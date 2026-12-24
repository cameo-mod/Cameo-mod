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
	// BWM step 5 slice 6 S6-4 (row fog_defence_centre). Default false (@classic keeps the old rule); the generic personalities arm it in ai.yaml.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("BWM step 5 slice 6 S6-4 (row fog_defence_centre, Orchestrator ruling 2026-12-19): an own building or harvester that is hit sets the defence centre at ITS OWN position; the attacker's position is used only when the attacker is visible",
			"to the bot at that moment, and the protection squad chases only a visible attacker (one helper, DefenceCentreCA). Off = the attacker's position, seen or not.")]
		public readonly bool FogHonestDefenceCentre = false;
	}
}
