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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REFINERY-GAP-01 (USER game 1: released refineries stood far from the ore). A refinery whose site search was released took the first legal cell of the whole area.
	// It now takes a site the refinery gap test admits, and with none in the area the legal site with the smallest gap to a field. It is never refused: with no field
	// known, or no legal site that keeps the spacing and has a usable dock, the whole-area search runs as before. One Lane C step per visit, the same cell budget.
	partial class BaseBuilderQueueManagerCA
	{
		sealed class RefineryGapPass
		{
			public RefineryGapSearch Search;
			public WVec[] Docks;
			public int LastTick;
			public int ReleasedTick;
			public int? OrderBy;
			public int? OriginalRelease;
			public int RefundStart => Math.Max(ReleasedTick, OriginalRelease ?? ReleasedTick);
			public int Visits;
			public int FallbackVisits;
			public int Restarts;
			public bool Spent;
			public bool ReleasedTickSet;
			public bool Fallback;
			public bool FallbackComplete;
			public bool DeadlineBest;
			public CPos? Best;
			public CPos? Served;
		}

		readonly ConditionalWeakTable<ProductionItem, RefineryGapPass> refineryGapPasses = new();
		int refineryGapStepTick = -1;
		AblationLatch ablateRefineryGapDeadline;
		AblationLatch ablateRefineryReadyClock;

		internal bool SharesReadyClock(ProductionItem item) =>
			baseBuilder.Info.RefineryReadyClock && OneScanOn && RefineryGapDeadlineOn && RefineryGapOn(item)
			&& !ablateRefineryReadyClock.Off(player, AblationIds.RefineryReadyClock);

		internal void ResumeReleasedGap(ProductionQueue queue, ProductionItem item, int orderBy, int originalRelease)
		{
			if (!SharesReadyClock(item) || !UsesReleasedRefineryPlacement(queue, item))
				return;

			var pass = refineryGapPasses.GetValue(item, static _ => new RefineryGapPass());
			pass.OrderBy = orderBy;
			pass.OriginalRelease = originalRelease;
			KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);
		}

		bool RefineryGapDeadlineOn => baseBuilder.RefineryGapDeadlineArmed
			&& PlaceAnywhere02On && !ablateRefineryGapDeadline.Off(player, AblationIds.RefineryGapDeadline01);

		bool RefineryGapOn(ProductionItem item) =>
			PlaceAnywhere02On && !baseBuilder.IsFragileType(item.Item) && baseBuilder.RefineryLawProvider() != null
			&& !(refineryGapPasses.TryGetValue(item, out var pass) &&
				((RefineryGapDeadlineOn && pass.Fallback) || pass.Spent && world.WorldTick - pass.LastTick <= 600));

		bool RefineryGapServes(ProductionItem item, CPos cell) =>
			refineryGapPasses.TryGetValue(item, out var pass) && pass.Served == cell;

		bool RefineryGapFallbackOn(ProductionItem item) =>
			RefineryGapDeadlineOn && refineryGapPasses.TryGetValue(item, out var pass) && pass.Fallback;

		bool RefineryGapFallbackCancelDue(ProductionItem item) =>
			RefineryGapDeadlineOn && refineryGapPasses.TryGetValue(item, out var pass) && pass.Fallback
			&& RefineryGapDeadlineCA.RefundDue(pass.RefundStart, world.WorldTick, pass.FallbackComplete, pass.OriginalRelease.HasValue);

		bool RefineryGapFallbackHardTimeout(ProductionItem item) =>
			RefineryGapDeadlineOn && refineryGapPasses.TryGetValue(item, out var pass) && pass.Fallback
			&& RefineryGapDeadlineCA.HardTimeout(pass.RefundStart, world.WorldTick, pass.FallbackComplete);

		bool TryCancelRefineryGapDeadline(IBot bot, ProductionQueue queue, ProductionItem item, string reason, bool retryPause)
		{
			RefineryGapDeadlineLog(item, "whole_area", reason, null);
			DropPendingAnywhere(queue);
			RefineryCancelRefund(bot, queue, item, retryPause ? (int?)RefineryGapDeadlineCA.TimeoutRetryPauseTicks : null);
			return true;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefineryGapDeadlineLog(ProductionItem item, string phase, string exitReason, CPos? chosen)
		{
#if CAMEO_DEV_LOGGING
			if (!refineryGapPasses.TryGetValue(item, out var pass))
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			var best = chosen ?? pass.Best ?? pass.Search?.Best;
			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "refinery_gap_deadline")
				.Str("item", item.Item).Int("released_age", world.WorldTick - pass.ReleasedTick)
				.Str("phase", phase).Int("visits", pass.Visits).Int("whole_area_visits", pass.FallbackVisits)
				.Str("best_cell", best is CPos cell ? $"{cell.X},{cell.Y}" : "none")
				.Str("exit_reason", exitReason));
#endif
		}

		void BeginRefineryGapFallback(ProductionItem item, RefineryGapPass pass, string reason)
		{
			pass.Best = pass.Search?.Best;
			pass.Search = null;
			pass.Spent = true;
			pass.Fallback = true;
			pass.FallbackComplete = false;
			pass.FallbackVisits = 0;
			pass.LastTick = world.WorldTick;
			NoteRefineryGapPhase("gap_fallback");
			RefineryGapDeadlineLog(item, "gap", reason, null);
		}

		/// <summary>One bounded visit, only while RefineryGapOn. A cell = place there; null = come back (then whole-area fallback if the deadline row is on).</summary>
		CPos? RefineryGapStep(ProductionQueue queue, ProductionItem item, ActorInfo actorInfo)
		{
			var law = baseBuilder.RefineryLawProvider();
			var bi = actorInfo.TraitInfo<BuildingInfo>();
#if CAMEO_DEV_LOGGING
			using var bbStep = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.SearchAnywhere);
			placeStepStamp = BbPlaceStepStamp.Now();
			placeAnywhereStepPhase = "refinery_gap";
			placeAnywhereStepRebuiltDomain = false;
			placeAnywhereStepBudget = 0;
			placeAnywhereStepTested = 0;
#endif
			placeAnywhereRan = true;
			NotePlaceAnywhereStep();
			var now = world.WorldTick;
			var pass = refineryGapPasses.GetValue(item, static _ => new RefineryGapPass());
			if (!pass.ReleasedTickSet)
			{
				pass.ReleasedTick = now;
				pass.ReleasedTickSet = true;
			}
			if (now - pass.LastTick > 600)
			{
				pass.Search = null;
				pass.Restarts = 0;
				pass.Spent = false;
				pass.Fallback = false;
				pass.FallbackComplete = false;
				pass.FallbackVisits = 0;
			}

			pass.LastTick = now;
			pass.Visits++;
			if (pass.Search == null)
			{
				// The first released visit latches the deadline and lists the area; searching resumes on the next visit.

				if (RefineryGapDeadlineOn && (long)now - pass.RefundStart >= RefineryGapDeadlineCA.HardReleaseLimitTicks)
				{
					BeginRefineryGapFallback(item, pass, "release_hard_deadline");
					return null;
				}

				var adjacent = actorInfo.TraitInfoOrDefault<RequiresBuildableAreaInfo>()?.Adjacent ?? 2;
				var center = baseBuilder.GetBaseCenterForActor(actorInfo);
				pass.Search = new RefineryGapSearch(PlaceAnywhereProviders()
					.OrderBy(a => (a.Location - center).LengthSquared).ThenBy(a => a.ActorID)
					.Select(a =>
					{
						var dims = a.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
						return PlaceAnywhereCA.CandidateRect(a.Location.X, a.Location.Y, dims.X, dims.Y, bi.Dimensions.X, bi.Dimensions.Y, adjacent);
					})
					.ToArray());
				pass.Docks = actorInfo.TraitInfos<DockHostInfo>().Select(d => d.DockOffset).DefaultIfEmpty(WVec.Zero).ToArray();
#if CAMEO_DEV_LOGGING
				placeAnywhereStepRebuiltDomain = true;
#endif
				return null;
			}

			var valuable = baseBuilder.ResourceMapModule?.Info.ValuableResourceTypes;
			bool Legal(CPos cell) =>
				EngineLegal(cell, actorInfo, bi, queue.Actor)
				&& !baseBuilder.PlacementMasked(item.Item, cell)
				&& SpaceGapOk(actorInfo, bi, cell)
				&& BaseBuilderQueueEvalCA.RefinerySiteLegal(world, player, resourceLayer, actorInfo, bi, queue.Actor, true, pass.Docks, valuable, cell);

			int Tier(CPos cell)
			{
				var tier = law.RefinerySpacingActive ? law.RefinerySiteSpacingTier(cell) : RefineryDemand.SpacingAllowed;
				return tier == RefineryDemand.SpacingAllowed ? 0 : tier == RefineryDemand.SpacingFallbackOnly ? 1 : 2;
			}

			var budget = CrawlGrant();
#if CAMEO_DEV_LOGGING
			var testedBefore = pass.Search.Tested;
#endif
			var outcome = RefineryGapDeadlineOn
				? pass.Search.Step(budget, RefineryGapDeadlineCA.MaxSkippedPerVisit, cell => law.RefineryResourceGap(item.Item, cell), Legal, Tier)
				: pass.Search.Step(budget, cell => law.RefineryResourceGap(item.Item, cell), Legal, Tier);
			placeAnywhereTestedTotal = pass.Search.Tested;
#if CAMEO_DEV_LOGGING
			placeAnywhereStepBudget = budget;
			placeAnywhereStepTested = pass.Search.Tested - testedBefore;
#endif
			if (outcome == RefineryGapSearch.Outcome.Running)
			{
				if (RefineryGapDeadlineOn && (RefineryGapDeadlineCA.Reached(pass.ReleasedTick, now)
					|| RefineryGapDeadlineCA.LastGapVisit(pass.OrderBy, now, baseBuilder.PaceGap)))
				{
					if (pass.Search.Best is CPos deadlineSite && Legal(deadlineSite))
					{
						var serves = RefinerySiteSearchLogic.AdmitSample(law.RefineryResourceGap(item.Item, deadlineSite));
						pass.Served = serves ? deadlineSite : null;
						pass.DeadlineBest = true;
						NoteRefineryGapPhase("gap_deadline_best");
						return deadlineSite;
					}

					BeginRefineryGapFallback(item, pass, "gap_deadline_no_legal_site");
				}

				return null;
			}

			if (outcome == RefineryGapSearch.Outcome.None && RefineryGapDeadlineOn)
			{
				BeginRefineryGapFallback(item, pass, "gap_search_no_site");
				return null;
			}

			// The best cell may have been found some ticks ago: it is tested once more before the order.
			if (outcome == RefineryGapSearch.Outcome.Site && pass.Search.Best is CPos site)
			{
				if (Legal(site))
				{
					var serves = RefinerySiteSearchLogic.AdmitSample(law.RefineryResourceGap(item.Item, site));
					pass.Served = serves ? site : null;
					NoteRefineryGapPhase(serves ? "gap_serving" : "gap_smallest");
					return site;
				}

				if (pass.Restarts < PlaceAnywhereCA.MaxProviderRestarts)
				{
					pass.Restarts++;
					pass.Search = null;
					return null;
				}
			}

			if (RefineryGapDeadlineOn)
				BeginRefineryGapFallback(item, pass, "gap_search_no_site");
			else
			{
				pass.Search = null;
				pass.Spent = true;
			}
			return null;
		}

#if CAMEO_DEV_LOGGING
		// DEV only: how the released refinery being placed now got its site (null = not by this search). Written on its Placed row.
		string refineryGapPhase;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void NoteRefineryGapPhase(string phase)
		{
#if CAMEO_DEV_LOGGING
			refineryGapPhase = phase;
#endif
		}
	}
}
