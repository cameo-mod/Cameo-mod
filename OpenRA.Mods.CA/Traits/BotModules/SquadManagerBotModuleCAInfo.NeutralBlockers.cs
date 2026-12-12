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
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("BOT-WORLD-MODEL-01 step 7 table 4 (row bwm_neutral_blockers): the stalemate breaker's neutral blocker set is copied from the world's table (load snapshot plus add/remove events) at the first route query instead of walking every actor. Same content as the walk at that moment (re-checked: alive, in world, owner non-playable). Off, no table or the breaker off = the walk.")]
		public readonly bool UseSharedNeutralBlockers = false;

		[Desc("BOT-WORLD-MODEL-01 step 7 table 4 DEV check (compiled into DEV logging builds only): at the first route query the old walk runs beside the table's copy and one NEUTRAL-BLOCKERS parity line logs both counts and every difference.")]
		public readonly bool VerifySharedNeutralBlockers = false;

		/// <summary>True when this squad manager runs the stalemate breaker and may read the world table.</summary>
		public bool UsesSharedNeutralBlockers => UseSharedNeutralBlockers && StalemateBreakerEnabled;
	}
}
