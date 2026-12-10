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
	}
}
