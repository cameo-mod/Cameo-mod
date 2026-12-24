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
	// PRESSURE-03 (USER playtest 12-09: no early pressure). The switch defaults to false (@classic keeps it); the six personalities arm it in ai.yaml. Owner: Sonnet.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("PRESSURE-03 (release switch, DEV row pressure_03). On, (a) the raid cap is at least the learned raider count times the cheapest buildable raider price. " +
			"The prior covers three such raiders. (b) A raiding squad (guerrilla or harass) does not take a target that lies " +
			"inside its own base unless an enemy is seen there. Off = as before.")]
		public readonly bool PressureEarly03 = false;

		[Desc("PRESSURE-03 (b) prior, learned (pd.base_radius_cells): radius in cells around the own buildings inside which a raid target is refused unless an enemy is seen there. Range 6-30.")]
		public readonly int PressureBaseRadiusCells = 14;

		[Desc("PRESSURE-03 (a) prior, learned (pd.raid_floor_units): raiders of the cheapest buildable type the raid cap floor holds. Range 1-6.")]
		public readonly int PressureRaidFloorUnits = 3;
	}
}
