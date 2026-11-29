#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		// PLACE-ORDER-DEDUP-01: the queue sweep and the refinery episode path do not issue a second PlaceBuilding for an item whose order is still pending.
		// Row off = the old sweep, which re-orders while an earlier order is in flight (the NW duplicate orders).
		public const string PlaceOrderDedup = "place_order_dedup";
	}
}
