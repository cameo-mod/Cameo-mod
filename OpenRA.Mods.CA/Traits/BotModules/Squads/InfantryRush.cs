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
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// INFANTRY-RUSH-01 (USER playtest 12-07: "no infantry rush"): the pure rules of one early infantry raid. The raid is formed from the cheapest buildable armed infantry
	/// (not only guerrilla-tagged ones), asked of the unit builder BEFORE admission, held until the learned onset tick and the learned package value are both met, and sent
	/// at a target that was seen or remembered, or else at a public start position nobody has explored yet. Pure functions for the tests.
	/// </summary>
	public static class InfantryRush
	{
		/// <summary>The squad is forming: from <paramref name="lead"/> ticks before the onset (production time) until the window after the onset closes.</summary>
		public static bool Forming(int now, int onset, int lead, int window) => now >= onset - Math.Max(0, lead) && now < onset + Math.Max(1, window);

		/// <summary>The window after the onset is over: a squad that never reached its package is released to the pool.</summary>
		public static bool Expired(int now, int onset, int window) => now >= onset + Math.Max(1, window);

		/// <summary>The launch condition: the onset tick is reached and the squad holds its package.</summary>
		public static bool Ready(int now, int onset, int present, int package) => now >= onset && present >= Math.Max(1, package);

		/// <summary>
		/// The package in units: the learned package value over the price of the unit the seat can build, within [min, max]. Unknown price (0 or less) = the minimum.
		/// </summary>
		public static int PackageUnits(int packageValue, int unitCost, int min, int max)
		{
			var lo = Math.Max(1, min);
			var hi = Math.Max(lo, max);
			if (unitCost <= 0)
				return lo;

			var units = (int)(((long)Math.Max(0, packageValue) + unitCost - 1) / unitCost);
			return Math.Clamp(units, lo, hi);
		}

		/// <summary>
		/// The units to ask of the unit builder: the package less the units that EXIST in the squad, less those already requested or in production
		/// (those only reduce the ask, they never count as present).
		/// </summary>
		public static int Demand(int present, int package, int alreadyAsked) =>
			Math.Max(0, Math.Max(0, package) - Math.Max(0, present) - Math.Max(0, alreadyAsked));

		/// <summary>A new unit joins the squad while it forms and holds fewer than its package.</summary>
		public static bool Admits(int now, int onset, int lead, int window, int present, int package) =>
			Forming(now, onset, lead, window) && present < Math.Max(1, package);

		/// <summary>
		/// The public start position to send the squad to: the nearest candidate that has not been explored (a seen-empty start is not a target; a seen enemy base is found by
		/// the ordinary pick before this). The candidates are tried nearest first and the first one <paramref name="skip"/> does not reject wins, so a costly skip test (a path check)
		/// runs for as few starts as possible. Null = none left.
		/// </summary>
		public static T? NearestUnexplored<T>(IEnumerable<T> candidates, Func<T, long> distanceSq, Func<T, bool> skip)
			where T : struct
		{
			foreach (var c in candidates.OrderBy(distanceSq))
				if (!skip(c))
					return c;

			return null;
		}
	}
}
