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
	// RAID-REMEMBERED-01 row.
	public static partial class AblationIds
	{
		// raid_remembered: with no economy target in view, a harvester raid may start toward a remembered enemy refinery. Needs raid_harv. Row off = a raid starts only toward a target in view.
		public const string RaidRemembered = "raid_remembered";
	}
}
