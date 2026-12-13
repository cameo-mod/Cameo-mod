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
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S3 part b: the safety gate (UpdateCrawlSafety) reads two honest inputs of design D5 behind two rows. The pure rules are CrawlAdmissionRule.
	//   - crawl_cover_aim (D5 iv): the MIDDLE-01 parity exemption reads the own defence cover at the AIM, the cell the next link lands on, not at the frontier. A tower the crawl
	//     placed at its own head no longer exempts the next link beyond it; a link that lands inside existing cover stays exempt. No aim = no exemption.
	//   - crawl_admission_corridor (D5 ii): the contested-front gate reads the highest remembered threat on the route nodes from the farthest attached node to the goal (the same
	//     CrawlRoute path the DEV row crawl_admission already samples), not only the frontier and the aim. With crawl_cover_aim on too, a link that lands inside cover passes the
	//     guard test ("corridor threat above the guard with no cover" is what contests the front).
	// Both read the fog-honest merged threat grid and own buildings only. Cost per plan: at most crawl.corridor_sample_nodes (4..16) grid reads; nothing per tick, no allocation.
	// Not in this part (S3-c): the check at each placement, one link per admission, the enemy estimate in the parity gate, and the pick-time check.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlCoverAim;
		AblationLatch ablateCrawlAdmissionCorridor;

		bool CrawlCoverAimOn => Info.CrawlCoverAim && Info.UseCrawlSafety && !ablateCrawlCoverAim.Off(player, AblationIds.CrawlCoverAim);

		bool CrawlAdmissionCorridorOn => Info.CrawlAdmissionCorridor && Info.UseCrawlSafety && !ablateCrawlAdmissionCorridor.Off(player, AblationIds.CrawlAdmissionCorridor);

		const int CorridorNodesRefreshTicks = 250;
		int corridorNodesTick = int.MinValue;
		int corridorNodes;

		// The learned number of route nodes the corridor reading samples (knob crawl.corridor_sample_nodes, bounds 4..16, prior Info.CrawlCorridorSampleNodes): refreshed at most every 250 ticks.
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

		/// <summary>D5 (ii): the highest remembered threat on the sampled route nodes of the current target, from the farthest attached node to the goal. 0 = no route for this target yet.</summary>
		int CrawlCorridorThreat()
		{
			if (Target == null || crawlRouteSearch == null || crawlRouteGoal != Target.Value.Index)
				return 0;

			var path = crawlRouteSearch.Path;
			var nodes = CorridorSampleNodesLearned;
			var max = 0;
			for (var k = 0; k < nodes; k++)
			{
				var index = CrawlAdmission.SampleIndex(crawlRouteBestAttached, path.Count, nodes, k);
				if (index < 0)
					break;

				max = Math.Max(max, threatProviders.MergedThreatAt(path[index]));
			}

			return max;
		}

		/// <summary>D5 (ii) with (iv): the next link lands inside existing cover, so the corridor's guard test does not hold it. Only with the cover read at the aim (crawl_cover_aim).</summary>
		bool CrawlCorridorCoverLifts(int threat, List<(CPos Cell, int Value)> defences)
		{
			if (!CrawlCoverAimOn || !crawlTargetEdge.HasValue)
				return false;

			return CrawlAdmissionRule.CoveredAtAim(new CrawlAdmissionRule.Inputs(threat, 0, Info.FrontGuardPercent,
				FrontCoverValue(crawlTargetEdge.Value, defences), Info.FrontCoverMinValue, false, 0, 0));
		}
	}
}
