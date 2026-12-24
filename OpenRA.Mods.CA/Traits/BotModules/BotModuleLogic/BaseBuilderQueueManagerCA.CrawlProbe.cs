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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CRAWL-FIX-E X6 (row crawl_exhausted_keep_cash, ablation crawl_link_probe; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_03 C4, K1 binding): the queue manager side of the pre-start crawl probe (see CrawlProbeCA).
	// Active only when the planner's switch is on AND this queue's QUEUE-BUSY rescue is on (QueueBusyOn): the rescue is the single owner of "the queue never idles", so with it off the claim never
	// consults the probe and the lane is master's. The probe is the placement's own budgeted forward search (findPos with the advance frontier, the same stream and cursor), run at the claim of the crawl
	// want before StartProduction. Exhausted: the claim is refused (A7: a refused claim holds nothing) and the refusal is settled after the sweep's pick: another item started = the target parks
	// (CrawlLinkNoAdvance, as at placement); nothing feasible = K1, the link starts as on master when it is affordable with a legal base cell, else the lane idles for one of the USER's three reasons.
	partial class BaseBuilderQueueManagerCA
	{
		readonly CrawlProbeCA.Record crawlProbe = new();

		// The crawl link the probe refused on this sweep (null = none); TickQueuePlanned settles it once the sweep's pick is known.
		string crawlProbeRefused;

		// K1 on this sweep: the refused link that had no legal base cell (null = none), so the empty-sweep log names no_legal_space for it.
		string crawlProbeNoBaseCell;

		// Crawl R1 (Fable d96dd32d F1): the refused link whose bounded base-cell walk is still running on this sweep (no answer yet; the empty-sweep row waits).
		string crawlProbeWalking;

		// CRAWL-LINK-01 F1 (row crawl_link_probe_veto): the refused link K1 did not start on this sweep because the veto holds (null = none), so the empty-sweep log names no_legal_space for it.
		string crawlProbeVetoed;

		bool CrawlKeepCashOn(IBotExpansionTargetProvider law) => law != null && law.CrawlExhaustedKeepCash && QueueBusyOn;

		// CRAWL-LINK-01 F1: the veto rides on the probe row (no probe, no refusal to veto); the provider's switch also needs the keep-cash row.
		bool CrawlProbeVetoOn(IBotExpansionTargetProvider law) => CrawlKeepCashOn(law) && law.CrawlLinkProbeVeto;

		// At the claim (PipelineTryClaim, for the published link only): true = the crawl want is refused because the probe proved that no legal cell advances the frontier. The stage is the planner
		// candidate's (null = the QUEUE-BUSY rescue): N5, the S1 power stage and another stage's A5 power swap keep master's claim; the MCV prerequisite of the same type is not the crawl want.
		bool CrawlProbeRefuses(ProductionQueue queue, IBotExpansionTargetProvider law, string admitted, BaseBuildStage? stage)
		{
			if (!CrawlKeepCashOn(law) || (stage.HasValue && stage.Value != BaseBuildStage.S2ExpansionRefinery) || admitted == law.WantedMcvPrerequisite)
				return false;

			if (!CrawlProbeCA.Refuses(true, true, true, CrawlProbe(queue.Actor, law, admitted)))
				return false;

			crawlProbeRefused = admitted;
			return true;
		}

		// The probe: one budgeted visit of the placement's forward search for (item, aim) at most once per tick; a found (unused) or exhausted record stands for the park knob's ticks while the aim is unchanged.
		// No aim, the advance search off or no own frontier = Pending (placement takes its other path, which the probe does not judge). Pending never refuses.
		CrawlProbeCA.Verdict CrawlProbe(Actor producer, IBotExpansionTargetProvider law, string item)
		{
#if CAMEO_DEV_LOGGING
			using var bbStep = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.SearchProbe);
#endif
			var target = baseBuilder.ExpansionTarget();
			if (target == null || !law.CrawlAdvanceOnly || !law.CrawlAdvanceSearch)
				return CrawlProbeCA.Verdict.Pending;

			var aim = law.CrawlTargetEdge ?? target.Value;
			var now = world.WorldTick;
			if (crawlProbe.Matches(item, aim) && CrawlProbeCA.Reusable(crawlProbe.Verdict, crawlProbe.Used, crawlProbe.Age(now), law.CrawlSearchBoundTicks, crawlProbe.Tick == now))
				return crawlProbe.Verdict;

			var frontierTiles = OwnBuildableAreaTiles(law.CrawlAllyAnchor);
			if (BaseBuilderQueueEvalCA.NearestTile(frontierTiles, aim) is not { } anchor)
				return CrawlProbeCA.Verdict.Pending;

			// distanceToBaseIsImportant: the placement path always passes true (TickQueue's placement block).
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			// CLEAR-PLAN-CELLS-01 (Leader ruling): a probe has no side effects. While this is set, ClearPlanHold refuses (today's path) and never issues the clear-plan Move order.
			clearPlanProbing = true;
			var found = findPos(item, true, producer, anchor, aim, 0, baseBuilder.Info.BaseCrawlRadius, bypassAdvisor: true,
				advanceFrontier: frontierTiles, advanceStats: stats);
			clearPlanProbing = false;
			var verdict = CrawlProbeCA.VerdictOf(found.Location.HasValue, stats.Outcome);
			crawlProbe.Set(item, aim, anchor, verdict, found.Location, found.Variant, stats.Scanned, now);
			return verdict;
		}

		// K1 (Leader GO): the rescue found nothing feasible and the probe refused the link on this sweep. The link is admitted as master admits it: the planner's own feasibility at the crawl want's
		// stage (limits, delays, power, cash), a legal base cell for it, and its crawl claim. Null = the lane idles; QueueBusyLogEmpty names the USER reason.
		(string Name, BaseBuildStage Stage, string Candidate)? CrawlProbeNoAlternative(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, BaseBuildSnapshot snapshot,
			IBotExpansionTargetProvider law)
		{
			crawlProbeNoBaseCell = null;
			crawlProbeWalking = null;
			crawlProbeVetoed = null;
			var link = crawlProbeRefused;
			if (link == null || law == null || law.WantedLinkBuilding != link || !world.Map.Rules.Actors.TryGetValue(link, out var info))
				return null;

			// CRAWL-LINK-01 F1 (row crawl_link_probe_veto): the probe proved that no legal cell advances the frontier, so K1 never buys the link (it could only land at a base cell); the settle parks
			// the target. Found and pending links were never refused and start as today.
			if (!CrawlProbeCA.NoAlternativeMayStart(CrawlProbeVetoOn(law), crawlProbe.Item == link ? crawlProbe.Verdict : CrawlProbeCA.Verdict.Exhausted))
			{
				crawlProbeVetoed = link;
				return null;
			}

			return CrawlProbeNoAlternativeAdmits(queue, buildable, power, snapshot, law, link, info) ? (link, BaseBuildStage.S2ExpansionRefinery, link) : null;
		}

		// The K1 tests, lazily in order. A separate method so the closures are allocated only after a refusal on this sweep (review f0ac74cf note: not on every idle sweep with the row off).
		bool CrawlProbeNoAlternativeAdmits(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, BaseBuildSnapshot snapshot, IBotExpansionTargetProvider law,
			string link, ActorInfo info)
		{
			return CrawlProbeCA.NoAlternativeAdmits(
				() =>
				{
					var names = new HashSet<string>(StringComparer.Ordinal);
					foreach (var a in buildable)
						names.Add(a.Name);

					return PipelineFeasible(queue, names, power, snapshot, new BaseBuildCandidate(link, BaseBuildStage.S2ExpansionRefinery), out var admitted) && admitted == link;
				},
				() =>
				{
					if (CrawlProbeBaseCell(queue.Actor, info, out var walkEnded))
						return true;

					// Crawl R1 (Fable 2194e410 N1): "no legal space" only once the walk proved it; a walk still running is not a reason yet.
					if (walkEnded)
						crawlProbeNoBaseCell = link;
					else
						crawlProbeWalking = link;

					return false;
				},
				() => law.TryClaimCrawlLink(queue.Actor, link, baseBuilder.ProductionCost(queue, info)));
		}

		// K1's legal base cell: the engine's placement and adjacency tests on the base annulus the base-cell fallback searches (variant 0, no random draw), first hit wins. The answer is kept for
		// CrawlProbeCA.BaseCellRecheckTicks on the probe record, so an idle lane does not walk the annulus every sweep.
		bool CrawlProbeBaseCell(Actor producer, ActorInfo info, out bool ended)
		{
			var now = world.WorldTick;
			var record = crawlProbe.Item == info.Name;
			ended = true;
			if (record && CrawlProbeCA.BaseCellCached(crawlProbe.BaseCellTick, now))
				return crawlProbe.BaseCellOk;

			var bi = info.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null)
			{
				if (record)
				{
					crawlProbe.BaseCellTick = now;
					crawlProbe.BaseCellOk = false;
					crawlProbe.BaseCellCursor = 0;
				}

				return false;
			}

#if CAMEO_DEV_LOGGING
			var walkStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif

			// Crawl R1: at most CrawlProbeCA.BaseCellWalkBudget cells per call. A pass keeps the centre it started with, so the resumed walk is the same annulus; a new pass draws the
			// centre as master did. Without a record for this item (not reached today: the refused link is the probed item) the walk cannot resume and only its first window is tested.
			// N3: a pass left unfinished for BaseCellRecheckTicks starts over (cells before the cursor may have become legal meanwhile).
			var cursor = record && !CrawlProbeCA.BaseCellWalkStale(crawlProbe.BaseCellWalkTick, now) ? crawlProbe.BaseCellCursor : 0;
			var centre = cursor > 0 ? crawlProbe.BaseCellCentre : baseBuilder.GetBaseCenterForActor(info);
			var step = CrawlProbeCA.WalkBaseCells(world.Map.FindTilesInAnnulus(centre, baseBuilder.Info.MinBaseRadius, baseBuilder.Info.MaxBaseRadius), cursor,
				CrawlProbeCA.BaseCellWalkBudget, cell => world.CanPlaceBuilding(cell, info, bi, null) && bi.IsCloseEnoughToBase(world, player, info, producer, cell));

			if (record)
			{
				crawlProbe.BaseCellCursor = step.Cursor;
				crawlProbe.BaseCellCentre = centre;
				crawlProbe.BaseCellWalkTick = now;
				crawlProbe.BaseCellScanned = step.Tested;
#if CAMEO_DEV_LOGGING
				crawlProbe.BaseCellUs = (System.Diagnostics.Stopwatch.GetTimestamp() - walkStart) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
#endif

				// The answer is kept only when the pass ended (found, or the annulus ran out); an unfinished pass answers "no base cell" for this sweep only.
				if (step.Ended)
				{
					crawlProbe.BaseCellTick = now;
					crawlProbe.BaseCellOk = step.Ok;
				}
			}

			ended = step.Ended;
			return step.Ended && step.Ok;
		}

		// End of TickQueuePlanned: what this sweep's refusal became. Another item started = the target parks as an exhausted placement parks it (the want ends); nothing started or the K1 start =
		// no park (an idle lane keeps the want, the K1 link is placed as on master).
		void CrawlProbeSettle(IBotExpansionTargetProvider law, string started)
		{
			var refused = crawlProbeRefused;
			if (refused == null)
				return;

			crawlProbeRefused = null;
			if (CrawlProbeCA.ParksTarget(refused, started) && law != null && law.WantedLinkBuilding == refused)
				law.CrawlLinkNoAdvance();
			else if (law != null && CrawlProbeCA.ParksTarget(refused, started, CrawlProbeVetoOn(law)) && law.WantedLinkBuilding == refused)
				law.CrawlLinkNoAdvance(); // CRAWL-LINK-01 F1: with the veto the idle lane parks the exhausted target at the claim too (the same park and duration as at placement)

			CrawlProbeObserved(refused, CrawlProbeCA.Settle(refused, started), started);
		}

		// At placement of a READY link (BaseCrawl, advance search on): the probe's found cell is placed if it is still legal, near the base and forward (the frontier moves while the link builds);
		// otherwise null and the normal search runs. afterProbe: whether a probe record for (item, aim) exists (crawl_no_forward_cell.after_probe); null with the row off.
		(CPos? Location, CPos? BaseCenter, int Variant)? CrawlProbePlacement(string actorType, Actor producer, CPos aim, CPos anchor, List<CPos> frontierTiles,
			IBotExpansionTargetProvider law, out bool? afterProbe)
		{
			afterProbe = null;
			if (!CrawlKeepCashOn(law))
				return null;

			afterProbe = crawlProbe.Matches(actorType, aim);
			if (afterProbe != true || crawlProbe.Verdict != CrawlProbeCA.Verdict.Found || crawlProbe.Used || !crawlProbe.Cell.HasValue
				|| crawlProbe.Age(world.WorldTick) > law.CrawlSearchBoundTicks)
				return null;

			crawlProbe.Used = true;
			var cell = crawlProbe.Cell.Value;
			var variant = crawlProbe.Variant;
			var info = CrawlProbeVariantInfo(actorType, variant);
			var bi = info?.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null || !info.HasTraitInfo<GivesBuildableAreaInfo>())
				return null;

			return CrawlProbeStillPlaceable(cell, info, bi, producer, frontierTiles, aim) ? (cell, anchor, variant) : null;
		}

		// The placement re-test, lazily in order. A separate method so the closures are allocated only for a stored found cell (review f0ac74cf note), not on every placement.
		bool CrawlProbeStillPlaceable(CPos cell, ActorInfo info, BuildingInfo bi, Actor producer, List<CPos> frontierTiles, CPos aim)
		{
			return CrawlProbeCA.StillPlaceable(
				() => world.CanPlaceBuilding(cell, info, bi, null),
				() => bi.IsCloseEnoughToBase(world, player, info, producer, cell),
				() => BaseBuilderQueueEvalCA.AdvancesFrontier(bi.Tiles(cell), frontierTiles, aim));
		}

		// The placed actor of a stored variant, as findPos resolves it (0 = the item itself).
		ActorInfo CrawlProbeVariantInfo(string actorType, int variant)
		{
			var info = world.Map.Rules.Actors[actorType];
			if (variant == 0)
				return info;

			var variants = info.TraitInfoOrDefault<PlaceBuildingVariantsInfo>()?.Actors ?? [];
			return variant - 1 < variants.Length ? world.Map.Rules.Actors[variants[variant - 1]] : null;
		}

		// The crawl search counters a reused probe cell reports on its crawl_pick row (no search ran at placement).
		static BaseBuilderQueueEvalCA.CrawlSearchStats CrawlProbeFoundStats(int variant) =>
			new() { Outcome = BaseBuilderQueueEvalCA.CrawlOutcome.Found, Variant = variant };

		// Row crawl_link_probe (DEV only, only while the crawl decision log is active): the probe's verdict and what the lane did with it.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CrawlProbeObserved(string item, CrawlProbeCA.Choice choice, string started)
		{
#if CAMEO_DEV_LOGGING
			if (!baseBuilder.CrawlLog.Active || crawlProbe.Item != item)
				return;

			var now = world.WorldTick;
			baseBuilder.CrawlLog.LinkProbe(item, crawlProbe.Aim, CrawlProbeCA.VerdictName(crawlProbe.Verdict), crawlProbe.Scanned, CrawlProbeCA.ChoiceName(choice), started, crawlProbe.Age(now), now,
				crawlProbe.BaseCellScanned, crawlProbe.BaseCellUs);
#endif
		}
	}
}
