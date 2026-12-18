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
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// YURI-HARV-COUNT-01 (row yuri_harv_count_01): the glue of HarvesterProducersCA. The harvester module is the one owner of the harvester counts: the unit
	// builder asks it (CountOwnHarvesters) instead of filtering HarvesterTypes itself. The spawner sets are derived once per ruleset while the player actor
	// is built (load time, no work after tick 10). USER 12-18: a spawner refinery is a refinery AND its full harvester quota; its slaves are never a buy demand.
	public partial class HarvesterBotModuleCA
	{
		static readonly ConditionalWeakTable<IReadOnlyDictionary<string, ActorInfo>, Dictionary<string, int>> ProducersByRules = new();
		static readonly Dictionary<string, int> NoProducers = new(StringComparer.Ordinal);

		AblationLatch ablateHarvCountByTrait;

		// The spawner producer units of the ruleset, name -> the harvesters each brings (HARV-VALUE-02 sizes them in miners; here the DEV row only).
		Dictionary<string, int> harvesterProducers = NoProducers;

		// The own producer units (alive, not deployed yet); null with the switch off.
		ActorIndex.OwnerAndNames producerIndex;

		// The refinery types that spawn their own harvesters (a deployed Yuri miner, the Naxis refinery), name -> harvesters it spawns.
		Dictionary<string, int> spawnerRefineryYield = NoProducers;

		/// <summary>The row is on: harvesters are counted by trait and a spawner refinery fills its own harvester quota.</summary>
		public bool HarvCountByTraitOn => producerIndex != null && !ablateHarvCountByTrait.Off(player, AblationIds.YuriHarvCount01);

		/// <summary>The spawner producer units of the ruleset with their yield (empty with the switch off). Shared: never modify.</summary>
		public IReadOnlyDictionary<string, int> HarvesterProducers => harvesterProducers;

		void YuriHarvCountInit(HarvesterBotModuleCAInfo info)
		{
			if (!info.HarvesterCountByTrait)
				return;

			var rules = world.Map.Rules.Actors;
			harvesterProducers = ProducersByRules.GetValue(rules, r => HarvesterProducersCA.Derive(r));
			producerIndex = new ActorIndex.OwnerAndNames(world, harvesterProducers.Keys, player);

			spawnerRefineryYield = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var name in info.RefineryTypes)
				if (rules.TryGetValue(name, out var refinery))
				{
					var spawned = HarvesterProducersCA.SpawnedHarvesters(refinery, rules);
					if (spawned > 0)
						spawnerRefineryYield[name] = spawned;
				}
		}

		/// <summary>The own standing spawner refineries whose spawner is spawning now (row on only; a paused master, as on the TKM refinery before its plug, is a plain refinery).</summary>
		public int OwnSpawnerRefineries()
		{
			var n = 0;
			foreach (var a in refineries.Actors)
				if (SpawningRefinery(a))
					n++;

			return n;
		}

		bool SpawningRefinery(Actor a) =>
			!a.IsDead && a.IsInWorld && spawnerRefineryYield.ContainsKey(a.Info.Name)
				&& HarvesterProducersCA.SpawnerActive(a.TraitsImplementing<BaseSpawnerMaster>().Select(m => (m.IsTraitDisabled, m.IsTraitPaused)));

		/// <summary>
		/// F1 (row on only): the live harvesters = every own Harvester-trait actor that is no spawned slave, plus <paramref name="quotaPerRefinery"/> for each
		/// standing spawner refinery (the miner fills its own refinery's quota; a lost slave is no shortfall).
		/// </summary>
		public int CountOwnHarvesters(int quotaPerRefinery)
		{
			var bought = 0;
			foreach (var a in world.ActorsHavingTrait<Harvester>())
				if (a.Owner == player && !a.IsDead && a.IsInWorld && HarvesterProducersCA.CountsAsHarvester(a.Info))
					bought++;

			return HarvesterProducersCA.Live(bought, OwnSpawnerRefineries(), quotaPerRefinery);
		}

		/// <summary>F3 (row on): the listed harvester an own enabled queue can build now (cheapest, then by name); null = none, no request.</summary>
		ActorInfo BuildableHarvesterProduct()
		{
			var seen = new HashSet<string>(StringComparer.Ordinal);
			var candidates = new List<(string Name, int Cost, int Yield)>();
			var infos = new Dictionary<string, ActorInfo>(StringComparer.Ordinal);
			foreach (var q in world.ActorsWithTrait<ProductionQueue>())
			{
				if (q.Actor.Owner != player || !q.Trait.Enabled)
					continue;

				foreach (var item in q.Trait.BuildableItems())
					if (Info.HarvesterTypes.Contains(item.Name) && seen.Add(item.Name))
					{
						candidates.Add((item.Name, item.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0, 1));
						infos[item.Name] = item;
					}
			}

			var pick = HarvesterProducersCA.PickBuildable(candidates);
			return pick != null ? infos[pick] : null;
		}

#if CAMEO_DEV_LOGGING
		// DEV only (Orchestrator 12-18: prove the Yuri income gap at the next playtest): per spawner economy, every SpawnerRowTicks, the deployed spawner
		// refineries, the mobile producers, the live spawned harvesters against the spawn capacity (slave survival) and the income of the window per spawner refinery.
		const int SpawnerRowTicks = 750;
		int spawnerRowTick = -1;
		int spawnerRowEarned;
		PlayerResources spawnerRowResources;

		void SpawnerEconomyRow(int tick)
		{
			if (!HarvCountByTraitOn || decisionHub?.Decisions.Enabled != true || (spawnerRowTick >= 0 && tick - spawnerRowTick < SpawnerRowTicks))
				return;

			spawnerRowResources ??= player.PlayerActor.TraitOrDefault<PlayerResources>();
			var earned = spawnerRowResources?.Earned ?? 0;
			var window = spawnerRowTick < 0 ? 0 : earned - spawnerRowEarned;
			var windowTicks = spawnerRowTick < 0 ? 0 : tick - spawnerRowTick;
			spawnerRowTick = tick;
			spawnerRowEarned = earned;

			int spawnerRefineries = 0, capacity = 0;
			foreach (var a in refineries.Actors)
				if (SpawningRefinery(a) && spawnerRefineryYield.TryGetValue(a.Info.Name, out var spawned))
				{
					spawnerRefineries++;
					capacity += spawned;
				}

			var mobile = producerIndex.Actors.Count(a => !a.IsDead && a.IsInWorld);
			if (spawnerRefineries == 0 && mobile == 0)
				return;

			var slaves = world.ActorsHavingTrait<Harvester>().Count(a => a.Owner == player && !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BaseSpawnerSlaveInfo>());
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "spawner_econ")
				.Int("spawner_refineries", spawnerRefineries)
				.Int("mobile_producers", mobile)
				.Int("slaves_live", slaves)
				.Int("slaves_capacity", capacity)
				.Int("earned_window", window)
				.Int("window_ticks", windowTicks)
				.Int("earned_per_spawner_refinery", spawnerRefineries > 0 ? window / spawnerRefineries : 0));
		}
#endif
	}
}
