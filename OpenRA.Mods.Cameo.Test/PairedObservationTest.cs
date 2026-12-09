#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// T24 H1: the harness is tested on a toy core. Each real consumer adds its own H1 test in its own slice.
	// The self tests prove the harness fails where it must: a back-door core, a core that ignores its observation,
	// and a hidden change that changes nothing.
	[TestFixture]
	public sealed class PairedObservationTest
	{
		sealed record ToyTruth(int Seen, int Unseen);
		sealed record ToyObservation(int Seen);
		sealed record ToyDecision(int Score, List<int> Notes);

		static readonly int[] Seeds = Enumerable.Range(1, 20).ToArray();

		static ToyTruth Build(int seed) => new(seed % 5, seed * 3);
		static ToyTruth HideChange(ToyTruth truth) => truth with { Unseen = truth.Unseen + 7 };
		static ToyTruth SeeChange(ToyTruth truth) => truth with { Seen = truth.Seen + 1 };
		static ToyObservation Observe(ToyTruth truth) => new(truth.Seen);
		static ToyDecision Decide(ToyObservation observation) => new(observation.Seen * 2, new List<int> { observation.Seen });

		[Test]
		public void HonestCoreIsInvariantToHiddenChanges()
		{
			PairedObservation.AssertHiddenInvariant<ToyTruth, ToyObservation, ToyDecision>(Seeds, Build, HideChange, Observe, Decide);
		}

		[Test]
		public void HonestCoreShowsVisibleChanges()
		{
			PairedObservation.AssertVisibleChangeIsSeen<ToyTruth, ToyObservation, ToyDecision>(Seeds, Build, SeeChange, Observe, Decide);
		}

		[Test]
		public void ImpureCoreThatReadsHiddenTruthThroughABackDoorFails()
		{
			ToyTruth lastTruth = null;
			ToyObservation ObserveAndRemember(ToyTruth truth)
			{
				lastTruth = truth;
				return new ToyObservation(truth.Seen);
			}

			ToyDecision DecideFromBackDoor(ToyObservation observation) =>
				new(observation.Seen * 2 + lastTruth.Unseen % 2, new List<int> { observation.Seen });

			Assert.That(() =>
			{
				PairedObservation.AssertHiddenInvariant<ToyTruth, ToyObservation, ToyDecision>(
					Seeds, Build, HideChange, ObserveAndRemember, DecideFromBackDoor);
			}, Throws.InstanceOf<AssertionException>());
		}

		[Test]
		public void CoreThatIgnoresItsObservationFailsTheVisibleControl()
		{
			static ToyDecision Constant(ToyObservation observation) => new(0, new List<int>());

			Assert.That(() =>
			{
				PairedObservation.AssertVisibleChangeIsSeen<ToyTruth, ToyObservation, ToyDecision>(
					Seeds, Build, SeeChange, Observe, Constant);
			}, Throws.InstanceOf<AssertionException>());
		}

		[Test]
		public void HiddenMutationThatChangesNothingFailsTheGuard()
		{
			static ToyTruth NoChange(ToyTruth truth) => truth;

			Assert.That(() =>
			{
				PairedObservation.AssertHiddenInvariant<ToyTruth, ToyObservation, ToyDecision>(
					Seeds, Build, NoChange, Observe, Decide);
			}, Throws.InstanceOf<AssertionException>());
		}

		[Test]
		public void EqualByValueRecordsWithSeparateListsAreEqual()
		{
			var first = new ToyDecision(4, new List<int> { 1, 2, 3 });
			var second = new ToyDecision(4, new List<int> { 1, 2, 3 });

			Assert.That(ReferenceEquals(first.Notes, second.Notes), Is.False, "the lists are separate objects");
			Assert.That(PairedObservation.StructurallyEqual(first, second), Is.True);
		}

		[Test]
		public void DifferentListContentOrLengthIsNotEqual()
		{
			var baseline = new ToyDecision(4, new List<int> { 1, 2, 3 });

			Assert.That(PairedObservation.StructurallyEqual(baseline, new ToyDecision(4, new List<int> { 1, 2, 4 })), Is.False);
			Assert.That(PairedObservation.StructurallyEqual(baseline, new ToyDecision(4, new List<int> { 1, 2 })), Is.False);
			Assert.That(PairedObservation.StructurallyEqual(baseline, new ToyDecision(5, new List<int> { 1, 2, 3 })), Is.False);
		}
	}
}
