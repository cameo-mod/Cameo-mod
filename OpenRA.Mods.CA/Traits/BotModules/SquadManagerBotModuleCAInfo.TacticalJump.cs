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
		[Desc("AIR-TACTICAL-JUMP-01 master flag (switch row tactical_jump). On = a far strike target is reached by a group chrono jump when the gates pass. Off = no jump.")]
		public readonly bool TacticalJumpOn = false;

		[Desc("AIR-TACTICAL-JUMP-01: the far-target distance in cells (learned as air.tactical_jump_distance_cells, rank 375). Prior 24. Range 4-60.")]
		public readonly int TacticalJumpDistanceCells = 24;

		[Desc("AIR-TACTICAL-JUMP-01: the permille share of the squad's value that must be able to jump, else nobody jumps (learned as air.tactical_jump_share_permille, rank 376). Prior 800. Range 0-1000.")]
		public readonly int TacticalJumpSharePermille = 800;
	}
}
