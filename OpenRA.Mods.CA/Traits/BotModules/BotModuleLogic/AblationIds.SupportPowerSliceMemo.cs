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
	// SUPPORTPOWER-SLICE-02 row (Orchestrator 11-30).
	public static partial class AblationIds
	{
		// SUPPORTPOWER-SLICE-02: a place is scored with each actor weighed once per bot tick and one world query per distinct radius, instead of the engine's function
		// for every place (3.7 to 13.6 ms for one place in game PT-M2). The scores are the same. Row off = slice 01 as it is, the engine's function for every place.
		public const string SupportPowerSliceMemo = "sp_slice_memo";
	}
}
