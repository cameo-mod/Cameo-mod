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

namespace OpenRA.Mods.CA
{
	/// <summary>
	/// PERF-BB-01 lane D (#9): memo for AIUtils.IsAreaAvailable. The answer depends only on the owner's cells of the trait
	/// (Util.AdjacentCells reads the target cell only), the radius and the terrain set. A stored answer is reused while the owned
	/// list is exactly the same (same actor ids, same cells, same order). The list is compared element by element, not hashed,
	/// so a stale answer cannot be returned. Terrain is assumed static for the life of the world; tile changes are not in the key.
	/// </summary>
	public sealed class AreaAvailabilityMemo<TKey>
		where TKey : notnull
	{
		sealed class Entry
		{
			public readonly List<(uint Id, CPos Cell)> Own = new List<(uint Id, CPos Cell)>();
			public bool Value;
		}

		readonly Dictionary<TKey, Entry> entries = new Dictionary<TKey, Entry>();

		/// <summary>How many times <c>compute</c> ran (a miss). Read by tests and the dev log only.</summary>
		public int Recomputes { get; private set; }

		/// <summary>Returns the memoised answer for <paramref name="key"/> when <paramref name="own"/> matches the stored list; otherwise runs <paramref name="compute"/> and stores it.</summary>
		public bool Resolve(TKey key, IReadOnlyList<(uint Id, CPos Cell)> own, Func<bool> compute)
		{
			if (!entries.TryGetValue(key, out var entry))
				entries[key] = entry = new Entry();
			else if (Same(entry.Own, own))
				return entry.Value;

			entry.Own.Clear();
			entry.Own.AddRange(own);
			entry.Value = compute();
			Recomputes++;
			return entry.Value;
		}

		static bool Same(List<(uint Id, CPos Cell)> stored, IReadOnlyList<(uint Id, CPos Cell)> own)
		{
			if (stored.Count != own.Count)
				return false;

			for (var i = 0; i < own.Count; i++)
				if (stored[i].Id != own[i].Id || stored[i].Cell != own[i].Cell)
					return false;

			return true;
		}
	}
}
