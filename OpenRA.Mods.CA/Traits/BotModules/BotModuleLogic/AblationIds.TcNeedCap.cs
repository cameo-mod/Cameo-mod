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
	// TEAM-CLUSTER-01 early slice.
	public static partial class AblationIds
	{
		// tc_need_cap: a team wave too small to split is capped by the need of its target (never under the wave bar); the nearest seats fill it, the rest stays home. Row off = every seat sends its whole pool, as before.
		public const string TcNeedCap = "tc_need_cap";
	}
}
