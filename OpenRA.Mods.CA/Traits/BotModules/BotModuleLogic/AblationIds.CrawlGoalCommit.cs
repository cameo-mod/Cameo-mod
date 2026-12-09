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
	// CRAWL-LEARN-01 L1 COMMIT. CrawlGoalCommit off = the crawl goal is only the lookahead's head (admitted by the hop window), commits only once a link is wanted, and a stall expires it whatever caused it (the 12-09 behaviour).
	public static partial class AblationIds
	{
		public const string CrawlGoalCommit = "crawl_goal_commit";
	}
}
