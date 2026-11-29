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
	// RAID-ROUTE-01 S2 (row raid_route; design note 2.1). Switch OFF in code and classic; armed in the six generic ai.yaml blocks only by S4, after S3 gave the squad its behaviour.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("RAID-ROUTE-01 (row raid_route): small fast raid squads that take a threat-cost route to an enemy harvester. Off in code and classic; armed in the generic blocks by S4.")]
		public readonly bool UseRaidRoute = false;

		[Desc("RAID-ROUTE-01: the ticks between formation checks (a throttle, not a behaviour number).")]
		public readonly int RaidRouteCheckTicks = 25;
	}
}
