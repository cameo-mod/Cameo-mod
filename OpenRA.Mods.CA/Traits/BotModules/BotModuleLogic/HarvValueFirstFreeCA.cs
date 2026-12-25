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
	// HARV-VALUE-FIRST-FREE-01: which busy queue gets the harvester. The pure half of UnitBuilderBotModuleCA.HarvValueFirstFree01.
	public static class HarvValueFirstFreeCA
	{
		// A queue takes it when it builds one item at a time, that item runs, it holds no harvester yet and it is not full by its own limit.
		// A running harvester counts too: so a queue is held for at most one item, and a waiting unit (an MCV too) is built between two harvesters.
		public static bool Takes(bool serial, bool running, bool holdsHarvester, int count, int queueLimit) =>
			serial && running && !holdsHarvester && (queueLimit <= 0 || count < queueLimit);

		// The queue that finishes its running item first, then the cheaper harvester, then the lower actor id and queue type (the same on every client).
		public static int Compare(int left, int cost, uint actor, string type, int otherLeft, int otherCost, uint otherActor, string otherType)
		{
			var order = left.CompareTo(otherLeft);
			if (order != 0)
				return order;

			order = cost.CompareTo(otherCost);
			if (order != 0)
				return order;

			order = actor.CompareTo(otherActor);
			return order != 0 ? order : string.CompareOrdinal(type, otherType);
		}
	}
}
