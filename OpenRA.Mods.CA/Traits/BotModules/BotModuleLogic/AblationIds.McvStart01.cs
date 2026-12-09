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
	// MCV-START-01 (playtest 12-09 NW, F5): the due MCV prerequisite leads the S2 stage, so it takes the next Building-queue slot on the tick its delay ends.
	// Row off = the old S2 order (refinery demand first, the MCV prerequisite after it).
	public static partial class AblationIds
	{
		public const string McvStart01 = "mcv_start_01";
	}
}
