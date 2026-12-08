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
	// PERF-PLAYTEST-01 slice 2 row (Leader GO 12-08, base e5057ece2).
	public static partial class AblationIds
	{
		// PERF-PLAYTEST-01 slice 2: the crate path search takes its enemy cost from a field built once per tick (no area query per expanded node),
		// and a crate scan computes at most PathsPerScan paths, the rest in the next bot tick. The 12-07 6v6 had 130 ms CratePickup calls.
		// Row off = the per-node query and no cap, untouched.
		public const string CratePathField = "crate_path_field";
	}
}
