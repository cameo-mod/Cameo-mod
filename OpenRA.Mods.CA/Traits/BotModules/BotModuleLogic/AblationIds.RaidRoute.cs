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
	// RAID-ROUTE-01 S2 row (design note 2.1).
	public static partial class AblationIds
	{
		// raid_route: the small-squad threat-cost raid. Row off = the old paths, byte for byte (no raid_route squad is ever formed).
		public const string RaidRoute = "raid_route";
	}
}
