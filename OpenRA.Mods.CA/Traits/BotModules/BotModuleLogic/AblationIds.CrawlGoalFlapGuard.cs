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
	// CRAWL-FIX-E X2 FLAP GUARD. CrawlGoalFlapGuard off = the committed goal is judged against the best raw score of ALL fields and a release returns the itinerary head, which may be the old goal
	// (a same-plan re-commit resets the stall clock, 249 of 407 releases in the 12-09 E playtest). CrawlParityClockHold off (with the guard on) = a parity refusal runs the stall clock and starts no pause, as on master.
	public static partial class AblationIds
	{
		public const string CrawlGoalFlapGuard = "crawl_goal_flap_guard";
		public const string CrawlParityClockHold = "crawl_parity_clock_hold";
	}
}
