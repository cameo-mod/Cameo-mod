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
	// PERF-PLAYTEST-01 slice 2, ChatGPT S6 F2 fix (pending/CHATGPT_S6_TRIAGE_01.md 0e5305ce, P0).
	public static partial class AblationIds
	{
		// The crate collector walks the threat-cost path it was checked with (waypoints along that path), not the engine's default path.
		// Row off = one Move to the crate cell on the default path, as before.
		public const string CrateSafeRoute = "crate_safe_route";
	}
}
