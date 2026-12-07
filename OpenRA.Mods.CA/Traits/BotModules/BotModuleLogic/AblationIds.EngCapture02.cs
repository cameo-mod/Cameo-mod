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
	// ENGINEER-CAPTURE-02 row (USER ruling 12-06: the engineer route-search cap is learned under a hard perf cap). Owner: Frontrunner.
	public static partial class AblationIds
	{
		// The per-tick SafeRoute call cap comes from the learned knob engineer.route_calls (clamped to 1..SafeRouteCallsHardCap) instead of the fixed SafeRouteCallsPerTick.
		// Off = the fixed SafeRouteCallsPerTick (the ENG-ROUTE-01 cap), exactly as before.
		public const string EngRouteLearnedCap = "er_route_learned_cap";
	}
}
