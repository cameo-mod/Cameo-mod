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
	// FACTORY-GROWTH-01 (USER game 3dc39282, Sonnet trace B9077612 part b; row factory_growth_01): a growth start keeps Surplus open while the free money
	// (bank less unpaid queued cost, less the start) is at least the learned share of the started building's price. Pure tests of the rule and source pins of the wiring.
	[TestFixture]
	public sealed class FactoryGrowth01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";

		[Test]
		public void FreeMoneyIsTheBankLessWhatIsOwedLessTheStart()
		{
			Assert.That(EconStateCA.GrowthFree(29026, 24061, 2000), Is.EqualTo(2965), "the game at t21,796: 29,026 banked, 24,061 already committed");
			Assert.That(EconStateCA.GrowthFree(1000, -50, -50), Is.EqualTo(1000), "negative inputs count as zero");
			Assert.That(EconStateCA.GrowthFree(1000, 3000, 500), Is.EqualTo(-2500), "more owed than banked: negative, never clamped up");
		}

		[Test]
		public void TheGameShape()
		{
			// t21,796: one more factory of 2,000 is covered once; the start after it (now also owed) is not
			Assert.That(EconStateCA.GrowthStaysOpen(29026, 24061, 2000, 1000), Is.True);
			Assert.That(EconStateCA.GrowthStaysOpen(29026, 24061 + 2000, 2000, 1000), Is.False, "sized on free money, not on the 29k");

			// a bank of 26,903 with little owed keeps growth open start after start until the free money is used
			Assert.That(EconStateCA.GrowthStaysOpen(26903, 4000, 2000, 1000), Is.True);
			Assert.That(EconStateCA.GrowthStaysOpen(26903, 22000, 2000, 1000), Is.True, "free 2,903");
			Assert.That(EconStateCA.GrowthStaysOpen(26903, 23000, 2000, 1000), Is.False, "free 1,903");
		}

		[Test]
		public void TheAmountIsDerivedFromThePriceAndTheLearnedShare()
		{
			Assert.That(EconStateCA.GrowthStaysOpen(4000, 0, 2000, 1000), Is.True, "exactly one more of the same");
			Assert.That(EconStateCA.GrowthStaysOpen(3999, 0, 2000, 1000), Is.False);
			Assert.That(EconStateCA.GrowthStaysOpen(3000, 0, 2000, 500), Is.True, "a lower learned share keeps it open sooner");
			Assert.That(EconStateCA.GrowthStaysOpen(5999, 0, 2000, 2000), Is.False, "a higher share needs more");
			Assert.That(EconStateCA.GrowthStaysOpen(2499, 0, 2000, 0), Is.False, "the share is clamped at 250");
			Assert.That(EconStateCA.GrowthStaysOpen(2500, 0, 2000, 0), Is.True);
			Assert.That(EconStateCA.GrowthStaysOpen(100000, 0, 0, 1000), Is.False, "an unpriced building never keeps it open");
			Assert.That(EconStateCA.MinGrowthKeep, Is.EqualTo(250));
			Assert.That(EconStateCA.MaxGrowthKeep, Is.EqualTo(8000));
		}

		[Test]
		public void TheStateMachineExitsStillEndAKeptSurplus()
		{
			var policy = new EconStateCA.Policy(750, 250, 1500, 250, 250, 300, 900, 4500);
			var kept = new EconStateCA.Result(EconState.Surplus, 5000, "bank_rising_queues_busy");
			Assert.That(EconStateCA.Step(kept, policy, new EconStateCA.Reading(true, 400, 2000, false, 750), 6000).Reason, Is.EqualTo("queue_idle"));
			Assert.That(EconStateCA.Step(kept, policy, new EconStateCA.Reading(true, -251, 2000, true, 750), 6000).Reason, Is.EqualTo("bank_draining"));
			Assert.That(EconStateCA.Step(kept, policy, new EconStateCA.Reading(true, 400, 100, true, 750), 6000).Reason, Is.EqualTo("income_low"));
		}

		[Test]
		public void TheWiring()
		{
			var econ = Source(Logic + "BaseBuilderQueueManagerCA.EconState01.cs");
			var stage = econ.IndexOf("if (stage != BaseBuildStage.S8ProductionCycle && stage != BaseBuildStage.S10Fractions && !rescued)", StringComparison.Ordinal);
			var keeps = econ.IndexOf("if (FactoryGrowthKeeps(started))", StringComparison.Ordinal);
			var spend = econ.IndexOf("if (machine.Spend(world.WorldTick))", StringComparison.Ordinal);
			Assert.That(stage, Is.GreaterThan(0));
			Assert.That(keeps, Is.GreaterThan(stage), "asked only for a growth start");
			Assert.That(spend, Is.GreaterThan(keeps), "before the token is spent");

			var part = Source(Logic + "BaseBuilderQueueManagerCA.FactoryGrowth01.cs");
			Assert.That(part, Does.Contain("bool FactoryGrowthOn => EconStateOn && baseBuilder.EconGrowthKeepOpenArmed && !ablateFactoryGrowth.Off(player, AblationIds.FactoryGrowth01);"));
			Assert.That(part, Does.Contain("var unpaid = SpendCommitmentsCA.UnpaidQueued(world, player) + factoryGrowthKeptCost;"), "sized on free money");
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(econKnobs, EconStateCA.GrowthKeepKnob, baseBuilder.Info.EconGrowthKeepPermille,"), "learnable");
			Assert.That(part, Does.Not.Contain("machine.Step").And.Not.Contain("QueueOrder").And.Not.Contain("Reserve"), "no state change, no order and no reserve here");
			Assert.That(AblationIds.FactoryGrowth01, Is.EqualTo("factory_growth_01"));
			Assert.That(EconStateCA.GrowthKeepKnob, Is.EqualTo("bb.econ_growth_keep_permille"));

			var info = new BaseBuilderBotModuleCAInfo();
			Assert.That(info.EconGrowthKeepOpen, Is.False, "code default off");
			Assert.That(info.EconGrowthKeepPermille, Is.EqualTo(1000));

			var ai = Source("packaging/ai.yaml");
			var generic = ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			const string ArmLine = "\t\tEconGrowthKeepOpen: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(generic));
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("    bb.econ_growth_keep_permille:\n        rank: 492\n"));
			Assert.That(registry, Does.Contain("bounds: min=250,max=8000,safety_floor=250,unit=permille\n        prior: 1000"), "the bounds are the code clamps");
		}

		// BUILD3_INTERACTION_01 K2: BQ-ORDER-01 holds the crawl link once per Surplus; a Surplus kept open does not start its window again.
		[Test]
		public void AKeptSurplusDoesNotHoldTheCrawlLinkAgain()
		{
			var surplus = new EconStateCA.Result(EconState.Surplus, 5000, "bank_rising_queues_busy");
			Assert.That(EconStateCA.GrowthKeptIn(surplus, int.MinValue), Is.False, "no start kept yet: the first hold of the period stands");
			Assert.That(EconStateCA.GrowthKeptIn(surplus, 5000), Is.True, "kept in this period");
			Assert.That(EconStateCA.GrowthKeptIn(EconStateCA.Spent(surplus, 5400), 5000), Is.False, "the period ended");
			Assert.That(EconStateCA.GrowthKeptIn(new EconStateCA.Result(EconState.Surplus, 7000, "bank_rising_queues_busy"), 5000), Is.False, "the next Surplus holds again");

			var machine = new EconStateMachine();
			machine.KeepGrowth();
			Assert.That(machine.GrowthKept, Is.False, "outside Surplus nothing is noted");

			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.FactoryGrowth01.cs"), Does.Contain("\t\t\t\tfactoryGrowthKeptTick = now;\n\t\t\t\tbaseBuilder.EconMachine.KeepGrowth();"), "noted only for a kept start");
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.BqOrder01.cs"),
				Does.Contain("&& buildable.Any(a => a.HasTraitInfo<ProductionInfo>())\n\t\t\t\t\t&& !baseBuilder.EconMachine.GrowthKept;"), "the Surplus want only");
		}
	}
}
