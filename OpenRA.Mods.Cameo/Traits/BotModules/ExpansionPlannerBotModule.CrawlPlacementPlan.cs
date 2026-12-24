#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7), DEV only: the row placement_plan, one per placement order the building queue sends (IBotExpansionTargetProvider.PlacementPlanDev).
	// It carries the fields the design asks of a placement row: plan, goal (the committed field, -1 = none) and fight_cell. It is its own row, joined to the queue's Placed row and the
	// placements file by tick, item and cell, so those writers stay as they are. Observation only: it reads the planner's goal, front-defence cell and aim and the fog-honest threat
	// providers, and writes one log row. A release build compiles none of this file.
	public partial class ExpansionPlannerBotModule
	{
		void IBotExpansionTargetProvider.PlacementPlanDev(string item, CPos cell, string type, bool placeBuilding, bool advisedDefence, bool refineryClaimed)
		{
			if (IsTraitDisabled || !CrawlDecisionLogOn)
				return;

			var fragile = item != null && world.Map.Rules.Actors.TryGetValue(item, out var info) && BotFragileRule.IsFragile(info)
				&& !BotBunkerRule.Managed(player, info);
			var coverRadius = FrontCoverRadiusLearned;
			var coverRadiusSq = (long)coverRadius * coverRadius;
			var atFront = frontDefenceCell is CPos front && (cell - front).LengthSquared <= coverRadiusSq;
			var plan = CrawlPlacementPlan.Of(type, placeBuilding, advisedDefence, refineryClaimed, fragile, crawlCommitIndex >= 0, atFront);
			var aimDistance = crawlTargetEdge is CPos aim ? (cell - aim).Length : -1;
			decisionHub.Decisions.Commit(CrawlPlacementPlan.Line(Seat, world.WorldTick, ModuleId, plan, item, type, cell, crawlCommitIndex, crawlPauseSince >= 0,
				threatProviders.MergedThreatAt(cell), aimDistance));
		}
	}
}
#endif
