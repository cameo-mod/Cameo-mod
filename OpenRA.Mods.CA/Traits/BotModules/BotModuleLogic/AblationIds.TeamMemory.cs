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
	// BOT-WORLD-MODEL-01 step 5 slice 1 row (neutral; needs team_visible_set). Constants only.
	public static partial class AblationIds
	{
		// Off = every bot keeps its own BotFogMemory table (the per-bot Observe walk); on = the enemy memory is the one table its shared-vision team keeps (TeamMemoryBoard).
		public const string TeamMemory = "bwm_team_memory";

		// BWM step 5 slice 2 (neutral; needs bwm_team_memory): off = every bot rolls up its own table into regions; on = the team board's one roll-up (a region centre is seen when any living member sees it).
		public const string TeamRegions = "bwm_team_regions";

		// BWM step 5 slice 5 (neutral; needs bwm_team_memory): off = the harvester reads the engine's live indice enemy counts (fog blind); on = the counts come from remembered enemy records (the team table, or the bot's own table when the board did not serve).
		public const string HarvesterCounts = "bwm_harvester_counts";

		// BWM step 5 slice 3 (neutral, telemetry only): off = the world log writer keeps its own seen memory for a bot observer (a second BotFogMemory and a 25-tick world walk); on = it reads the bot's own memory, the team table where the board serves.
		public const string TeamLogMemory = "bwm_team_log_memory";

		// BWM step 5 slice 4 (neutral, telemetry only): off = every bot walks the ranged-GPS providers and keeps its own radar tracks; on = one frame walk and one track table per team on the brain.
		public const string TeamRadarTracks = "bwm_team_radar_tracks";
	}
}
