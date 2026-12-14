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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>M8-0: the income meter's arithmetic (pure), and the shadow wiring in BaseBuilderBotModuleCA (source pins).</summary>
	[TestFixture]
	public sealed class SpendIncomeMeterTest
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void FirstSampleOnlyPrimes()
		{
			var meter = new SpendIncomeMeter(250);
			Assert.That(meter.Sample(0, 100, out var closed), Is.False);
			Assert.That(closed, Is.EqualTo(0));
		}

		[Test]
		public void WindowNetsEarnedDeltasAndClosesOnTheBoundary()
		{
			var meter = new SpendIncomeMeter(250);
			meter.Sample(0, 100, out _);
			Assert.That(meter.Sample(100, 150, out _), Is.False);
			Assert.That(meter.Sample(250, 300, out var closed), Is.True);
			Assert.That(closed, Is.EqualTo(200));
		}

		[Test]
		public void NextWindowStartsFresh()
		{
			var meter = new SpendIncomeMeter(250);
			meter.Sample(0, 100, out _);
			meter.Sample(250, 300, out _);
			Assert.That(meter.Sample(300, 330, out _), Is.False);
			Assert.That(meter.Sample(500, 330, out var closed), Is.True);
			Assert.That(closed, Is.EqualTo(30));
		}

		[Test]
		public void NoEarnedChangeMeansZeroIncome()
		{
			// A refund leaves Earned unchanged (PlayerResources.cs:138, :185), so it adds nothing.
			var meter = new SpendIncomeMeter(250);
			meter.Sample(0, 500, out _);
			Assert.That(meter.Sample(250, 500, out var closed), Is.True);
			Assert.That(closed, Is.EqualTo(0));
		}

		[Test]
		public void NegativeDeltaIsNettedAndCounted()
		{
			var meter = new SpendIncomeMeter(250);
			meter.Sample(0, 0, out _);
			meter.Sample(100, 40, out _);
			meter.Sample(200, 30, out _);
			Assert.That(meter.Sample(250, 30, out var closed), Is.True);
			Assert.That(closed, Is.EqualTo(30));
			Assert.That(meter.NegativeSamples, Is.EqualTo(1));
		}

		[Test]
		public void ClosedWindowsSumToTheEarnedGrowthWithoutDoubleCounting()
		{
			var meter = new SpendIncomeMeter(250);
			long total = 0;
			long earned = 0;
			meter.Sample(0, earned, out _);
			for (var tick = 10; tick <= 500; tick += 10)
			{
				earned = tick * 2;
				if (meter.Sample(tick, earned, out var closed))
					total += closed;
			}

			Assert.That(total, Is.EqualTo(earned));
		}

		[Test]
		public void ConstructorRejectsANonPositiveWindow()
		{
			Assert.That(() => new SpendIncomeMeter(0), Throws.TypeOf<ArgumentOutOfRangeException>());
			Assert.That(() => new SpendIncomeMeter(-5), Throws.TypeOf<ArgumentOutOfRangeException>());
		}

		[Test]
		public void BaseBuilderSamplesTheMeterOncePerTickAndTracesOnlyInDev()
		{
			var src = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(src, Does.Contain("readonly SpendIncomeMeter spendIncomeMeter = new(SpendIncomeWindowTicks);"));
			Assert.That(src, Does.Contain("void IBotTick.BotTick(IBot bot)\n\t\t{\n\t\t\tSampleSpendIncome();"));
			Assert.That(src, Does.Contain("CashLedger.Earned(playerResources), out var income))"));
			Assert.That(src, Does.Contain("void TraceSpendIncome(long income)"));
			Assert.That(src, Does.Contain("eco_income window_end="));
			Assert.That(src, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid TraceSpendIncome"));
		}
	}
}
