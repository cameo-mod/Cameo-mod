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
	// PROD-CAP-01 (FIX_PLAN_20261209B F2; USER playtest 12-09: bank 14.7-20.4k unspent, no production building after tick 3537).
	// Row off = the production cycle (S8) keeps its place behind S5-S7 and needs the tier line or sustained cash, as before.
	public static partial class AblationIds
	{
		public const string ProdCap01 = "prod_cap_01";
	}
}
