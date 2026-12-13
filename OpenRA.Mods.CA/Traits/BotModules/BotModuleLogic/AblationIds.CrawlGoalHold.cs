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

namespace OpenRA.Mods.CA.Traits
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S2, D4 GOAL HOLD (USER 12-12: keep the goal until reached or truly blocked; no target flip-flop). CrawlGoalHold off = the committed goal is judged by
	// CrawlGoal.Judge as on master: another field may take it by the learned margin (beaten_by_margin) and a field whose centre is in reach reads as reached.
	public static partial class AblationIds
	{
		public const string CrawlGoalHold = "crawl_goal_hold";

		// D7 ONE OWNER PER GOAL. CrawlTeamGoalClaim off = crawl goals are not published on the team registry: two allies may commit the same field, and an ally's later MCV site claim near
		// my goal makes it ineligible, as on master.
		public const string CrawlTeamGoalClaim = "crawl_team_goal_claim";
	}
}
