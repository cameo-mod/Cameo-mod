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
	// PRESSURE-01 (USER playtest 12-07). Every switch defaults to false (@classic keeps it); the six personalities arm them in ai.yaml.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("PRESSURE-01 (release switch; the DEV row is pr_raid_package). On, with the squad pipeline and the harass cap: a raid that is still forming is admitted on its REAL package value " +
			"(its units + the candidate + the missing units at the price of the cheapest raider the seat can build, against the unchanged cap), and the missing raiders are requested from the unit builder. " +
			"Off = the cap asks for HarassMinUnits copies of the candidate, as before.")]
		public readonly bool PressureRaidPackage = false;

		[Desc("PRESSURE-01 (release switch; the DEV row is pr_gather_stall). On: a team order that holds its push below the bar is closed when it has no squad left for " +
			"PressureOrderEmptyTicks, or when its arrived value made no new best for PressureGatherStallTicks; its squads go back to the pool and the leader publishes again. Off = as before.")]
		public readonly bool PressureGatherStall = false;

		[Desc("PRESSURE-01: ticks an open team order may hold no committed unit before it is closed (a safety bound, not learned). Range 150-3000.")]
		public readonly int PressureOrderEmptyTicks = 600;

		[Desc("PRESSURE-01: ticks an open team order may hold below the bar without its arrived value reaching a new best before it is closed (a safety bound, not learned). Range 900-9000.")]
		public readonly int PressureGatherStallTicks = 2400;
	}
}
