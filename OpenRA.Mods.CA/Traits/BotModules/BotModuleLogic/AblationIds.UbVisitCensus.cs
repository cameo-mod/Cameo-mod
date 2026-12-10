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
	// PERF-UB-01 census row (Workhorse, design PERF_UB_CENSUS_01_DESIGN_01 706b9fb6, 2026-12-10).
	public static partial class AblationIds
	{
		// PERF-UB-01 census: the unit builder's own-actor walks read one per-tick census over the shared own-asset index (Unit + Stowed + Building) instead of walking
		// the world. Same actors, same per-site filters, no decision changes. Row off = every site walks the world as before.
		// Declared bot-only deviations (Fable rulings on 88079b0d), all visible in the DEV row ub_census_parity: (1) the :3063/:3252 walks have no IsDead filter, so a
		// passenger killed this tick before its dispose was counted there; the census does not count it (the correct value; stowed_dead). (3) The per-name alive count
		// is a once-per-tick snapshot. (4) G2: an own in-world actor that is neither a unit nor a building is not in the census; no site counts one.
		public const string UnitVisitCensus = "ub_visit_census";
	}
}
