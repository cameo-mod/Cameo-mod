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
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// HARV-VALUE-02 (row harv_income_edge_01): the glue of HarvIncomeEdgeCA. The harvester module is the one sizing owner; it buys nothing itself.
	// Normal path: the unit builder's count target (RefreshHarvesterCounts) asks IncomeEdgeTarget. Spawner path: the base builder's refinery stage asks
	// SpawnerMinerWanted when its own refinery want is met, and offers the spawner refinery (the deployed miner) through its existing gates.
	// Static work (the fields, the per-type values, the miner locomotor) is done at load; the enemy value and the free fields are re-read at most every
	// EdgeInputTicks (perf budget, not a behaviour value).
	public partial class HarvesterBotModuleCA
	{
		const int EdgeInputTicks = 125;

		// A refinery docks beside its field: one standing within this many cells of the field's box holds it (field geometry, not a behaviour value).
		const int FieldHoldRadius = 4;

		AblationLatch ablateIncomeEdge;
		IBotLearnedKnobs edgeKnobs;
		bool edgeKnobsResolved;
		IBotObservedEnemyProvider observedEnemy;
		bool observedEnemyResolved;

		// Load time: the cheapest listed harvester (fallback value per harvester), the harvester value each spawner refinery type brings, the fields and
		// the mobile miner's locomotor.
		int listedHarvesterCost;
		readonly Dictionary<string, int> spawnerRefineryValue = new(StringComparer.Ordinal);
		HashSet<string> spawnerRefineryTypes = new(StringComparer.Ordinal);
		HarvIncomeEdgeCA.Field[] fields = Array.Empty<HarvIncomeEdgeCA.Field>();
		Locomotor minerLocomotor;
		IPathFinder pathFinder;

		int edgeInputTick = -1;
		long edgeEnemyValue;
		int freeFieldTick = -1;
		int freeFieldsLast;
		readonly Dictionary<Player, long> enemyValueByOwner = new();
		readonly List<CPos> holdingRefineries = new();

		/// <summary>The row is on.</summary>
		public bool IncomeEdgeOn => Info.HarvIncomeEdge && !ablateIncomeEdge.Off(player, AblationIds.HarvIncomeEdge01);

		/// <summary>The spawner refinery types (a deployed Yuri miner, the Naxis refinery); empty unless the trait count row is armed.</summary>
		public IReadOnlySet<string> SpawnerRefineryTypes => spawnerRefineryTypes;

		void IncomeEdgeInit(HarvesterBotModuleCAInfo info)
		{
			if (!info.HarvIncomeEdge)
				return;

			var rules = world.Map.Rules.Actors;
			listedHarvesterCost = 0;
			foreach (var name in info.HarvesterTypes)
				if (rules.TryGetValue(name, out var harvester))
				{
					var cost = harvester.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
					if (cost > 0 && (listedHarvesterCost == 0 || cost < listedHarvesterCost))
						listedHarvesterCost = cost;
				}

			// The spawner refinery set comes from the trait count row (YuriHarvCountInit runs first); without it no spawner path.
			spawnerRefineryTypes = new HashSet<string>(spawnerRefineryYield.Keys, StringComparer.Ordinal);
			foreach (var name in spawnerRefineryTypes)
			{
				long value = 0;
				foreach (var master in rules[name].TraitInfos<BaseSpawnerMasterInfo>())
					foreach (var spawned in master.Actors)
						if (rules.TryGetValue(spawned.ToLowerInvariant(), out var slave) && slave.HasTraitInfo<HarvesterInfo>())
							value += slave.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

				spawnerRefineryValue[name] = (int)Math.Min(int.MaxValue, value);
			}
		}

		// WorldLoaded (after resourceTypesByCell is filled): the fields and the miner locomotor, only for a player whose rules hold a spawner refinery.
		void IncomeEdgeWorldLoaded(World w)
		{
			if (!Info.HarvIncomeEdge || spawnerRefineryTypes.Count == 0)
				return;

			fields = HarvIncomeEdgeCA.GroupFields(resourceTypesByCell.Keys).Select(HarvIncomeEdgeCA.Describe).ToArray();
			pathFinder = w.WorldActor.TraitOrDefault<IPathFinder>();

			// The locomotor of the mobile miner (the first producer by name that moves); none = no field is reachable, so no extra miner (fail-safe).
			var rules = w.Map.Rules.Actors;
			foreach (var name in harvesterProducers.Keys.OrderBy(n => n, StringComparer.Ordinal))
			{
				var loco = rules.TryGetValue(name, out var producer) ? producer.TraitInfoOrDefault<MobileInfo>()?.Locomotor : null;
				if (loco == null)
					continue;

				minerLocomotor = w.WorldActor.TraitsImplementing<Locomotor>().FirstOrDefault(l => l.Info.Name == loco);
				if (minerLocomotor != null)
					break;
			}
		}

		int EdgeMargin()
		{
			if (!edgeKnobsResolved)
			{
				edgeKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				edgeKnobsResolved = true;
			}

			return RefineryLearn.Resolve(edgeKnobs, HarvIncomeEdgeCA.MarginKnob, Info.HarvIncomeEdgeMarginPermille, HarvIncomeEdgeCA.MinMargin, HarvIncomeEdgeCA.MaxMargin);
		}

		// Fog-honest: the remembered enemy harvester sightings only (visible-only records with the fog memory's own timeout), each at its observed value or
		// its observed type's cost; per enemy summed, then the mean over the enemies with a sighting. Nothing observed = 0.
		long EnemyHarvesterValue()
		{
			var now = world.WorldTick;
			if (edgeInputTick >= 0 && now - edgeInputTick < EdgeInputTicks)
				return edgeEnemyValue;

			edgeInputTick = now;
			if (!observedEnemyResolved)
			{
				observedEnemy = player.PlayerActor.TraitsImplementing<IBotObservedEnemyProvider>().FirstOrDefault();
				observedEnemyResolved = true;
			}

			enemyValueByOwner.Clear();
			if (observedEnemy != null)
				foreach (var seen in observedEnemy.ObservedEnemyEconomy())
					if (seen.Harvester && seen.Owner != null)
						enemyValueByOwner[seen.Owner] = enemyValueByOwner.GetValueOrDefault(seen.Owner) + Math.Max(0, seen.Value);

			edgeEnemyValue = HarvIncomeEdgeCA.EnemyValue(enemyValueByOwner.Values);
			return edgeEnemyValue;
		}

		// The value of one own bought harvester: the mean cost of the live ones (slaves are not bought), else the cheapest listed harvester.
		long ValuePerHarvester()
		{
			long sum = 0;
			var n = 0;
			foreach (var a in world.ActorsHavingTrait<Harvester>())
				if (a.Owner == player && !a.IsDead && a.IsInWorld && HarvesterProducersCA.CountsAsHarvester(a.Info))
				{
					sum += a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
					n++;
				}

			return n > 0 && sum > 0 ? (sum + n - 1) / n : listedHarvesterCost;
		}

		/// <summary>
		/// Normal path (row on): the unit builder's harvester target with the edge. The plain refineries get the edge in bought harvesters, capped by their
		/// share of the count cap; the spawning refineries keep their plain quota (their edge is the miner path). Linear in refineries, like the old target.
		/// </summary>
		public int IncomeEdgeTarget(int plainRefineries, int spawningRefineries, int perRefinery, int slackPerRefinery)
		{
			var plain = Math.Max(0, plainRefineries);
			var baseTarget = HarvesterTarget.Target(plain, perRefinery);
			var cap = HarvesterTarget.Cap(plain, perRefinery, slackPerRefinery);
			var enemy = EnemyHarvesterValue();
			var perHarvester = ValuePerHarvester();
			var margin = EdgeMargin();
			var edge = HarvIncomeEdgeCA.Harvesters(baseTarget, cap, enemy, perHarvester, margin);
			IncomeEdgeRow("harvesters", baseTarget, cap, edge, enemy, perHarvester, margin, 0);
			return HarvesterTarget.Target(Math.Max(0, spawningRefineries), perRefinery) + edge.Final;
		}

		/// <summary>
		/// Spawner path (row on, USER 12-18 in MINERS): one more miner of <paramref name="minerType"/> is wanted. Only for a spawner economy (every own
		/// standing refinery spawning). Own miners = standing refineries + mobile miners + <paramref name="queuedMiners"/>; the target is
		/// min(field bound, ceil(margin x max(<paramref name="plannedRefineries"/>, observed enemy harvester value / value per miner))).
		/// </summary>
		public bool SpawnerMinerWanted(string minerType, int plannedRefineries, int queuedMiners)
		{
			if (!IncomeEdgeOn || !HarvCountByTraitOn || minerType == null || !spawnerRefineryValue.TryGetValue(minerType, out var perMiner))
				return false;

			var own = 0;
			foreach (var a in refineries.Actors)
				if (!a.IsDead && a.IsInWorld)
					own++;

			var spawning = OwnSpawnerRefineries();
			if (!HarvIncomeEdgeCA.SpawnerEconomy(own, spawning))
				return false;

			var mobile = producerIndex.Actors.Count(a => !a.IsDead && a.IsInWorld);
			var enemy = EnemyHarvesterValue();
			var margin = EdgeMargin();
			var free = FreeFields();
			var edge = HarvIncomeEdgeCA.Miners(plannedRefineries, HarvIncomeEdgeCA.FieldBound(own, free), enemy, perMiner, margin);
			var ownMiners = own + mobile + Math.Max(0, queuedMiners);
			IncomeEdgeRow("miners", plannedRefineries, ownMiners, edge, enemy, perMiner, margin, free);
			return HarvIncomeEdgeCA.MinerWanted(ownMiners, edge);
		}

		// The free fields (cached EdgeInputTicks): seen (explored centre), still holding resources, reachable for the mobile miner from an own refinery,
		// and held by no refinery of anyone: own and allied ones from the world (shared vision), enemy ones only as remembered sightings (fog-honest).
		int FreeFields()
		{
			var now = world.WorldTick;
			if (freeFieldTick >= 0 && now - freeFieldTick < EdgeInputTicks)
				return freeFieldsLast;

			freeFieldTick = now;
			freeFieldsLast = 0;
			if (fields.Length == 0 || minerLocomotor == null || pathFinder == null)
				return 0;

			Actor source = null;
			foreach (var a in refineries.Actors)
				if (!a.IsDead && a.IsInWorld && (source == null || a.ActorID < source.ActorID))
					source = a;

			if (source == null)
				return 0;

			holdingRefineries.Clear();
			foreach (var a in world.ActorsHavingTrait<Refinery>())
				if (!a.IsDead && a.IsInWorld && a.Owner.IsAlliedWith(player))
					holdingRefineries.Add(a.Location);

			if (observedEnemy != null)
				foreach (var seen in observedEnemy.ObservedEnemyEconomy())
					if (seen.Refinery)
						holdingRefineries.Add(seen.Location);

			foreach (var field in fields)
			{
				var held = false;
				foreach (var r in holdingRefineries)
					if (HarvIncomeEdgeCA.Held(field, r, FieldHoldRadius))
					{
						held = true;
						break;
					}

				if (held || !FieldHasResources(field))
					continue;

				var explored = player.Shroud.IsExplored(field.Center);
				var reachable = explored && pathFinder.PathExistsForLocomotor(minerLocomotor, source.Location, field.Center);
				if (HarvIncomeEdgeCA.FieldFree(explored, reachable, held))
					freeFieldsLast++;
			}

			return freeFieldsLast;
		}

		bool FieldHasResources(HarvIncomeEdgeCA.Field field)
		{
			var known = KnownOre();
			foreach (var c in field.Cells)
				if (known == null || player.Shroud.IsVisible(c) ? resourceTypesByCell.ContainsKey(c) : known.HasOreAt(c))
					return true;

			return false;
		}

#if CAMEO_DEV_LOGGING
		(string Path, int A, int B, int Want, int Final, bool Hit, long Enemy, long Per, int Margin, int Free) incomeEdgeLast;
#endif

		// DEV only (ruling Q3: the excess is a DEV row, not a buy): one line per change of the inputs or the verdict. a/b = base target and cap
		// (harvesters) or planned refineries and own miners (miners).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void IncomeEdgeRow(string path, int a, int b, HarvIncomeEdgeCA.Edge edge, long enemy, long per, int margin, int free)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var now = (path, a, b, edge.Want, edge.Final, edge.FieldBoundHit, enemy, per, margin, free);
			if (now == incomeEdgeLast)
				return;

			incomeEdgeLast = now;
			var line = BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "income_edge")
				.Str("path", path)
				.Int(path == "miners" ? "planned_refineries" : "base_target", a)
				.Int(path == "miners" ? "own_miners" : "cap", b)
				.Int("want", edge.Want)
				.Int("final", edge.Final)
				.Int("excess", edge.Excess)
				.Long("enemy_harvester_value", enemy)
				.Long(path == "miners" ? "value_per_miner" : "value_per_harvester", per)
				.Int("margin_permille", margin);
			if (path == "miners")
				line = line.Int("free_fields", free).Bool("field_bound_hit", edge.FieldBoundHit);

			decisionHub.Decisions.Commit(line);
#endif
		}
	}
}
