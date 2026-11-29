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
	// TEAM-WAVE-01 slice 1.
	public static partial class AblationIds
	{
		// team_wave_trigger: the team's ready test uses the WAVE-MIN bars as a floor only (no age ratchet above it). Row off = the lp_age_min bars (or WAVE-MIN when that row is off), as before.
		public const string TeamWaveTrigger = "team_wave_trigger";

		// team_wave_fallback: a ready team push with no pickable target is sent toward the nearest likely-enemy map start instead of publishing nothing. Row off = nothing is published, as before.
		public const string TeamWaveFallback = "team_wave_fallback";
	}
}
