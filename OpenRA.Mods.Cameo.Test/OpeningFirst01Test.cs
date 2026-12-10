#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// C1 (DESIGN_05 section 5-6): the opening walk order helper. Pure tests; the S2b gate is wired separately and armed only in yaml.
	/// </summary>
	[TestFixture]
	public class OpeningFirst01Test
	{
		[Test]
		public void StartTickIsDesiredCompletionLessTheObservedWaitNeverBelowZero()
		{
			Assert.That(OpeningFirstCA.StartTick(600, 600), Is.Zero, "seed: prior 600 less seed wait 600");
			Assert.That(OpeningFirstCA.StartTick(2000, 600), Is.EqualTo(1400));
			Assert.That(OpeningFirstCA.StartTick(300, 1500), Is.Zero, "wait clamped to 1500, never below 0");
			Assert.That(OpeningFirstCA.StartTick(900, -50), Is.EqualTo(900), "a negative wait counts as 0");
			Assert.That(OpeningFirstCA.StartTick(900, 5000), Is.Zero, "wait clamped to MaxObservedWait");
		}

		[Test]
		public void SeedsAndBoundsArePinned()
		{
			Assert.That(OpeningFirstCA.DesiredKnob, Is.EqualTo("opening.desired_completion_tick.first_armed_unit"));
			Assert.That(OpeningFirstCA.PriorDesired, Is.EqualTo(600));
			Assert.That(OpeningFirstCA.MinDesired, Is.EqualTo(300));
			Assert.That(OpeningFirstCA.MaxDesired, Is.EqualTo(2000));
			Assert.That(OpeningFirstCA.SeedObservedWait, Is.EqualTo(600));
		}

		[Test]
		public void OpeningFirstNeedsTheSwitchAndTheStartTick()
		{
			Assert.That(OpeningFirstCA.OpeningFirst(false, 5000, 0), Is.False, "switch off: nothing changes");
			Assert.That(OpeningFirstCA.OpeningFirst(true, 99, 100), Is.False, "before the start tick: planner wants first");
			Assert.That(OpeningFirstCA.OpeningFirst(true, 100, 100), Is.True, "at the start tick: S3Opening first");
			Assert.That(OpeningFirstCA.OpeningFirst(true, 5000, 100), Is.True);
		}
	}
}
