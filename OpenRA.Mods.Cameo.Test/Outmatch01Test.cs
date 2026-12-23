#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// OUTMATCH-01 stage 1 (FIX_PLAN_20261209B F2 part 2, row outmatch_01; OUTMATCH_01_DESIGN sections 2 and 3). DESIGNER rule: the bot sees and expects the enemy
	/// strength and outmatches it, Hard = 1.25. The deficit leans the unit roll on counters and keeps cash for units before S9/S10 buildings.
	/// </summary>
	[TestFixture]
	public sealed class Outmatch01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void PublishedEstimateReplacesOnlyTheOutmatchInput()
		{
			Assert.That(new UnitBuilderBotModuleCAInfo().EnemyEstimateOutmatch, Is.False);
			Assert.That(UnitBuilderBotModuleCA.SelectOutmatch(false, 6000, 10000), Is.EqualTo((6000L, false)));
			Assert.That(UnitBuilderBotModuleCA.SelectOutmatch(true, 6000, null), Is.EqualTo((6000L, false)));
			Assert.That(UnitBuilderBotModuleCA.SelectOutmatch(true, 6000, 0), Is.EqualTo((0L, true)));
			var pick = UnitBuilderBotModuleCA.SelectOutmatch(true, 6000, 10000);
			Assert.That(pick, Is.EqualTo((10000L, true)));
			Assert.That(OutmatchCA.Target(pick.Value, 1100, 1250, 2), Is.EqualTo(6875));
			var large = UnitBuilderBotModuleCA.SelectOutmatch(true, 0, long.MaxValue);
			Assert.That(OutmatchCA.Boost(OutmatchCA.Target(large.Value, 1500, 1600, 1), 1, 1000), Is.EqualTo(OutmatchCA.BoostCap));
			Assert.That(Source("packaging/ai.yaml").Split("\t\tEnemyEstimateOutmatch: true\n").Length - 1, Is.EqualTo(1));
			var wiring = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.Outmatch01.cs");
			Assert.That(wiring, Does.Contain("candidate.Armed && candidate.Current != null").And.Contain("provider?.EnemyArmyTotal"));
			Assert.That(wiring, Does.Contain("seen = input.Value;").And.Contain("outmatch.live").And.Contain("enemy_smoothed"));
			Assert.That(wiring, Does.Contain("outmatch.old_boost").And.Contain("outmatch.new_boost").And.Contain("outmatch.new_boost_step_max"));
			Assert.That(wiring.IndexOf("maxNewBoostStep = Math.Max", StringComparison.Ordinal),
				Is.LessThan(wiring.IndexOf("provider.TryEstimateRow(", StringComparison.Ordinal)));
		}

		[Test]
		public void HardOutmatchesByAQuarterOnTheTierLine()
		{
			Assert.That(OutmatchCA.Permille(600), Is.EqualTo(1250), "Hard: share line 600 = r 4 = 1000 + 50 x 5");
			Assert.That(OutmatchCA.Permille(500), Is.EqualTo(1050));
			Assert.That(OutmatchCA.Permille(750), Is.EqualTo(1550));
			Assert.That(OutmatchCA.Permille(475), Is.EqualTo(1000), "never below a match");
			Assert.That(OutmatchCA.Permille(-1), Is.Zero, "no tier line = inert");
		}

		[Test]
		public void TheTargetIsSeenTimesExpectedTimesOutmatchPerTeamSeat()
		{
			Assert.That(OutmatchCA.Target(10000, 1100, 1250, 1), Is.EqualTo(13750));
			Assert.That(OutmatchCA.Target(10000, 1000, 1250, 1), Is.EqualTo(12500), "seen only");
			Assert.That(OutmatchCA.Target(10000, 1100, 1250, 2), Is.EqualTo(6875), "two living seats share the enemy");
			Assert.That(OutmatchCA.Target(10000, 1100, 1250, 0), Is.EqualTo(13750));
			Assert.That(OutmatchCA.Target(0, 1100, 1250, 1), Is.Zero, "nothing seen = no target (observation only)");
			Assert.That(OutmatchCA.Target(10000, 1100, 0, 1), Is.Zero, "no tier line");
			Assert.That(OutmatchCA.Target(10000, 9999, 1250, 1), Is.EqualTo(OutmatchCA.Target(10000, 1500, 1250, 1)), "the expectation is clamped");
		}

		[Test]
		public void TheBoostIsDeficitOverOwnArmyCappedAtAFifth()
		{
			Assert.That(OutmatchCA.Deficit(13750, 10000), Is.EqualTo(3750));
			Assert.That(OutmatchCA.Deficit(13750, 20000), Is.Zero);
			Assert.That(OutmatchCA.Boost(3750, 10000, 200), Is.EqualTo(75));
			Assert.That(OutmatchCA.Boost(10000, 10000, 200), Is.EqualTo(200));
			Assert.That(OutmatchCA.Boost(50000, 10000, 200), Is.EqualTo(OutmatchCA.BoostCap));
			Assert.That(OutmatchCA.Boost(5000, 0, 200), Is.EqualTo(OutmatchCA.BoostCap), "no army at all against a seen one");
			Assert.That(OutmatchCA.Boost(0, 10000, 200), Is.Zero);
			Assert.That(OutmatchCA.Boost(3750, 10000, 400), Is.EqualTo(150), "the learned K moves it");
		}

		[Test]
		public void TheCounterStrengthGrowsWithTheBoostAndAnOffProfileStaysOff()
		{
			Assert.That(OutmatchCA.CounterStrength(100, 0, 100), Is.EqualTo(100), "not behind = as is");
			Assert.That(OutmatchCA.CounterStrength(100, 200, 100), Is.EqualTo(200), "full boost, gain 100 percent");
			Assert.That(OutmatchCA.CounterStrength(100, 100, 100), Is.EqualTo(150));
			Assert.That(OutmatchCA.CounterStrength(100, 200, 0), Is.EqualTo(100), "gain learned to 0");
			Assert.That(OutmatchCA.CounterStrength(0, 200, 100), Is.Zero, "a profile that is off or ablated stays off");
			Assert.That(OutmatchCA.CounterStrength(100, 999, 100), Is.EqualTo(200), "the boost is capped here too");
		}

		[Test]
		public void OnlyExtraDefenceAndFractionsWaitAndNothingElseChanges()
		{
			Assert.That(OutmatchCA.ExtraReserve(3750, 75), Is.EqualTo(281));
			Assert.That(OutmatchCA.ExtraReserve(10000, 200), Is.EqualTo(2000), "at most a fifth of the deficit");
			Assert.That(OutmatchCA.ExtraReserve(0, 200), Is.Zero);

			foreach (BaseBuildStage stage in Enum.GetValues(typeof(BaseBuildStage)))
			{
				var waits = stage == BaseBuildStage.S9ExtraDefence || stage == BaseBuildStage.S10Fractions;
				Assert.That(OutmatchCA.StageReserve(stage, 2000, 500), Is.EqualTo(waits ? 2500 : 2000), stage.ToString());
				Assert.That(OutmatchCA.StageReserve(stage, 2000, 0), Is.EqualTo(2000), "row off or not behind: " + stage);
				Assert.That(OutmatchCA.StageReserve(stage, -1, 0), Is.EqualTo(-1), "an unset reserve stays unset: " + stage);
			}

			Assert.That(OutmatchCA.StageReserve(BaseBuildStage.S10Fractions, -1, 500), Is.EqualTo(500));
		}

		[Test]
		public void TheRowIsOffInCodeArmedOnceAndReadsObservedEnemyOnly()
		{
			Assert.That(AblationIds.Outmatch01, Is.EqualTo("outmatch_01"));
			Assert.That(new UnitBuilderBotModuleCAInfo().Outmatch, Is.False);

			var wiring = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.Outmatch01.cs");
			Assert.That(wiring, Does.Contain("bool OutmatchOn => switchesActive && Info.Outmatch && UnitRollOn && !ablateOutmatch.Off(player, AblationIds.Outmatch01);"));
			Assert.That(wiring, Does.Contain("foreach (var kv in counters.ObservedEnemyValue)"), "the enemy input is the observed memory");
			Assert.That(wiring, Does.Contain("if (a.Owner == player && !a.IsDead && a.IsInWorld"), "the only actor scan is of own actors");
			Assert.That(wiring, Does.Not.Contain("PlayerRelationship.Enemy").And.Not.Contain("RelationshipWith"), "no enemy actor is read");
			Assert.That(wiring, Does.Contain("if (now - (long)outmatchScanTick < OutmatchScanTicks)\n\t\t\t\treturn;"), "one scan per OutmatchScanTicks");
			Assert.That(wiring, Does.Contain("OutmatchCA.ExpectKnob").And.Contain("OutmatchCA.BoostKKnob").And.Contain("OutmatchCA.CounterGainKnob"), "all three values are learned");
			Assert.That(wiring, Does.Contain("if (strength <= 0 || !OutmatchOn)\n\t\t\t\treturn strength;").And.Contain("if (!OutmatchOn)\n\t\t\t\treturn 0;"), "row off = nothing is read");

			var units = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(units, Does.Contain("strength[UnitRoll.Counter] = OutmatchCounterStrength(strength[UnitRoll.Counter]);"));

			var pipeline = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("s.OutmatchReserve = OutmatchReserve();"));
			Assert.That(pipeline, Does.Contain("OutmatchCA.StageReserve(c.Stage, CashLedger.BuildingReserve(c.Stage, s.ProductionCashReserve, s.ReserveLean), s.OutmatchReserve)"));

			var rescue = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.QueueBusy01.cs");
			Assert.That(rescue, Does.Not.Contain("Outmatch"), "the queue-busy rescue never waits for it (USER 12-09: only no cash, no space, limit reached stop a build)");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("\t\tOutmatch: true\n").Length - 1, Is.EqualTo(1), "armed once, in the unit builder block that arms UnitRoll");
			Assert.That(yaml, Does.Contain("\t\tUnitRoll: true\n\t\t# OUTMATCH-01"));

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("    om.boost_k_permille:\n        rank: 79\n"));
			Assert.That(registry, Does.Contain("    om.expect_permille:\n        rank: 80\n"));
			Assert.That(registry, Does.Contain("    om.counter_gain_pct:\n        rank: 81\n"));
			Assert.That(OutmatchCA.BoostKKnob, Is.EqualTo("om.boost_k_permille"));
			Assert.That(OutmatchCA.ExpectKnob, Is.EqualTo("om.expect_permille"));
			Assert.That(OutmatchCA.CounterGainKnob, Is.EqualTo("om.counter_gain_pct"));
		}
	}
}
