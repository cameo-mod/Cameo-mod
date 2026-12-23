#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// HARV-EARLY-SLOT-01.
	public static partial class AblationIds
	{
		// A wanted harvester may take the top-up slot of a serial queue, before the expansion MCV and the unit roll. Off = it needs an empty queue.
		public const string HarvTopUpSlot01 = "harv_topup_slot_01";
	}
}
