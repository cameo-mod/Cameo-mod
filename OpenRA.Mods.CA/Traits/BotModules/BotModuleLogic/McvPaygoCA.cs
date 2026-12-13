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
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Reports whether a construction MCV has a current, observed long-range expansion opportunity.</summary>
	[RequireExplicitImplementation]
	public interface IBotMcvExpansionOpportunityProvider
	{
		bool HasLongMcvOpportunity();
	}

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
		/// Expansion starts require a live long-range opportunity; rebuilds remain unconditional. <paramref name="cashGate"/> = the expansion cash term (McvExpansionCash).
		/// False under mcv_paygo_no_cash (MCV-PAYGO-CASH-01, USER 12-12 pay-as-you-go, PROD-R06-01): an expansion then needs only the opportunity.
		/// The delay, the opportunity and the single-MCV checks always apply.
		/// </summary>
		public static bool McvAdmits(bool mcvType, bool hasYard, int mcvInQueues, int cash, int expansionCash, bool hasLongMcvOpportunity, bool cashGate = true) =>
			mcvType && mcvInQueues <= 0 && (!hasYard || hasLongMcvOpportunity && (!cashGate || cash >= Math.Max(0, expansionCash)));

		/// <summary>
		/// MCVs in production as the admission counts them: the ones in a queue plus one for an MCV order of the last <paramref name="latencyTicks"/> ticks that has not reached the queue scan yet.
		/// Every path that starts an MCV stamps the same tick (rebuild step, paygo request step, BuildUnit), so all of them read this one count.
		/// </summary>
		public static int McvInProduction(int inQueues, int ticksSinceLastStart, int latencyTicks) =>
			Math.Max(0, inQueues) + (ticksSinceLastStart < latencyTicks ? 1 : 0);

		/// <summary>MCV-DELAY-01: a unit delay still runs at this tick (delay x modifier percent against the world tick). The ShouldBuild gate and a paygo MCV's
		/// request read this one test, so a paygo MCV is refused exactly while an ordinary request is.</summary>
		public static bool DelayRunning(int delayTicks, int modifierPercent, int worldTick) =>
			delayTicks * modifierPercent / 100 > worldTick;

		/// <summary>MCV-DELAY-01: a paygo MCV waits for its unit or building delay only while a construction yard exists. With no yard the MCV rebuild starts at once (USER ruling).</summary>
		public static bool PaygoMcvDelayed(bool hasYard, bool unitDelay, bool buildingDelay) => hasYard && (unitDelay || buildingDelay);

		/// <summary>How an external unit request is routed (Sol FIX_STATIC 2c0cd0b4: identity and admission are two questions).</summary>
		public enum RequestRoute
		{
			/// <summary>Any other name, and every name with the rows off: the original ShouldBuild test and the full gate cost.</summary>
			Ordinary,

			/// <summary>A harvester under harv_paygo.</summary>
			PaygoHarvester,

			/// <summary>A construction MCV that mcv_paygo admits: pay-as-you-go.</summary>
			PaygoMcv,

			/// <summary>A construction MCV that mcv_paygo recognises but does NOT admit now (expansion below the cash, or one is already in production): it waits, it never takes the ordinary path.</summary>
			DeferMcv,
		}

		/// <summary>
		/// The route of one external request. <paramref name="mcvIdentity"/> = the name is a construction MCV and mcv_paygo is on; <paramref name="mcvAdmitted"/> = McvAdmits said yes now.
		/// A recognised MCV is never Ordinary: with unit_afford_weight the ordinary gate cost is 0, so the ordinary path would start it below the expansion cash or beside another MCV.
		/// </summary>
		public static RequestRoute Route(bool paygoHarvester, bool mcvIdentity, bool mcvAdmitted)
		{
			if (paygoHarvester)
				return RequestRoute.PaygoHarvester;

			if (mcvIdentity)
				return mcvAdmitted ? RequestRoute.PaygoMcv : RequestRoute.DeferMcv;

			return RequestRoute.Ordinary;
		}

		/// <summary>
		/// The fair-service queue pick of BuildUnit: the first candidate with a free slot after the batch's reservations and, unless the request is pay-as-you-go, whose gate cost the bank and the reserve admit.
		/// BuildUnit calls this exact function (and nothing else picks the queue of an external request), so the tests drive the real pick with a real batch.
		/// </summary>
		public static T PickRequestQueue<T>(IEnumerable<T> candidates, Func<T, int> liveFreeSlots, Func<T, int> gateCost, bool paygo, ProducerServiceBatch batch, Func<ProducerServiceBatch, int, bool> reserveAdmits)
			where T : class
		{
			foreach (var queue in candidates)
			{
				if (batch.SlotsFree(queue, liveFreeSlots(queue)) <= 0)
					continue;

				if (paygo)
					return queue;

				var cost = gateCost(queue);
				if (batch.Affords(cost) && reserveAdmits(batch, cost))
					return queue;
			}

			return null;
		}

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
