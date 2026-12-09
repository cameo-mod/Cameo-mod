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

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// PRESSURE-01 (USER playtest 12-07, 1v1 Nuclear Winter: no early raid): the raid admission measured on the REAL package, not on candidate x minRaid.
	/// HarassAllowsByValue asks for minRaid copies of the candidate to fit the cap (25 percent of the army), so equal-value raiders block each other and
	/// an army of 12 raiders' worth is needed before the first raid. Here a raid that is still forming is valued as what it will really be: the units it has,
	/// the candidate, and the missing units at the price of the cheapest raider the seat can build; the army grows by those units too. The existing cap
	/// (percent of the army) is unchanged. Pure rules for the tests.
	/// </summary>
	public static class RaidPackage
	{
		/// <summary>The missing raiders of a forming raid after the candidate joins it (0 once the raid has its minimum).</summary>
		public static int Missing(int raiders, int minRaid) => Math.Max(0, Math.Max(0, minRaid) - Math.Max(0, raiders) - 1);

		/// <summary>The value of one missing raider: the cheapest known buildable raider; unknown (0 or less) = the candidate.</summary>
		public static long MissingUnitValue(int candidateValue, int cheapestBuildable)
		{
			var candidate = Math.Max(0, candidateValue);
			return cheapestBuildable > 0 ? cheapestBuildable : candidate;
		}

		/// <summary>
		/// One more raider is allowed. <paramref name="totalValue"/> is the seat's ground combat value including the candidate. The raid (value
		/// <paramref name="raidValue"/>, <paramref name="raiders"/> units, candidate excluded) plus the candidate plus the missing units must stay at or under
		/// <paramref name="capPercent"/> percent of the total plus the missing units. <paramref name="packageValue"/> and <paramref name="cap"/> are the two numbers compared.
		/// </summary>
		public static bool Allows(long raidValue, int raiders, long totalValue, int candidateValue, int capPercent, int minRaid, int cheapestBuildable,
			out long packageValue, out long cap, long capFloor = 0)
		{
			var missing = Missing(raiders, minRaid);
			var unit = MissingUnitValue(candidateValue, cheapestBuildable);
			var future = (long)missing * unit;
			packageValue = Math.Max(0, raidValue) + Math.Max(0, candidateValue) + future;
			cap = Math.Max(ArmyPlanCA.HarassCap(Math.Max(0, totalValue) + future, capPercent), Math.Max(0, capFloor));
			return capPercent >= 100 || packageValue <= cap;
		}

		/// <summary>
		/// PRESSURE-03 (row pressure_03): the value the raid cap may never go below, so the percent share can never refuse the first raid of the cheapest eligible type.
		/// <paramref name="floorUnits"/> raiders of the cheapest buildable raider (0 or less = the minimum raid, at least one raider). 0 when the cheapest raider is unknown.
		/// The percent share itself stays as it is (and learned); only its lower bound is set here.
		/// </summary>
		public static long CapFloor(int minRaid, int cheapestBuildable, int floorUnits)
		{
			if (cheapestBuildable <= 0)
				return 0;

			var units = floorUnits > 0 ? floorUnits : Math.Max(1, minRaid);
			return (long)cheapestBuildable * units;
		}

		/// <summary>PRESSURE-03 (b): a cell at squared distance <paramref name="distSquared"/> (cells) lies inside the base of <paramref name="radiusCells"/> cells. A radius of 0 or less = no base.</summary>
		public static bool InsideBase(long distSquared, int radiusCells) => radiusCells > 0 && distSquared <= (long)radiusCells * radiusCells;

		/// <summary>
		/// How many raiders to ask the unit builder for after an admitted candidate: the missing units of the package, less those already requested.
		/// 0 when the raid already has its minimum.
		/// </summary>
		public static int Demand(int raiders, int minRaid, int alreadyRequested) => Math.Max(0, Missing(raiders, minRaid) - Math.Max(0, alreadyRequested));
	}
}
