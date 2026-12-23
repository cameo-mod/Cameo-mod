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
		[Desc("TACTICS-01 T5 master flag (switch row tac_air_edge). Off = an air strike takes only the threat route, as before.")]
		public readonly bool AirEdgeOn = false;
		[Desc("TACTICS-01 T5: learned as tac.air_edge_bonus_permille (rank 388). Discount in permille on the edge arc's remembered anti-air cost. Prior 200. Range 0-1000.")]
		public readonly int AirEdgeBonusPermille = 200;
	}
}
