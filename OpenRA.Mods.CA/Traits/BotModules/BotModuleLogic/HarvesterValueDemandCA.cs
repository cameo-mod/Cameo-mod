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
	/// HARV-VALUE-TARGET-01 (USER 12-23: harvesters are counted by value, not by number). One more harvester is wanted while the live value plus the queued
	/// value is below the demanded value: 8 harvesters of 500 credits, 4 of 1000 or 3 of 1500 per refinery at the prior of 4000. Pure, no world.
	/// </summary>
	public static class HarvesterValueDemandCA
	{
		/// <summary>Safety bound, not learned: the income edge never asks for more than this many times the norm of the refineries that stand.</summary>
		public const int EdgeMaxNorms = 2;

		/// <summary>The value one harvester without a price counts as, so a price-less type can never be wanted without end.</summary>
		public const int UnpricedValue = 1000;

		/// <summary>The learned norm: the value per refinery times the standing plain refineries. A spawner refinery keeps its own quota and adds nothing.</summary>
		public static long Norm(int valuePerRefinery, int plainRefineries) => (long)Math.Max(0, valuePerRefinery) * Math.Max(0, plainRefineries);

		/// <summary>The norm, or the margin over the observed enemy harvester value when that is more (at most <see cref="EdgeMaxNorms"/> norms).</summary>
		public static long Demand(long norm, long enemyValue, int marginPermille)
		{
			if (norm <= 0)
				return 0;

			var edge = (Math.Max(0, enemyValue) * Math.Clamp(marginPermille, HarvIncomeEdgeCA.MinMargin, HarvIncomeEdgeCA.MaxMargin) + 999) / 1000;
			return Math.Clamp(edge, norm, norm * EdgeMaxNorms);
		}

		/// <summary>While the rebuy hold is on nothing beyond the live value is wanted (HARV-LOSS-01).</summary>
		public static long Held(long wanted, long live, bool hold) => hold ? Math.Min(wanted, Math.Max(0, live)) : wanted;

		/// <summary>One more harvester is wanted. It stays open until the value is met; the last one may pass it by less than its own price.</summary>
		public static bool Due(long live, long queued, long wanted) => Math.Max(0, live) + Math.Max(0, queued) < wanted;

		/// <summary>
		/// A harvester starts first, in a free slot or a top-up slot. By value: while the value is below the norm, whatever the bank holds (the engine pays progressively).
		/// By count (<paramref name="byValue"/> false): <paramref name="countDue"/>, the count rule with its own cash floor. The income edge above the norm is left to the
		/// module's request and the army mix.
		/// </summary>
		public static bool FirstStart(bool byValue, bool countDue, long live, long queued, long norm) => byValue ? Due(live, queued, norm) : countDue;

		public static int ValueOf(int cost) => cost > 0 ? cost : UnpricedValue;
	}
}
