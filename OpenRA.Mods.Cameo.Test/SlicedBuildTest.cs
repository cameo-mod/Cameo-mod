#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TACMAP-SPIKE-01 S2: the topology build runs as a resumable run; no world tick exceeds its cap, and the result is published only at Done.
	[TestFixture]
	public sealed class SlicedBuildTest
	{
		// Each unit is one visit; the run records how many units ran so the cap can be checked per step.
		static IEnumerable<int> Units(int count, List<int> ran)
		{
			for (var i = 0; i < count; i++)
			{
				ran.Add(i);
				yield return i;
			}
		}

		[Test]
		public void NoStepRunsMoreUnitsThanTheCap()
		{
			foreach (var cap in new[] { 1, 2, 3, 5, 64 })
			{
				var ran = new List<int>();
				var build = new SlicedBuild<int>(Units(20, ran), () => ran.Count);
				while (!build.Done)
					Assert.That(build.Step(cap), Is.LessThanOrEqualTo(cap), "cap " + cap);

				Assert.That(ran.Count, Is.EqualTo(20), "every unit runs exactly once, cap " + cap);
			}
		}

		[Test]
		public void TheResultIsPublishedOnlyWhenEveryUnitHasRun()
		{
			var ran = new List<int>();
			var build = new SlicedBuild<string>(Units(10, ran), () => "new topology");

			Assert.That(build.Step(3), Is.EqualTo(3));
			Assert.That(build.Done, Is.False);
			Assert.That(build.Result, Is.Null, "the live topology must not see a half-built result");

			while (!build.Done)
				build.Step(3);

			Assert.That(build.Result, Is.EqualTo("new topology"));
		}

		[Test]
		public void AStepAfterDoneRunsNothing()
		{
			var ran = new List<int>();
			var build = new SlicedBuild<int>(Units(2, ran), () => 7);
			while (!build.Done)
				build.Step(5);

			Assert.That(build.Step(5), Is.Zero);
			Assert.That(ran.Count, Is.EqualTo(2));
		}

		[Test]
		public void FinishRunsOnceAfterTheLastUnitAndNoUnitRunsAfterIt()
		{
			// Finish contract pin (Luna FIX): finish is the O(1) publish, called once, after every unit has run.
			var ran = new List<int>();
			var finishes = 0;
			var ranAtFinish = -1;
			var build = new SlicedBuild<int>(Units(7, ran), () =>
			{
				finishes++;
				ranAtFinish = ran.Count;
				return 1;
			});

			while (!build.Done)
				build.Step(3);

			Assert.That(finishes, Is.EqualTo(1), "finish runs exactly once");
			Assert.That(ranAtFinish, Is.EqualTo(7), "every unit has run before finish");

			build.Step(3);
			Assert.That(finishes, Is.EqualTo(1), "a step after Done does not call finish again");
			Assert.That(ran.Count, Is.EqualTo(7), "and runs no unit");
		}

		[Test]
		public void TheRowIsItsOwnAblationRow()
		{
			Assert.That(AblationIds.TacticalMapSpreadRecut, Is.EqualTo("tm_spread_recut"));
		}
	}
}
