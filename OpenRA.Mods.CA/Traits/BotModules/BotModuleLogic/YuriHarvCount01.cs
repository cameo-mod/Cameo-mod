#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// YURI-HARV-COUNT-01 (YURI_ECON_RCA_01 7b821e45, Orchestrator ruling 12-18; row yuri_harv_count_01). The derived harvester role keeps only actors a queue
	// can build (BotRoleSets.DeriveOnlyBuildable), so spawned harvesters such as the Yuri slaves (YRSLAV, no Queue) are in no harvester list: the bot counted
	// 0 harvesters on 5 refineries all game and asked for a random foreign-faction harvester. With the row on:
	// F1 live harvesters = every own actor with the Harvester trait, whatever its buildability;
	// F2 the build set also holds the spawner producers: a buildable unit whose spawner master (directly, or through Transforms.IntoActor) spawns Harvester
	//    actors, each worth the harvesters it brings (its yield); a producer that is alive but has not spawned yet counts as pending harvesters;
	// F3 a harvester request names only an item an own queue can build now, never the mod-wide random fallback.
	// Everything is derived from traits at load; no type list. Row off = today, bit for bit.
	public static partial class AblationIds
	{
		public const string YuriHarvCount01 = "yuri_harv_count_01";
	}

	public static class HarvesterProducersCA
	{
		/// <summary>The Harvester actors the spawner masters of <paramref name="info"/> spawn (one per Actors entry whose actor has the Harvester trait).</summary>
		public static int SpawnedHarvesters(ActorInfo info, IReadOnlyDictionary<string, ActorInfo> rules)
		{
			var n = 0;
			foreach (var spawner in info.TraitInfos<BaseSpawnerMasterInfo>())
				foreach (var name in spawner.Actors)
					if (name != null && rules.TryGetValue(name.ToLowerInvariant(), out var spawned) && spawned.HasTraitInfo<HarvesterInfo>())
						n++;

			return n;
		}

		/// <summary>
		/// The harvesters one <paramref name="info"/> brings: 1 for a harvester; else what its spawner masters spawn; else what the actor it transforms into
		/// spawns (one step, so a deploy-to-refinery miner counts). 0 = not a harvester producer.
		/// </summary>
		public static int Yield(ActorInfo info, IReadOnlyDictionary<string, ActorInfo> rules)
		{
			if (info.HasTraitInfo<HarvesterInfo>())
				return 1;

			var own = SpawnedHarvesters(info, rules);
			if (own > 0)
				return own;

			var best = 0;
			foreach (var transforms in info.TraitInfos<TransformsInfo>())
				if (transforms.IntoActor != null && rules.TryGetValue(transforms.IntoActor.ToLowerInvariant(), out var into))
					best = Math.Max(best, into.HasTraitInfo<HarvesterInfo>() ? 1 : SpawnedHarvesters(into, rules));

			return best;
		}

		/// <summary>
		/// The spawner producers of a ruleset, name -> yield: units (no Building) a queue can build (Buildable with a Queue) that are no harvester themselves
		/// and bring at least one Harvester actor. Buildings are left to the base builder (a deployed miner is a refinery there). Static per ruleset.
		/// </summary>
		public static Dictionary<string, int> Derive(IReadOnlyDictionary<string, ActorInfo> rules)
		{
			var producers = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var pair in rules)
			{
				var info = pair.Value;
				if (info.HasTraitInfo<HarvesterInfo>() || info.HasTraitInfo<BuildingInfo>())
					continue;

				var buildable = info.TraitInfoOrDefault<BuildableInfo>();
				if (buildable == null || buildable.Queue.Count == 0)
					continue;

				var yield = Yield(info, rules);
				if (yield > 0)
					producers[pair.Key] = yield;
			}

			return producers;
		}

		/// <summary>F1 and F2: live = own actors with the Harvester trait; pending = the yield of own producers that are alive (not spawned yet).</summary>
		public static (int Live, int Pending) Count(IEnumerable<ActorInfo> ownActors, IReadOnlyDictionary<string, int> producers)
		{
			int live = 0, pending = 0;
			foreach (var info in ownActors)
			{
				if (info.HasTraitInfo<HarvesterInfo>())
					live++;
				else if (producers.TryGetValue(info.Name, out var yield))
					pending += yield;
			}

			return (live, pending);
		}

		/// <summary>F3: the item a harvester request may name: only one an own queue can build now (the cheapest per harvester, then by name); none = null.</summary>
		public static string PickBuildable(IEnumerable<(string Name, int Cost, int Yield)> buildable)
		{
			string best = null;
			long bestCost = 0, bestYield = 1;
			foreach (var (name, cost, yield) in buildable)
			{
				if (yield <= 0)
					continue;

				// cost / yield compared as cross products, no division
				var better = best == null || (long)cost * bestYield < bestCost * yield
					|| ((long)cost * bestYield == bestCost * yield && string.CompareOrdinal(name, best) < 0);
				if (better)
				{
					best = name;
					bestCost = cost;
					bestYield = yield;
				}
			}

			return best;
		}
	}
}
