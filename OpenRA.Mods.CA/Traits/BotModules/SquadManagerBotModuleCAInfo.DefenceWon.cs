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
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("SMART-B1-DEFENCE-WON-01 (release switch, code default off; the DEV row is sq_ahead_defence_won; needs ArmyAheadEnabled). On: after a home or team defence alarm ended with enough enemy value seen destroyed, " +
			"the team order is all-in and goes where the attackers were last seen. The wave minimum is unchanged. The bars are the learned ahead.defence_won_kill_value, ahead.defence_won_ratio_pct and " +
			"ahead.defence_won_window_ticks.")]
		public readonly bool ArmyAheadDefenceWonEnabled = false;
	}
}
