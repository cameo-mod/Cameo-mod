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
	/// CRAWL-LEARN-01 F6a FORWARD CRAWL (Orchestrator FIX_PLAN_20261209B_01, F6; ablation row crawl_forward). The 12-09 playtest refused the crawl link 11 times with claimable_anchors_in_reach (t=750-8500): while ANY
	/// refinery anchor was claimable in reach the planner published no link want, so the chain only grew when a reactor happened to be queued (picks 2126-2962 ticks apart) and the middle field was never reached. The
	/// refinery does not need that gate: the building queue already serves the expansion refinery FIRST (pipeline stage S2 asks for it before the planner's wants), so a link want beside a claimable anchor costs the
	/// refinery nothing, it only fills the queue when no refinery is due. With the row on, a COMMITTED goal that still needs links is crawled toward whether or not a refinery anchor is claimable. Pure and world-free,
	/// for the tests.
	/// </summary>
	public static class CrawlForward
	{
		/// <summary>
		/// The goal the crawl is committed to and that still needs links: the commit row is on, a goal is committed, it is the target of this plan and it is not yet in reach.
		/// </summary>
		public static bool CommittedFarGoal(bool commitOn, int commitIndex, int? targetIndex, int? targetHops) =>
			commitOn && commitIndex >= 0 && targetIndex == commitIndex && targetHops > 0;

		/// <summary>
		/// The refinery-block count the crawl want sees. Row off, no committed far goal or no link building: the count as it was (a claimable anchor in reach still blocks). Row on with a committed far goal and a link
		/// building to place: nothing blocks it.
		/// </summary>
		public static int Blocks(int blocks, bool rowOn, bool committedFarGoal, bool linkAvailable) =>
			rowOn && committedFarGoal && linkAvailable ? 0 : blocks;
	}
}
