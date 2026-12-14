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
	// GARRISON-FIT-01 row (switch GarrisonFitNearest). Ablated = GarrisonContestBotModule fills each garrison the old way: the nearest walker decides, and a walker that does not fit ends the fill.
	public static partial class AblationIds
	{
		public const string GarrisonFit = "gc_garrison_fit";
	}
}
