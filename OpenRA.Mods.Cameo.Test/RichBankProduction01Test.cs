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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RICH-BANK-01 (row rich_bank_production_01): build 4 game 11, about 19,000 credits in the bank and one war factory held by an MCV.</summary>
	[TestFixture]
	public sealed class RichBankProduction01Test
	{
		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";
		const long Bank = 18784;

		// The three producers in the order the production cycle gives them (fewest standing first).
		static readonly RichBankCA.Producer[] Cycle =
		[
			new("airpad", ["Aircraft"]),
			new("barracks", ["Infantry"]),
			new("warfactory", ["Vehicle"])
		];

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static RichBankCA.Queue Busy(string type, long rate) => new(type, true, rate);
		static RichBankCA.Queue Idle(string type) => new(type, false, 0);

		sealed class Probe : IBaseBuildFeasibility
		{
			public string[] Blocked = [];
			public readonly List<(string Name, BaseBuildStage Stage)> Asked = new();

			public bool StageAdmits(BaseBuildCandidate c) => true;

			public bool Feasible(BaseBuildCandidate c, out string admitted)
			{
				Asked.Add((c.Name, c.Stage));
				admitted = c.Name;
				return !Blocked.Contains(c.Name);
			}

			public bool TryClaim(BaseBuildCandidate c, string admitted) => true;
		}

		// S2 as PipelineExpansionStage walks its zone-demand branch: the rich producers inside the slot, then the refinery.
		static IEnumerable<string> ZoneDemand(BaseBuildSnapshot s)
		{
			if (s.RichProducers != null)
			{
				s.RichSlot = true;
				foreach (var name in s.RichProducers)
					yield return name;

				s.RichSlot = false;
			}

			yield return "refinery";
		}

		static BaseBuildPick Pick(Probe probe, params string[] rich)
		{
			var s = new BaseBuildSnapshot { Bank = (int)Bank, RichProducers = rich.Length == 0 ? null : rich };
			s.StageSource = stage => stage == BaseBuildStage.S2ExpansionRefinery ? ZoneDemand(s) : null;
			return BaseBuildPlanCA.Plan(s, probe, new MersenneTwister(1));
		}

		[Test]
		public void GameElevenAsksForASecondWarFactory()
		{
			// t7141: the only war factory holds an MCV, the other unit queues work, an upgrade queue is idle.
			var queues = new[] { Busy("Vehicle", 2000), Busy("Infantry", 1167), Busy("Infantry", 1167), Busy("Aircraft", 1333) };
			var spendable = ProdCapCA.Spendable(5667, 750);
			Assert.That(ProdCapCA.Short(true, Bank, 0, queues.Length, 1, spendable, 1000), Is.False, "before: one idle queue of any type stops the capacity test");

			var bank = ProdCapCA.Short(true, Bank, 0, queues.Length, 0, spendable, 1000);
			Assert.That(bank, Is.True);
			Assert.That(RichBankCA.Open(bank, false, true, 0), Is.True);
			Assert.That(RichBankCA.Wants(Cycle, queues), Is.EqualTo(new[] { "warfactory", "airpad", "barracks" }), "the type that spends the most per queue first");
		}

		[Test]
		public void AnIdleQueueOfTheSameTypeStopsOnlyThatType()
		{
			Assert.That(RichBankCA.Wants(Cycle, new[] { Busy("Vehicle", 2000), Idle("Vehicle"), Busy("Infantry", 1000) }), Is.EqualTo(new[] { "barracks" }));
			Assert.That(RichBankCA.Wants(Cycle, new[] { Idle("Vehicle"), Idle("Infantry") }), Is.Null);
			Assert.That(RichBankCA.Wants(Cycle, Array.Empty<RichBankCA.Queue>()), Is.Null, "the first building of a type is not this row's business");
		}

		[Test]
		public void EqualTypesKeepTheOrderOfTheCycle()
		{
			Assert.That(RichBankCA.Wants(Cycle, new[] { Busy("Vehicle", 1000), Busy("Infantry", 1000), Busy("Aircraft", 1000) }),
				Is.EqualTo(new[] { "airpad", "barracks", "warfactory" }));
		}

		[Test]
		public void OneStepAtATime()
		{
			Assert.That(RichBankCA.Open(true, false, true, 1), Is.False, "a production building is on its way");
			Assert.That(RichBankCA.Open(true, true, true, 0), Is.False, "the opening");
			Assert.That(RichBankCA.Open(true, false, false, 0), Is.False, "no economy growth");
			Assert.That(RichBankCA.Open(false, false, true, 0), Is.False, "the bank is not rich");
		}

		[Test]
		public void TheProducerStartsAheadOfTheFurtherRefineryAsAnS8Start()
		{
			var probe = new Probe();
			Assert.That(Pick(probe, "warfactory"), Is.EqualTo(new BaseBuildPick("warfactory", BaseBuildStage.S8ProductionCycle, "warfactory", 0)), "its test is not counted");
			Assert.That(probe.Asked, Is.EqualTo(new[] { ("warfactory", BaseBuildStage.S8ProductionCycle) }));
		}

		[Test]
		public void NothingIsSavedUpAndWithoutAWantTheRefineryIsFirst()
		{
			Assert.That(Pick(new Probe { Blocked = ["warfactory"] }, "warfactory"),
				Is.EqualTo(new BaseBuildPick("refinery", BaseBuildStage.S2ExpansionRefinery, "refinery", 1)), "same visit, and the refinery keeps its own stage");
			Assert.That(Pick(new Probe()), Is.EqualTo(new BaseBuildPick("refinery", BaseBuildStage.S2ExpansionRefinery, "refinery", 1)));
		}

		// S8 as PipelineProductionCycleStage walks it: the wants first, then every other type unless the row alone opened the stage.
		static IEnumerable<string> CycleStage(BaseBuildSnapshot s, params string[] others)
		{
			foreach (var name in s.RichProducers)
				yield return name;

			if (!s.RichOpen)
				foreach (var name in others)
					yield return name;
		}

		[Test]
		public void RefineryOneAndTwoNeverYield()
		{
			Assert.That(RichBankCA.RefineryYields(0, false), Is.False, "the first refinery");
			Assert.That(RichBankCA.RefineryYields(1, false), Is.False, "the second: one stands or is queued");
			Assert.That(RichBankCA.RefineryYields(2, false), Is.True, "the third");
			Assert.That(RichBankCA.RefineryYields(3, false), Is.True, "game 11, t6423: the fourth, on served land");
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.RichBank01.cs"),
				Does.Contain("RichBankCA.RefineryYields(baseBuilder.RefineryCountWithQueued(), law == null || law.ReachedFieldUnserved("), "standing + queued, read in this row");
		}

		[Test]
		public void TheRefineryOfAReachedFieldWithoutOneNeverYields()
		{
			Assert.That(RichBankCA.RefineryYields(3, true), Is.False);
			Assert.That(RichBankCA.RefineryYields(9, true), Is.False);
			Assert.That(Source("mods/CA/Traits/BotModules/IBotExpansionTargetProvider.cs"), Does.Contain("bool ReachedFieldUnserved(uint producerId) => true;"), "unknown = it does not yield");

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.RichBank01.cs");
			Assert.That(planner, Does.Contain("foreach (var i in keptClaimOrder)"));
			Assert.That(planner, Does.Contain("if (RefineryFirstOpen(i, tick))\n\t\t\t\t\treturn true;"));
			Assert.That(planner, Does.Contain("return served == 0;"), "no open field known = it does not yield");
			Assert.That(planner, Does.Not.Contain("RefineryFirstArmed").And.Not.Contain("refineryFirstAnchors"), "not through the switch of another row");
		}

		[Test]
		public void AnOpenCycleKeepsEveryOffer()
		{
			// CycleOpen(source, capacityShort, tierLine, bank)
			Assert.That(RichBankCA.CycleOpen(true, false, 5000, 18784), Is.True, "the bank is at the tier line");
			Assert.That(RichBankCA.CycleOpen(true, true, 0, 18784), Is.True, "PROD-CAP-01 opened it");
			Assert.That(RichBankCA.CycleOpen(false, false, 5000, 18784), Is.False, "no trigger");
			Assert.That(RichBankCA.CycleOpen(true, false, 20000, 18784), Is.False, "below the tier line");
			Assert.That(RichBankCA.CycleOpen(true, false, 0, 18784), Is.False, "no tier line");

			var probe = new Probe { Blocked = ["warfactory"] };
			var s = new BaseBuildSnapshot { Bank = (int)Bank, TierLine = 5000, RichProducers = ["warfactory"] };
			s.StageSource = stage => stage == BaseBuildStage.S8ProductionCycle ? CycleStage(s, "airpad", "barracks") : null;
			Assert.That(BaseBuildPlanCA.Plan(s, probe, new MersenneTwister(1)), Is.EqualTo(new BaseBuildPick("airpad", BaseBuildStage.S8ProductionCycle, "airpad", 2)));

			var cycle = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01Cycle.cs");
			Assert.That(cycle, Does.Contain("if (richBankLift)\n\t\t\t\tyield break;"));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.RichBank01.cs"),
				Does.Contain("&& !RichBankCA.CycleOpen(CycleOn || SustainedActive || prodCapShortSweep, s.ProdCapShort, s.TierLine, s.Bank)\n"), "the lift needs a closed cycle");
		}

		[Test]
		public void TheLiftMovesNoStageAndAWantThatCannotStartWithholdsNothing()
		{
			// The ordinary cycle is closed (below the tier line), sustained cash is on and the S8 offer holds S9 back when it counts.
			var probe = new Probe { Blocked = ["passive", "warfactory"] };
			var s = new BaseBuildSnapshot { Bank = (int)Bank, TierLine = 20000, S8CashHold = true, S8HoldMaxTicks = 1000, RichProducers = ["warfactory"], RichOpen = true };
			s.StageSource = stage => stage switch
			{
				BaseBuildStage.S6PassiveIncome => ["passive"],
				BaseBuildStage.S8ProductionCycle => CycleStage(s, "airpad"),
				BaseBuildStage.S9ExtraDefence => ["turret"],
				_ => null
			};

			Assert.That(BaseBuildPlanCA.Plan(s, probe, new MersenneTwister(1)), Is.EqualTo(new BaseBuildPick("turret", BaseBuildStage.S9ExtraDefence, "turret", 2)));
			Assert.That(probe.Asked, Is.EqualTo(new[] { ("passive", BaseBuildStage.S6PassiveIncome), ("warfactory", BaseBuildStage.S8ProductionCycle), ("turret", BaseBuildStage.S9ExtraDefence) }),
				"S8 keeps its place and offers the want alone");
			Assert.That(s.S8CashBlocked, Is.Null, "no cash hold");

			s.SustainedActive = true;
			Assert.That(BaseBuildPlanCA.Plan(s, new Probe { Blocked = ["passive", "warfactory"] }, new MersenneTwister(1)).Name, Is.EqualTo("turret"), "nor the hold of a sustained cycle");
		}

		[Test]
		public void WantsThatCannotStartUseUpNoTests()
		{
			var wants = Enumerable.Range(0, BaseBuildPlanCA.MaxFeasibilityTests + 1).Select(i => "want" + i).ToArray();
			Assert.That(Pick(new Probe { Blocked = wants }, wants), Is.EqualTo(new BaseBuildPick("refinery", BaseBuildStage.S2ExpansionRefinery, "refinery", 1)));
		}

		[Test]
		public void OnlyTheZoneDemandRefineryYields()
		{
			var stages = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01Stages.cs");
			Assert.That(stages.Split("snapshot.RichSlot = true;").Length - 1, Is.EqualTo(1));
			var zone = stages.IndexOf("else if (ZoneDemandAtS2(law))", StringComparison.Ordinal);
			Assert.That(zone, Is.GreaterThan(stages.IndexOf("yield return dueRefinery.Name;", StringComparison.Ordinal)), "the refinery of a reached field stays first");
			Assert.That(stages.IndexOf("snapshot.RichSlot = true;", StringComparison.Ordinal), Is.GreaterThan(zone));
			Assert.That(stages.IndexOf("snapshot.RichSlot = true;", StringComparison.Ordinal), Is.LessThan(stages.IndexOf("RefFirstServiceS2Row(queue, \"no_demand\");", StringComparison.Ordinal)));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.RefFirstService01.cs"),
				Does.Not.Contain("RichBank"), "REFINERY-BEFORE-TECH-01 keeps its hold: it waits for the first refinery of a field");
		}

		[Test]
		public void TheScanSeesEveryUnitQueueAndTheRowIsOffInCode()
		{
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.ProdCap01.cs"),
				Does.Contain("var item = q.Trait.CurrentItem();\n\t\t\t\t\tRichBankNote(q.Trait, item);\n\t\t\t\t\tif (item == null)"));
			Assert.That(AblationIds.RichBank01, Is.EqualTo("rich_bank_production_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().RichBankProduction, Is.False);

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai.Split("\n\t\tRichBankProduction: true\n").Length - 1, Is.EqualTo(1), "armed once");
			var arm = ai.IndexOf("\n\t\tRichBankProduction: true\n", StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(ai.IndexOf("\n\tBaseBuilderBotModuleCA@generic:", StringComparison.Ordinal)));
			Assert.That(arm, Is.LessThan(ai.IndexOf("\n\tBaseBuilderBotModuleCA@classic:", StringComparison.Ordinal)));
		}
	}
}
