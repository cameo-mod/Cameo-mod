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
	/// <summary>One production item, closed once: ticks at the head of its queue, payment-stall ticks, and paused, producer-paused and low-power ticks counted apart.</summary>
	public readonly record struct PayStallRecord(int Queue, string Item, long HeadTicks, long StallTicks, long PausedTicks, long LowPowerTicks, long PausedProducerTicks, bool Done);

	/// <summary>
	/// M8-0b G3 (addendum 04): measures payment stall per production item. Pure and measurement-only: it never influences a decision.
	/// The engine's ProductionItem.Tick returns before RemainingTime-- exactly when a cash payment fails, so RemainingTime falls only on a
	/// tick that progressed. A payment stall is a tick at head, started, not done, not paused, producer not paused, power normal, where
	/// RemainingTime did not fall. (ResourcesPaid is not used: it counts only the ore-funded share.)
	/// Producer-paused ticks (every production trait of the queue paused, so the engine skips the head) are a bucket of their own, never a stall.
	/// The first observation after a start only sets the baseline. A done item is recorded once and then only kept until it leaves its queue.
	/// An item that leaves its queue unfinished is recorded with Done = false. A disabled queue is not in the walk (FindQueues returns enabled
	/// queues only), so an item whose queue was just disabled shows as left unfinished. Keys are compared by reference. An older tick is ignored.
	/// </summary>
	public sealed class PayStallTracker
	{
		sealed class Entry
		{
			public int Queue;
			public string Item;
			public long HeadTicks;
			public long StallTicks;
			public long PausedTicks;
			public long LowPowerTicks;
			public long PausedProducerTicks;
			public long LastSeen = -1;
			public int LastRemaining;
			public bool HasBaseline;
			public bool Closed;
		}

		readonly Dictionary<object, Entry> entries = new(ReferenceEqualityComparer.Instance);
		readonly List<PayStallRecord> records = new();
		long tick = -1;
#if CAMEO_DEV_LOGGING
		internal bool StalledOnObservation { get; private set; }
#endif

		/// <summary>Starts a tick. An older tick is ignored.</summary>
		public void BeginTick(long worldTick)
		{
			if (worldTick < tick)
				return;

			tick = worldTick;
		}

		/// <summary>
		/// One live item this tick. <paramref name="remainingTime"/> is the item's RemainingTime (ProductionItem.RemainingTime).
		/// <paramref name="producerPaused"/> is true when every production trait of the item's queue is paused (the engine skips the head).
		/// </summary>
		public void Observe(object key, int queue, string item, bool atHead, bool started, bool done, bool paused, bool powerNormal, int remainingTime, bool producerPaused = false)
		{
#if CAMEO_DEV_LOGGING
			StalledOnObservation = false;
#endif
			if (key == null)
				throw new ArgumentNullException(nameof(key));

			if (!entries.TryGetValue(key, out var e))
			{
				e = new Entry { Queue = queue, Item = item };
				entries[key] = e;
			}

			if (e.LastSeen == tick)
				return;

			e.LastSeen = tick;
			if (e.Closed)
				return;

			if (done)
			{
				e.Closed = true;
				records.Add(new PayStallRecord(e.Queue, e.Item, e.HeadTicks, e.StallTicks, e.PausedTicks, e.LowPowerTicks, e.PausedProducerTicks, true));
				return;
			}

			if (!started)
				return;

			if (paused)
			{
				e.PausedTicks++;
				e.LastRemaining = remainingTime;
				e.HasBaseline = true;
				return;
			}

			if (producerPaused)
			{
				e.PausedProducerTicks++;
				e.LastRemaining = remainingTime;
				e.HasBaseline = true;
				return;
			}

			if (!powerNormal)
			{
				e.LowPowerTicks++;
				e.LastRemaining = remainingTime;
				e.HasBaseline = true;
				return;
			}

			if (atHead && e.HasBaseline)
			{
				e.HeadTicks++;
				if (remainingTime >= e.LastRemaining)
				{
					e.StallTicks++;
#if CAMEO_DEV_LOGGING
					StalledOnObservation = true;
#endif
				}
			}

			e.LastRemaining = remainingTime;
			e.HasBaseline = true;
		}

		/// <summary>
		/// Closes the tick. An item not observed this tick has left its queue: if it was never closed, it is recorded with Done = false;
		/// either way it is forgotten.
		/// </summary>
		public void EndTick()
		{
			List<object> gone = null;
			foreach (var kv in entries)
			{
				if (kv.Value.LastSeen == tick)
					continue;

				gone ??= new List<object>();
				gone.Add(kv.Key);
			}

			if (gone == null)
				return;

			foreach (var key in gone)
			{
				var e = entries[key];
				if (!e.Closed)
					records.Add(new PayStallRecord(e.Queue, e.Item, e.HeadTicks, e.StallTicks, e.PausedTicks, e.LowPowerTicks, e.PausedProducerTicks, false));
				entries.Remove(key);
			}
		}

		/// <summary>The records closed since the last drain, in the order they closed. Clears them.</summary>
		public IReadOnlyList<PayStallRecord> Drain()
		{
			var drained = records.ToArray();
			records.Clear();
			return drained;
		}

		/// <summary>Items currently tracked (live, or done and still in the queue).</summary>
		public int Live => entries.Count;
	}
}
