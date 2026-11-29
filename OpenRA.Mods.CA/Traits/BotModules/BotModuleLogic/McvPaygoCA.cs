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
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	// NW-REGRESS-01 fix 1 (rows unit_afford_weight, harv_paygo, mcv_paygo). Pure decisions, no state, nothing read from the game.
	public static class McvPaygoCA
	{
		/// <summary>The prior of the learned expansion-MCV cash (knob ub.mcv_expand_cash): an expansion MCV counts as this many credits (USER 11-28).</summary>
		public const int ExpansionCashPrior = 1000;

		/// <summary>The prior of the learned affordable multiplier in percent (knob ub.afford_mult): 200 = x2 (USER 11-28).</summary>
		public const int AffordPercentPrior = 200;

		/// <summary>The clamp of the learned affordable multiplier in percent: never below neutral, never above x5.</summary>
		public const int AffordPercentMin = 100, AffordPercentMax = 500;

		/// <summary>
		/// A construction-MCV request may start now. Only when this bot has no MCV in any of its queues (at most one in production), and either it has no construction yard (a REBUILD: always, any cash,
		/// as MCV-REBUILD-01) or the cash covers the expansion MCV's counted price (an EXPANSION: ordered only at that moment's cash; afterwards it builds pay-as-you-go).
		/// </summary>
		public static bool McvAdmits(bool mcvType, bool hasYard, int mcvInQueues, int cash, int expansionCash) =>
			mcvType && mcvInQueues <= 0 && (!hasYard || cash >= Math.Max(0, expansionCash));

		/// <summary>The learned multiplier clamped to its range (a seed outside it is pulled in).</summary>
		public static int ClampAffordPercent(int percent) => Math.Min(AffordPercentMax, Math.Max(AffordPercentMin, percent));

		/// <summary>A unit counts as affordable when its price is at most the cash left (a free unit always is).</summary>
		public static bool Affordable(int price, int cash) => Math.Max(0, price) <= Math.Max(0, cash);

		/// <summary>The roll weight of one candidate after the affordable multiplier (the LAST step on the weights): affordable x percent/100, otherwise unchanged. The multiplier is never excluding: weight x1 stays a legal draw.</summary>
		public static double AffordWeight(double weight, bool affordable, int percent) =>
			affordable ? weight * ClampAffordPercent(percent) / 100.0 : weight;

		/// <summary>
		/// The queue a paygo request starts in: the cheapest of the queues that can build it and still have a free slot (ties keep the earlier one), or -1 when none is free.
		/// A harvester served first uses up its slot (the caller lowers <paramref name="freeSlots"/>), so an MCV that wants the same single-slot queue gets none (-1) and waits for the next visit,
		/// or takes another queue that can build it: the harvester goes first (economy first, USER 11-28), neither is blocked.
		/// </summary>
		public static int CheapestFree(IReadOnlyList<int> freeSlots, IReadOnlyList<int> costs)
		{
			var best = -1;
			for (var i = 0; i < freeSlots.Count; i++)
				if (freeSlots[i] > 0 && (best < 0 || costs[i] < costs[best]))
					best = i;

			return best;
		}
	}
}
