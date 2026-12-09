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
	// QUEUE-BUSY-01 (playtest 12-09): an empty Building queue takes a rescue pick on the same sweep; a latch or the hold of another item never stops it.
	// Row off = the planner alone, the queue-wide latch as before.
	public static partial class AblationIds
	{
		public const string QueueBusy01 = "queue_busy_01";
	}
}
