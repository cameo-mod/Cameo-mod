#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>The thresholds of the starvation clock. All values are learned (4-value rule, DEV training only); the priors are the doc's proposals (HARV_VALUE_02 section 3).</summary>
	public readonly record struct StarvationPolicy(
		long LowCash,
		long LowIncomePerWindow,
		int WindowTicks,
		int ReleaseTicks,
		int RampPer1000,
		int MaximumMilli,
		int GraceTicks)
	{
		/// <summary>The policy of HARV_VALUE_02: cash and income thresholds are multiples of the cheapest harvester cost.</summary>
		public static StarvationPolicy FromCheapestHarvester(long cheapestCost, long cashMult1000 = 1000, long incomeMult1000 = 1000,
			int windowTicks = 500, int releaseTicks = 300, int rampPer1000 = 500, int maximumMilli = 4000, int graceTicks = 3000) =>
			new(Math.Max(0, cheapestCost) * cashMult1000 / 1000, Math.Max(0, cheapestCost) * incomeMult1000 / 1000, windowTicks, releaseTicks, rampPer1000, maximumMilli, graceTicks);

		/// <summary>True when the policy can be evaluated (no zero or negative clock constant, maximum at least 1000).</summary>
		public bool IsValid => WindowTicks > 0 && ReleaseTicks > 0 && RampPer1000 > 0 && MaximumMilli >= 1000 && GraceTicks >= 0 && LowCash >= 0 && LowIncomePerWindow >= 0;
	}

	/// <summary>The clock state: world ticks counted low, and world ticks counted clear since the last low window.</summary>
	public readonly record struct StarvationState(long LowTicks, long ClearTicks);

	/// <summary>What the ring says about income (HARV_VALUE_02 addendum 04 B4).</summary>
	public enum IncomeReading
	{
		/// <summary>The clock is paused: the input is not a measurement.</summary>
		Unknown,

		/// <summary>Zero income that is real (no harvester alive, or the ring is full and still empty).</summary>
		Low,

		/// <summary>At least one weighted delivery in the horizon: test the rate.</summary>
		Rate
	}

	/// <summary>
	/// HARV-VALUE-02 H1: the starvation clock. Pure integers and longs, no world, no actor, no division inside a decision (rates are compared by
	/// cross-multiplication). Counts qualified world ticks, never module visits; unknown input pauses it; one delivery does not reset it (hysteresis);
	/// the accumulator saturates at the maximum level, so it cannot wind up. Pressure creates no order: it only raises demand signals.
	/// </summary>
	public static class EconStarvation
	{
		/// <summary>The ring state to a reading (addendum 04 B4 table).</summary>
		public static IncomeReading Classify(bool sourceKnown, long gapTicks, int windowTicks, bool anyWeightedDelivery, bool ringFull, bool harvesterAlive)
		{
			if (!sourceKnown || windowTicks <= 0 || gapTicks > 4L * windowTicks)
				return IncomeReading.Unknown;

			if (anyWeightedDelivery)
				return IncomeReading.Rate;

			if (!harvesterAlive)
				return IncomeReading.Low;

			return ringFull ? IncomeReading.Low : IncomeReading.Unknown;
		}

		/// <summary>The accumulator bound derived from the maximum level, so a saturated state never exceeds it.</summary>
		public static long MaxLowTicks(StarvationPolicy policy) =>
			((long)(policy.MaximumMilli - 1000) * 1000 + policy.RampPer1000 - 1) / policy.RampPer1000;

		/// <summary>The low test on a horizon: cash below the threshold and the delivered credits per window below the threshold, compared as longs.</summary>
		public static bool IsLow(StarvationPolicy policy, long cash, long deliveredInHorizon, long horizonTicks) =>
			cash < policy.LowCash && deliveredInHorizon * policy.WindowTicks < policy.LowIncomePerWindow * horizonTicks;

		/// <summary>
		/// One step per closed window. <paramref name="elapsed"/> is the world ticks since the previous stamp. <paramref name="tick"/> is the world tick of the stamp.
		/// <paramref name="noYardOrRefinery"/>: the opening grace does not apply (zero income is real, no fake income).
		/// </summary>
		public static StarvationState Step(StarvationState state, StarvationPolicy policy, IncomeReading reading, long elapsed, long tick,
			long cash, long deliveredInHorizon, long horizonTicks, bool noYardOrRefinery)
		{
			if (elapsed < 0)
				throw new ArgumentOutOfRangeException(nameof(elapsed));

			if (!policy.IsValid)
				throw new ArgumentException("invalid policy", nameof(policy));

			if (reading == IncomeReading.Unknown)
				return state;

			if (tick < policy.GraceTicks && !noYardOrRefinery)
				return state;

			bool low;
			if (reading == IncomeReading.Low)
				low = cash < policy.LowCash;
			else
			{
				if (horizonTicks <= 0)
					return state;

				low = IsLow(policy, cash, deliveredInHorizon, horizonTicks);
			}

			if (low)
				return new StarvationState(Math.Min(MaxLowTicks(policy), state.LowTicks + elapsed), 0);

			var clear = state.ClearTicks + elapsed;
			return clear >= policy.ReleaseTicks ? default : new StarvationState(state.LowTicks, clear);
		}

		/// <summary>The pressure in per mille: 1000 = none. Saturates at the policy maximum.</summary>
		public static int Pressure(StarvationState state, StarvationPolicy policy) =>
			(int)Math.Min(policy.MaximumMilli, 1000 + state.LowTicks * policy.RampPer1000 / 1000);
	}
}
