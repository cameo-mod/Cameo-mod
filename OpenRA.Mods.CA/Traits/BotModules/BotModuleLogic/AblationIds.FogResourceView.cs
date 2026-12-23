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
	// BWM step 5 slice 8a (capability; needs bwm_team_memory): what the bot knows about ore narrows to what its team has seen (plus the authored start ore).
	public static partial class AblationIds
	{
		// fog_resource_view off = the expansion planner and the harvester read the live resource layer (a cell nobody has seen counts); on = they read the team's remembered ore view (TeamResourceBoard).
		public const string FogResourceView = "fog_resource_view";
		public const string HarvesterKnownOre01 = "harvester_known_ore_01";
	}
}
