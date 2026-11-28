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
	// TEAM-WAVE-01 slice 1 (Orchestrator ruling on pending/TEAM_WAVE_01.md). Both switches are off in code and in classic, armed in the generic yaml, and each has its own row.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TEAM-WAVE-01 (row team_wave_trigger; needs the one launcher and WAVE-MIN): the team's ready test uses the WAVE-MIN bars as a FLOOR only, defined once for the team. The age growth of lp_age_min no longer",
			"ratchets the leader's bar above that floor (the age factor belongs to the need of the picked target, TEAM-CLUSTER-01). Off in code and classic = the bars of lp_age_min as before.")]
		public readonly bool TeamWaveTriggerEnabled = false;

		[Desc("TEAM-WAVE-01 (row team_wave_fallback; needs the one launcher): a ready team push with no pickable target never idles silently: after every other tier failed it is sent toward the nearest map start no own or allied",
			"player holds (public map data, fog-safe; a start the bot sees now is skipped, the least recently sent is tried first, an unreachable one is skipped) and a DEV line says so. Off in code and classic = publishes nothing, as before.")]
		public readonly bool TeamWaveFallbackEnabled = false;
	}
}
