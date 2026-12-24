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
	// OPENING-ALL-FACTIONS-01 (USER 11-22, binding, all factions: power plant, barracks, refinery, war factory, power if needed, refinery).
	// Row on: the barracks-first opening asks no faction list, and the opening ban holds new starts (never cancels): at most 2 barracks before the
	// first refinery, which is no later than the 4th non-power start (a defence passes it under threat). Row off = the faction list and no ban.
	public static partial class AblationIds
	{
		public const string OpeningAllFactions01 = "opening_all_factions_01";
	}
}
