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
	// MAIN-BUILDING-REFINERY-01.
	public static partial class AblationIds
	{
		// A main building with the Refinery trait, our own or an ally's, is a drop-off point only and never the refinery of a field (Info MainBuildingDropOffOnly on the expansion planner).
		// Off = it serves every field in range like a refinery.
		public const string MainBuildingDropOff01 = "main_building_drop_off_01";
	}
}
