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
	// PLACE-ANYWHERE-GAP-01 (PT1213-PLACE, USER 12-14: always leave at least 1 free cell between buildings). Row off = the placement legality as before (own-building gap on the preferred path only).
	public static partial class AblationIds
	{
		public const string PlaceGap01 = "place_gap_01";
	}
}
