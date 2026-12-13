#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// M8-CASHGATE-01 (USER 12-12: OpenRA is pay-as-you-go, so no cash reserve and no saving target anywhere; census pending/M8_CASHGATE_CENSUS_FABLE_01.md 4dcfe7e9). Owner: Fable.
	// Each row removes one cash test that could leave a queue idle while money exists. Off in code, armed in the generic yaml block.
	public static partial class AblationIds
	{
		// The defence queue is never closed by cash: S9 and S10 stay open below the tier line, and a defence the mobile/static ratio would hold only for a low bank is admitted.
		public const string PaygoDefenceQueue = "paygo_defence_queue";

		// A paid upgrade is never held for its full cost or for a cash reserve (one at a time and the army floor stay).
		public const string PaygoUpgrade = "paygo_upgrade";

		// The opening defence unit starts without its full cost banked; the starting-cash budget is replaced by a learned number of units.
		public const string PaygoOpeningDefence = "paygo_opening_defence";

		// A stale unit hold is released by its age alone, whatever the bank.
		public const string PaygoStaleRelease = "paygo_stale_release";
	}
}
