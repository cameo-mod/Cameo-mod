#region Copyright & License Information
/*
 * Copyright (c) The Cameo Developers (see AUTHORS)
 * This file is part of Cameo, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// ALLOC-GC-01 batch 1: the live-actor list and the per-owner lists of one BotSituation rebuild, kept by the owner and refilled in place.
	// It replaces `World.Actors.Where(live).ToArray()` plus `GroupBy(Owner).ToDictionary(.ToArray())` (about 200 KB per rebuild at 4,000 actors).
	// Same content, same order: the live list follows World.Actors; each owner list follows World.Actors; owners enter the dictionary in the order
	// their first live actor appears. The lists are scratch: only the rebuild that filled them may read them, nothing keeps one past the rebuild
	// (a snapshot that publishes actors takes its own array, as OwnBuildingSnapshot does).
	internal sealed class BotActorBuckets
	{
		// Bound (ALLOC-GC-01 rule): a list that grew past this is dropped on the next reset, so no permanent large-object buffer outlives a crowded moment.
		internal const int RetainCapacity = 16384;

		// The answer for an owner with no live actor. Never written: a reader only reads or enumerates it.
		internal static readonly List<Actor> None = new(0);

		List<Actor> live = new();
		readonly Dictionary<OpenRA.Player, List<Actor>> byOwner = new();
		readonly List<List<Actor>> pool = new();
		int poolUsed;

		internal ArmyBusySnapshot Busy;

		internal List<Actor> Live => live;
		internal Dictionary<OpenRA.Player, List<Actor>> ByOwner => byOwner;

		internal void Rebuild(IEnumerable<Actor> world)
		{
			Reset();
			foreach (var a in world)
			{
				if (!a.IsInWorld || a.IsDead)
					continue;

				Busy?.Friendly(a);
				live.Add(a);
				if (!byOwner.TryGetValue(a.Owner, out var list))
				{
					list = Rent();
					byOwner.Add(a.Owner, list);
				}

				list.Add(a);
			}
		}

		// MASTERAI-COST-02: a rebuild that runs over several bot visits drops what died, left the world or changed hands since the walk.
		internal void DropGone()
		{
			live.RemoveAll(static a => a.IsDead || !a.IsInWorld);
			foreach (var pair in byOwner)
			{
				var owner = pair.Key;
				pair.Value.RemoveAll(a => a.IsDead || !a.IsInWorld || a.Owner != owner);
			}
		}

		// Drops every actor reference (a dead building keeps its whole trait graph alive while a list holds it). Called when the rebuild is done.
		internal void Release()
		{
			Reset();
		}

		void Reset()
		{
			byOwner.Clear();
			for (var i = 0; i < poolUsed; i++)
			{
				pool[i].Clear();
				if (pool[i].Capacity > RetainCapacity)
					pool[i] = new List<Actor>();
			}

			poolUsed = 0;
			live.Clear();
			if (live.Capacity > RetainCapacity)
				live = new List<Actor>();
		}

		List<Actor> Rent()
		{
			if (poolUsed == pool.Count)
				pool.Add(new List<Actor>());

			return pool[poolUsed++];
		}
	}
}
