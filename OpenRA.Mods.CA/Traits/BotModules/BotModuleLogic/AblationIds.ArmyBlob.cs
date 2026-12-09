#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// ARMY-BLOB-01 (F1, FIX_PLAN_20261209B_01) rows. Owner: Workhorse.
	public static partial class AblationIds
	{
		// F1a. Ablated = the team target pick takes a garrisoned civilian building like any enemy building (the pre-F1a pick).
		public const string TeamLeadCivilianLast = "tl_civilian_last";

		// F1b. Ablated = the order rally may lie inside the own base and a pushed order is never closed for lack of progress (the pre-F1b order).
		public const string TeamLeadPushProgress = "tl_push_progress";

		// F1c. Ablated = the quiet guard lends its ordinary share and idle raiders join the team order only from the late start (the pre-F1c blob).
		public const string TeamLeadBlobAll = "tl_blob_all";

		// F1d. Ablated = the team push goes when the WAVE-MIN bars pass, whatever the observed enemy at the target (the pre-F1d push).
		public const string TeamLeadEngageLine = "tl_engage_line";

		// F1e E2. Ablated = the WAVE-MIN unit bar is the tier unit bar for every roster (the pre-E2 bar).
		public const string WaveBarValueAware = "wave_bar_value_aware";

		// F1e E1. Ablated = the leader's order-target pick ignores published contest targets (the pre-E1 pick).
		public const string TeamLeadContestTarget = "tl_contest_target";
	}
}
