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
	// PERF-BB-01 Lane C (row perf_bb_one_scan_per_tick), design 02 (PERF_BB_LANE_C_DESIGN_02.md). Off in code; armed in ai.yaml.
	// At most one PlaceAnywhere step per manager per tick, and none in a tick with a classic placement search of the same queue.
	// A deferred item gets a pending entry: its next visit runs the PlaceAnywhere step directly, with no classic search.
	// A deferral or a step that continues never counts toward failCount and never reaches the cancel gate.
	public static class PerfBbLaneCRules
	{
		// A NEW PlaceAnywhere step is deferred when the switch is armed and either a classic search of this queue ran this tick
		// or another PlaceAnywhere step of this manager already ran this tick.
		public static bool DeferNewStep(bool armed, bool classicSearchThisTick, bool placeAnywhereStepThisTick) =>
			armed && (classicSearchThisTick || placeAnywhereStepThisTick);

		// A pending entry keeps its queue only while the switch and PlaceAnywhere are on and the queue's first item is still the entry's item and Done.
		public static bool OwnsAnywhere(bool armed, bool placeAnywhereOn, bool firstQueuedIsItemAndDone) =>
			armed && placeAnywhereOn && firstQueuedIsItemAndDone;
	}

	partial class BaseBuilderQueueManagerCA
	{
		// Stamps are written in every mode; they are read only when the switch is armed.
		int classicScanTick = -1;
		ProductionQueue classicScanQueue;
		int paStepTick = -1;
		int anywhereRefreshTick = -1;

		Dictionary<ProductionQueue, PendingAnywhere> pendingAnywhere;

		sealed class PendingAnywhere
		{
			public CPos? ReleasedFront;
			public bool PreferredCrawlRejected;
			public bool RefineryReleased;
			public ProductionItem Item;
			public string ItemName;
			public BuildingType Type;
		}

		bool OneScanOn => baseBuilder.OneScanPerTickArmed;

		// Classic placement search of this queue ran this tick (READY call sites and the completing AdvancePlacement).
		void NoteClassicScan(ProductionQueue queue)
		{
			classicScanTick = world.WorldTick;
			classicScanQueue = queue;
		}

		// One PlaceAnywhere pass step ran for this manager this tick (called from PlaceAnywhereSearch).
		void NotePlaceAnywhereStep() => paStepTick = world.WorldTick;

		bool DeferPlaceAnywhereStep(ProductionQueue queue) =>
			PerfBbLaneCRules.DeferNewStep(OneScanOn,
				classicScanTick == world.WorldTick && classicScanQueue == queue,
				paStepTick == world.WorldTick);

		// A deferred or continuing PlaceAnywhere step keeps (or creates) the queue's pending entry. Off in code: nothing is created.
		void KeepPendingAnywhere(ProductionQueue queue, ProductionItem item, BuildingType type, bool refineryReleased = false)
		{
			if (!OneScanOn)
				return;

			pendingAnywhere ??= new Dictionary<ProductionQueue, PendingAnywhere>();
			// N1: one entry per queue; a repeat for the same item only updates its type.
			if (pendingAnywhere.TryGetValue(queue, out var entry) && ReferenceEquals(entry.Item, item))
			{
				entry.Type = type;
				entry.RefineryReleased = refineryReleased;
				entry.PreferredCrawlRejected = defenseMaskActive && defenseCrawlRejected;
				entry.ReleasedFront = ReleasedFront(type, item.Item);
				return;
			}

			pendingAnywhere[queue] = new PendingAnywhere
			{
				ReleasedFront = ReleasedFront(type, item.Item),
				PreferredCrawlRejected = defenseMaskActive && defenseCrawlRejected,
				RefineryReleased = refineryReleased,
				Item = item,
				ItemName = item.Item,
				Type = type
			};
		}

		CPos? ReleasedFront(BuildingType type, string item) =>
			type == BuildingType.Defense && LocalSitesActive() ? FrontDefenseAnchor(type, item) : null;

		void DropPendingAnywhere(ProductionQueue queue)
		{
			if (pendingAnywhere != null)
				pendingAnywhere.Remove(queue);
		}

		// K3: a separate ownership test. It reads the item, the queue and the two switches only; it does not use PlacementStillOwned,
		// which needs lane B and its own-asset tracker.
		bool AnywhereStillOwned(ProductionQueue queue, PendingAnywhere entry) =>
			PerfBbLaneCRules.OwnsAnywhere(OneScanOn, PlaceAnywhereOn || entry.RefineryReleased,
				!queue.Actor.IsDead && queue.Actor != baseBuilder.RelocationHoldConyard
				&& ReferenceEquals(queue.AllQueued().FirstOrDefault(), entry.Item) && entry.Item.Done
				&& !baseBuilder.RefPlacementMarkLive(entry.Item) && !baseBuilder.RefinerySearchOwns(entry.Item)
				&& (entry.RefineryReleased
					? UsesReleasedRefineryPlacement(queue, entry.Item)
					: (!baseBuilder.ExpansionPrebuildEnabled || baseBuilder.DemandForQueuedItem(entry.ItemName, queue.Actor) == null)
						&& (!baseBuilder.TryGetBuildingLimit(entry.ItemName, out var limit)
							|| !BaseBuilderQueueEvalCA.LimitReached(AIUtils.CountBuildingByCommonName(new HashSet<string> { entry.ItemName }, player), limit))));

		// K1: the pending visit. Returns false when the queue has no entry (the normal visit runs). Otherwise the visit is handled here
		// and active carries the queue's active flag.
		bool TryVisitPendingAnywhere(IBot bot, ProductionQueue queue, out bool active)
		{
			active = false;
			if (pendingAnywhere == null || !pendingAnywhere.TryGetValue(queue, out var entry))
				return false;

#if CAMEO_DEV_LOGGING
			using var bbVisit = BbStepScope.Visit(baseBuilder.BbSpikeActive, queue);
#endif
			// CRAWL-HOLD-01: an item with an order in flight leaves the pending lane; the normal visit reads the same order record.
			if (!AnywhereStillOwned(queue, entry) || entry.ReleasedFront != ReleasedFront(entry.Type, entry.ItemName)
				|| CrawlHoldOrderInFlight(queue, entry.Item))
			{
				pendingAnywhere.Remove(queue);
				return false;
			}

			if (entry.RefineryReleased)
			{
				active = PlaceReleasedRefinery(bot, queue, entry.Item);
				return true;
			}

			if (ObjectiveWaitingForSpace(entry.Item))
			{
				active = true;
				return true;
			}

			// K7: the same deferral rule as a new step (a classic search of this queue this tick, or another step of this manager this tick): the entry waits; no classic search, no failure.
			if (DeferPlaceAnywhereStep(queue))
			{
				active = true;
				return true;
			}

			var info = world.Map.Rules.Actors[entry.ItemName];
			baseBuilder.CrawlPath5Ask(entry.Item); // CRAWL-PATH5-01

			// CRAWL-HOLD-01: a resumed step also serves the nearest-cell pass once the wait has ended.
			if (TryCrawlHoldNearest(bot, queue, entry.Item, info, "PlaceBuilding", out active))
				return true;

			// K2c: the cancel gate reads only this visit's real pass result.
			PlaceAnywhereReset();
			BeginDefenseMask(entry.Type, info);
			defenseCrawlRejected = defenseMaskActive && entry.PreferredCrawlRejected;
			active = FinishReadyPlacement(bot, queue, entry.Item, info, null, entry.Type, null, 0, "PlaceBuilding", false, false, 0, false);
			return true;
		}

		// K4: pending entries resume on non-sweep ticks too. They run outside ResumePlacementSearches' early return, and playerBuildings
		// is refreshed once per tick before the first step.
		void ResumePendingAnywhere(IBot bot)
		{
			if (pendingAnywhere == null || pendingAnywhere.Count == 0
				|| pendingAnywhere.Values.All(entry => ObjectiveWaitingForSpace(entry.Item)))
				return;

			if (anywhereRefreshTick != world.WorldTick)
			{
				if (baseBuilder.PaceOn)
					playerBuildings = baseBuilder.PaceBuildings();
				else
					playerBuildings = world.ActorsHavingTrait<Building>().Where(a => a.Owner == player).ToArray();
				anywhereRefreshTick = world.WorldTick;
			}

			foreach (var queue in pendingAnywhere.Keys.ToArray())
				TryVisitPendingAnywhere(bot, queue, out _);
		}

#if CAMEO_DEV_LOGGING
		// DEV only: the time of one PlaceAnywhereSearch call alone (restart and A2 re-read included), in microseconds, through the decision log.
		void PlaceAnywhereStepLog(string item, double milliseconds)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			var row = BotDecisionLine.Begin("perf_bb_lane_c", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("item", item)
				.Int("us", (int)Math.Round(milliseconds * 1000))
				.Str("phase", placeAnywhereStepPhase ?? "none").Bool("rebuilt_domain", placeAnywhereStepRebuiltDomain)
				.Int("cell_budget", placeAnywhereStepBudget).Int("tested", placeAnywhereStepTested);

			// PERF-N4: GC and JIT of this step alone, on a slow step only (after tick 10, 5 ms or more, so inside a slow visit).
			// Deltas from the stamp taken where the step started.
			if (world.WorldTick > 10 && milliseconds >= 5)
			{
				var after = BbPlaceStepStamp.Now();
				row.Int("gc_pause_us", (int)((after.PauseTicks - placeStepStamp.PauseTicks) / 10)).Int("gc0", after.Gen0 - placeStepStamp.Gen0)
					.Int("jit_us", (int)((after.JitTicks - placeStepStamp.JitTicks) / 10));
			}

			sink.Commit(row);
		}
#endif
	}
}
