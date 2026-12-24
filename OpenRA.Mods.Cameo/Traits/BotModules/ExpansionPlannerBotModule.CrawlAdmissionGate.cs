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
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S3 part b: the safety gate (UpdateCrawlSafety) reads two honest inputs of design D5 behind two rows. The pure rules are CrawlAdmissionRule.
	//   - crawl_cover_aim (D5 iv): the MIDDLE-01 parity exemption reads the own defence cover at the AIM, the cell the next link lands on, not at the frontier. A tower the crawl
	//     placed at its own head no longer exempts the next link beyond it; a link that lands inside existing cover stays exempt. No aim = no exemption.
	//   - crawl_admission_corridor (D5 ii): the contested-front step also reads the highest RECENT remembered threat on the route nodes from the farthest attached node to the goal
	//     (the same CrawlRoute path the DEV row crawl_admission samples). Review ruling B1 (R_CRAWL_S3B_8DBF92B5_ORCH_01): that reading NEVER holds a link, demands a tower or
	//     starts the pause clock; where it exceeds the threat at the two ends and the guard does not outweigh it, it publishes an escort request and the link goes on. Only the
	//     threat at the frontier or the aim can hold. It counts only memory at most crawl.corridor_memory_ticks old, so an old sighting decays out of it. With crawl_cover_aim on
	//     too, a link that lands inside cover is not held by the guard test of the two ends (a loosening; the DEV row shows it as decided_by aim_cover).
	// Both read the fog-honest merged threat grid and own buildings only. Cost per plan: at most crawl.corridor_sample_nodes (4..16) grid reads and one pass over the guards;
	// nothing per tick.
	//   - crawl_admission_each_link (D5 "one link per admission"): each plan that publishes the link want opens one admission; the queue's StartProduction order of the wanted link
	//     uses it, and a further optional link is refused until the next plan publishes the want again (a fresh pass of the safety gate). NW 1v1: one admission per plan, but two
	//     links per admission, because the queue that held the claim could order again between plans. Exit: the next plan; a mandatory-power link is never refused.
	//     No slowdown (Orchestrator ruling): when the ordered link leaves its producer's queue the planner plans early (CrawlEarlyReplanDue, at most once per ordered link),
	//     so the next link has its fresh safety pass without waiting for the regular plan. Review notes on that (R_CRAWL_S3G_ED54FAEF_ORCH_01): N3, the early plan runs on
	//     the bot's next stagger slot (CrawlEarlyReplanSlot, at most CrawlAdmissionRule.EarlySlotTicks - 1 ticks later), so the early plans of two bots never share a tick;
	//     N2, only an order that came through the crawl claim (same producer, same building) uses the admission and arms the watch; N4, the watch drops its queues when it ends.
	// Learned knobs of the gate (refreshed at most every 250 ticks): crawl.pause_bound_ticks (the longest pause of crawl_pause_bound) and crawl.front_cover_radius_cells.
	// Not in this part (later S3-c parts): the check at each placement, the enemy estimate in the parity gate, and the pick-time check.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlCoverAim;
		AblationLatch ablateCrawlAdmissionCorridor;
		AblationLatch ablateCrawlAdmissionEachLink;

		bool CrawlCoverAimOn => Info.CrawlCoverAim && Info.UseCrawlSafety && !ablateCrawlCoverAim.Off(player, AblationIds.CrawlCoverAim);

		bool CrawlAdmissionCorridorOn => Info.CrawlAdmissionCorridor && Info.UseCrawlSafety && !ablateCrawlAdmissionCorridor.Off(player, AblationIds.CrawlAdmissionCorridor);

		bool CrawlAdmissionEachLinkOn => Info.CrawlAdmissionEachLink && Info.UseCrawlSafety && !ablateCrawlAdmissionEachLink.Off(player, AblationIds.CrawlAdmissionEachLink);

		// D5, one link per admission: the id of the admission the published want rides on (-1 = none yet) and the id the last ordered link used (-1 = none). Not saved: after a
		// load the next plan opens a new admission.
		int crawlAdmissionId = -1;
		int crawlPaidAdmission = -1;

		// Review note N2: the producer and building of the last crawl claim the planner accepted. An order uses the admission only when it matches; a plan that publishes
		// the want again drops an unused tag, so a tag never outlives one plan interval. One slot on purpose (review F3): a later accepted claim replaces the tag, and an
		// order that then finds no matching tag is not counted. That fails soft: the admission stays open and the watch is not armed (the behaviour before the row), nothing is refused.
		object crawlClaimOwner;
		string crawlClaimItem;

		/// <summary>The crawl claim path accepted this producer's claim of the wanted link.</summary>
		void TagCrawlClaim(object owner, string item)
		{
			crawlClaimOwner = owner;
			crawlClaimItem = item;
		}

		/// <summary>A plan published the link want: a new admission (ids stay non-negative).</summary>
		void OpenCrawlAdmission()
		{
			crawlAdmissionId = CrawlAdmissionRule.NextAdmission(crawlAdmissionId);
			crawlClaimOwner = null;
			crawlClaimItem = null;
		}

		/// <summary>The optional link's admission is already used by an ordered link (row on). The next plan that publishes the want opens a new one.</summary>
		bool CrawlAdmissionSpent(bool mandatory) =>
			CrawlAdmissionEachLinkOn && !mandatory && !CrawlAdmissionRule.AdmissionOpen(crawlAdmissionId, crawlPaidAdmission);

		/// <summary>
		/// The claim's refusal for a spent admission, named like the other refusals of TryClaimCrawlLink (CRAWL-LEARN-01 L1: no refusal there is a bare `return false`,
		/// each one states what it does to the stall clock). This one changes neither mark on purpose. The admission is spent only after this plan's claim was ACCEPTED and
		/// its link ordered, so the marks are the ones that accepted claim left (own queue not refusing), and the next plan clears both and opens a new admission. Marking it
		/// as an own-queue refusal would charge the own-queue hold budget for a wait the plan itself asked for; marking it as a budget refusal would be false.
		/// </summary>
		static bool RefusedBySpentAdmission() => false;

		void IBotExpansionTargetProvider.NoteCrawlLinkOrdered(object owner, string item)
		{
			if (!LawActive || !Info.DriveBaseCrawl || item != wantedLinkBuilding)
				return;

			// Review note N2: an order of the same building that did not come through the crawl claim is not the crawl link.
			if (!CrawlAdmissionRule.OrderFromClaim(ReferenceEquals(crawlClaimOwner, owner), crawlClaimItem == item))
				return;

			crawlClaimOwner = null;
			crawlClaimItem = null;
			crawlPaidAdmission = crawlAdmissionId;
			// A committed link is no longer an unqueued consumer. Never count its drain twice.
			crawlPowerWait = null;

			// The watch for the early re-plan: this order, its producer and its queues (resolved once per order).
			crawlOrderState = CrawlAdmissionRule.OrderIssued;
			crawlOrderItem = item;
			crawlOrderTick = world.WorldTick;
			crawlOrderQueues = owner is Actor producer && !producer.IsDead ? producer.TraitsImplementing<ProductionQueue>().ToArray() : null;
		}

		int crawlOrderState = CrawlAdmissionRule.OrderNone;
		string crawlOrderItem;
		int crawlOrderTick;
		ProductionQueue[] crawlOrderQueues;

		/// <summary>
		/// One link per admission without a slowdown (Orchestrator ruling on S3-f): true on the one tick the ordered link is found gone from its producer's queue after it was
		/// seen there. The caller plans at once. At most once per ordered link; nothing is watched with the row off or with no order. Cost per tick while an order is watched:
		/// the queued items of one producer. The regular plan cadence is not touched.
		/// </summary>
		bool CrawlEarlyReplanDue()
		{
			if (crawlOrderState == CrawlAdmissionRule.OrderNone)
				return false;

			if (crawlOrderQueues == null || !CrawlAdmissionEachLinkOn)
			{
				crawlOrderState = CrawlAdmissionRule.OrderNone;
				crawlOrderQueues = null;
				return false;
			}

			var inProduction = false;
			for (var i = 0; i < crawlOrderQueues.Length && !inProduction; i++)
				if (!crawlOrderQueues[i].Actor.IsDead)
					foreach (var queued in crawlOrderQueues[i].AllQueued())
						if (queued.Item == crawlOrderItem)
						{
							inProduction = true;
							break;
						}

			crawlOrderState = CrawlAdmissionRule.StepOrder(crawlOrderState, inProduction, world.WorldTick - crawlOrderTick, Info.ReplanTicks, out var fire);
			if (crawlOrderState == CrawlAdmissionRule.OrderNone)
				crawlOrderQueues = null;

#if CAMEO_DEV_LOGGING
			if (fire)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): crawl link {crawlOrderItem} left production at tick {world.WorldTick}: early re-plan (one link per admission)");
#endif
			return fire;
		}

		// Review note N3: the tick of the bot's stagger slot the fired early plan waits for (-1 = none pending). Not saved: after a load the regular plan handles it.
		int crawlEarlyDueTick = -1;

		/// <summary>
		/// Called once per BotTick call, after CrawlEarlyReplanDue and ReplanDue. True on the one call the early plan runs: the bot's next slot of
		/// CrawlAdmissionRule.EarlySlotTicks after the watch fired (the firing tick itself for a bot without a stagger phase). A regular plan in between uses it up.
		/// </summary>
		bool CrawlEarlyReplanSlot(IBot bot, bool fired, bool regularPlan)
		{
			var phase = 0;
			var phased = fired && BotSlotPhases.TryResolve(bot, CrawlAdmissionRule.EarlySlotTicks, out phase);
			crawlEarlyDueTick = CrawlAdmissionRule.StepEarlySlot(crawlEarlyDueTick, fired, regularPlan, world.WorldTick, phased, phase, CrawlAdmissionRule.EarlySlotTicks, out var plan);
			return plan;
		}

		int crawlGateKnobsTick = int.MinValue;
		int crawlPauseBoundLearned;
		int crawlFrontCoverRadiusLearned;

		// The two learned knobs of the gate, read through the learned-knob seam at most every 250 ticks. Without a provider each is its clamped prior, so nothing changes.
		void RefreshCrawlGateKnobs()
		{
			var tick = world.WorldTick;
			if (crawlGateKnobsTick != int.MinValue && tick >= crawlGateKnobsTick && tick - crawlGateKnobsTick < CorridorNodesRefreshTicks)
				return;

			crawlGateKnobsTick = tick;
			var pausePrior = BotDifficultyLadder.Scale(Info.CrawlMaxPauseEasiest, Info.CrawlMaxPauseHardest, player, Info.CrawlMaxPauseUnranked);
			crawlPauseBoundLearned = pausePrior <= 0 ? 0 : RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.PauseBoundKnob, CrawlAdmissionRule.ClampPauseBoundTicks(pausePrior),
				CrawlAdmissionRule.MinPauseBoundTicks, CrawlAdmissionRule.MaxPauseBoundTicks);
			crawlFrontCoverRadiusLearned = RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.FrontCoverRadiusKnob, CrawlAdmissionRule.ClampFrontCoverRadius(Info.FrontCoverRadiusCells),
				CrawlAdmissionRule.MinFrontCoverRadius, CrawlAdmissionRule.MaxFrontCoverRadius);
		}

		/// <summary>The longest pause of crawl_pause_bound (knob crawl.pause_bound_ticks, bounds 250..4500, prior = the difficulty-scaled CrawlMaxPause; a prior of 0 stays 0).</summary>
		int CrawlPauseBoundTicksLearned
		{
			get
			{
				RefreshCrawlGateKnobs();
				return crawlPauseBoundLearned;
			}
		}

		/// <summary>
		/// The cover radius (knob crawl.front_cover_radius_cells, bounds 4..20, prior Info.FrontCoverRadiusCells). Review F2 (R_CRAWL_S3H_7592B43F_SONNETSUB_01): the ONE accessor.
		/// The safety gate, the expansion refinery defence (claim and pick) and the DEV placement row all read it, so they cannot disagree once a provider exists.
		/// </summary>
		int FrontCoverRadiusLearned
		{
			get
			{
				RefreshCrawlGateKnobs();
				return crawlFrontCoverRadiusLearned;
			}
		}

		const int CorridorNodesRefreshTicks = 250;
		int corridorNodesTick = int.MinValue;
		int corridorNodes;
		int corridorMemoryTicks = CrawlAdmissionRule.MemoryTicksPrior;

		// The learned number of route nodes the corridor reading samples (knob crawl.corridor_sample_nodes, bounds 4..16, prior Info.CrawlCorridorSampleNodes): refreshed at most every 250 ticks.
		// The same refresh resolves corridorMemoryTicks (knob crawl.corridor_memory_ticks, bounds 250..7500, prior Info.CrawlCorridorMemoryTicks).
		int CorridorSampleNodesLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (corridorNodesTick == int.MinValue || tick - corridorNodesTick >= CorridorNodesRefreshTicks || tick < corridorNodesTick)
				{
					corridorNodesTick = tick;
					corridorNodes = RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.SampleNodesKnob, CrawlAdmissionRule.ClampSampleNodes(Info.CrawlCorridorSampleNodes),
						CrawlAdmissionRule.MinSampleNodes, CrawlAdmissionRule.MaxSampleNodes);
					corridorMemoryTicks = RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.MemoryTicksKnob, CrawlAdmissionRule.ClampMemoryTicks(Info.CrawlCorridorMemoryTicks),
						CrawlAdmissionRule.MinMemoryTicks, CrawlAdmissionRule.MaxMemoryTicks);
				}

				return corridorNodes;
			}
		}

		/// <summary>D5 (iv): the parity gate is exempt when the next link lands inside the own defence cover. Read at the aim; with no aim nothing is exempt.</summary>
		bool ParityCoverExemptAtAim(List<(CPos Cell, int Value)> defences)
		{
			var aim = crawlTargetEdge;
			return !CrawlParityTeam.GateApplies(Info.CrawlParityCoverExempt, aim.HasValue, aim.HasValue ? FrontCoverValue(aim.Value, defences) : 0, Info.FrontCoverMinValue);
		}

		/// <summary>D5 (ii): the highest recent remembered threat on the sampled route nodes of the current target, from the farthest attached node to the goal. 0 = no route for this target yet.</summary>
		int CrawlCorridorThreat()
		{
			if (Target == null || crawlRouteSearch == null || crawlRouteGoal != Target.Value.Index)
				return 0;

			var path = crawlRouteSearch.Path;
			var nodes = CorridorSampleNodesLearned;
			var memory = corridorMemoryTicks;
			var max = 0;
			for (var k = 0; k < nodes; k++)
			{
				var index = CrawlAdmission.SampleIndex(crawlRouteBestAttached, path.Count, nodes, k);
				if (index < 0)
					break;

				max = Math.Max(max, threatProviders.MergedRecentThreatAt(path[index], memory));
			}

			return max;
		}

		/// <summary>
		/// Ruling B1 (a): the route reading asks for an escort and never holds. Called only after the two ends admitted the link. Where the recent route threat exceeds the threat at
		/// the ends and the guard at the frontier does not outweigh it, one escort request is published at the frontier (the same request the guard test publishes). No refusal, no
		/// front-defence demand, no pause clock.
		/// </summary>
		void RequestCrawlCorridorEscort(CPos frontier, int endsThreat, int linkCost, List<(CPos Cell, int Value)> guards, int tick)
		{
			var corridor = CrawlCorridorThreat();
			if (!CrawlAdmissionRule.CorridorBeyondEnds(endsThreat, corridor))
				return;

			var guardRadiusSq = (long)Info.GuardRadiusCells * Info.GuardRadiusCells;
			var guard = 0;
			for (var i = 0; i < guards.Count; i++)
				if ((guards[i].Cell - frontier).LengthSquared <= guardRadiusSq)
					guard += guards[i].Value;

			var source = CrawlAdmissionRule.CorridorSource(guard, corridor, Info.FrontGuardPercent);
			if (source == CrawlAdmissionRule.SourceCorridorEscort)
				protectionRequests.Add(new BotProtectionRequest(frontier,
					EscortRequestValue(CrawlPauseBoundOn, corridor, linkCost, CrawlPauseBoundOn ? CrawlEscortValue() : 0), tick + Info.EscortRequestTicks));

			NoteCrawlAdmissionSource(source, corridor);
		}

		/// <summary>D5 (ii) with (iv): the next link lands inside existing cover, so the guard test of the two ends does not hold it. Only with the cover read at the aim (crawl_cover_aim).</summary>
		bool CrawlCorridorCoverLifts(int threat, List<(CPos Cell, int Value)> defences)
		{
			if (!CrawlCoverAimOn || !crawlTargetEdge.HasValue)
				return false;

			return CrawlAdmissionRule.CoveredAtAim(new CrawlAdmissionRule.Inputs(threat, 0, Info.FrontGuardPercent,
				FrontCoverValue(crawlTargetEdge.Value, defences), Info.FrontCoverMinValue, false, 0, 0));
		}
	}
}
