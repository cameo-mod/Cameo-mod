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

using System;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PROD-CAP-01 (FIX_PLAN_20261209B F2). USER playtest 12-09: the bank grew to 14.7-20.4k while the bot kept 3 production buildings; the one Building queue was
	/// always busy with one-off buildings, power and refineries, so the production cycle (S8, behind them) never got a turn. Rule: production capacity is SHORT
	/// while the bank above the reserve is more than the unit queues can spend in a learned horizon. While it is short the cycle is walked right after the
	/// opening (BaseBuildTiersCA.ProdCapOrder) and is open without the tier line. Pure: own cash and own queues only, no enemy input, no map input.
	/// Both values are learned priors (4-value rule through IBotLearnedKnobs); nothing here is a fixed hold: the stage only moves forward in the walk.
	/// </summary>
	public static class ProdCapCA
	{
		public const string HorizonKnob = "prod_cap.horizon_ticks";
		public const int MinHorizon = 250;
		public const int MaxHorizon = 1500;

		public const string SurplusKnob = "prod_cap.surplus_permille";
		public const int MinSurplus = 500;
		public const int MaxSurplus = 3000;

		/// <summary>The cash one busy queue spends per 1000 ticks on its current item (pay-as-you-go: cost over build time). 0 for a free or instant item.</summary>
		public static long RateMilli(int totalCost, int totalTime) => totalCost <= 0 || totalTime <= 0 ? 0 : totalCost * 1000L / totalTime;

		/// <summary>The cash the busy unit queues spend in <paramref name="horizonTicks"/> at their current rate.</summary>
		public static long Spendable(long rateMilliSum, int horizonTicks) => Math.Max(0, rateMilliSum) * Math.Max(0, horizonTicks) / 1000;

		/// <summary>
		/// Capacity is short when at least one unit queue is busy (an idle unit builder is not a capacity problem) and the bank above the reserve exceeds
		/// what the busy queues spend in the horizon, scaled by <paramref name="surplusPermille"/> (1000 = exactly one horizon of spending).
		/// C2 (DESIGN_05 section 1): a feasible idle unit queue that is not vetoed (<paramref name="feasibleIdle"/> &gt; 0) means capacity is NOT short:
		/// UnitBuilder is left to fill it, and a factory is not added while it can still be filled. With no busy and no feasible idle queue, false.
		/// </summary>
		public static bool Short(bool rowOn, long bank, long reserve, int busyQueues, int feasibleIdle, long spendable, int surplusPermille)
		{
			if (!rowOn || (busyQueues <= 0 && feasibleIdle <= 0))
				return false;

			if (feasibleIdle > 0)
				return false;

			var free = bank - Math.Max(0, reserve);
			return free > 0 && free > spendable * Math.Max(1, surplusPermille) / 1000;
		}

		/// <summary>C2 (DESIGN_05 section 2.2): a feasible idle unit queue unfilled for this many ticks is vetoed (not counted), so a factory may be added.</summary>
		public const int IdleVetoTicks = 1200;

		/// <summary>True once a feasible idle queue, first seen at <paramref name="idleSince"/>, has stayed unfilled for <paramref name="vetoTicks"/>.</summary>
		public static bool Vetoed(int idleSince, int now, int vetoTicks) => now - idleSince >= vetoTicks;

		/// <summary>C2 unit-cap guard (DESIGN_05 section 2.4): with the UnitBuilder unit cap reached a factory is useless, so no idle queue is counted.</summary>
		public static int CountedFeasibleIdle(bool capReached, int feasibleNotVetoed) => capReached ? 0 : feasibleNotVetoed;
	}
}
