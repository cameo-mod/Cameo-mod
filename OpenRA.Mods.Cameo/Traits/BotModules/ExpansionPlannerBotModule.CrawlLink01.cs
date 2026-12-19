#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-LINK-01 (PLAYTEST_20261210_6V6_BEHAV_RCA_01 A): in the 12-10 6v6, 275 of 447 crawl links were placed at a base cell and advanced nothing, and every link was the cheapest power plant.
	// Each fix is its own row, off in code and armed in ai.yaml.
	public partial class ExpansionPlannerBotModule
	{
		// F1 (row crawl_link_probe_veto): the planner only publishes the switch; the veto and the park at the claim are the queue manager's (BaseBuilderQueueManagerCA.CrawlProbe).
		AblationLatch ablateCrawlLinkProbeVeto;

		bool CrawlLinkProbeVetoOn => Info.CrawlLinkProbeVeto && CrawlExhaustedKeepCashOn && !ablateCrawlLinkProbeVeto.Off(player, AblationIds.CrawlLinkProbeVeto);

		bool IBotExpansionTargetProvider.CrawlLinkProbeVeto => CrawlLinkProbeVetoOn;

		// F2 (row crawl_link_commitment; S21_RULING_01 ruling 6 replaced the per-bot cap): the per-bot ledger of paid links not yet settled by frontier progress, which a field switch does not
		// reset. The links are recorded where TF-1 charges them (Reconcile marks a claim paid), so the ledger sees exactly the links the per-target allowance charges, whatever field they were for.
		// Nothing outstanding always admits, and mandatory power bypasses it in the caller as it bypasses the allowance: it can delay a link, never refuse the one the crawl needs.
		AblationLatch ablateCrawlLinkCommitment;
		readonly CrawlLinkCommitment crawlLinkCommitment = new();
		const int CrawlLinkAllowanceRefreshTicks = 250;
		int crawlLinkAllowanceTick = int.MinValue;
		int crawlLinkAllowance;
#if CAMEO_DEV_LOGGING
		bool crawlLinkCommitRefusing;
#endif

		bool CrawlLinkCommitmentOn => Info.CrawlLinkCommitment && Info.BoundCrawlLinkSupply && !ablateCrawlLinkCommitment.Off(player, AblationIds.CrawlLinkCommitment);

		// The learned allowance (knob crawl.link_commit_allowance, bounds 0..20000 credits, prior CrawlLinkCommitAllowance), refreshed at most every 250 ticks through the refinery-knob seam.
		int CrawlLinkAllowanceLearned()
		{
			var tick = world.WorldTick;
			if (crawlLinkAllowanceTick == int.MinValue || tick - crawlLinkAllowanceTick >= CrawlLinkAllowanceRefreshTicks || tick < crawlLinkAllowanceTick)
			{
				crawlLinkAllowanceTick = tick;
				crawlLinkAllowance = RefineryLearn.Resolve(RefineryKnobs, CrawlLinkCommitment.AllowanceKnob, CrawlLinkCommitment.ClampAllowance(Info.CrawlLinkCommitAllowance),
					CrawlLinkCommitment.MinAllowance, CrawlLinkCommitment.MaxAllowance);
			}

			return crawlLinkAllowance;
		}

		// Called once per plan that reaches the TF-1 measure (Fable N1: never on a plan an earlier gate ended, which could not see progress): every outstanding link ages one measured plan
		// (a link that reaches OptionalLinkNonprogressReplans without progress is written off), then the claims that became paid since the last measure join the ledger. Progress at the same
		// measure settles them all and ends the streak.
		void CrawlLinkCommitmentReplan(List<int> paidCosts)
		{
			if (!CrawlLinkCommitmentOn)
				return;

			var written = crawlLinkCommitment.Replan(Info.OptionalLinkNonprogressReplans);
			foreach (var cost in paidCosts)
				crawlLinkCommitment.Paid(cost);
#if CAMEO_DEV_LOGGING
			if (written > 0)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-LINK-01 commitment: {written} link(s) written off after {Info.OptionalLinkNonprogressReplans} re-plans without progress, streak {crawlLinkCommitment.Streak}, outstanding {crawlLinkCommitment.OutstandingCount} link(s) {crawlLinkCommitment.OutstandingCost} credits, at tick {world.WorldTick}");
#else
			_ = written;
#endif
		}

		// Frontier progress (TF-1 NoteDistance saw it): every outstanding link settles and the streak ends.
		void CrawlLinkCommitmentProgress()
		{
#if CAMEO_DEV_LOGGING
			ObserveCrawlAdvance();
#endif
			if (!CrawlLinkCommitmentOn)
				return;

			var settled = crawlLinkCommitment.Progress();
#if CAMEO_DEV_LOGGING
			if (settled > 0)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-LINK-01 commitment: {settled} link(s) settled by frontier progress, at tick {world.WorldTick}");
#else
			_ = settled;
#endif
		}

		bool CrawlLinkCommitmentAdmits(int cost)
		{
			if (!CrawlLinkCommitmentOn)
				return true;

			var allowance = CrawlLinkAllowanceLearned();
			var admits = crawlLinkCommitment.Admits(cost, allowance);
#if CAMEO_DEV_LOGGING
			// DEV reason, once per refusal run: the ledger behind the TF-1 refusal 'outstanding commitment'.
			if (!admits && !crawlLinkCommitRefusing)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-LINK-01 outstanding commitment: {crawlLinkCommitment.OutstandingCount} link(s) {crawlLinkCommitment.OutstandingCost} + {cost} credits over the allowance {CrawlLinkCommitment.EffectiveAllowance(allowance, crawlLinkCommitment.Streak)} (learned {allowance}, streak {crawlLinkCommitment.Streak}), crawl link refused at tick {world.WorldTick}");
			crawlLinkCommitRefusing = !admits;
#endif
			return admits;
		}

		// F3 (row crawl_link_in_reach): needs the advance law, whose target park (crawlParkedUntil) the field scoring honours.
		AblationLatch ablateCrawlLinkInReach;

		bool CrawlLinkInReachOn => Info.CrawlLinkInReach && CrawlAdvanceOnlyOn && !ablateCrawlLinkInReach.Off(player, AblationIds.CrawlLinkInReach);

		// The frontier (the own buildable-area tiles) is within the claim reach of the field's edge (crawlTargetEdge, LinkTargetEdge: the field cell nearest those tiles): the target parks as
		// CrawlLinkNoAdvance parks it (crawlParkedUntil, CrawlNoAdvanceParkTicks) with its own reason, and the edge is not published. One pass over the tiles the plan already holds, per replan.
		bool CrawlLinkInReachParks(List<CPos> buildingTiles)
		{
			if (!CrawlLinkInReachOn || Target is not FieldScore target || crawlTargetEdge is not CPos edge || buildingTiles.Count == 0)
				return false;

			var frontierSq = int.MaxValue;
			foreach (var b in buildingTiles)
				frontierSq = Math.Min(frontierSq, (b - edge).LengthSquared);

			if (!CrawlLink01.EdgeInReach(frontierSq, Info.ReachCells))
				return false;

			// G-REF-2 (row RefineryFlushOwner): the flush owner decides. Placeable parks; a proven None parks only when the frontier touches the edge; a capped None,
			// any other None and a field with no finished scan continue to the route and the link want (design 01 3.2, design 02 K2, Fable C1). Off = park as before.
			if (RefineryFlushOn)
			{
				var decision = FlushInReachDecision(target, frontierSq);
				if (decision == RefineryFlushPark.Continue)
					return false;

				// G_REF_2_PARK_ORPHAN_RCA_01 F1 (Fable PASS 88936e03): a flush cell can stand and the edge is in the claim reach, so the field is REACHED, not refused. It takes the
				// same "field reached" step as the hops <= 0 path (refinery-wait park, reached release under the commit guard, follow), not the no-advance park and its
				// in_reach_no_link refusal (those stay for ParkTouching). No re-plan in this pass: the next target comes at the next plan, as after the old park (Fable N1).
				if (decision == RefineryFlushPark.ParkPlaceable)
				{
					var tick = world.WorldTick;
					crawlTargetEdge = null;
					RecordCrawlLinkStop(target.Index, tick, "in_reach_placeable");
					CrawlFieldReached(target.Index, tick);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-LINK-01 in_reach_placeable: field {target.Index} at {target.Center} reached (refinery-wait park {Info.CrawlNoAdvanceParkTicks} ticks), frontier distSq {frontierSq} to the edge {edge} is within the reach {Info.ReachCells}, at tick {tick}");
#endif
					return true;
				}
			}

			crawlParkedUntil[target.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;
			NoteCrawlParkWhy(target.Index, CrawlGoalHold.InReachParked);
			crawlTargetEdge = null;
			RecordCrawlRefusal("in_reach_no_link", target);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-LINK-01 in_reach_no_link: parked target field {target.Index} at {target.Center} for {Info.CrawlNoAdvanceParkTicks} ticks, frontier distSq {frontierSq} to the edge {edge} is within the reach {Info.ReachCells}, at tick {world.WorldTick}");
#endif
			return true;
		}

		// F5 (row crawl_link_route_progress; S21_RULING_01 ruling 6: "detours that increase straight-line distance count as progress if route progress is real"): under crawl_route the aim is a
		// waypoint of a buildable path, and a link that attaches a later path cell moves the aim to the next waypoint. TF-1 saw only a moved aim (a re-baseline, never progress), so a detour around
		// a cliff never settled its claims nor the commitment ledger. With the row on, a finished waypoint scan whose farthest attached path cell lies later on the SAME path than before (or that
		// reached the goal) is progress. A restarted or new search is a new baseline. The flag stays set until the TF-1 measure consumes it, so a plan that ends at an earlier gate does not lose it.
		AblationLatch ablateCrawlLinkRouteProgress;
		int crawlRouteBestAttached = -1;
		bool crawlRouteAdvanced;

		bool CrawlLinkRouteProgressOn => Info.CrawlLinkRouteProgress && CrawlRouteOn && !ablateCrawlLinkRouteProgress.Off(player, AblationIds.CrawlLinkRouteProgress);

		void NoteCrawlRouteAttached(int attachedIndex, bool goalReached)
		{
			if (CrawlLink01.RouteAdvanced(crawlRouteBestAttached, attachedIndex, goalReached))
			{
				crawlRouteAdvanced = true;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-LINK-01 route progress: farthest attached path cell {crawlRouteBestAttached} -> {attachedIndex}{(goalReached ? " (goal reached)" : "")}, at tick {world.WorldTick}");
#endif
			}

			crawlRouteBestAttached = CrawlLink01.BestAttachedAfter(crawlRouteBestAttached, attachedIndex, goalReached);
		}

		// The route progress since the last TF-1 measure (row off = never), consumed by the read.
		bool ConsumeCrawlRouteProgress()
		{
			var advanced = crawlRouteAdvanced && CrawlLinkRouteProgressOn;
			crawlRouteAdvanced = false;
			return advanced;
		}
	}
}
