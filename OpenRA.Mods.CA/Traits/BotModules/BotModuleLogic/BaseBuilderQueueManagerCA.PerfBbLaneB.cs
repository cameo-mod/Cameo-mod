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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string PerfBbLaneB = "perf_bb_lane_b";
	}

	partial class BaseBuilderQueueManagerCA
	{
		readonly record struct PlacementInputs(string Item, Actor Producer, CPos Center, CPos Target,
			int MinRange, int MaxRange, int Distance, bool CheckAdjacency, bool SortMax, bool DefenseGap,
			CPos? AnchorTieBreak, bool AnchorOrder, bool BypassAdvisor, int Gap, IBotPlacementAdvisor Ranker);

		sealed class PendingPlacement
		{
			public ProductionItem Item;
			public PlacementInputs Inputs;
			public int BuildingVersion;
			public int StartedTick;
			public int Visits;
			public int Repicks;
			public bool CrawlRejected;
			public int Variant;
			public BuildingType Type;
			public CPos? DefenseCenter;
			public CPos? FrontDefenseAnchor;
			public FrontBackPick? FrontBackPick;
			public bool BypassFrontBack;
			public PlacementSearchCursor Cursor;
			public Func<CPos, bool> Legal;
			public Func<IReadOnlyList<CPos>, CPos?> Rank;
		}

		Dictionary<ProductionQueue, PendingPlacement> pendingPlacements;
		ProductionQueue placementQueue;
		ProductionItem placementItem;
		BuildingType placementType;
		bool placementTriedThisVisit;
		bool placementYield;
		IBotOwnAssets placementOwnAssets;
		AblationLatch ablatePlacementVisits;

		bool VisitPlacementQueue(IBot bot, ProductionQueue queue)
		{
#if CAMEO_DEV_LOGGING
			using var bbVisit = BbStepScope.Visit(baseBuilder.BbSpikeActive, queue);
#endif
			// PERF-BB-01 Lane C (K1): a queue with a pending PlaceAnywhere entry resumes it without a classic search.
			if (TryVisitPendingAnywhere(bot, queue, out var pendingActive))
				return pendingActive;

			if (pendingPlacements != null && pendingPlacements.TryGetValue(queue, out var search))
			{
				if (PlacementStillOwned(queue, search))
					return ResumePlacement(bot, queue, search);

				DropPlacement(queue);
			}

			placementQueue = queue;
			placementItem = null;
			placementTriedThisVisit = false;
			placementYield = false;
			var active = TickQueue(bot, queue);
			if (!placementYield)
				DropPlacement(queue);

			placementQueue = null;
			placementItem = null;
			return active;
		}

		bool PlacementStillOwned(ProductionQueue queue, PendingPlacement search) =>
			baseBuilder.PerfBbLaneBArmed && !ablatePlacementVisits.Off(player, AblationIds.PerfBbLaneB)
			&& (search.Type != BuildingType.Defense || !LocalSitesActive()
				|| search.FrontDefenseAnchor == FrontDefenseAnchor(search.Type, search.Item.Item))
			&& placementOwnAssets.Armed && queue.Actor != baseBuilder.RelocationHoldConyard
			&& ReferenceEquals(queue.AllQueued().FirstOrDefault(), search.Item) && search.Item.Done
			&& !baseBuilder.RefPlacementMarkLive(search.Item) && !baseBuilder.RefinerySearchOwns(search.Item)
			&& (!baseBuilder.ExpansionPrebuildEnabled || baseBuilder.DemandForQueuedItem(search.Item.Item, queue.Actor) == null)
			&& (!baseBuilder.TryGetBuildingLimit(search.Item.Item, out var limit)
				|| !BaseBuilderQueueEvalCA.LimitReached(AIUtils.CountBuildingByCommonName(new HashSet<string> { search.Item.Item }, player), limit));

		void DropPlacement(ProductionQueue queue)
		{
			if (pendingPlacements != null && pendingPlacements.Remove(queue, out var search))
				search.Cursor?.Dispose();
		}

		void ResumePlacementSearches(IBot bot)
		{
			if (pendingPlacements == null || pendingPlacements.Count == 0)
				return;

			var pendingQueues = AIUtils.FindQueues(player, Category)
				.Where(q => pendingPlacements.TryGetValue(q, out var search) && PlacementStillOwned(q, search)).ToArray();
			foreach (var queue in pendingPlacements.Keys.ToArray())
				if (!pendingQueues.Contains(queue))
					DropPlacement(queue);

			if (pendingQueues.Length == 0)
				return;

			playerBuildings = baseBuilder.PaceOn ? baseBuilder.PaceBuildings() :
				world.ActorsHavingTrait<Building>().Where(a => a.Owner == player).ToArray();
			foreach (var queue in pendingQueues)
				ResumePlacement(bot, queue, pendingPlacements[queue]);
		}

		bool ResumePlacement(IBot bot, ProductionQueue queue, PendingPlacement search)
		{
#if CAMEO_DEV_LOGGING
			using var bbVisit = BbStepScope.Visit(baseBuilder.BbSpikeActive, queue);
#endif
			baseBuilder.CrawlPath5Ask(search.Item); // CRAWL-PATH5-01
			var version = placementOwnAssets.VersionOf(OwnAssetClass.Building);
			CPos? cell;
			var variant = search.Variant;
			var info = world.Map.Rules.Actors[search.Item.Item];
			BeginDefenseMask(search.Type, info);
			defenseCrawlRejected = defenseMaskActive && search.CrawlRejected;
			var diameter = 2L * search.Inputs.MaxRange + 1;
			var visitCap = Math.Max(24, diameter * diameter / PlacementSearchCursor.TestsPerVisit + 2);
			if (search.Visits >= visitCap || (ReadyWatchdogOn
				&& world.WorldTick - search.StartedTick >= Math.Max(1, baseBuilder.Info.ReadyWatchdogTicks)))
			{
				// The watchdog may hand off to the existing bounded whole-area search. An
				// incomplete preferred scan cannot authorize a failure or cancellation.
				PlacementVisitLog(search.Item.Item, search.Visits, search.Repicks, true);
				DropPlacement(queue);
				lastFrontBackPick = search.FrontBackPick;
				demandAdvisedDefense = false;
				PlaceAnywhereReset();
				if (IsRefineryItem(search.Item.Item))
					return RefineryWatchdogHandoff(bot, queue, search, info);

				return FinishReadyPlacement(bot, queue, search.Item, info, null, search.Type, null,
					0, "PlaceBuilding", false, false, 0, false, preferredIncomplete: true);
			}

			if (version != search.BuildingVersion || baseBuilder.DefenseCenter != search.DefenseCenter
				|| FrontDefenseAnchor(search.Type, search.Item.Item) != search.FrontDefenseAnchor)
			{
				// Replan only on a changed generation. Retain the original classification.
				search.Cursor?.Dispose();
				placementQueue = queue;
				placementItem = search.Item;
				placementType = search.Type;
				placementTriedThisVisit = false;
				placementYield = false;
				lastFrontBackPick = null;
				frontBackHold = false;
				bypassFrontBackHold = search.BypassFrontBack;
				CPos? center;
				try
				{
					(cell, center, variant) = ChooseBuildLocation(search.Item.Item, search.Inputs.CheckAdjacency, queue.Actor, search.Type);
					NoteClassicScan(queue);
				}
				finally
				{
					bypassFrontBackHold = false;
					placementQueue = null;
					placementItem = null;
				}

				if (placementYield)
					return false;

				if (frontBackHold && cell == null && !PlaceAnywhereOn)
				{
					DropPlacement(queue);
					return false;
				}

				baseCenterKeepsFailing = center;
			}
			else
			{
				if (!AdvancePlacement(search, out cell))
					return false;
				NoteClassicScan(queue);

				lastFrontBackPick = search.FrontBackPick;
				baseCenterKeepsFailing = search.Inputs.Center;
			}

			DropPlacement(queue);
			demandAdvisedDefense = false;
			PlaceAnywhereReset();
			return FinishReadyPlacement(bot, queue, search.Item, info, null, search.Type, cell,
				variant, "PlaceBuilding", false, false, 0, false);
		}

		CPos? FrontDefenseAnchor(BuildingType type, string item)
		{
			var law = type == BuildingType.Defense ? baseBuilder.RefineryLawProvider() : null;
			return law != null && law.WantedFrontDefence == item ? law.FrontDefenceCell : null;
		}

		PendingPlacement PlacementSearchFor(PlacementInputs inputs)
		{
			if (!baseBuilder.PerfBbLaneBArmed || placementItem == null || placementTriedThisVisit
				|| ablatePlacementVisits.Off(player, AblationIds.PerfBbLaneB))
				return null;

			placementOwnAssets ??= player.PlayerActor.TraitsImplementing<IBotOwnAssets>().FirstOrDefault();
			if (placementOwnAssets?.Armed != true)
				return null;

			placementTriedThisVisit = true;
			pendingPlacements ??= [];
			if (!pendingPlacements.TryGetValue(placementQueue, out var search))
			{
				search = new PendingPlacement { Item = placementItem, StartedTick = world.WorldTick };
				pendingPlacements[placementQueue] = search;
			}

			search.Inputs = inputs;
			search.BuildingVersion = placementOwnAssets.VersionOf(OwnAssetClass.Building);
			return search;
		}

		bool AdvancePlacement(PendingPlacement search, out CPos? selected)
		{
			search.Visits++;
			var complete = search.Cursor.Visit(search.Legal, search.Rank, out selected, out var repicks);
			search.CrawlRejected = defenseCrawlRejected;
			search.Repicks += repicks;
			if (complete)
				PlacementVisitLog(search.Item.Item, search.Visits, search.Repicks, false);

			return complete;
		}

		void PlacementVisitLog(string item, int visits, int repicks, bool fallback)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("perf_bb_lane_b", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("item", item)
				.Int("visits", visits).Int("repicks", repicks).Int("fallbacks", fallback ? 1 : 0));
#endif
		}
	}

	// Retain the lazy legacy order so a successful short scan consumes only its prefix.
	public sealed class PlacementSearchCursor(IEnumerable<CPos> cells, int limit) : IDisposable
	{
		public const int TestsPerVisit = 64;
		readonly IEnumerator<CPos> stream = cells.GetEnumerator();
		readonly List<CPos> shortlist = [];
		readonly HashSet<CPos> scanned = [];
		bool exhausted;

		public bool Visit(Func<CPos, bool> legal, Func<IReadOnlyList<CPos>, CPos?> rank,
			out CPos? selected, out int repicks)
		{
			selected = null;
			repicks = 0;
			for (var i = 0; i < TestsPerVisit && !exhausted && shortlist.Count < limit; i++)
			{
				exhausted = !stream.MoveNext();
				if (!exhausted && scanned.Add(stream.Current) && legal(stream.Current))
					shortlist.Add(stream.Current);
			}

			if (!exhausted && shortlist.Count < limit)
				return false;

			while (shortlist.Count > 0)
			{
				var candidate = rank(shortlist) ?? shortlist[0];
				if (legal(candidate))
				{
					selected = candidate;
					return true;
				}

				shortlist.Remove(candidate);
				repicks++;
			}

			// A stale shortlist resumes at the next untested candidate. An unchanged empty walk
			// is already an exact null result and never triggers a synchronous second walk.
			return exhausted;
		}

		public void Dispose() => stream.Dispose();
	}
}
