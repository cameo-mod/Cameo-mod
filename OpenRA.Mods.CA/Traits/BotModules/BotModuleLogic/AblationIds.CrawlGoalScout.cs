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
	// CRAWL-LEARN-01 F6c SCOUT THE GOAL. CrawlGoalScout off = the committed crawl goal's field is never looked at before the chain reaches it (only an unexplored aim cell asks the scout module): an enemy that settled it stays unseen.
	public static partial class AblationIds
	{
		public const string CrawlGoalScout = "crawl_goal_scout";
	}
}
