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
	// NW-REGRESS-01 fix 1 rows (USER 11-28, Nuclear Winter regression F3: the full-price admission starved expansion MCVs and skewed armies toward cheap units). Owner: Frontrunner.
	public static partial class AblationIds
	{
		// No unit is excluded for its price: the afford, reserve and depth gates read cost 0, and a candidate whose price is at most the bank left gets its roll weight times the affordable multiplier.
		public const string UnitAffordWeight = "unit_afford_weight";

		// Harvesters are always built: no bank minimum on the target path, and a waiting harvester request skips the full price, the pause votes and the reserve (the over-cap guard stays).
		public const string HarvPaygo = "harv_paygo";

		// Construction MCVs: a rebuild (no yard) always starts; an expansion MCV counts as 1000 credits and starts only with that much cash (the cash term is dropped under mcv_paygo_no_cash); then it builds pay-as-you-go. At most one MCV in production.
		public const string McvPaygo = "mcv_paygo";

		// MCV-PAYGO-CASH-01 (PROD-R06-01, USER 12-12 pay-as-you-go): an expansion MCV needs the live long-range opportunity only, not the expansion cash. Off in code; armed in the generic block of ai.yaml.
		public const string McvPaygoNoCash = "mcv_paygo_no_cash";
	}
}
