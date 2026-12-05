#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// EXPAND-FIX-01: the own and allied actors the expansion rules read, kept from the world's add and remove events instead of being found by walking the world each time. World-free so the tests can drive it.
	/// It keeps no verdict and reads no actor type: the planner classifies an entry (ownership, life, visibility, then type) when a cursor pass reaches it, and re-checks it every time it reads it.
	/// Entries are kept in actor-id order, so every client pages through them the same way. A page is bounded by its caller (<see cref="Page"/>): nothing here walks the whole index except Prune and Clear,
	/// which run once at the seed and once when the alliances change.
	/// </summary>
	public sealed class AssetIndex<TOwner, TItem>
	{
		readonly struct Entry
		{
			public readonly TOwner Owner;
			public readonly TItem Item;

			public Entry(TOwner owner, TItem item)
			{
				Owner = owner;
				Item = item;
			}
		}

		readonly Dictionary<uint, Entry> entries = new();

		// Ascending actor ids: the page cursor is a binary search, so removing an entry while a pass is in progress never moves the cursor.
		readonly List<uint> order = new();

		public int Count => order.Count;

		/// <summary>Adds (or replaces) an entry.</summary>
		public void Add(uint id, TOwner owner, TItem item)
		{
			var replace = entries.ContainsKey(id);
			entries[id] = new Entry(owner, item);
			if (replace)
				return;

			var at = order.BinarySearch(id);
			order.Insert(~at, id);
		}

		public bool Remove(uint id)
		{
			if (!entries.Remove(id))
				return false;

			var at = order.BinarySearch(id);
			if (at >= 0)
				order.RemoveAt(at);

			return true;
		}

		public void Clear()
		{
			entries.Clear();
			order.Clear();
		}

		/// <summary>Drops every entry whose owner the predicate no longer keeps (an alliance ended). Returns how many were dropped. Runs once per alliance change.</summary>
		public int Prune(Func<TOwner, bool> keepOwner)
		{
			var dropped = 0;
			var kept = new List<uint>(order.Count);
			foreach (var id in order)
			{
				if (keepOwner(entries[id].Owner))
					kept.Add(id);
				else
				{
					entries.Remove(id);
					dropped++;
				}
			}

			if (dropped > 0)
			{
				order.Clear();
				order.AddRange(kept);
			}

			return dropped;
		}

		/// <summary>
		/// Appends up to <paramref name="max"/> entries with an id of at least <paramref name="cursor"/>, in id order, and returns how many it appended: fewer than <paramref name="max"/> = the end of the index.
		/// The caller continues at the last id it got plus one. A bounded step: O(log n + max).
		/// </summary>
		public int Page(uint cursor, int max, List<(uint Id, TItem Item)> into)
		{
			if (max <= 0)
				return 0;

			var at = order.BinarySearch(cursor);
			if (at < 0)
				at = ~at;

			var n = 0;
			for (; at < order.Count && n < max; at++, n++)
			{
				var id = order[at];
				into.Add((id, entries[id].Item));
			}

			return n;
		}
	}
}
