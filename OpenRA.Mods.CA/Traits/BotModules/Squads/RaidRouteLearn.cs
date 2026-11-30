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
using System.Numerics;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// The learning arithmetic of the raid_route keys (RAID-ROUTE-01 design note, section 2.6; DESIGNER RULE 4-value aggregation): integer only, so that two machines read the same number from the same
	/// snapshot. The aggregate is read in normal play; the step, the exploration and the outcome are used by the DEV-only writer (S4). Nothing here reads the game or the clock.
	/// <para>Aggregate: matchup value = clamp((G x F_own x E_eff x S_obs)^(1/4)). A stored value is floored at 0.05 before the mean. S_obs is NOT stepped before the style classifier exists: it is recomputed
	/// as the 3-value result of the stepped and clamped G, F and E, which makes the 4-value mean equal the 3-value mean (within the integer rounding of one milli-unit).</para>
	/// </summary>
	public static class RaidRouteLearn
	{
		/// <summary>The relative step gain, permille (eta = 0.03).</summary>
		public const int EtaPermille = 30;

		/// <summary>The cap of one game's step, permille of the stored value (+-10 percent).</summary>
		public const int StepLimitPermille = 100;

		/// <summary>The relative exploration size, permille (eps = 0.10).</summary>
		public const int ExplorePermille = 100;

		/// <summary>The rate of the outcome baseline (EMA), permille.</summary>
		public const int BaselineRatePermille = 100;

		/// <summary>The step gain of an integer key, in milli-units per unit of (f - b) (eta_int = 0.3).</summary>
		public const int EtaIntMilli = 300;

		/// <summary>The cap of one game's step of an integer key, milli-units (+-0.5).</summary>
		public const int IntStepLimitMilli = 500;

		public const int FitnessMinMilli = -1000;
		public const int FitnessMaxMilli = 2000;

		static long Floored(long milli) => Math.Max(milli, RaidRouteKeys.StoredFloorMilli);

		/// <summary>The floor of the integer k-th root of n (n &gt;= 0), exact.</summary>
		static long IntegerRoot(BigInteger n, int k)
		{
			if (n <= 0)
				return 0;

			long lo = 0, hi = 1L << 40;
			while (lo < hi)
			{
				var mid = lo + ((hi - lo + 1) / 2);
				if (BigInteger.Pow(mid, k) <= n)
					lo = mid;
				else
					hi = mid - 1;
			}

			return lo;
		}

		/// <summary>The 3-value result (G x F x E)^(1/3), milli (exact floor), inputs floored at 0.05.</summary>
		public static long Aggregate3(long g, long f, long e) => IntegerRoot(new BigInteger(Floored(g)) * Floored(f) * Floored(e), 3);

		/// <summary>The 4-value result (G x F x E x S)^(1/4), milli (exact floor), inputs floored at 0.05.</summary>
		public static long Aggregate4(long g, long f, long e, long s) => IntegerRoot(new BigInteger(Floored(g)) * Floored(f) * Floored(e) * Floored(s), 4);

		/// <summary>The enemy value of a TEAM game: the geometric mean of the all-enemy-factions aggregate and the current main-target enemy faction's value.</summary>
		public static long TeamEnemy(long allEnemyAggregate, long mainTargetValue) => IntegerRoot(new BigInteger(Floored(allEnemyAggregate)) * Floored(mainTargetValue), 2);

		/// <summary>The value a bot plays for <paramref name="key"/>: the 4-value aggregate, clamped to the key's range (the safety clamp applies after the aggregate).</summary>
		public static int Matchup(RaidRouteKey key, long g, long f, long e, long s) => RaidRouteKeys.ClampMilli(key, Aggregate4(g, f, e, s));

		/// <summary>The value S_obs takes while no classifier exists, and as a new S starts: the 3-value result of the (stepped, clamped) G, F and E.</summary>
		public static long ObservedStyleStart(long g, long f, long e) => Aggregate3(g, f, e);

		/// <summary>
		/// The outcome of one raid squad, milli: (enemy value killed - own value lost) / the raid cost, clamped to [-1, +2]. Null when the raid cost is not positive (a squad that never launched has no outcome).
		/// </summary>
		public static int? Fitness(long killed, long lost, long raidCost)
		{
			if (raidCost <= 0)
				return null;

			return (int)Math.Clamp((killed - lost) * 1000 / raidCost, FitnessMinMilli, FitnessMaxMilli);
		}

		/// <summary>The outcome of a game with several squads: the launch-value-weighted mean of their outcomes. Null when no squad has an outcome (no update).</summary>
		public static int? GameFitness(IReadOnlyList<(int FitnessMilli, long RaidCost)> squads)
		{
			if (squads == null)
				return null;

			long sum = 0, weight = 0;
			foreach (var (fitness, cost) in squads)
			{
				if (cost <= 0)
					continue;

				sum += fitness * cost;
				weight += cost;
			}

			return weight <= 0 ? null : (int)(sum / weight);
		}

		/// <summary>The outcome baseline after one more game: an exponential moving average, b + rate x (f - b).</summary>
		public static int Baseline(int baselineMilli, int fitnessMilli) => baselineMilli + ((fitnessMilli - baselineMilli) * BaselineRatePermille / 1000);

		/// <summary>The value played WITHOUT a perturbation: the stored value rounded to the key's resolution (an integer key plays a whole number).</summary>
		public static int PlayedBase(RaidRouteKey key, long storedMilli)
		{
			var spec = RaidRouteKeys.Spec(key);
			return spec.Integer ? RaidRouteKeys.PlayedMilli(key, WholeMilli(storedMilli)) : RaidRouteKeys.PlayedMilli(key, storedMilli);
		}

		/// <summary>
		/// The value played with the exploration perturbation <paramref name="u"/> (+1 or -1): a real or tick key plays value x (1 + 0.10 u); an integer key plays round(value) + u (so the perturbation is never rounded away),
		/// both clamped and rounded to the key's resolution.
		/// </summary>
		public static int PlayedPerturbed(RaidRouteKey key, long storedMilli, int u)
		{
			var sign = u < 0 ? -1 : u > 0 ? 1 : 0;
			var spec = RaidRouteKeys.Spec(key);
			if (spec.Integer)
				return RaidRouteKeys.PlayedMilli(key, WholeMilli(storedMilli) + (sign * RaidRouteKeys.Milli));

			return RaidRouteKeys.PlayedMilli(key, storedMilli * (1000 + (sign * ExplorePermille)) / 1000);
		}

		static long WholeMilli(long storedMilli) => ((storedMilli + (RaidRouteKeys.Milli / 2)) / RaidRouteKeys.Milli) * RaidRouteKeys.Milli;

		/// <summary>
		/// A key is EXERCISED in a game iff a decision of that game read it AND its played value (after the perturbation, rounding and clamp) differs from the played value without the perturbation. A key at a clamp
		/// bound pushed outwards, or a real key whose perturbed value rounds to the same played value, is not exercised and is not updated.
		/// </summary>
		public static bool Exercised(RaidRouteKey key, long storedMilli, int u, bool readByADecision) => readByADecision && PlayedPerturbed(key, storedMilli, u) != PlayedBase(key, storedMilli);

		/// <summary>
		/// One game's update of a stored value (G, F or E; S follows by recomputation): x x (1 + eta (f - b) u), the step limited to +-10 percent of x, then floored at 0.05 and clamped to the key's range. An integer key
		/// steps in milli-units: eta_int (f - b) u, limited to +-0.5. A key that was not exercised, and a game with no outcome (the caller passes none), change nothing: this returns the stored value.
		/// </summary>
		public static long Step(RaidRouteKey key, long storedMilli, int fitnessMilli, int baselineMilli, int u, bool exercised)
		{
			if (!exercised)
				return storedMilli;

			var sign = u < 0 ? -1 : u > 0 ? 1 : 0;
			var spec = RaidRouteKeys.Spec(key);
			var diff = (long)fitnessMilli - baselineMilli;
			long delta;
			if (spec.Integer)
				delta = Math.Clamp(EtaIntMilli * diff * sign / 1000, -IntStepLimitMilli, IntStepLimitMilli);
			else
			{
				// A negative stored value is not a legal state; it is treated as 0 so Math.Clamp never sees an inverted range (Fable review 3891d101, nit 11).
				storedMilli = Math.Max(0, storedMilli);
				var limit = storedMilli * StepLimitPermille / 1000;
				var numerator = storedMilli * EtaPermille * diff * sign;

				// Rounded half away from zero, not truncated: a truncated step is 0 for a small stored value (150 milli needed |f - b| >= 223), a dead zone where evidence made no step. A game that carries evidence
				// (a non-zero f - b with a non-zero perturbation) always moves a stored value that has room by at least one milli-unit (Fable review 3891d101, finding 2).
				delta = (numerator + (numerator >= 0 ? 500_000 : -500_000)) / 1_000_000;
				if (delta == 0 && numerator != 0)
					delta = numerator > 0 ? 1 : -1;

				delta = Math.Clamp(delta, -Math.Max(1, limit), Math.Max(1, limit));
			}

			return Math.Clamp(storedMilli + delta, RaidRouteKeys.LearnedMinMilli(key), spec.MaxMilli);
		}
	}
}
