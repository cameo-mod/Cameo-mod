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
	// PROD-OPENER-01 (USER 12-18; Orchestrator design GO): the production headroom (income plus the spendable share of the bank against what the busy unit queues spend) opens
	// the economy state's Surplus, so production grows in Balanced too. Row off = the state machine as PROD-FIX-01 left it.
	public static partial class AblationIds
	{
		public const string EconHeadroom01 = "econ_headroom_01";
	}
}
