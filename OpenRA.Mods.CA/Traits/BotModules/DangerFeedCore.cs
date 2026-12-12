#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 6 (M3-b) S1: the world-free ring behind the danger feed. A fixed-size ring keeps the newest
	/// <see cref="Capacity"/> items; <see cref="Sequence"/> counts every item ever appended, so a cursor is a plain integer.
	/// A cursor that fell behind the ring receives the oldest kept item and the lost count is reported as dropped. No allocation
	/// per append; <see cref="ReadSince"/> only adds to the caller's list.
	/// </summary>
	public sealed class DangerFeedCore<T> where T : struct
	{
		readonly T[] ring;
		int sequence;

		public DangerFeedCore(int capacity)
		{
			if (capacity < 1)
				throw new ArgumentOutOfRangeException(nameof(capacity), "A feed ring holds at least one item.");

			ring = new T[capacity];
		}

		public int Capacity => ring.Length;

		/// <summary>Items ever appended (not the ring fill). Grows by one per <see cref="Append"/>.</summary>
		public int Sequence => sequence;

		public void Append(in T item)
		{
			ring[sequence % ring.Length] = item;
			sequence++;
		}

		/// <summary>
		/// Adds the items after <paramref name="cursor"/> to <paramref name="into"/>, oldest first, and returns the new cursor
		/// (the current <see cref="Sequence"/>). <paramref name="dropped"/> counts the items between the cursor and the ring that
		/// were overwritten before this read.
		/// </summary>
		public int ReadSince(int cursor, List<T> into, out int dropped)
		{
			dropped = 0;
			var oldest = Math.Max(0, sequence - ring.Length);
			if (cursor < oldest)
			{
				dropped = oldest - cursor;
				cursor = oldest;
			}

			for (var s = cursor; s < sequence; s++)
				into.Add(ring[s % ring.Length]);

			return sequence;
		}
	}
}
