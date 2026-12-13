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
	//     No slowdown (Orchestrator ruling): when the ordered link leaves its producer's queue the planner plans at once (CrawlEarlyReplanDue, at most once per ordered link),
	//     so the next link has its fresh safety pass without waiting for the regular plan.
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

		/// <summary>A plan published the link want: a new admission (ids stay non-negative).</summary>
		void OpenCrawlAdmission() => crawlAdmissionId = CrawlAdmissionRule.NextAdmission(crawlAdmissionId);

		/// <summary>The optional link's admission is already used by an ordered link (row on). The next plan that publishes the want opens a new one.</summary>
		bool CrawlAdmissionSpent(bool mandatory) =>
			CrawlAdmissionEachLinkOn && !mandatory && !CrawlAdmissionRule.AdmissionOpen(crawlAdmissionId, crawlPaidAdmission);

		void IBotExpansionTargetProvider.NoteCrawlLinkOrdered(object owner, string item)
		{
			if (!LawActive || !Info.DriveBaseCrawl || item != wantedLinkBuilding)
				return;

			crawlPaidAdmission = crawlAdmissionId;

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
				Log.Write("debug", $"AI ({player.ClientIndex}): crawl link {crawlOrderItem} left production at tick {world.WorldTick}: early re-plan (one link per admission)");
#endif
			return fire;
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
