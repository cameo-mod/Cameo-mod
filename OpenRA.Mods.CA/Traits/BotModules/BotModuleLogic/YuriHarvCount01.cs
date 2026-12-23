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
	// 0 harvesters on 5 refineries all game and asked for a random foreign-faction harvester. USER ruling 12-18 (binding): a spawner miner is BOTH a refinery
	// and that refinery's harvester; its slaves are free and never a buy demand. With the row on:
	// F1 a standing spawner refinery (its spawner master spawns Harvester actors: a deployed Yuri miner, the Naxis refinery) fills its refinery slot AND that
	//    refinery's full harvester quota; spawned slaves (BaseSpawnerSlave) are not counted one by one, so a lost slave is never a harvester shortfall; every
	//    other own Harvester-trait actor counts, whatever its buildability;
	// F2 the spawner producers (a buildable unit whose spawner master, directly or through Transforms.IntoActor, spawns Harvester actors) are derived with
	//    their yield. They are never bought to fill a harvester quota: HARV-VALUE-02 sizes them in MINERS. Here they feed only the DEV row;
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

		/// <summary>
		/// F1 (USER 12-18): the live harvesters = every own Harvester-trait actor that is no spawned slave, plus the full quota of every standing spawner
		/// refinery (a miner is a refinery and its harvesters in one unit; its slaves are free).
		/// </summary>
		public static int Live(IEnumerable<ActorInfo> ownHarvesters, int spawnerRefineries, int quotaPerRefinery)
		{
			var live = 0;
			foreach (var info in ownHarvesters)
				if (CountsAsHarvester(info))
					live++;

			return Live(live, spawnerRefineries, quotaPerRefinery);
		}

		/// <summary>F1: the same sum from counts (the glue counts in its own loop, no list).</summary>
		public static int Live(int boughtHarvesters, int spawnerRefineries, int quotaPerRefinery) =>
			Math.Max(0, boughtHarvesters) + Math.Max(0, spawnerRefineries) * Math.Max(0, quotaPerRefinery);

		/// <summary>F1: a Harvester-trait actor that is no spawned slave.</summary>
		public static bool CountsAsHarvester(ActorInfo info) => info.HasTraitInfo<HarvesterInfo>() && !info.HasTraitInfo<BaseSpawnerSlaveInfo>();

		/// <summary>
		/// Sonnet F1 on 96d79e13: a spawner refinery fills its quota only while one of its spawner masters is spawning (enabled and not paused). The TKM refinery's
		/// master is paused until its Support Labor plug, so before it the refinery is a plain refinery that needs bought harvesters.
		/// </summary>
		public static bool SpawnerActive(IEnumerable<(bool Disabled, bool Paused)> masters)
		{
			foreach (var (disabled, paused) in masters)
				if (!disabled && !paused)
					return true;

			return false;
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
