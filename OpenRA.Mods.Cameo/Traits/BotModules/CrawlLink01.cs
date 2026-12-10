#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-LINK-01 (PLAYTEST_20261210_6V6_BEHAV_RCA_01 A): the pure rules of the crawl-link fixes. World-free, for the tests. The per-bot commitment ledger (F2) is <see cref="CrawlLinkCommitment"/>.
	/// </summary>
	public static class CrawlLink01
	{
		/// <summary>
		/// F3 (row crawl_link_in_reach): the own frontier already has the target field's edge in reach, so no link is wanted. The measure is the planner's own claim reach (ClaimOrder): the
		/// distance from the nearest tile of an own buildable-area building to the field's nearest resource cell, as <c>CVec.Length</c> (the floor root of the squared distance), at most
		/// <paramref name="reachCells"/> (ReachCells). <paramref name="frontierToEdgeSq"/> below 0 = no frontier evidence = not in reach.
		/// </summary>
		public static bool EdgeInReach(int frontierToEdgeSq, int reachCells) =>
			frontierToEdgeSq >= 0 && Exts.ISqrt(frontierToEdgeSq) <= reachCells;

		/// <summary>The best index once the goal is reached: nothing later on the path can be progress again until a new search starts.</summary>
		public const int GoalReachedIndex = int.MaxValue;

		/// <summary>
		/// F5 (row crawl_link_route_progress): a finished waypoint scan is route progress when a baseline exists on this path (<paramref name="bestAttached"/> 0 or more) and the farthest attached
		/// path cell moved later (<paramref name="attachedIndex"/> above the best) or the goal was reached. The first scan of a path (best -1) is the baseline, never progress.
		/// </summary>
		public static bool RouteAdvanced(int bestAttached, int attachedIndex, bool goalReached) =>
			bestAttached >= 0 && bestAttached != GoalReachedIndex && (goalReached || attachedIndex > bestAttached);

		/// <summary>The best attached index after a finished scan: the highest seen on this path, or <see cref="GoalReachedIndex"/> once the goal is reached.</summary>
		public static int BestAttachedAfter(int bestAttached, int attachedIndex, bool goalReached) =>
			goalReached ? GoalReachedIndex : System.Math.Max(bestAttached, attachedIndex);
	}
}
