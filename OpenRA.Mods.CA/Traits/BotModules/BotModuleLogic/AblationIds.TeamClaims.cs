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
	public static partial class AblationIds
	{
		// BWM step 5 slice 7 (neutral): off = no member arms the team claim board, every claim answer is NotArmed and no holder is read; on = keyed team claims (first key crawlplan:<fieldId>).
		public const string BwmTeamClaims = "bwm_team_claims";
	}
}
