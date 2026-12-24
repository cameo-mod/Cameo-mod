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
	// PROTECT-LEASH-01 and ARBITER-FEED-01 (PT1218 findings 1 to 3): one id per row, the Info switch of the same name is in SquadManagerBotModuleCAInfo.ProtectLeash.cs.
	public static partial class AblationIds
	{
		// A Protection squad never chases beyond a leash from its protected point (capped by the nearest own base building); a target that leaves it is dropped.
		public const string ProtectLeash = "protect_leash";

		// Outside the core of the own base an engagement needs a minimum of units and cover over the fog-honest estimate of the enemy at the target.
		public const string ProtectVerdict = "protect_verdict";

		// A quiet Protection squad keeps only what the known threat at home needs; the rest goes to the idle pool (the arbiter's feed).
		public const string ProtectFeed = "protect_feed";

		// R1: the own-threat arbiter answers only when what it can send covers the open attack at a margin that decays to a parity floor.
		public const string ArbFeedCover = "arb_feed_cover";

		// R2: the final team wave bar has one owner: the age bar, the time exit and the value exit over the remembered enemy estimate.
		public const string ArbFeedBarExit = "arb_feed_bar_exit";
	}
}
