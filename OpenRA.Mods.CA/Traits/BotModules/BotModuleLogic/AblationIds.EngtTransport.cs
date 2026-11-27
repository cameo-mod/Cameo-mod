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
	// ENGT-GRANT-01 row. Owner: Sonnet. Off = the engineer module sees NO capture-transport provider, exactly as on master before the
	// engt-transport grant reached the tier bots (no drop, no transport request, no plan call, no lease claimed for a run).
	public static partial class AblationIds
	{
		public const string EngtTransport = "engt_transport";

		// ENGT-GRANT-01 (Opus ruling 2026-11-27): the fog gate on drop targets. Off = the old omniscient drop pool (the 16 E_engt_transport A/B bots saw it before).
		public const string DropTargetsFogSafe = "drop_targets_fog_safe";
	}
}
