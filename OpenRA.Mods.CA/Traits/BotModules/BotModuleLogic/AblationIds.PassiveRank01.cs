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
	// PASSIVE-RANK-01 (USER game 3dc39282, t14,500-17,528: a passive-income plant took the one building queue ahead of the factories while every unit queue was busy and
	// the bank rose; Orchestrator 12-22): in the Surplus economy state the passive-income stage (S6) is walked directly behind the production cycle (S8).
	// Row off = the stage order as before.
	public static partial class AblationIds
	{
		public const string PassiveRank01 = "passive_rank_01";
	}
}
