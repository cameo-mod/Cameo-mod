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
	// HARV-DOCK-QUEUE-01 (row harv_dock_queue_retreat): a truck that is only queued in a dock reservation retreats under fire; a truck at its dock keeps
	// the exemption for at most the learned patience.
	public static partial class AblationIds
	{
		public const string HarvDockQueueRetreat = "harv_dock_queue_retreat";
	}
}
