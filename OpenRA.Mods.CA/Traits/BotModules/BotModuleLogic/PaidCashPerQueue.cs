#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// One closed window of one queue: <c>Paid</c> is the sum of the signed paid deltas (cash AND stored ore, see <see cref="PaidCashPerQueue"/>),
	/// <c>LeftUnfinished</c> counts the items that left the queue before they were done, and <c>Incomplete</c> is true when some of the paid cash
	/// cannot be attributed to a tick of the window.
	/// </summary>
	public readonly record struct PaidQueueWindow(long Paid, int LeftUnfinished, bool Incomplete);

	/// <summary>
	/// M8-0b G2 (addendum 03 section 5): paid cost per queue per window. Pure and measurement-only.
	/// Each tick the caller calls <see cref="BeginTick"/>, passes every live item to <see cref="Observe"/>, then calls <see cref="Close"/> with the
	/// same tick. An item's paid amount is <c>TotalCost - RemainingCost</c>, which falls with every successful payment whatever funded it, so the
	/// total is cash and stored ore together, not cash alone; a refund lowers it. The window's Paid is the sum of the per-item deltas of the queue.
	/// Nothing is guessed: an item that is first seen with a nonzero paid amount, or that leaves its queue unfinished (replaced, cancelled, or
	/// removed mid-window), makes the window of its queue Incomplete. Its departure tick is the tick Close first sees it gone.
	/// </summary>
	public sealed class PaidCashPerQueue
	{
		sealed class Item
		{
			public int Queue;
			public int Paid;
			public bool Done;
			public long Seen = -1;
		}

		sealed class Tally
		{
			public long Paid;
			public int LeftUnfinished;
			public bool Incomplete;
		}

		readonly int windowTicks;
		readonly Dictionary<object, Item> items = new(ReferenceEqualityComparer.Instance);
		readonly Dictionary<int, Tally> tallies = new();
		long tick = -1;
		long windowStart = -1;
#if CAMEO_DEV_LOGGING
		internal long PaymentOnObservation { get; private set; }
		internal bool PaymentBaselineUnknown { get; private set; }
		internal bool FirstPaymentObservation { get; private set; }
		internal Action<object, bool> ItemDeparted { get; set; }
#endif

		public PaidCashPerQueue(int windowTicks)
		{
			if (windowTicks <= 0)
				throw new ArgumentOutOfRangeException(nameof(windowTicks));

			this.windowTicks = windowTicks;
		}

		/// <summary>Starts a tick. An older tick is ignored.</summary>
		public void BeginTick(long worldTick)
		{
			if (worldTick >= tick)
				tick = worldTick;
		}

		/// <summary>One live item this tick, with its cumulative paid amount. A second observation of the same item in a tick is ignored.</summary>
		public void Observe(object key, int queue, int resourcesPaid, bool done = false)
		{
#if CAMEO_DEV_LOGGING
			PaymentOnObservation = 0;
			PaymentBaselineUnknown = false;
			FirstPaymentObservation = false;
#endif
			if (key == null)
				throw new ArgumentNullException(nameof(key));

			if (!items.TryGetValue(key, out var item))
			{
				items[key] = new Item { Queue = queue, Paid = resourcesPaid, Done = done, Seen = tick };
				var first = TallyOf(queue);
				// The cash paid before the first sight is unknown: a nonzero baseline makes the window incomplete, it is not guessed.
				if (resourcesPaid != 0)
					first.Incomplete = true;
#if CAMEO_DEV_LOGGING
				PaymentBaselineUnknown = resourcesPaid != 0;
				FirstPaymentObservation = true;
#endif
				return;
			}

			if (item.Seen == tick)
				return;

			item.Seen = tick;
			TallyOf(item.Queue).Paid += resourcesPaid - item.Paid;
#if CAMEO_DEV_LOGGING
			PaymentOnObservation = (long)resourcesPaid - item.Paid;
#endif
			item.Paid = resourcesPaid;
			item.Done = done;
		}

		/// <summary>
		/// Ends the tick: an item not observed in it has left its queue. An unfinished departure is counted and makes its queue's window Incomplete.
		/// Then the window closes once <c>windowTicks</c> have passed since it opened: the per-queue windows are returned and the next window starts.
		/// Returns null while the window is still open. The first call opens the window.
		/// </summary>
		public IReadOnlyDictionary<int, PaidQueueWindow> Close(long worldTick)
		{
			if (windowStart < 0)
				windowStart = worldTick;

			List<object> gone = null;
			foreach (var kv in items)
			{
				if (kv.Value.Seen == worldTick)
					continue;

				gone ??= new List<object>();
				gone.Add(kv.Key);
			}

			if (gone != null)
				foreach (var key in gone)
				{
					var item = items[key];
					if (!item.Done)
					{
						var tally = TallyOf(item.Queue);
						tally.LeftUnfinished++;
						tally.Incomplete = true;
					}

#if CAMEO_DEV_LOGGING
					ItemDeparted?.Invoke(key, !item.Done);
#endif

					items.Remove(key);
				}

			if (worldTick - windowStart < windowTicks)
				return null;

			var closed = new Dictionary<int, PaidQueueWindow>(tallies.Count);
			foreach (var kv in tallies)
				closed[kv.Key] = new PaidQueueWindow(kv.Value.Paid, kv.Value.LeftUnfinished, kv.Value.Incomplete);

			tallies.Clear();
			windowStart = worldTick;
			return closed;
		}

		Tally TallyOf(int queue)
		{
			if (!tallies.TryGetValue(queue, out var tally))
			{
				tally = new Tally();
				tallies[queue] = tally;
			}

			return tally;
		}
	}
}
