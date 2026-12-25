#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
	// READY-PLACE-TIME-01: the pure half. The limit runs from "building ready" to "building placed"; an order needs about two module visit gaps to arrive.
	public static class ReadyPlaceTimeCA
	{
		// Ticks taken off a hold for the order's way. Never more than half of the limit, so a hold keeps a search window in a very slow game.
		public static int OrderMargin(int limit, int gap) => (int)Math.Clamp(2L * gap, 0, Math.Max(0, limit) / 2);

		// Ordered inside the limit and placed outside it: only the order's way made it late. A tick below 0 is not known.
		public static bool LateOnTheWay(int readyTick, int issuedTick, int placedTick, int limit) =>
			readyTick >= 0 && issuedTick >= 0 && issuedTick - readyTick <= limit && placedTick - readyTick > limit;
	}
}
