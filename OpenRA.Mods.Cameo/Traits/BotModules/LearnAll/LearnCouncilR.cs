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
using System.Numerics;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// LEARN_COUNCIL step 5b (design 02 sections 4.2, 4.3, 5 and 10): the reader half of R, the fifth (map) scope. SHADOW ONLY: nothing in the game calls
	/// this yet; A4 stays the live value until A5 is promoted (design 02 section 8, step 9). tools/ai/learn_council_r.py (u_at, r_permille, a5_value) is the
	/// python mirror; both replay tools/tests/learn_council_r_golden_01.json.
	///  - u = clamp( RoundHalfAway(sum_j w_j x phi_j, 1000), -UMax, +UMax ) in micro-log; a feature with phi_j = 0 is not read.
	///  - R = clamp( ExpPermille(u), 250, 4000 ) in permille. The map is static, so a reader evaluates R once at load (design 02 section 10, Perf).
	///  - A5 on the R1 reader (C2): clamp( RootRounded( FloorDiv(A4^(n+1) x R, 1000), n+1 ), 50, 20000 ), with R == 1000 short-circuited to A4.
	///    n = the present terms among G, F, E, S (3, plus 1 when the observed style is held).
	///  - A5 on the R2 reader (C1) lives next to Matchup: WaveMixCA.MatchupA5 / MatchupTerms (real-valued, as Matchup is; Matchup is not edited).
	/// This file is integers only (every peer, replay and loaded save agree; det-lint DL4 clean). No allocation per call.
	/// The learnables learn.map.rate (rank 411) and learn.map.eps (rank 412) are read by the offline fitter only; their priors are mirrored here so the
	/// registry owner names the C# side of R (design 02 C9).
	/// </summary>
	public static class LearnCouncilR
	{
		/// <summary>round(10^6 x ln 4): the R clamp [250, 4000] in micro-log.</summary>
		public const long UMax = 1386294L;

		public const int RMin = 250;
		public const int RMax = 4000;
		public const int One = 1000;

		/// <summary>|w_j| &lt;= 10^9: the safety clamp of one stored weight (fitter side; a reader never clamps w, it clamps u).</summary>
		public const long WMax = 1000000000L;

		/// <summary>learn.map.rate (rank 411): the fitter's gain in permille, prior 40, safety bound 0..50 (never learned above 50).</summary>
		public const int RatePrior = 40;
		public const int RateMax = 50;

		/// <summary>learn.map.eps (rank 412): the fitter's normaliser in permille^2, prior 10^6 (one normalised unit squared).</summary>
		public const long EpsPrior = 1000000L;

		/// <summary>u in micro-log at a map: weights and phi in contract order, equal length. A feature with phi_j = 0 is neither read nor counted.</summary>
		public static long UMicro(ReadOnlySpan<long> weights, ReadOnlySpan<long> phi)
		{
			if (weights.Length != phi.Length)
				throw new ArgumentException("weights and phi must have the contract length");

			var sum = BigInteger.Zero;
			for (var j = 0; j < phi.Length; j++)
				if (phi[j] != 0)
					sum += (BigInteger)weights[j] * phi[j];

			var u = LearnCouncilKit.RoundHalfAway(sum, 1000);
			if (u > UMax)
				return UMax;

			if (u < -UMax)
				return -UMax;

			return (long)u;
		}

		/// <summary>R in permille from u: clamp(ExpPermille(u), 250, 4000). R(0) == 1000 exactly.</summary>
		public static int RPermille(long u) => Math.Clamp(LearnCouncilKit.ExpPermille(u), RMin, RMax);

		/// <summary>R in permille at a map: <see cref="RPermille"/> of <see cref="UMicro"/>.</summary>
		public static int RAt(ReadOnlySpan<long> weights, ReadOnlySpan<long> phi) => RPermille(UMicro(weights, phi));

		/// <summary>The R1 term count n: G, F and E are always present on the R1 resolve; the observed style adds one when it is held (&gt; 0).</summary>
		public static int R1Terms(int observedStyle) => observedStyle > 0 ? 4 : 3;

		/// <summary>
		/// A5 on the R1 reader (design 02 section 4.2, C2), n in 1..4. R comes from <see cref="RPermille"/> (250..4000; not clamped again, as in the
		/// python mirror). A4 is store-clamped first. R == 1000 returns A4 exactly; otherwise the radicand A4^(n+1) x R is formed in BigInteger and
		/// floor-divided by 1000 (both non-negative), and its rounded (n+1)-th root is store-clamped again.
		/// </summary>
		public static int A5R1(int a4, int r, int n)
		{
			if (n < 1 || n > 4)
				throw new ArgumentOutOfRangeException(nameof(n), "n is the present-term count, 1..4");

			a4 = LearnAllMath.ClampStore(a4);
			if (r == One)
				return a4;

			var radicand = LearnCouncilKit.FloorDiv(BigInteger.Pow(a4, n + 1) * r, One);
			return LearnAllMath.ClampStore(LearnAllMath.RootRounded(radicand, n + 1));
		}
	}
}
