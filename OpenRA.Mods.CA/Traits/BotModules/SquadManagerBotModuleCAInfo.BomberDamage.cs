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
		[Desc("AIR-BOMBER-DAMAGE-01 master flag (switch row bomber_damage_targets). On = the bomber strike target is the damage-profile pick. Off = the tag-priority pick.")]
		public readonly bool BomberDamageTargetsOn = false;

		[Desc("AIR-BOMBER-DAMAGE-01: weight of the target's value in the bomber score, permille (learned as air.bomber_value_weight_permille, rank 352). Prior 1000. Range 0-4000.")]
		public readonly int BomberValueWeightPermille = 1000;

		[Desc("AIR-BOMBER-DAMAGE-01: weight of the route AA risk in the bomber score, permille (learned as air.bomber_aa_risk_weight_permille, rank 353). Prior 1000. Range 0-4000.")]
		public readonly int BomberAaRiskWeightPermille = 1000;
	}
}
