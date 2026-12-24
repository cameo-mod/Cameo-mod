// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using static OpenRA.Mods.Cameo.Traits.BotModules.LearnCouncilKit;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// A missing enemy name still consumes a seat in Total. C uses exact fractions,
	// whereas B rounds each enemy column independently (learn_council_bc.py).
	internal sealed class CouncilQuery
	{
		public readonly string Own, Style;
		public readonly int[] Phi;
		public readonly int Den;
		readonly Dictionary<string, int> shares = new(StringComparer.Ordinal);

		public CouncilQuery(string own, string style, int[] phi, Dictionary<string, int> weights, int total, string main)
		{
			Own = own;
			Style = style;
			Phi = phi;
			Den = total == 0 ? (main == null ? 0 : 1) : total * (main == null ? 1 : 2);
			foreach (var pair in weights)
				shares.Add(pair.Key, pair.Value);
			if (main != null)
				shares[main] = shares.GetValueOrDefault(main) + Math.Max(1, total);
		}

		public bool Known => Own != null && Den > 0 && Phi != null;

		public int Enemy(string name) =>
			Den == 0 ? 0 : (int)RoundHalfAway(1000L * shares.GetValueOrDefault(name), Den);

		public long Overlap(CouncilQuery other)
		{
			long sum = 0;
			foreach (var pair in shares)
				if (other.shares.TryGetValue(pair.Key, out var n))
					sum += Math.Min((long)pair.Value * other.Den, (long)n * Den);
			return sum;
		}
	}

	internal static class LearnCouncilB
	{
		internal readonly record struct Term(string Kind, string Name, string Second, int Index, long Beta);

		public static int Value(Term[] terms, CouncilQuery q)
		{
			long dot = 0;
			foreach (var t in terms)
			{
				var x = t.Kind switch
				{
					"1" => 1000,
					"own" => q.Own == t.Name ? 1000 : 0,
					"style" => q.Style == t.Name ? 1000 : 0,
					"enemy" => q.Enemy(t.Name),
					"pair" => q.Own == t.Name ? q.Enemy(t.Second) : 0,
					"phi" => q.Phi[t.Index],
					_ => throw new InvalidOperationException()
				};
				dot += t.Beta * x;
			}

			return Math.Clamp(ExpPermille(RoundHalfAway(dot, 1000)), 50, 20000);
		}
	}

	internal static class CouncilKernel
	{
		const long Omega = 720720;
		internal readonly record struct Sample(CouncilQuery Context, int Label, int Distance);

		public static int Kernel(CouncilQuery q, Sample r)
		{
			var h = r.Context;
			if (!q.Known || !h.Known)
				return 0;

			var d = r.Distance + (q.Own == h.Own ? 0 : LearnCouncilC.DeltaFPrior) + (q.Style == h.Style ? 0 : LearnCouncilC.DeltaSPrior);
			if (d >= LearnCouncilC.HPrior)
				return 0;

			var den = (long)q.Den * h.Den;
			var distance = d * den + LearnCouncilC.DeltaEPrior * (den - q.Overlap(h));
			return Math.Max(0, 1000 - (int)RoundHalfAway(1000 * distance, LearnCouncilC.HPrior * den));
		}

		public static int? Value(Sample[][] slots, CouncilQuery q, out string reason)
		{
			reason = "unknown_context";
			if (!q.Known)
				return null;

			long mass = 0, weighted = 0;
			var support = 0;
			foreach (var slot in slots)
			{
				long k = 0, ky = 0;
				foreach (var row in slot)
				{
					var weight = Kernel(q, row);
					k += weight;
					ky += weight * row.Label;
				}

				if (k > 0)
					support++;
				var scale = FloorDiv(Omega, slot.Length);
				mass += scale * k;
				weighted += scale * ky;
			}

			reason = support < 3 ? "support" : mass < 2000 * Omega ? "mass" : null;
			if (reason != null)
				return null;

			const long PriorMass = 2000 * Omega;
			return (int)Math.Clamp(RoundHalfAway(1000 * PriorMass + weighted, PriorMass + mass), 50, 20000);
		}

		public static int Blend(int a, int? b, int? c) =>
			(int)Math.Clamp(RoundHalfAway(334L * a + 333L * (b ?? a) + 333L * (c ?? a), 1000), 50, 20000);
	}
}
#endif
