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
	/// LEARN_COUNCIL step 2 (design 02 section 10, Fable C3 and C4): the integer kit of the learning council. <see cref="FloorDiv(long, long)"/> is the
	/// mathematical floor, <see cref="RoundHalfAway(long, long)"/> rounds a signed quotient half away from zero, and <see cref="ExpPermille"/> is
	/// e^(x / 10^6) in permille from a micro-log input. Integers only, so every peer, replay and loaded save gets the same value; no allocation per call.
	/// tools/ai/learn_council_kit.py is the python mirror; both replay tools/tests/learn_council_golden_01.json. The C# side never takes a logarithm
	/// (LnMicro lives in the python fitter only). Rule C4: council code names FloorDiv wherever a floor is meant and never divides a signed value with '/'.
	/// </summary>
	public static class LearnCouncilKit
	{
		/// <summary>ln 2 in Q32, rounded to the nearest integer: round(0.693147180559945... x 2^32).</summary>
		public const long Ln2Q32 = 2977044472L;

		/// <summary>The input range of <see cref="ExpPermille"/> in micro-log: e^-3 .. e^3, a superset of the store domain 50..20000 permille.</summary>
		public const long ExpMinMicro = -3000000L;
		public const long ExpMaxMicro = 3000000L;

		/// <summary>Taylor terms of e^r: term_0 = 2^32 (the 1) through term_12.</summary>
		public const int ExpTerms = 13;

		const int Q = 32;
		const long MicroPerUnit = 1000000L;

		/// <summary>The mathematical floor of num / den for den &gt; 0.</summary>
		public static long FloorDiv(long num, long den)
		{
			if (den <= 0)
				throw new ArgumentOutOfRangeException(nameof(den), "FloorDiv needs a positive divisor.");

			// The one place where the '/' operator is the implementation: it truncates toward zero, so a negative
			// quotient that leaves a remainder steps down by one to reach the floor.
			var q = num / den;
			if (num % den != 0 && num < 0)
				q--;

			return q;
		}

		/// <summary>The mathematical floor of num / den for den &gt; 0.</summary>
		public static BigInteger FloorDiv(BigInteger num, BigInteger den)
		{
			if (den.Sign <= 0)
				throw new ArgumentOutOfRangeException(nameof(den), "FloorDiv needs a positive divisor.");

			// DivRem truncates toward zero; with den > 0 a negative remainder means the floor is one lower.
			var q = BigInteger.DivRem(num, den, out var remainder);
			if (remainder.Sign < 0)
				q -= BigInteger.One;

			return q;
		}

		/// <summary>
		/// num / den rounded to the nearest integer, an exact half away from zero, for den &gt; 0: sign(num) x FloorDiv(2|num| + den, 2 den) (rule C4).
		/// The long overload is checked: an input whose 2|num| + den or 2 den leaves the long range throws instead of wrapping.
		/// </summary>
		public static long RoundHalfAway(long num, long den)
		{
			if (den <= 0)
				throw new ArgumentOutOfRangeException(nameof(den), "RoundHalfAway needs a positive divisor.");

			return Math.Sign(num) * FloorDiv(checked((2 * Math.Abs(num)) + den), checked(2 * den));
		}

		/// <summary>num / den rounded to the nearest integer, an exact half away from zero, for den &gt; 0: sign(num) x FloorDiv(2|num| + den, 2 den) (rule C4).</summary>
		public static BigInteger RoundHalfAway(BigInteger num, BigInteger den)
		{
			if (den.Sign <= 0)
				throw new ArgumentOutOfRangeException(nameof(den), "RoundHalfAway needs a positive divisor.");

			return num.Sign * FloorDiv((2 * BigInteger.Abs(num)) + den, 2 * den);
		}

		/// <summary>
		/// e^(x / 10^6) x 1000, rounded, for a micro-log x clamped to [<see cref="ExpMinMicro"/>, <see cref="ExpMaxMicro"/>] (Fable C3).
		/// ExpPermille(0) == 1000 exactly, and the result is monotone (non-decreasing) in x. The result lies in [50, 20086].
		/// </summary>
		public static int ExpPermille(long x)
		{
			x = Math.Clamp(x, ExpMinMicro, ExpMaxMicro);

			// Range reduction in Q32: y = x / 10^6 in Q32 (|x| x 2^32 < 2^54 fits a long), then y = k ln 2 + r with r in [0, ln 2) and k in [-5, 4].
			var y = FloorDiv(x * (1L << Q), MicroPerUnit);
			var k = FloorDiv(y, Ln2Q32);
			var r = (ulong)(y - (k * Ln2Q32));

			// e^r by the Taylor series in Q32: term_0 = 2^32, term_i = floor(term_(i-1) x r / (i x 2^32)), 13 terms, all non-negative.
			// term x r stays below 2^64 here (the design budgets 2^65); UInt128 holds it with room. Every term and the sum stay below 2^33.
			var term = 1UL << Q;
			var sum = term;
			for (var i = 1; i < ExpTerms; i++)
			{
				term = (ulong)((UInt128)term * r / ((UInt128)(ulong)i << Q));
				sum += term;
			}

			// permille = round(1000 x sum / 2^s) with s = 32 - k in [28, 37]; every value is positive, so the half rounds up.
			var s = Q - (int)k;
			return (int)(((1000UL * sum) + (1UL << (s - 1))) >> s);
		}
	}
}
