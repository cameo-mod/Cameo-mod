#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("AIR-SCOUT-01 master flag (switch row air_scout). Off = a helicopter squad with no frontline or target idles as before.")]
		public readonly bool AirScoutOn = false;

		[Desc("AIR-SCOUT-01: ticks a scout aim is kept before the squad re-aims (learned as air.scout_aim_ticks, rank 351). Design prior 900. Range 300-3000.")]
		public readonly int ScoutAimTicks = 900;
	}
}
