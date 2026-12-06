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
	// ENGINEER-CAPTURE-01 rows, first slice F-1 + F-2 (ENGINEER_CAPTURE_RCA_01 7fb50f5a). Owner: Frontrunner.
	public static partial class AblationIds
	{
		// F-1 (RCA R1): a safe route found while ranking the capture targets is kept for the rest of the world tick and the route gate of the same visit reuses it,
		// so the ranking no longer spends the SafeRouteCallsPerTick cap that the gate then needs. Off = the gate searches again (and is deferred at the cap).
		public const string EngRouteReuse = "er_route_reuse";

		// F-2 (RCA R2): inside ApproachCells of the target the safe-route search charges no danger, the rule the exposure gate already applies (ExposedCells excludes the final approach).
		// Off = the search charges the approach ring and a defended target overruns the expansion budget.
		public const string EngRouteApproachFree = "er_route_approach_free";
	}
}
