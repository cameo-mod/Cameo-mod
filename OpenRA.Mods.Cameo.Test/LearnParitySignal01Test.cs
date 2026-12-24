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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN-PARITY-SIGNAL-01 (Orchestrator ruling 12-23): crawl.parity_floor_pct counts "up" only after a pass close to the floor (ratio under floor x 1.25), "down" only after a refusal close to it (above floor / 1.25), and gives a signal from three events up.
	[TestFixture]
	public sealed class LearnParitySignal01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void APassCountsOnlyWhenItIsCloseToTheFloor()
		{
			Assert.That(CrawlParityHold.PassIsMarginal(57, 57), Is.True, "at the floor");
			Assert.That(CrawlParityHold.PassIsMarginal(71, 57), Is.True, "71 is under 71.25");
			Assert.That(CrawlParityHold.PassIsMarginal(72, 57), Is.False, "a higher floor would still have passed it");
			Assert.That(CrawlParityHold.PassIsMarginal(int.MaxValue, 57), Is.False, "no enemy seen");
			Assert.That(CrawlParityHold.PassIsMarginal(0, 0), Is.False, "the gate is off or exempt");
		}

		[Test]
		public void APauseWithTheArmyFarBelowTheFloorGivesNoSignal()
		{
			Assert.That(CrawlParityHold.RefusalIsMarginal(10, 57), Is.False, "a lower floor would still have refused it");
			Assert.That(CrawlParityHold.RefusalIsMarginal(45, 57), Is.False, "45 is under 45.6");
			Assert.That(CrawlParityHold.RefusalIsMarginal(46, 57), Is.True);
			Assert.That(CrawlParityHold.RefusalIsMarginal(0, 0), Is.False, "the gate is off or exempt");

			var wiring = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlParityTeam.cs");
			var guard = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlFlapGuard.cs");
			Assert.That(wiring, Does.Contain("parityRefusalMarginal = !admits && CrawlParityHold.RefusalIsMarginal(ratio, floor);"));
			Assert.That(guard, Does.Contain("if (parityRefusalMarginal && CrawlParityHold.QuietPause(pauseStart, lastParityCorridorLossTick))\n\t\t\t\tparityFloorDown++;"));
		}

		[Test]
		public void TwoEventsGiveNoSignal()
		{
			Assert.That(CrawlParityHold.MinSignalEvents, Is.EqualTo(3));
			Assert.That(LearnRule.Balance(2, 0, CrawlParityHold.MinSignalEvents), Is.Null);
			Assert.That(LearnRule.Balance(3, 0, CrawlParityHold.MinSignalEvents), Is.EqualTo(1.0));
			Assert.That(LearnRule.Balance(2, 1, CrawlParityHold.MinSignalEvents), Is.EqualTo(1.0 / 3).Within(1e-9));
		}

		[Test]
		public void TheGateMarksTheMarginalPassAndTheCreditReadsIt()
		{
			var wiring = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlParityTeam.cs");
			var guard = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlFlapGuard.cs");

			Assert.That(wiring, Does.Contain("parityPassMarginal = admits && CrawlParityHold.PassIsMarginal(ratio, floor);"));
			Assert.That(guard, Does.Contain("if (!parityCoverExempt)\n\t\t\t\tlastParityPassMarginal = parityPassMarginal;\n\n\t\t\tparityPassMarginal = false;"));
			Assert.That(guard, Does.Contain("if (lastParityPassMarginal && CrawlParityHold.LossAfterPass(lastParityPassTick, tick))"));
		}
	}
}
