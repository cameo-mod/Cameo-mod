#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// PROD-CAP-01 (FIX_PLAN_20261209B F2, row prod_cap_01). USER playtest 12-09: bank 14.7-20.4k unspent with 3 production buildings, none added after tick 3537
	/// because the one Building queue was always busy with one-off buildings and refineries ahead of the production cycle.
	/// </summary>
	[TestFixture]
	public sealed class ProdCap01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheRateIsCostOverBuildTimeAndAFreeOrInstantItemSpendsNothing()
		{
			Assert.That(ProdCapCA.RateMilli(1000, 500), Is.EqualTo(2000), "2 credits per tick = 2000 per 1000 ticks");
			Assert.That(ProdCapCA.RateMilli(0, 500), Is.Zero);
			Assert.That(ProdCapCA.RateMilli(1000, 0), Is.Zero);
			Assert.That(ProdCapCA.Spendable(2000 + 1500, 750), Is.EqualTo(2625), "two queues, 3.5 credits per tick, 750 ticks");
			Assert.That(ProdCapCA.Spendable(-5, 750), Is.Zero);
		}

		[Test]
		public void ThePlaytestBankIsShortAndAModestBankIsNot()
		{
			// The 12-09 game: 3 busy factories at about 3.5 credits per tick together spend about 2.6k in 750 ticks; the bank was 14.7k-20.4k.
			var spendable = ProdCapCA.Spendable(3500, 750);
			Assert.That(ProdCapCA.Short(true, 14700, 2000, 3, 0, spendable, 1000), Is.True);
			Assert.That(ProdCapCA.Short(true, 20400, 2000, 3, 0, spendable, 1000), Is.True);

			// A bank the queues spend inside the horizon is not a capacity problem.
			Assert.That(ProdCapCA.Short(true, 4000, 2000, 3, 0, spendable, 1000), Is.False, "2000 free against 2625 spendable");
			Assert.That(ProdCapCA.Short(true, 4626, 2000, 3, 0, spendable, 1000), Is.True, "one credit over");
			Assert.That(ProdCapCA.Short(true, 4625, 2000, 3, 0, spendable, 1000), Is.False, "exactly one horizon is not over it");
		}

		[Test]
		public void TheRowOffAnIdleUnitBuilderOrABankAtTheReserveIsNeverShort()
		{
			Assert.That(ProdCapCA.Short(false, 99999, 0, 3, 0, 0, 1000), Is.False, "row off");
			Assert.That(ProdCapCA.Short(true, 99999, 0, 0, 0, 0, 1000), Is.False, "no unit queue is busy: more factories would not spend more");
			Assert.That(ProdCapCA.Short(true, 2000, 2000, 3, 0, 0, 1000), Is.False, "nothing above the reserve");
			Assert.That(ProdCapCA.Short(true, 1000, 2000, 3, 0, 0, 1000), Is.False);
		}

		// C2 (Sonnet C1-C4 on 2ec72ea6): source pins for the census split, the oldest-queue fields, the two refusal values and the log trigger.
		[Test]
		public void C2CensusRunsOncePerScanAndPinsOldestQueueUnitCapAndIdleNotFilled()
		{
			var wiring = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs");
			Assert.That(wiring, Does.Contain("\t\t\t\t\tif (item == null)\n\t\t\t\t\t{\n\t\t\t\t\t\tprodCapIdle++;\n\t\t\t\t\t\tprodCapIdleQueues.Add(q.Trait);"),
				"C1: the census add sits inside the idle branch");
			Assert.That(wiring, Does.Contain("FeasibleIdleCensus(snapshot.Bank, reserve, now);"), "the census runs inside the scan block (once per scan)");
			Assert.That(wiring, Does.Not.Contain("var seen = new Dictionary"), "C3: no new dictionary per run");
			Assert.That(wiring, Does.Contain("if (feasible == 1 || age > prodCapIdleAge)"), "oldest feasible queue fields");
			Assert.That(wiring, Does.Contain("\"unit_cap\"").And.Contain("\"idle_not_filled\""), "both refusal values pinned");
			Assert.That(wiring, Does.Contain("prodCapShortSweep == prodCapLogged && prodCapRefusal == prodCapLoggedRefusal"), "C2: the log also writes on a refusal change");
		}

		// C5 (Sonnet on 07c951a3): capacity_short_since moves only when the short flag flips.
		[Test]
		public void CapacityShortSinceMovesOnlyOnAFlagFlip()
		{
			var wiring = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs");
			Assert.That(wiring, Does.Contain("if (prodCapShortSweep != wasShort)"), "C5: the since-tick moves only on a short flip");
		}

		// C2 veto and unit-cap guard (DESIGN_05 section 2.2 and 2.4).
		[Test]
		public void IdleVetoIsAfterTwelveHundredTicksAndTheUnitCapGuardCountsNothing()
		{
			Assert.That(ProdCapCA.IdleVetoTicks, Is.EqualTo(1200));
			Assert.That(ProdCapCA.Vetoed(0, 1199, ProdCapCA.IdleVetoTicks), Is.False, "not vetoed one tick early");
			Assert.That(ProdCapCA.Vetoed(0, 1200, ProdCapCA.IdleVetoTicks), Is.True, "vetoed at 1200");
			Assert.That(ProdCapCA.CountedFeasibleIdle(false, 2), Is.EqualTo(2));
			Assert.That(ProdCapCA.CountedFeasibleIdle(true, 2), Is.Zero, "unit cap reached: a feasible idle queue counts for nothing");
		}

		// C2 (DESIGN_05 section 2 / section 8): a feasible idle, non-vetoed unit queue means capacity is not short; a factory is not added while it can be filled.
		[Test]
		public void T18FeasibleIdleQueueMeansNotShortAndVetoLetsTheBankDecide()
		{
			// T18a: a busy queue with one feasible idle queue is NOT short, even with a bank far above the spend.
			Assert.That(ProdCapCA.Short(true, 20000, 0, 1, 1, 1000, 1000), Is.False, "T18a: feasible idle queue, not vetoed");

			// T18b: the same bank with no feasible idle queue (e.g. vetoed after IdleVetoTicks) is short again.
			Assert.That(ProdCapCA.Short(true, 20000, 0, 1, 0, 1000, 1000), Is.True, "T18b: no feasible idle queue, bank over spend");

			// T18c: no busy and no feasible idle queue is never short.
			Assert.That(ProdCapCA.Short(true, 99999, 0, 0, 0, 0, 1000), Is.False, "T18c: nothing busy, nothing idle and feasible");

			// A feasible idle queue with no busy queue is still not short (it is left to be filled, not replaced by a factory).
			Assert.That(ProdCapCA.Short(true, 99999, 0, 0, 1, 0, 1000), Is.False, "feasible idle with no busy queue is not short");
		}

		[Test]
		public void TheLearnedSurplusFactorMovesTheLine()
		{
			var spendable = ProdCapCA.Spendable(3500, 750); // 2625
			Assert.That(ProdCapCA.Short(true, 6000, 2000, 3, 0, spendable, 1000), Is.True, "4000 free > 2625");
			Assert.That(ProdCapCA.Short(true, 6000, 2000, 3, 0, spendable, 2000), Is.False, "4000 free < 5250");
			Assert.That(ProdCapCA.Short(true, 6000, 2000, 3, 0, spendable, 500), Is.True);
		}

		[Test]
		public void WhileShortTheCycleIsWalkedRightBehindTheOpeningAndIsOpenWithoutTheTierLine()
		{
			var order = BaseBuildTiersCA.Order(false, 0, true);
			Assert.That(order, Is.EqualTo(new[]
			{
				BaseBuildStage.S1Power, BaseBuildStage.S2ExpansionRefinery, BaseBuildStage.S3Opening, BaseBuildStage.S8ProductionCycle,
				BaseBuildStage.S4AntiRush, BaseBuildStage.S5CoreOnce, BaseBuildStage.S6PassiveIncome, BaseBuildStage.S7RefineryPerField,
				BaseBuildStage.S9ExtraDefence, BaseBuildStage.S10Fractions,
			}));
			Assert.That(BaseBuildTiersCA.Order(true, 3500, true), Is.EqualTo(order), "it wins over the sustained order");
			Assert.That(order.Distinct().Count(), Is.EqualTo(BaseBuildPlanCA.Stages.Count), "every stage once");

			// Not short = the orders and the S8 rule as before.
			Assert.That(BaseBuildTiersCA.Order(false, 3500, false), Is.EqualTo(BaseBuildTiersCA.Order(false, 3500)));
			Assert.That(BaseBuildTiersCA.Order(true, 3500, false), Is.EqualTo(BaseBuildTiersCA.Order(true, 3500)));
			Assert.That(BaseBuildTiersCA.Open(BaseBuildStage.S8ProductionCycle, 0, 99999, true, false, false, false), Is.False);
			Assert.That(BaseBuildTiersCA.Open(BaseBuildStage.S8ProductionCycle, 0, 99999, true, false, false, false, true), Is.True, "short: no tier line needed");
			Assert.That(BaseBuildTiersCA.Open(BaseBuildStage.S8ProductionCycle, 3500, 1800, true, false, false, false, true), Is.True, "short: open below the line too");

			// It changes no other stage.
			foreach (var stage in new[] { BaseBuildStage.S9ExtraDefence, BaseBuildStage.S10Fractions })
				Assert.That(BaseBuildTiersCA.Open(stage, 3500, 1800, true, false, false, false, true), Is.EqualTo(BaseBuildTiersCA.Open(stage, 3500, 1800, true, false, false, false)), stage.ToString());
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndReadsOwnQueuesOnly()
		{
			Assert.That(AblationIds.ProdCap01, Is.EqualTo("prod_cap_01"));

			var info = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(info, Does.Contain("public readonly bool ProdCap = false;"));
			Assert.That(info, Does.Contain("public readonly int ProdCapHorizonTicks = 750;"));
			Assert.That(info, Does.Contain("public readonly int ProdCapSurplusPermille = 1000;"));
			Assert.That(info, Does.Contain("public bool ProdCapArmed => Info.ProdCap && switchesActive;"));

			var wiring = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs");
			Assert.That(wiring, Does.Contain("bool ProdCapOn => baseBuilder.ProdCapArmed && !ablateProdCap.Off(player, AblationIds.ProdCap01);"));
			Assert.That(wiring, Does.Contain("if (snapshot.DefenceQueue || !ProdCapOn)\n\t\t\t\treturn false;"), "row off or a defence queue: nothing is read");
			Assert.That(wiring, Does.Contain("if (q.Actor.Owner != player || !q.Trait.Enabled || Array.IndexOf(prodCapUnitQueues, q.Trait.Info.Type) < 0)\n\t\t\t\t\t\tcontinue;"), "own unit queues only");
			Assert.That(wiring, Does.Contain("if (now - (long)prodCapScanTick >= ProdCapScanTicks)"), "one queue scan per ProdCapScanTicks, never per sweep");
			Assert.That(wiring, Does.Contain("RefineryLearn.Resolve(prodCapKnobs, ProdCapCA.HorizonKnob").And.Contain("RefineryLearn.Resolve(prodCapKnobs, ProdCapCA.SurplusKnob"), "both values are learned");
			Assert.That(wiring, Does.Not.Contain("Enemy").And.Not.Contain("Stance"), "no enemy input");

			var pipeline = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("s.ProdCapShort = ProdCapShort(s);"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("\t\tProdCap: true\n").Length - 1, Is.EqualTo(1), "armed once, in the generic base builder block");

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("    prod_cap.horizon_ticks:\n        rank: 75\n"));
			Assert.That(registry, Does.Contain("    prod_cap.surplus_permille:\n        rank: 76\n"));
			Assert.That(ProdCapCA.HorizonKnob, Is.EqualTo("prod_cap.horizon_ticks"));
			Assert.That(ProdCapCA.SurplusKnob, Is.EqualTo("prod_cap.surplus_permille"));
		}
	}
}
