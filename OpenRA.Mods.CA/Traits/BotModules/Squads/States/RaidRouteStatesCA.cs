#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// RAID-ROUTE-01 S2: the placeholder state of a raid_route squad. It does nothing (the squad holds where it formed) until S3 gives it the travel, strike and retreat states. The switch is off in code and in every
	/// block until S4, which lands after S3, so no seat ever runs this placeholder.
	/// </summary>
	class RaidRouteIdleStateCA : IState
	{
		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner) { }

		public void Deactivate(SquadCA owner) { }
	}
}
