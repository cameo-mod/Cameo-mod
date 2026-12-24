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
using System.Linq;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>M2E-ORDER-SITE-01: the three lists an air squad keeps beside its members (new, waiting, rearming) may name members only.</summary>
	public static class AirSquadSets
	{
		/// <summary>Drops every unit from the three lists that is not in `members`. Reads nothing while all three are empty.</summary>
		public static void KeepMembers<T>(IEnumerable<T> members, HashSet<T> fresh, HashSet<T> waiting, HashSet<T> rearming)
		{
			if (fresh.Count == 0 && waiting.Count == 0 && rearming.Count == 0)
				return;

			var current = members.ToHashSet();
			fresh.IntersectWith(current);
			waiting.IntersectWith(current);
			rearming.IntersectWith(current);
		}
	}
}
