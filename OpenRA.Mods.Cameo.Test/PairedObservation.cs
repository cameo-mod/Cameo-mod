#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// T24 H1: a paired-world observation harness. A decision core must give the same output for two truths that differ
	/// only in what the bot cannot see. The harness holds a TRUTH, runs the production observe step (the fog provider the
	/// module really uses), and then the decision on the observation only (F1). Outputs are compared structurally, so
	/// lists inside records compare by content, never by reference (F2).
	/// </summary>
	public static class PairedObservation
	{
		/// <summary>Asserts that a hidden change to the truth does not move the decision, for every seed.
		/// Guard: the mutation must really change the truth, or the pair proves nothing (vacuity).</summary>
		public static void AssertHiddenInvariant<TTruth, TObs, TOut>(
			IEnumerable<int> seeds,
			Func<int, TTruth> build,
			Func<TTruth, TTruth> mutateHidden,
			Func<TTruth, TObs> observe,
			Func<TObs, TOut> decide)
		{
			foreach (var seed in seeds)
			{
				var truthA = build(seed);
				var truthB = mutateHidden(truthA);
				Assert.That(StructurallyEqual(truthA, truthB), Is.False,
					$"seed {seed}: mutateHidden did not change the truth, so the pair proves nothing");

				var outA = decide(observe(truthA));
				var outB = decide(observe(truthB));
				Assert.That(StructurallyEqual(outA, outB), Is.True,
					$"seed {seed}: a change the bot cannot see moved the decision");
			}
		}

		/// <summary>Negative control: a change to a visible fact must move the decision, for every seed. Without it the
		/// hidden invariant could pass on a core that ignores its observation altogether.</summary>
		public static void AssertVisibleChangeIsSeen<TTruth, TObs, TOut>(
			IEnumerable<int> seeds,
			Func<int, TTruth> build,
			Func<TTruth, TTruth> mutateVisible,
			Func<TTruth, TObs> observe,
			Func<TObs, TOut> decide)
		{
			foreach (var seed in seeds)
			{
				var truth = build(seed);
				var changed = mutateVisible(truth);
				var outA = decide(observe(truth));
				var outB = decide(observe(changed));
				Assert.That(StructurallyEqual(outA, outB), Is.False,
					$"seed {seed}: a visible change did not move the decision; the hidden check proves nothing");
			}
		}

		/// <summary>Structural equality: sequences by content, classes and records by their public readable properties, and
		/// everything else by Equals. Two equal-by-value records holding separate lists are equal.</summary>
		public static bool StructurallyEqual(object a, object b)
		{
			if (ReferenceEquals(a, b))
				return true;

			if (a == null || b == null)
				return false;

			if (a is string sa)
				return b is string sb && sa == sb;

			if (a is IEnumerable ea)
			{
				if (b is not IEnumerable eb)
					return false;

				var la = ea.Cast<object>().ToList();
				var lb = eb.Cast<object>().ToList();
				return la.Count == lb.Count && la.Zip(lb).All(pair => StructurallyEqual(pair.First, pair.Second));
			}

			var type = a.GetType();
			if (type.IsPrimitive || type.IsEnum || a is decimal)
				return a.Equals(b);

			if (type != b.GetType())
				return false;

			var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
				.Where(p => p.GetIndexParameters().Length == 0 && p.CanRead)
				.ToList();

			if (properties.Count == 0)
				return a.Equals(b);

			return properties.All(p => StructurallyEqual(p.GetValue(a), p.GetValue(b)));
		}
	}
}
