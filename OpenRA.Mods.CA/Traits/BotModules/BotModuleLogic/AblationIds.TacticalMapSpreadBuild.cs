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
	// TACMAP-SPIKE-01 S1 row. Owner: Code Monkey.
	// Off = the tactical-map topology is built synchronously in one tick, exactly as before, even when SpreadBuild is armed.
	public static partial class AblationIds
	{
		public const string TacticalMapSpreadBuild = "tm_spread_build";
	}
}
