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
	// UNIT-INTERVAL-EMPTY-QUEUE-01 row.
	public static partial class AblationIds
	{
		// UnitIntervals only chooses between units: an empty queue whose roll has nothing else takes the interval-held unit. Row off = the queue stands empty until the interval ends.
		public const string UbIntervalGiveWay = "ub_interval_giveway";
	}
}
