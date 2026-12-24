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
	// YARD-RECOVERY-01.
	public static partial class AblationIds
	{
		// A construction MCV may take the top-up slot of a serial queue (the slot the unit roll takes before the running item ends). Off = it needs an empty queue.
		public const string McvTopUpSlot01 = "mcv_topup_slot_01";

		// With no yard and no MCV the rebuild runs before the harvester steps, and other starts wait while the MCV is not paid. Off = the old order, no hold.
		public const string YardFirst01 = "yard_first_01";

		// With no yard, no MCV and no free slot the running item of one factory is cancelled with a refund for an affordable MCV. Off = the MCV waits.
		public const string YardCancelHead01 = "yard_cancel_head_01";
	}
}
