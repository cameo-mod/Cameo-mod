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
		[Desc("RAIDER-ELIG-01 master flag (switch row raider_ceiling). Off = no raider cost ceiling; the derived Skirmisher eligibility stays.")]
		public readonly bool RaiderCeilingOn = false;

		[Desc("RAIDER-ELIG-01: the generic personalities take guerrilla raiders from the derived Skirmisher role (IsGuerrillaRaider). Classic retains its original list.")]
		public readonly bool DerivedRaiders = false;

		[Desc("GUERRILLA-TYPES-01: admit mobile ground units with the guerrilla BotRoles trait. Off preserves the generic Skirmisher path and its no-provider fallback.")]
		public readonly bool GuerrillaRolesOn = false;

		[Desc("RAIDER-ELIG-01: prior of the raider cost ceiling in permille of the median buildable mobile ground unit cost (learned as raid.guerrilla_cost_ceiling_permille, rank 389). Range 1000-10000.")]
		public readonly int RaiderCostCeilingPermille = 3000;
	}
}
