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
	// EXPAND-FIX-01 rows (RCA EXPAND_RCA_CODE_01, playtest 2026-12-04). Owner: Frontrunner.
	// McvAllyAccess off = the long-MCV gate measures from the own yards only (no allied yard as access).
	// McvAllyExclusion off = a field is excluded only within ClaimRadiusCells of own and claimed MCV sites (no allied yard/refinery/lease exclusion, no wider radius).
	// McvLeasePublish off = own MCV leases are not published to the team (nor republished at a load).
	// McvFallbackGuard off = the safe-path base fallback runs as before (USER ruling 12-05 on: the base deploy only for a player with no construction yard at all).
	public static partial class AblationIds
	{
		public const string McvAllyAccess = "mcv_ally_access";
		public const string McvAllyExclusion = "mcv_ally_exclusion";
		public const string McvLeasePublish = "mcv_lease_publish";
		public const string McvFallbackGuard = "mcv_fallback_guard";
	}
}
