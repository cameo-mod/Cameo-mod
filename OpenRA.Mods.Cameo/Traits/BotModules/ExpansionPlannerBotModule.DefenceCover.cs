#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule : ITick
	{
		const string CoverWorkKnob = "def_cover.work_per_tick";
		const int CoverMinWork = 32;
		const int CoverMaxWork = 128;

		readonly record struct CoverOption(ActorInfo Item, ProductionQueue Queue, int Cost);

		Dictionary<string, ActorInfo[]> coverCatalogue;
		ImmutableList<ProductionQueue> coverQueues = ImmutableList<ProductionQueue>.Empty;
		ImmutableList<ProductionQueue> coverQueuePass;
		ActorInfo[] coverOptions;
		int coverQueueIndex;
		int coverOptionIndex;
		CoverOption coverBestInPass;
		CoverOption coverBest;
		DefenseCoveragePlanner coverPlanner;
		DefenseCoveragePlanner.CoverSweep coverSweep;
		Actor coverAsset;
		Actor coverSweepBest;
		ImmutableHashSet<uint> coverOpen = ImmutableHashSet<uint>.Empty;
		ImmutableHashSet<uint> coverSweepOpen = ImmutableHashSet<uint>.Empty;
		bool coverOuterFirst;
		int? lastPaidCoverLane;

		int CoverLane(CPos home, CPos cell) => DefenseLanes.Bucket(cell.X - home.X, cell.Y - home.Y, 8);

		int IBotFrontDefenseObjectiveProvider.UncoveredFor(string item, out uint asset)
		{
			asset = 0;
			if (item == null || item != wantedFrontDefence || frontDefenceClaim != null || !MayOfferFrontObjective()
				|| frontObjective is not FrontSite site || !FrontObjectiveLive(site) || FrontObjectiveCovered(site))
				return 0;

			asset = site.Asset.ActorID;
			return Math.Max(1, coverOpen.Count);
		}

		int coverSweepPriority;
		int coverGrantTick = int.MinValue;
		int coverGrant;

		void LoadDefenceCover()
		{
			if (!Info.FrontObjectiveDefence)
				return;

			coverPlanner = player.PlayerActor.TraitOrDefault<DefenseCoveragePlanner>();
			if (coverPlanner == null)
				return;

			var actors = world.Map.Rules.Actors.Values;
			var candidates = actors.Where(a => a.HasTraitInfo<BuildingInfo>() && !a.HasTraitInfo<RefineryInfo>()
				&& a.HasTraitInfo<AttackBaseInfo>() && !BaseBuilderQueueEvalCA.IsDedicatedAntiAir(a)
				&& DefenseCoveragePlanner.MaxRangeCells(a) > 0).ToArray();
			var names = candidates.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
			var retained = actors.SelectMany(a => a.TraitInfos<ConditionPrerequisiteInfo>())
				.Where(p => p.Actor != null && names.Contains(p.Actor)).ToArray();
			coverCatalogue = actors.SelectMany(a => a.TraitInfos<ProductionQueueInfo>())
				.Select(q => q.Type).Where(type => type != null).Distinct(StringComparer.Ordinal)
				.ToDictionary(type => type, type => CrawlCensusCandidatesForCategory(candidates, type,
					retained.Where(p => p.Queue.Contains(type)).Select(p => p.Actor).ToHashSet(StringComparer.Ordinal)),
					StringComparer.Ordinal);

			foreach (var pair in world.ActorsWithTrait<ProductionQueue>())
				if (pair.Actor.Owner == player)
					RegisterCoverQueue(pair.Trait);

			world.ActorAdded += AddCoverQueues;
			world.ActorRemoved += RemoveCoverQueues;
			selectCoverGap = ConsiderCoverGap;
		}

		void RegisterCoverQueue(ProductionQueue queue)
		{
			if (queue.Info.Type != null && coverCatalogue.TryGetValue(queue.Info.Type, out var options) && options.Length != 0)
				coverQueues = coverQueues.Add(queue);
		}

		void AddCoverQueues(Actor actor)
		{
			if (actor.Owner == player)
				foreach (var queue in actor.TraitsImplementing<ProductionQueue>())
					RegisterCoverQueue(queue);
		}

		void RemoveCoverQueues(Actor actor)
		{
			if (actor.Owner == player)
				foreach (var queue in actor.TraitsImplementing<ProductionQueue>())
					coverQueues = coverQueues.Remove(queue);
		}

		void UnloadDefenceCover()
		{
			if (coverCatalogue == null)
				return;

			world.ActorAdded -= AddCoverQueues;
			world.ActorRemoved -= RemoveCoverQueues;
			coverSweep?.Dispose();
#if CAMEO_DEV_LOGGING
			coverAudit?.Dispose();
#endif
		}

		bool QueueCanServeCover(ProductionQueue queue) =>
			queue.Actor.Owner == player && queue.Actor.IsInWorld && !queue.Actor.IsDead && queue.AnyItemsToBuild();

		bool ManagedCoverQueue(string category)
		{
			if (baseBuilders != null)
				foreach (var builder in baseBuilders)
					if (builder.IsTraitEnabled() && (builder.Info.BuildingQueues.Contains(category) || builder.Info.DefenseQueues.Contains(category)))
						return true;

			return false;
		}

		bool CoverTypeBanned(string item)
		{
			if (baseBuilders != null)
				foreach (var builder in baseBuilders)
					if (builder.ObjectiveDefenceTypeBanned(item))
						return true;

			return false;
		}

		ActorInfo CoverDefenceOption()
		{
			if (coverBest is { Item: { } item, Queue: { } queue } && QueueCanServeCover(queue)
				&& ManagedCoverQueue(queue.Info.Type) && queue.CanBuild(item) && !CoverTypeBanned(item.Name))
				return item;

			return null;
		}

		void StepCoverQueues(int grant)
		{
			if (coverQueuePass == null)
			{
				if (coverQueues.Count == 0)
				{
					coverBest = default;
					return;
				}

				coverQueuePass = coverQueues;
				coverQueueIndex = 0;
				coverBestInPass = default;
			}

			while (grant-- > 0)
			{
				if (coverQueueIndex >= coverQueuePass.Count)
				{
					coverBest = coverBestInPass;
					coverQueuePass = null;
					return;
				}

				var queue = coverQueuePass[coverQueueIndex];
				if (coverOptions == null)
				{
					if (!QueueCanServeCover(queue) || !ManagedCoverQueue(queue.Info.Type))
						coverQueueIndex++;
					else
					{
						coverOptions = coverCatalogue[queue.Info.Type];
						coverOptionIndex = 0;
					}

					continue;
				}

				var item = coverOptions[coverOptionIndex++];
				if (queue.CanBuild(item) && !CoverTypeBanned(item.Name))
				{
					var cost = queue.GetProductionCost(item);
					if (cost > 0 && (coverBestInPass.Item == null || cost < coverBestInPass.Cost
						|| cost == coverBestInPass.Cost && string.CompareOrdinal(item.Name, coverBestInPass.Item.Name) < 0))
						coverBestInPass = new CoverOption(item, queue, cost);
				}

				if (coverOptionIndex == coverOptions.Length)
				{
					coverOptions = null;
					coverQueueIndex++;
				}
			}
		}

		List<ImmutableSortedDictionary<uint, DefenseCoveragePlanner.CoverBuilding>> TeamCoverSnapshot()
		{
			var result = new List<ImmutableSortedDictionary<uint, DefenseCoveragePlanner.CoverBuilding>>();
			foreach (var teammate in world.Players)
			{
				if (teammate != player && !teammate.IsAlliedWith(player))
					continue;

				if (teammate.PlayerActor?.TraitOrDefault<DefenseCoveragePlanner>() is { } planner)
					result.Add(planner.CoverTurrets);
			}

			return result;
		}

		Action<DefenseCoveragePlanner.CoverBuilding> selectCoverGap;

		int CoverPriority(CPos cell)
		{
			var hot = (baseCenter is CPos home && coverPlanner.OnCoverLane(home, cell))
				|| threatProviders.MergedThreatAt(cell) > 0;
			return hot ? 1 : 0;
		}

		void ConsiderCoverGap(DefenseCoveragePlanner.CoverBuilding gap)
		{
			if (!FrontAssetLive(gap.Actor))
				return;

			coverSweepOpen = coverSweepOpen.Add(gap.Actor.ActorID);
			var priority = CoverPriority(gap.Cell);
			if (coverOuterFirst && baseCenter is CPos home)
			{
				int? lane = gap.Cell == home ? null : CoverLane(home, gap.Cell);
				priority = CoverCapacityCA.Priority(priority, !lane.HasValue || lane == lastPaidCoverLane, (gap.Cell - home).LengthSquared);
			}
			if (coverSweepBest == null || priority > coverSweepPriority)
			{
				coverSweepBest = gap.Actor;
				coverSweepPriority = priority;
			}
		}

		void StepLiveCover(int grant)
		{
			if (coverSweep == null)
			{
				if (coverPlanner.CoverAssets.Count == 0)
				{
					coverAsset = null;
					return;
				}

				coverOuterFirst = baseBuilders != null && baseBuilders.Any(b => b.IsTraitEnabled() && b.CoverCapOn);
				coverSweep = new DefenseCoveragePlanner.CoverSweep(coverPlanner.CoverAssets, TeamCoverSnapshot(), true);
				coverSweepBest = null;
				coverSweepPriority = 0;
			}

			while (grant-- > 0)
				if (!coverSweep.Step(player, selectCoverGap))
				{
					coverAsset = coverSweepBest;
					coverOpen = coverSweepOpen;
					coverSweepOpen = ImmutableHashSet<uint>.Empty;
					coverSweep.Dispose();
					coverSweep = null;
					break;
				}
		}

		void ITick.Tick(Actor self)
		{
			if (!FrontObjectiveOn && (releasedFrontDefence != null || heldReleasedFrontDefences.Count != 0))
				PruneReleasedFrontDefences();

			if (coverPlanner is not IBotDefensePlacementAdvisor { IsActive: true } || IsTraitDisabled)
				return;

#if CAMEO_DEV_LOGGING
			var measure = world.WorldTick > 10 && CameoTelemetry.Enabled(world);
			var start = measure ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
#endif
			TickDefenceCover();
#if CAMEO_DEV_LOGGING
			if (measure)
			{
				var us = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000000L / System.Diagnostics.Stopwatch.Frequency;
				if (us >= 2000)
					Log.Write("debug", $"FRONT-COVER-PERF seat={player.ClientIndex} tick={world.WorldTick} us={us} grant={coverGrant}");
			}
#endif
		}

		void TickDefenceCover()
		{
			var now = world.WorldTick;
			if (now >= coverGrantTick)
			{
				coverGrant = RefineryLearn.Resolve(RefineryKnobs, CoverWorkKnob, Info.FrontCoverWorkPerTick, CoverMinWork, CoverMaxWork);
				coverGrantTick = now + Math.Max(1, Info.ReplanTicks);
			}

			var auditGrant = StepCoverAudit(now, coverGrant / 2);
			if (!FrontObjectiveOn)
				return;

			var queueGrant = coverGrant / 4;
			StepCoverQueues(queueGrant);
			StepLiveCover(coverGrant - auditGrant - queueGrant);
		}

		int StepCoverAudit(int now, int grant)
		{
#if CAMEO_DEV_LOGGING
			if (CameoTelemetry.Enabled(world))
				return RunCoverAudit(now, grant);
#endif
			return 0;
		}

#if CAMEO_DEV_LOGGING
		const int CoverSamplePeriod = 3000;
		DefenseCoveragePlanner.CoverSweep coverAudit;
		int coverSampleTick;
		int coverUncovered;
		Action<DefenseCoveragePlanner.CoverBuilding> writeCoverGap;

		int RunCoverAudit(int now, int grant)
		{
			if (now > 0 && now % CoverSamplePeriod == 0)
			{
				if (coverAudit != null)
					Log.Write("debug", $"FRONT-COVER-SAMPLE seat={player.ClientIndex} sample={now} event=overrun");
				else
				{
					coverAudit = new DefenseCoveragePlanner.CoverSweep(coverPlanner.CoverAssets, TeamCoverSnapshot(), false);
					coverSampleTick = now;
					coverUncovered = 0;
					writeCoverGap ??= WriteCoverGap;
				}
			}

			if (coverAudit == null)
				return 0;

			for (var i = 0; i < grant; i++)
				if (!coverAudit.Step(player, writeCoverGap))
				{
					Log.Write("debug", $"FRONT-COVER-SAMPLE seat={player.ClientIndex} sample={coverSampleTick} event=complete assets={coverAudit.Examined} uncovered={coverUncovered}");
					coverAudit.Dispose();
					coverAudit = null;
					return i + 1;
				}

			return grant;
		}

		void WriteCoverGap(DefenseCoveragePlanner.CoverBuilding gap)
		{
			coverUncovered++;
			Log.Write("debug", $"FRONT-COVER-SAMPLE seat={player.ClientIndex} sample={coverSampleTick} event=uncovered asset={gap.Actor.ActorID} item={gap.Actor.Info.Name} anchor={gap.Cell}");
		}
#endif
	}
}
