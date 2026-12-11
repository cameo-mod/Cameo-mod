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
	// ARMY-ONE-ISSUER-01 B1 (row sq_rank_enforce). Off in code and in @classic; armed in the six generic blocks.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("ARMY-ONE-ISSUER-01 B1 (row sq_rank_enforce): keep a unit -> duty map in every build and refuse three takes: the own-base defence picking an ally defender out of a squad (unless the core falls),",
			"the stalemate breaker taking a defender, and anything but its own order (or a defender) taking a guard-lent unit; a lend whose order closed goes back to the guard. Off in code and classic.")]
		public readonly bool SqRankEnforce = false;

		[Desc("The PRIOR of the TTL in ticks of a duty claim with no order and no known squad (learned: registry sq.duty_claim_ttl_ticks; floor 250, max 6000).")]
		public readonly int SqDutyClaimTtlTicks = 1500;
	}
}
