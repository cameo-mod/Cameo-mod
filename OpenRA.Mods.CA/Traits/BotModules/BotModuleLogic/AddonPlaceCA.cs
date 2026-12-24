#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	public enum AddonStep { Wait, Place, CancelNoHost, CancelRefused }

	/// <summary>
	/// ADDON-PLACE-01 (USER games 12-22: the bot bought add-ons and nothing placed them). A finished add-on at the head of its queue is placed on an accepting own
	/// host, or leaves the queue: it never stays there. Pure rules; the module does the reading and the orders.
	/// </summary>
	public static class AddonPlaceCA
	{
		// Fixed guards, not behaviour numbers: how long a place order may take to show, and how many refused orders end the item.
		public const int WaitTicks = 25;
		public const int MaxTries = 3;

		/// <summary>What to do with a finished add-on at this visit. Every path ends in Place or a cancel, so the item cannot block the queue for good.</summary>
		public static AddonStep Decide(bool orderInFlight, bool hasHost, int tries)
		{
			if (orderInFlight)
				return AddonStep.Wait;

			if (!hasHost)
				return AddonStep.CancelNoHost;

			return tries >= MaxTries ? AddonStep.CancelRefused : AddonStep.Place;
		}

		public static bool OrderInFlight(int orderTick, int now) => orderTick >= 0 && now - orderTick < WaitTicks;

		/// <summary>The add-ons in buying order: the one that unlocks more comes first (a town hall level before a tower); equal ones keep their yaml order.</summary>
		public static List<T> ByUnlocks<T>(IReadOnlyList<T> addons, System.Func<T, int> unlocks)
		{
			var sorted = new List<T>(addons);
			for (var i = 1; i < sorted.Count; i++)
			{
				var moved = sorted[i];
				var count = unlocks(moved);
				var j = i - 1;
				while (j >= 0 && unlocks(sorted[j]) < count)
				{
					sorted[j + 1] = sorted[j];
					j--;
				}

				sorted[j + 1] = moved;
			}

			return sorted;
		}
	}

	// Row off = a finished add-on waits for the building manager, which serves the add-on queue only where it is listed (Classic), and the paid slot counts every unpaid item.
	public static partial class AblationIds
	{
		public const string AddonPlace01 = "addon_place_01";
	}
}
