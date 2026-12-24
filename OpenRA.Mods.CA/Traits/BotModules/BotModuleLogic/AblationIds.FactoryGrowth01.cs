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
	// FACTORY-GROWTH-01 (USER game 3dc39282, Sonnet trace B9077612 part b; Orchestrator 12-22): a growth start does not end Surplus while the free money
	// (bank less what the queues still owe, less this start) is at least a learned share of the price of the building just started.
	// Row off = one growth start per Surplus, as PROD-FIX-01 left it.
	public static partial class AblationIds
	{
		public const string FactoryGrowth01 = "factory_growth_01";
	}
}
