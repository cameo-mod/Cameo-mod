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
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ADAPT-SPIKE-01: one hitch must not cost seconds of slow-motion. The 2026-12-10 playtest lost 3 to 6 s per hitch of 250 to 300 ms (a 294 ms GC pause
	// cost about 5 s) because one sample past the 46 ms overload line moved the EMA and the controller then held and recovered slowly.
	[TestFixture]
	public sealed class AdaptiveSpikeFilterTest
	{
		const int Budget = 40;

		readonly struct Run
		{
			public readonly double TotalExtraMs;
			public readonly double SlowdownExtraMs;
			public readonly float MaxScale;
			public readonly float FinalScale;
			public readonly float[] Scales;

			public Run(double totalExtraMs, double slowdownExtraMs, float maxScale, float finalScale, float[] scales)
			{
				TotalExtraMs = totalExtraMs;
				SlowdownExtraMs = slowdownExtraMs;
				MaxScale = maxScale;
				FinalScale = finalScale;
				Scales = scales;
			}
		}

		// The loop's behaviour: the period of a tick is the larger of the paced timestep (Budget x the scale asked for last tick) and the real compute.
		// TotalExtra is the wall time over 40 ms per tick; SlowdownExtra is the part the pacing added on top of the real compute.
		static Run Simulate(Func<int, double> computeMs, int ticks, int spikeFilterSamples)
		{
			var c = new AdaptiveSpeedController(25, 0.15f, 0.30f, 0.01f, 0.04f, 25, spikeFilterSamples);
			double total = 0;
			double slowdown = 0;
			var scale = 1f;
			var max = 1f;
			var scales = new float[ticks];
			for (var i = 0; i < ticks; i++)
			{
				var compute = computeMs(i);
				var period = Math.Max(Budget * (double)scale, compute);
				total += period - Budget;
				slowdown += period - Math.Max(compute, Budget);
				scale = c.Update((long)Math.Round(period), Budget);
				scales[i] = scale;
				max = Math.Max(max, scale);
			}

			return new Run(total, slowdown, max, scale, scales);
		}

		static double Calm(int tick) => Budget;

		[Test]
		public void OneThreeHundredMillisecondHitchCostsAtMostHalfASecond()
		{
			var run = Simulate(t => t == 200 ? 300 : Budget, 700, AdaptiveSpeedController.DefaultSpikeFilterSamples);
			Assert.That(run.TotalExtraMs, Is.LessThanOrEqualTo(500), "the hitch itself is 260 ms over; the pacing adds nothing");
			Assert.That(run.SlowdownExtraMs, Is.EqualTo(0).Within(0.001));
			Assert.That(run.MaxScale, Is.EqualTo(1f), "the game never slowed down");
		}

		[Test]
		public void TheOldBehaviourCostSecondsForTheSameHitch()
		{
			// Window 1 = no filter. This pins what the fix removes: with it off the same 300 ms hitch cost about 4.4 s of slow-motion.
			var run = Simulate(t => t == 200 ? 300 : Budget, 700, 1);
			Assert.That(run.SlowdownExtraMs, Is.GreaterThan(3000), "the pre-fix controller turned one hitch into seconds of slow-motion");
			Assert.That(run.MaxScale, Is.GreaterThan(3f));
		}

		[Test]
		public void TwoHitchesInARowAreIgnoredToo()
		{
			var run = Simulate(t => (t is 200 or 201) ? 300 : Budget, 700, AdaptiveSpeedController.DefaultSpikeFilterSamples);
			Assert.That(run.SlowdownExtraMs, Is.EqualTo(0).Within(0.001));
			Assert.That(run.MaxScale, Is.EqualTo(1f));
		}

		[Test]
		public void IsolatedHitchesEverySecondDoNotSlowTheGame()
		{
			// A 150 ms hitch every 25 ticks (once a second) for 20 s: each is a single sample in a window of 5.
			var run = Simulate(t => t % 25 == 10 ? 150 : Budget, 500, AdaptiveSpeedController.DefaultSpikeFilterSamples);
			Assert.That(run.MaxScale, Is.EqualTo(1f));
			Assert.That(run.SlowdownExtraMs, Is.EqualTo(0).Within(0.001));
		}

		[Test]
		public void AStallOfSixTicksInARowIsSustainedLoadAndDoesSlowTheGame()
		{
			var run = Simulate(t => (t is >= 200 and <= 205) ? 300 : Budget, 700, AdaptiveSpeedController.DefaultSpikeFilterSamples);
			Assert.That(run.MaxScale, Is.GreaterThan(1.5f), "a stall of several ticks in a row is real overload");
		}

		[Test]
		public void SustainedOverloadStillSlowsTheGameWithinAFewTicks()
		{
			// 200 calm ticks, then 90 ms of compute per tick (2.25 x the budget): the median needs 3 of 5 samples, so the scale reacts at most a few ticks late.
			var run = Simulate(t => t < 200 ? Budget : 90, 400, AdaptiveSpeedController.DefaultSpikeFilterSamples);
			Assert.That(run.Scales[200 + 9], Is.GreaterThanOrEqualTo(2.0f), "scale 2.0 or more within 10 ticks of the onset");
			Assert.That(run.Scales[199], Is.EqualTo(1f));
			Assert.That(run.MaxScale, Is.LessThanOrEqualTo(4f));
		}

		[Test]
		public void SustainedEightyMillisecondLoadIsDetectedWithinTenTicks()
		{
			// The filter must not hide real overload: 80 ms of compute per tick (2 x the budget) after 200 calm ticks.
			var filtered = Simulate(t => t < 200 ? Budget : 80, 400, AdaptiveSpeedController.DefaultSpikeFilterSamples);
			var unfiltered = Simulate(t => t < 200 ? Budget : 80, 400, 1);
			var first = Array.FindIndex(filtered.Scales, 200, s => s > 1f) - 200;
			var firstUnfiltered = Array.FindIndex(unfiltered.Scales, 200, s => s > 1f) - 200;

			Assert.That(first, Is.InRange(0, 9), "the game slows down within 10 ticks of the onset");
			Assert.That(first - firstUnfiltered, Is.LessThanOrEqualTo(3), "and at most 3 ticks later than without the filter");
			Assert.That(filtered.Scales[200 + 9], Is.GreaterThanOrEqualTo(1.9f), "the scale has reached the 2.0 level by tick 10");
		}

		[Test]
		public void ItRecoversToFullSpeedWhenTheLoadClears()
		{
			var run = Simulate(t => (t is >= 100 and < 160) ? 90 : Budget, 700, AdaptiveSpeedController.DefaultSpikeFilterSamples);
			Assert.That(run.MaxScale, Is.GreaterThan(2f), "the overload was real");
			Assert.That(run.FinalScale, Is.EqualTo(1f), "and the game is back at full speed");
		}

		[Test]
		public void ACalmGameNeverLeavesFullSpeed()
		{
			var run = Simulate(Calm, 300, AdaptiveSpeedController.DefaultSpikeFilterSamples);
			Assert.That(run.MaxScale, Is.EqualTo(1f));
			Assert.That(run.TotalExtraMs, Is.EqualTo(0).Within(0.001));
		}

		[Test]
		public void ResetClearsTheSampleWindow()
		{
			var c = new AdaptiveSpeedController(25, 0.15f, 0.30f, 0.01f, 0.04f, 25);
			for (var i = 0; i < 5; i++)
				c.Update(40, Budget);

			c.Reset();

			// After a reset the first samples react at once (fewer than 3 samples: no filter), as a freshly started controller does.
			Assert.That(c.Update(200, Budget), Is.GreaterThan(3f));
		}

		[Test]
		public void BothTraitsPassTheFilterSizeAndItIsOnlyInTheController()
		{
			string Src(string f) => System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "source", f));
			Assert.That(Src("mods/Cameo/Traits/AdaptiveGameSpeed.cs"), Does.Contain("info.OverloadHoldTicks, info.SpikeFilterSamples);"));
			Assert.That(Src("mods/Cameo/Traits/AdaptiveGameSpeedHost.cs"), Does.Contain("info.OverloadHoldTicks, info.SpikeFilterSamples);"));
			Assert.That(Src("mods/Cameo/Traits/AdaptiveSpeedController.cs"), Does.Contain("periodMs = Median(periodMs);"));
		}
	}
}
