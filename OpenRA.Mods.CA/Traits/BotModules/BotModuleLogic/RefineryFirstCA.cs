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
	/// <summary>
	/// REFINERY-FIRST-01 (USER 12-22: once a refinery can be placed next to resources it is built and placed, no other building starts first). Pure rules; the modules do the reading.
	/// The numbers are fixed safety limits, not behaviour numbers: every hold here ends by itself.
	/// </summary>
	public static class RefineryFirstCA
	{
		/// <summary>The reached, unserved fields one replan keeps, and the claim entries it tests for them.</summary>
		public const int MaxFields = 4;
		public const int MaxTested = 8;

		/// <summary>The longest time a started, unpaid refinery holds new spending.</summary>
		public const int CashHoldMaxTicks = 1000;

		/// <summary>The longest time a refused refinery keeps the big items off the building lane.</summary>
		public const int LaneGuardMaxTicks = 3000;

		/// <summary>How long a start may take to show in its queue.</summary>
		public const int OrderShowTicks = 25;

		/// <summary>
		/// A refinery is due: more reached, unserved, safe fields than refineries on the way. The first refinery is never due here, so the opening order
		/// (barracks before the first refinery) stays as it is.
		/// </summary>
		public static bool Due(int openFields, int standing, int inFlight) => standing + inFlight > 0 && openFields > inFlight;

		/// <summary>A due refinery outranks the interval between refineries and the first copies. The first vehicle factory still comes before the second refinery.</summary>
		public static bool OutranksEconomy(bool due, RefineryFieldGateCA.EconomyVerdict verdict) =>
			due && (verdict == RefineryFieldGateCA.EconomyVerdict.WaitInterval || verdict == RefineryFieldGateCA.EconomyVerdict.YieldEssential);

		/// <summary>
		/// A due refinery was refused at this visit: an item that costs more than the refinery and more than the bank does not get the lane it waits for
		/// (USER game g2: a 15,000 gold mine took it with bank 2 for 4,068 ticks). A smaller item may still go.
		/// </summary>
		public static bool LaneGuard(bool refused, int waitedTicks, int itemCost, int bank, int refineryCost) =>
			refused && waitedTicks <= LaneGuardMaxTicks && itemCost > Math.Max(bank, refineryCost);

		/// <summary><paramref name="remainingCost"/>: what the started refinery still has to pay; 0 = paid, below 0 = it is not in its queue.</summary>
		public static bool CashHoldEnds(int ageTicks, int remainingCost) =>
			ageTicks > CashHoldMaxTicks || remainingCost == 0 || (remainingCost < 0 && ageTicks > OrderShowTicks);

		/// <summary>The refinery gets the first call on cash while the bank does not cover the rest of its price. Never under attack.</summary>
		public static bool CashHolds(int bank, int remainingCost, bool underAttack) => !underAttack && remainingCost > 0 && bank < remainingCost;

		/// <summary>A wanted MCV prerequisite that stands by now is not bought again. A type the planner also wants as a link or as front defence is not judged here.</summary>
		public static bool StalePrerequisite(string want, string mcvPrerequisite, string link, string frontDefence, bool standing) =>
			standing && want != null && want == mcvPrerequisite && want != link && want != frontDefence;

		/// <summary>The cause of a dropped refinery pick, in three parts (it was one: space_delay_or_power).</summary>
		public static string DropCause(string failedTest) =>
			failedTest is "a5_relief_basic" or "a5_power" ? "power" : failedTest ?? "unknown";
	}

	// Row off = a due refinery competes with every other building start, as in build 2.
	public static partial class AblationIds
	{
		public const string RefineryFirst01 = "refinery_first_01";
	}
}
