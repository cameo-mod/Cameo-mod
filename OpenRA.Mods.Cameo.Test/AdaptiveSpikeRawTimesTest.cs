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
	// LAG-PROBE-01 (S23 ruling item 11, Frontrunner handover): the probe keeps the raw tick times. The pacing filter (the median
	// in AdaptiveSpeedController) acts on its own copy and never rewrites a logged row. These pins cover the raw-time rule, an
	// isolated stall and sustained slowness, through the same window the probe logs into.
	[TestFixture]
	public sealed class AdaptiveSpikeRawTimesTest
	{
		const int Budget = 40;

		static FrameSample Row(double periodMs) => new FrameSample(periodMs, Budget, 0, 0, 0, 0, 1f, 0f);

		static AdaptiveSpeedController NewController() =>
			new AdaptiveSpeedController(25, 0.15f, 0.30f, 0.01f, 0.04f, 25, AdaptiveSpeedController.DefaultSpikeFilterSamples);

		[Test]
		public void RawSpikeStaysRawInTheWindowWhileTheControllerFilters()
		{
			// (a) The window logs the raw 294 ms; the controller, fed the same tick, still returns the unslowed scale.
			var window = new FrameProbeWindow();
			var controller = NewController();
			for (var i = 0; i < 5; i++)
			{
				window.Add(Row(Budget));
				controller.Update(Budget, Budget);
			}

			window.Add(Row(294));
			var scale = controller.Update(294, Budget);

			Assert.That(window.PeriodMaxMs, Is.EqualTo(294d), "the logged maximum is the raw 294 ms, never the filtered median");
			Assert.That(window.PeriodSumMs, Is.EqualTo((double)(5 * Budget + 294)), "the logged sum keeps the raw spike");
			Assert.That(window.Hitches, Is.EqualTo(1), "the raw spike is counted as a hitch row");
			Assert.That(scale, Is.EqualTo(1f), "the controller acts on the filtered period, so the game does not slow");
		}

		[Test]
		public void AnIsolatedStallDoesNotSlowThePacingForTheNextTwoSeconds()
		{
			// (b) One 294 ms stall at tick 40, then two seconds (50 ticks at 40 ms) of calm play: the scale never leaves 1.
			var controller = NewController();
			var scale = 1f;
			var worst = 1f;
			for (var t = 0; t < 40 + 50 + 1; t++)
			{
				var compute = t == 40 ? 294 : Budget;
				var period = Math.Max(Budget * (double)scale, compute);
				scale = controller.Update((long)Math.Round(period), Budget);
				if (t >= 40)
					worst = Math.Max(worst, scale);
			}

			Assert.That(worst, Is.EqualTo(1f), "one stall does not slow pacing, not even for the next two seconds");
		}

		[Test]
		public void SustainedSlownessIsStillVisibleRawAndTheGameSlows()
		{
			// (c) 200 calm ticks, then 90 ms per tick. The window logs the slow raw periods (hitch rows), and the controller
			// reaches scale 2 or more within ten ticks of the onset. The filter does not hide real overload.
			var window = new FrameProbeWindow();
			var controller = NewController();
			var scale = 1f;
			var scales = new float[400];
			for (var t = 0; t < 400; t++)
			{
				var compute = t < 200 ? Budget : 90;
				var period = Math.Max(Budget * (double)scale, compute);
				window.Add(Row(period));
				scale = controller.Update((long)Math.Round(period), Budget);
				scales[t] = scale;
			}

			Assert.That(window.Hitches, Is.GreaterThan(0), "sustained slow periods are logged as hitch rows, raw");
			Assert.That(window.PeriodMaxMs, Is.GreaterThanOrEqualTo(90d), "the raw slow periods are kept in the window");
			Assert.That(scales[200 + 9], Is.GreaterThanOrEqualTo(2f), "the scale reaches 2 within ten ticks of the onset");
		}
	}
}
