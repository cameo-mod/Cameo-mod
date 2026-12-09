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
	// GARRISON-ALL rows. Owner: Sonnet. gc_all_01: ablated = the contest orders candidates by the flank score / nearest-first and keeps MaxConcurrentClaims, as before.
	public static partial class AblationIds
	{
		public const string GarrisonAll = "gc_all_01";

		// gc_scout_01: ablated = the module publishes no scout interest cells.
		public const string GarrisonScout = "gc_scout_01";

		// gc_demand_01: ablated = the garrison infantry request is sized by the best house alone and capped by GarrisonDemandCap, as before.
		public const string GarrisonDemand = "gc_demand_01";
	}
}
