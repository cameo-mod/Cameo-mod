#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BQ-ORDER-01 (USER 12-18, PT1217_USER_VS_BOT_01 rows 1-2; row bq_order_01): a wanted production building goes ahead of the crawl link in the Building queue. Pure tests of BqOrderCA /
	// BqOrderMachine and source pins of the wiring (the pinned planner lines stay as they were).
	[TestFixture]
	public sealed class BqOrder01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";

		[Test]
		public void OnlyTheLinkLeavesTheWants()
		{
			var wants = PlannerWantsCA.Order("tech", "turret", "nuke");
			var kept = BqOrderCA.WithoutLink(wants, "nuke", "tech", "turret");
			Assert.That(kept, Is.EqualTo(new[] { "tech", "turret" }));
		}

		[Test]
		public void ALinkThatIsAlsoTheFrontDefenceOrThePrerequisiteStays()
		{
			Assert.That(BqOrderCA.WithoutLink(PlannerWantsCA.Order(null, "pillbox", "pillbox"), "pillbox", null, "pillbox"), Is.EqualTo(new[] { "pillbox" }));
			Assert.That(BqOrderCA.WithoutLink(PlannerWantsCA.Order("radar", null, "radar"), "radar", "radar", null), Is.EqualTo(new[] { "radar" }));
			Assert.That(BqOrderCA.WithoutLink(PlannerWantsCA.Order(null, null, null), null, null, null), Is.Empty);
		}

		[Test]
		public void TheWantIsTheFirstBarracksOfTheOpeningOrSurplusWithNothingInFlight()
		{
			Assert.That(BqOrderCA.ProductionWanted(true, 0, true, false, 0), Is.True, "opening, no barracks, one buildable");
			Assert.That(BqOrderCA.ProductionWanted(true, 1, true, false, 0), Is.False, "a barracks is owned or queued");
			Assert.That(BqOrderCA.ProductionWanted(true, 0, false, false, 0), Is.False, "no barracks buildable (a faction without one)");
			Assert.That(BqOrderCA.ProductionWanted(false, 0, true, false, 0), Is.False, "the opening is over: only Surplus asks");
			Assert.That(BqOrderCA.ProductionWanted(false, 3, false, true, 0), Is.True, "Surplus, nothing in flight");
			Assert.That(BqOrderCA.ProductionWanted(false, 3, false, true, 1), Is.False, "a production building is already in flight");
		}

		[Test]
		public void TheHoldHoldsWhileTheWantLastsAndDecaysAtTheWindow()
		{
			var m = new BqOrderMachine();
			Assert.That(m.Step(100, true, 1200), Is.True, "the first read holds (no time has passed)");
			var now = 100;
			var held = true;
			while (held && now < 100 + 5000)
			{
				now += 100;
				held = m.Step(now, true, 1200);
			}

			Assert.That(held, Is.False, "the window is spent");
			Assert.That(m.Spent, Is.True);
			Assert.That(now - 100, Is.InRange(1200, 1300), "spent at the learned window, not before");
			Assert.That(m.Step(now + 100, true, 1200), Is.False, "stays spent while the same want lasts");
		}

		[Test]
		public void AStartEndsTheHoldAndTheNextWantGetsAFreshWindow()
		{
			var m = new BqOrderMachine();
			m.Step(0, true, 600);
			for (var t = 100; t <= 800; t += 100)
				m.Step(t, true, 600);
			Assert.That(m.Spent, Is.True);

			Assert.That(m.Step(900, false, 600), Is.False, "production in flight: no want");
			Assert.That(m.Spent, Is.False, "the spent flag resets with the want");
			Assert.That(m.HeldTicks, Is.EqualTo(0));
			Assert.That(m.Step(1000, true, 600), Is.True, "a new want holds again");
		}

		[Test]
		public void ASparseReadCannotSpendTheWindowInOneStep()
		{
			var m = new BqOrderMachine();
			m.Step(0, true, 1200);
			Assert.That(m.Step(100000, true, 1200), Is.True, "one huge gap counts at most MaxStepTicks");
			Assert.That(m.HeldTicks, Is.EqualTo(BqOrderCA.MaxStepTicks));
		}

		[Test]
		public void TheWindowIsClampedToItsBounds()
		{
			var m = new BqOrderMachine();
			m.Step(0, true, 1);
			m.Step(100, true, 1);
			m.Step(200, true, 1);
			Assert.That(m.Spent, Is.False, "a window below the bound reads as the minimum (300)");
			Assert.That(m.Step(300, true, 1), Is.False);
			Assert.That(m.Spent, Is.True);
		}

		[Test]
		public void TheRowIsOffInCodeArmedOnceInGenericAndRegistered()
		{
			Assert.That(AblationIds.BqOrder01, Is.EqualTo("bq_order_01"));
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("public readonly bool BqOrder = false;"));
			Assert.That(bb, Does.Contain("public bool BqOrderArmed => Info.BqOrder && switchesActive;"));
			Assert.That(bb, Does.Contain("public readonly int BqOrderWindowTicks = 1200;"));
			Assert.That(bb, Does.Contain("public readonly BqOrderMachine BqOrderMachine = new();"));

			var glue = Source(Logic + "BaseBuilderQueueManagerCA.BqOrder01.cs");
			Assert.That(glue, Does.Contain("bool BqOrderOn => baseBuilder.BqOrderArmed && PipelineOn && !ablateBqOrder.Off(player, AblationIds.BqOrder01);"));
			Assert.That(glue, Does.Contain("if (!BqOrderOn || s.DefenceQueue)"), "no hold on a defence queue or with the row off");
			Assert.That(glue, Does.Contain("BqOrderCA.WindowKnob"));
			Assert.That(glue, Does.Contain("surplus = pending == 0 && !(econUnitBuilder != null && econUnitBuilder.IdleAtLimit) && EconGrowthOpen()"), "no Surplus want, so no lift, at the unit cap (PROD-CAP capBlocks)");
			foreach (var banned in new[] { "ProductionCashReserve", "BuildingReserve", "Random", "PowerTypes" })
				Assert.That(glue, Does.Not.Contain(banned), banned);

			var ai = Source("packaging/ai.yaml");
			var generic = ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			const string ArmLine = "\t\tBqOrder: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(generic));
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("    bb.bq_order_window_ticks:\n        rank: 345\n"));
			Assert.That(registry, Does.Contain("bounds: min=300,max=3000,safety_floor=300,unit=ticks\n        prior: 1200"), "the bounds are the code clamps");
		}

		[Test]
		public void TheHooksAreSeparateLinesAndThePinnedPlannerLinesAreUntouched()
		{
			var stages = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01Stages.cs");
			Assert.That(stages, Does.Contain("? PlannerWantsCA.Order(null, law.WantedFrontDefence, law.WantedLinkBuilding)"));
			Assert.That(stages, Does.Contain(": PlannerWantsCA.Order(law.WantedMcvPrerequisite, law.WantedFrontDefence, law.WantedLinkBuilding);"));
			Assert.That(stages, Does.Contain("wants = BqOrderWants(wants, law);"));
			Assert.That(stages.IndexOf("wants = BqOrderWants(wants, law);", StringComparison.Ordinal), Is.GreaterThan(stages.IndexOf("var wants = McvStartOn", StringComparison.Ordinal)));
			Assert.That(stages.IndexOf("wants = BqOrderWants(wants, law);", StringComparison.Ordinal), Is.LessThan(stages.IndexOf("foreach (var want in wants)", StringComparison.Ordinal)));

			var pipeline = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("s.ProdCapShort = ProdCapShort(s);"));
			Assert.That(pipeline.IndexOf("BqOrderUpdate(s, buildable, law);", StringComparison.Ordinal), Is.GreaterThan(pipeline.IndexOf("s.OpeningActive = true;", StringComparison.Ordinal)),
				"read after the opening is set up");

			var cycle = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01Cycle.cs");
			Assert.That(cycle, Does.Contain("if (!(CycleOn || SustainedActive || prodCapShortSweep) || playerBuildings == null)"));
		}
	}
}
