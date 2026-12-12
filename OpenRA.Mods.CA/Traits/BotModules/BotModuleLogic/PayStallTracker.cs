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
	/// <summary>One finished (or cancelled) production item: ticks at the head of its queue and ticks in which its payment did not move.</summary>
	public readonly record struct PayStallRecord(int Queue, string Item, long HeadTicks, long StallTicks, bool Done);

	/// <summary>
	/// M8-0b G3 (addendum 04): measures payment stall per production item. Pure and measurement-only: it never influences a decision.
	/// Each tick the caller passes every live item of every queue (<see cref="BeginTick"/>, <see cref="Observe"/>, <see cref="EndTick"/>).
	/// An item is at head while it is the queue's current item and not done. A tick is a payment stall when the item is at head, not done,
	/// and its paid amount did not rise since the previous observation. The first observation only sets the baseline, so it counts nothing.
	/// An item that leaves the queue without finishing is recorded with Done = false. Keys are compared by reference.
	/// </summary>
	public sealed class PayStallTracker
	{
		sealed class Entry
		{
			public int Queue;
			public string Item;
			public long HeadTicks;
			public long StallTicks;
			public long LastSeen = -1;
			public long LastPaid;
			public bool HasBaseline;
		}

		readonly Dictionary<object, Entry> entries = new(ReferenceEqualityComparer.Instance);
		readonly List<PayStallRecord> records = new();
		long tick = -1;

		/// <summary>Starts a tick. Ticks must not go backwards; an older tick is ignored.</summary>
		public void BeginTick(long worldTick)
		{
			if (worldTick < tick)
				throw new ArgumentOutOfRangeException(nameof(worldTick));

			tick = worldTick;
		}

		/// <summary>One live item this tick. <paramref name="resourcesPaid"/> is its cumulative paid amount.</summary>
		public void Observe(object key, int queue, string item, bool atHead, bool done, int resourcesPaid)
		{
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
			if (done)
			{
				records.Add(new PayStallRecord(e.Queue, e.Item, e.HeadTicks, e.StallTicks, true));
				entries.Remove(key);
				return;
			}

			if (e.HasBaseline && atHead)
			{
				e.HeadTicks++;
				if (resourcesPaid <= e.LastPaid)
					e.StallTicks++;
			}

			e.LastPaid = resourcesPaid;
			e.HasBaseline = true;
		}

		/// <summary>Closes the tick: an item not observed this tick has left its queue unfinished and is recorded with Done = false.</summary>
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
				records.Add(new PayStallRecord(e.Queue, e.Item, e.HeadTicks, e.StallTicks, false));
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

		/// <summary>Items currently tracked (live, not yet closed).</summary>
		public int Live => entries.Count;
	}
}
