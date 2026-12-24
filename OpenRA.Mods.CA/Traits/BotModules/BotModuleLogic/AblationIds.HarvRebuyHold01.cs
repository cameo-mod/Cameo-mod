#region Copyright & License Information
/*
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
	// HARV-LOSS-01 (row harv_rebuy_hold_01): after a truck loss, no replacement truck beyond the live count while no field is safe, and the trucks hold
	// beside their refinery until the hold ends.
	public static partial class AblationIds
	{
		public const string HarvRebuyHold01 = "harv_rebuy_hold_01";
	}
}
