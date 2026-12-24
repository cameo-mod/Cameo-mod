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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CRAWL-SPREAD-DIR-01 (USER 12-22; row crawl_spread_dir_01): the bot side of CrawlSpreadCA, called from RankReady for one READY building.
	// It ranks legal cells only and never refuses a placement: with no better cell today's chooser keeps its own. The wait stays on the READY watchdog's clock.
	// Fragile buildings, refineries, defences, plugs, the service depot and buildings that extend no buildable area keep their own site rules.
	partial class BaseBuilderQueueManagerCA
	{
		// Searches for one item: an order that does not land is searched again, a bounded number of times.
		const int CrawlSpreadRuns = 3;

		sealed class CrawlSpreadState
		{
			public CrawlSpreadPass Search;
			public int Runs;
		}

		readonly ConditionalWeakTable<ProductionItem, CrawlSpreadState> crawlSpreads = new();
		readonly BotDecisionReasonTracker crawlSpreadLog = new("crawl_spread_dir_01");
		AblationLatch ablateCrawlSpreadDir;
		bool CrawlSpreadOn => baseBuilder.CrawlSpreadDirArmed && !ablateCrawlSpreadDir.Off(player, AblationIds.CrawlSpreadDir01);

		bool CrawlSpreadApplies(ActorInfo actor, bool refinery, bool depot) =>
			!depot && CrawlSpreadOn && CrawlHoldCA.Applies(RanksCrawl(actor.Name), false, refinery, ExtendsArea(actor),
				actor.HasTraitInfo<RequiresBuildableAreaInfo>(), actor.HasTraitInfo<AttackBaseInfo>(), actor.HasTraitInfo<PlugInfo>());

		List<CrawlGoalCA> CrawlSpreadGoals(CrawlFrame frame)
		{
			var edge = baseBuilder.RefineryLawProvider()?.CrawlTargetEdge;
			var goals = new List<CrawlGoalCA>(frame.Goals.Count);
			for (var i = 0; i < frame.Goals.Count; i++)
				goals.Add(new CrawlGoalCA(frame.Goals[i], frame.Distance(i), frame.Goals[i] == edge ? "edge" : frame.Goals[i] == frame.Lane ? "enemy" : "field"));

			return CrawlSpreadCA.Open(goals, RefineryLearn.Resolve(CrawlKnobs(), CrawlSpreadCA.ReachKnob, CrawlSpreadCA.ReachPrior,
				CrawlSpreadCA.ReachMin, CrawlSpreadCA.ReachMax));
		}

		// The goal of the nearest-cell pass of CRAWL-HOLD-01: with the row on the first open goal, not one the base has already reached.
		CPos? CrawlOpenAim(CrawlFrame frame) => frame == null || !CrawlSpreadOn ? frame?.Aim : CrawlSpreadGoals(frame)[0].Cell;

		static CVec[] CrawlSpreadTiles(BuildingInfo shape) =>
			shape.Footprint.Where(t => t.Value != FootprintCellType.Empty).Select(t => t.Key).ToArray();

		CrawlSpreadPass CrawlSpreadStart(ProductionQueue queue, ActorInfo actor, BuildingInfo bi, CrawlFrame frame, CrawlPass pass, bool keepNative, bool nativeLegal)
		{
			var own = new List<PlaceAnywhereCA.Rect>();
			foreach (var b in playerBuildings)
				if (!b.IsDead && b.IsInWorld && IsGapStructure(b.Info))
				{
					var size = b.Info.TraitInfo<BuildingInfo>().Dimensions;
					own.Add(new PlaceAnywhereCA.Rect(b.Location.X, b.Location.Y, size.X, size.Y));
				}

			var search = new CrawlSpreadPass(CrawlSpreadGoals(frame), CrawlHoldRects(actor, bi), own, CrawlSpreadTiles(bi), bi.Dimensions,
				actor.TraitInfo<RequiresBuildableAreaInfo>().Adjacent,
				RefineryLearn.Resolve(CrawlKnobs(), CrawlSpreadCA.ProgressKnob, CrawlSpreadCA.ProgressPrior, CrawlSpreadCA.ProgressMin, CrawlSpreadCA.ProgressMax),
				RefineryLearn.Resolve(CrawlKnobs(), CrawlSpreadCA.GapKnob, CrawlSpreadCA.GapPrior, CrawlSpreadCA.GapMin, CrawlSpreadCA.GapMax),
				CrawlHoldIndex, world.Map.MapSize.Width * world.Map.MapSize.Height, unchecked((uint)world.WorldTick + queue.Actor.ActorID));

			if (nativeLegal && pass.Preferred is CPos first && CrawlVariant(actor, pass.Variant).TraitInfoOrDefault<BuildingInfo>() is { } shape)
				search.SetNative(first, CrawlSpreadTiles(shape), shape.Dimensions, LostHere(first), keepNative);

			return search;
		}

		// One step of the search. True = another visit is needed; false = the building is placed now at winner (null = the whole-area search takes over).
		bool CrawlSpreadStep(ProductionQueue queue, ProductionItem item, ActorInfo actor, BuildingInfo bi, CrawlFrame frame, CrawlPass pass,
			bool baseCrawl, bool link, int budget, ref CPos? winner, ref int variant, ref string source, out bool ranked)
		{
			ranked = false;
			bool Legal(CPos cell, ActorInfo info, BuildingInfo shape) =>
				shape != null && EngineLegal(cell, info, shape, queue.Actor)
				&& !baseBuilder.PlacementMasked(info.Name, cell)
				&& SpaceGapOk(info, shape, cell)
				&& (link || !BaseBuilderBotModuleCA.CrawlFootprintBlocked(frame.Plan, shape, cell));

			bool NativeLegal() => pass.Preferred is CPos first
				&& CrawlVariant(actor, pass.Variant) is { } info && Legal(first, info, info.TraitInfoOrDefault<BuildingInfo>());

			// Set, so that a later visit does not read the chooser's cell again.
			pass.Domain ??= Array.Empty<PlaceAnywhereCA.Rect>();
			var deadline = CrawlPlacementOrder.Deadline(ReadyWatchdogOn, world.WorldTick, baseBuilder.CrawlReadyAt(item), baseBuilder.Info.ReadyWatchdogTicks);
			var state = crawlSpreads.GetValue(item, static _ => new CrawlSpreadState());
			state.Search ??= CrawlSpreadStart(queue, actor, bi, frame, pass, baseCrawl, NativeLegal());

			var search = state.Search;
			search.PreferUnlost = PreferUnlost(actor);
			var more = search.Step(CrawlPlacementOrder.CursorSlots(budget, false), RefineryLearn.Resolve(CrawlKnobs(), "bb.crawl_rank_visits", 4, 1, 64),
				deadline, cell => Legal(cell, actor, bi), LostHere);
#if CAMEO_DEV_LOGGING
			if (search.Winner != null)
				PaceSeen(item);
			placeAnywhereStepPhase = "crawl_spread";
			placeAnywhereStepRebuiltDomain = search.LastListed;
			placeAnywhereStepTested = search.LastTested;
#endif
			if (more)
				return true;

			// The world can change between the steps: the site is asked once more before it is ordered.
			var site = search.Winner;
			var stale = site is CrawlSiteCA found && !(found.Native ? NativeLegal() : Legal(found.Cell, actor, bi));
			state.Search = null;
			state.Runs++;
			if (stale)
			{
				if (!deadline && state.Runs < CrawlSpreadRuns)
					return true;

				site = null;
			}

			// The no-aim hold of the crawl (WaitForGain) stays as it is: a new field may be published before the watchdog ends the wait.
			if (CrawlPlacementOrder.WaitForGain(pass.WaitForGain, ReadyWatchdogOn, deadline, site is CrawlSiteCA held && CrawlSpreadCA.Forward(held) ? 0 : 2))
			{
				state.Runs--;
				return true;
			}

			pass.Domain = null;
			pass.Seen = null;
			pass.Done = site == null || state.Runs >= CrawlSpreadRuns;
			pass.RankedWinner = site != null;
			CrawlSpreadNote(item, search, site, stale, deadline);

			winner = site?.Cell;
			variant = site is CrawlSiteCA { Native: true } ? pass.Variant : 0;
			if (site != null)
				source = site.Value.Native ? pass.Source : "crawl_spread";

			ranked = site != null;
			return false;
		}

		// Decision-log line (topic crawl_spread_dir_01), one per placed building: gain in hundredths of a cell toward the goal (negative = behind the base edge), free
		// cells to the nearest own building, the goal, the best rejected site and today's own cell. Observation only.
		void CrawlSpreadNote(ProductionItem item, CrawlSpreadPass search, CrawlSiteCA? site, bool stale, bool deadline)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var outcome = site is not CrawlSiteCA placed ? (stale ? "stale" : "no_legal_cell") : CrawlSpreadCA.Forward(placed) ? "forward" :
				search.Legal > 0 ? "front_no_forward" : "native_only";
			var line = crawlSpreadLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), outcome, true);
			if (line == null)
				return;

			line.Str("item", item.Item).Int("legal", search.Legal).Int("tested", search.Tested).Bool("deadline", deadline)
				.Int("watchdog_age", world.WorldTick - baseBuilder.CrawlReadyAt(item));

			void Site(string name, CrawlSiteCA? cell)
			{
				if (cell is CrawlSiteCA c)
					line.Int(name + "_x", c.Cell.X).Int(name + "_y", c.Cell.Y).Int(name + "_gain_x100", (int)(c.Progress * 100 / CrawlSpreadCA.Unit)).Int(name + "_gap", c.Gap);
			}

			if (site != null)
				line.Str("goal", search.WinnerGoal.Kind).Int("goal_x", search.WinnerGoal.Cell.X).Int("goal_y", search.WinnerGoal.Cell.Y)
					.Bool("native", site.Value.Native);

			Site("cell", site);
			Site("next", search.Alternative);
			Site("today", search.NativeSite);
			sink.Commit(line);
		}
	}
}
