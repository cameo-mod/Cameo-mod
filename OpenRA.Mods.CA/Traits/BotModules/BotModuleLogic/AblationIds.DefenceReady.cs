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
	// DEFENCE-READY-01 rows (DEFENCE_READY_DESIGN_03 section 9). Row off = the build without that feature.
	public static partial class AblationIds
	{
		// The whole DEFENCE-READY module. Slice 1: a READY defence may wait for a forecast arrival on the READY watchdog's clock (USER D1).
		public const string DefenceReady = "def_ready";
	}
}
