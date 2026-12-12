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
	/// M8-0b G2 (addendum 03 section 5): paid cash per queue per window. Pure and measurement-only.
	/// Each tick the caller passes every live item with its cumulative paid amount. The paid cash of a queue in a window is the sum of
	/// the per-item paid deltas, signed: a refund lowers it while the item is still queued; a refund on an item that left its queue before the sample is not seen. An item's first observation only sets its baseline, so cash
	/// paid before the item was first seen is not counted. An item not observed in a window is forgotten at that window's close.
	/// </summary>
	public sealed class PaidCashPerQueue
	{
		sealed class Last
		{
			public int Paid;
			public long Gen;
		}

		readonly int windowTicks;
		readonly Dictionary<object, Last> lastPaid = new(ReferenceEqualityComparer.Instance);
		readonly Dictionary<int, long> totals = new();
		long windowStart = -1;
		long gen;

		public PaidCashPerQueue(int windowTicks)
		{
			if (windowTicks <= 0)
				throw new ArgumentOutOfRangeException(nameof(windowTicks));

			this.windowTicks = windowTicks;
		}

		/// <summary>One live item this tick, with its cumulative paid amount.</summary>
		public void Observe(object key, int queue, int resourcesPaid)
		{
			if (key == null)
				throw new ArgumentNullException(nameof(key));

			if (lastPaid.TryGetValue(key, out var last))
			{
				totals[queue] = (totals.TryGetValue(queue, out var t) ? t : 0) + (resourcesPaid - last.Paid);
				last.Paid = resourcesPaid;
				last.Gen = gen;
			}
			else
			{
				lastPaid[key] = new Last { Paid = resourcesPaid, Gen = gen };
				totals.TryAdd(queue, 0);
			}
		}

		/// <summary>
		/// Closes the window once <c>windowTicks</c> have passed since it opened. Returns the per-queue totals of the closed window, or null
		/// while it is still open. Items not observed during the closed window are forgotten.
		/// </summary>
		public IReadOnlyDictionary<int, long> Close(long worldTick)
		{
			if (windowStart < 0)
				windowStart = worldTick;

			if (worldTick - windowStart < windowTicks)
				return null;

			var closed = new Dictionary<int, long>(totals);
			totals.Clear();

			List<object> stale = null;
			foreach (var kv in lastPaid)
			{
				if (kv.Value.Gen == gen)
					continue;

				stale ??= new List<object>();
				stale.Add(kv.Key);
			}

			if (stale != null)
				foreach (var key in stale)
					lastPaid.Remove(key);

			gen++;
			windowStart = worldTick;
			return closed;
		}
	}
}
