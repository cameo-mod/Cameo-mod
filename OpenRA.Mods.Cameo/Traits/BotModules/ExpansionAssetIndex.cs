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
	/// <summary>What an indexed actor is, as far as the expansion planner's access and exclusion rules care.</summary>
	[Flags]
	public enum IndexedAssetKind
	{
		None = 0,

		/// <summary>Gives a buildable area (a yard, or any building that gives build access).</summary>
		Provider = 1,

		/// <summary>A refinery.</summary>
		Refinery = 2,

		/// <summary>A mobile actor that can transform (an MCV candidate).</summary>
		Transformer = 4,
	}

	/// <summary>
	/// EXPAND-FIX-01: the own and allied actors the expansion rules read, kept from the world's add and remove events instead of being found by walking the world each time.
	/// World-free so the tests can drive it. Entries come out in actor-id order, so every client iterates them the same way. The index stores no verdict: the caller re-checks life, ownership
	/// and visibility each time it reads an entry, so a hidden, dead, captured or de-allied actor never governs anything.
	/// </summary>
	public sealed class AssetIndex<TOwner, TItem>
	{
		readonly struct Entry
		{
			public readonly TOwner Owner;
			public readonly TItem Item;
			public readonly IndexedAssetKind Kinds;

			public Entry(TOwner owner, TItem item, IndexedAssetKind kinds)
			{
				Owner = owner;
				Item = item;
				Kinds = kinds;
			}
		}

		readonly SortedDictionary<uint, Entry> entries = new();

		public int Count => entries.Count;

		/// <summary>Adds (or replaces) an entry. An actor of no indexed kind is not stored.</summary>
		public bool Add(uint id, TOwner owner, TItem item, IndexedAssetKind kinds)
		{
			if (kinds == IndexedAssetKind.None)
				return false;

			entries[id] = new Entry(owner, item, kinds);
			return true;
		}

		public bool Remove(uint id) => entries.Remove(id);

		public void Clear() => entries.Clear();

		/// <summary>Drops every entry whose owner the predicate no longer keeps (an alliance ended). Returns how many were dropped.</summary>
		public int Prune(Func<TOwner, bool> keepOwner)
		{
			List<uint> drop = null;
			foreach (var (id, e) in entries)
				if (!keepOwner(e.Owner))
					(drop ??= new List<uint>()).Add(id);

			if (drop == null)
				return 0;

			foreach (var id in drop)
				entries.Remove(id);

			return drop.Count;
		}

		/// <summary>The entries of a kind, in actor-id order.</summary>
		public IEnumerable<(uint Id, TItem Item)> Of(IndexedAssetKind kind)
		{
			foreach (var (id, e) in entries)
				if ((e.Kinds & kind) != 0)
					yield return (id, e.Item);
		}
	}
}
