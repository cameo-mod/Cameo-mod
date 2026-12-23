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
	// EXP-FOLLOWUP-01 (d) (M7 site ladder; EXP_FOLLOWUP_01_RULING items 2-4). d1: the per-yard ladder state and its DEV rows (exp_site_state, exp_yard_lost,
	// exp_yard_packed) on the expansion planner (Info ExpSiteLadder) and the base-builder switch (ExpSiteLadderEnabled, no reader yet). Off = no ladder state, no rows.
	public static partial class AblationIds
	{
		public const string ExpSiteLadder = "exp_site_ladder";
		public const string ExpEvac = "exp_evac_01";
	}
}
