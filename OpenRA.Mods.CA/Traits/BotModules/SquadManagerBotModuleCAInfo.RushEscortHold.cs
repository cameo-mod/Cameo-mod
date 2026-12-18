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
		[Desc("RUSH-ESCORT-HOLD master flag (DEV row rush_escort_hold). On: a rush leader holds while its escort trails beyond the learned radius, for at most RushEscortHoldMaxTicks. Off: the leader never holds for an escort.")]
		public readonly bool RushEscortHold = false;

		[Desc("Design prior for the longest continuous escort hold, in ticks (learned as sq.rush_escort_max_hold_ticks, rank 334). Range 100-1800.")]
		public readonly int RushEscortHoldMaxTicks = 450;

		[Desc("Design prior, permille of the occupied area: escort radius while the leader waits (learned as sq.rush_escort_waiting_permille, rank 336). Was the constant 2. Range 1000-6000.")]
		public readonly int RushEscortWaitingPermille = 2000;

		[Desc("Design prior, permille of the occupied area: escort radius while the leader moves (learned as sq.rush_escort_moving_permille, rank 337). Was the constant 3. Range 1000-8000.")]
		public readonly int RushEscortMovingPermille = 3000;

		[Desc("Design prior, ticks: the concave commit retry window (learned as sq.concave_commit_retry_ticks, rank 335). Was the constant 60. Range 20-300.")]
		public readonly int ConcaveCommitRetryTicks = 60;
	}
}
