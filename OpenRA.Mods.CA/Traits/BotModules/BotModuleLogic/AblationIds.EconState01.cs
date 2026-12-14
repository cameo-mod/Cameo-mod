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
	// PROD-FIX-01 (PT1213_PROD_AUDIT_01, USER 12-14): the economy state machine (EconStateCA) decides when a new production or tech building may start.
	// Row off = S8, S10 and the QUEUE-BUSY rescue as before.
	public static partial class AblationIds
	{
		public const string EconState01 = "econ_state_01";
	}
}
