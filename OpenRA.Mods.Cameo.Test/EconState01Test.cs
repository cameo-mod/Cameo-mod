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

namespace OpenRA.Mods.Cameo.Test
{
	// PROD-FIX-01 (PT1213_PROD_AUDIT_01 a9f42804; USER 12-14: no cash gate, a state machine decides what to spend on; row econ_state_01).
	// Pure tests of EconStateCA / EconStateMachine and source pins of the wiring: S8 and S10 and the rescue's non-power picks start only in Surplus,
	// one start per Surplus; the B5 paygo bits are unchanged, so the S8 cash hold stays inert (Fable M8_CASHGATE_CENSUS G-rows).
	[TestFixture]
	public sealed class EconState01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";

		// window 750, dwell 250, grace 1500, surplus enter +250 / exit -250, starve enter 300 / exit 900
		static readonly EconStateCA.Policy P = new(750, 250, 1500, 250, 250, 300, 900);

		static EconStateCA.Result Start => new(EconState.Balanced, -1, null);

		static EconStateCA.Reading R(long rise, long income, bool busy, bool full = true) => new(full, rise, income, busy);

		[Test]
		public void NothingChangesBeforeAFullWindowOrBeforeTheGrace()
		{
			Assert.That(EconStateCA.Step(Start, P, R(5000, 5000, true, full: false), 3000).State, Is.EqualTo(EconState.Balanced));
			Assert.That(EconStateCA.Step(Start, P, R(5000, 5000, true), 1499).State, Is.EqualTo(EconState.Balanced));
			Assert.That(EconStateCA.Step(Start, P, R(0, 0, false), 1499).State, Is.EqualTo(EconState.Balanced), "no Starved inside the opening grace");
		}

		[Test]
		public void SurplusNeedsEveryQueueBusyAndARisingBank()
		{
			Assert.That(EconStateCA.Step(Start, P, R(250, 2000, true), 2000).State, Is.EqualTo(EconState.Surplus));
			Assert.That(EconStateCA.Step(Start, P, R(250, 2000, true), 2000).Reason, Is.EqualTo("bank_rising_queues_busy"));
			Assert.That(EconStateCA.Step(Start, P, R(249, 2000, true), 2000).State, Is.EqualTo(EconState.Balanced), "below the enter rise");
			Assert.That(EconStateCA.Step(Start, P, R(5000, 2000, false), 2000).State, Is.EqualTo(EconState.Balanced), "an idle queue can still spend: no growth");

			// a zero enter rise still needs a bank that rises (a flat bank at 0 is a cash-bound economy, not a surplus)
			var zero = P with { SurplusEnterRise = 0 };
			Assert.That(EconStateCA.Step(Start, zero, R(0, 2000, true), 2000).State, Is.EqualTo(EconState.Balanced));
			Assert.That(EconStateCA.Step(Start, zero, R(1, 2000, true), 2000).State, Is.EqualTo(EconState.Surplus));
		}

		[Test]
		public void StarvedHasHysteresisBetweenTheEnterAndTheExitIncome()
		{
			var starved = EconStateCA.Step(Start, P, R(0, 299, true), 2000);
			Assert.That(starved.State, Is.EqualTo(EconState.Starved));
			Assert.That(starved.Reason, Is.EqualTo("income_low"));

			// between 300 and 899 it stays Starved; at 900 it leaves
			Assert.That(EconStateCA.Step(starved, P, R(5000, 899, true), 3000).State, Is.EqualTo(EconState.Starved));
			Assert.That(EconStateCA.Step(starved, P, R(5000, 900, true), 3000).State, Is.EqualTo(EconState.Balanced));
			Assert.That(EconStateCA.Step(starved, P, R(5000, 900, true), 3000).Reason, Is.EqualTo("income_recovered"));

			// low income beats a rising bank
			Assert.That(EconStateCA.Step(Start, P, R(5000, 100, true), 2000).State, Is.EqualTo(EconState.Starved));

			// an exit below the enter is lifted to the enter (the clamp keeps the hysteresis)
			Assert.That((P with { StarveExitIncome = 100 }).Clamped().StarveExitIncome, Is.EqualTo(300));
		}

		[Test]
		public void TheDwellStopsAFlipFlop()
		{
			var surplus = EconStateCA.Step(Start, P, R(500, 2000, true), 2000);
			Assert.That(surplus.State, Is.EqualTo(EconState.Surplus));
			Assert.That(EconStateCA.Step(surplus, P, R(-5000, 2000, false), 2249).State, Is.EqualTo(EconState.Surplus), "inside the dwell");
			Assert.That(EconStateCA.Step(surplus, P, R(-5000, 2000, false), 2250).State, Is.EqualTo(EconState.Balanced));
		}

		[Test]
		public void SurplusLeavesOnAnIdleQueueADrainingBankOrLowIncome()
		{
			var surplus = new EconStateCA.Result(EconState.Surplus, 2000, "bank_rising_queues_busy");
			Assert.That(EconStateCA.Step(surplus, P, R(0, 2000, false), 3000).Reason, Is.EqualTo("queue_idle"));
			Assert.That(EconStateCA.Step(surplus, P, R(-251, 2000, true), 3000).Reason, Is.EqualTo("bank_draining"));
			Assert.That(EconStateCA.Step(surplus, P, R(-250, 2000, true), 3000).State, Is.EqualTo(EconState.Surplus), "inside the exit band");
			Assert.That(EconStateCA.Step(surplus, P, R(500, 100, true), 3000).State, Is.EqualTo(EconState.Starved));
		}

		[Test]
		public void OneGrowthStartPerSurplusThenBalancedUntilTheNextEvaluationAfterTheDwell()
		{
			var surplus = EconStateCA.Step(Start, P, R(500, 2000, true), 2000);
			var spent = EconStateCA.Spent(surplus, 2100);
			Assert.That(spent.State, Is.EqualTo(EconState.Balanced));
			Assert.That(spent.Reason, Is.EqualTo("growth_started"));
			Assert.That(EconStateCA.GrowthOpen(spent.State), Is.False, "no burst: the second start of the same sweep is held");
			Assert.That(EconStateCA.Step(spent, P, R(500, 2000, true), 2349).State, Is.EqualTo(EconState.Balanced), "the dwell after the spend");
			Assert.That(EconStateCA.Step(spent, P, R(500, 2000, true), 2350).State, Is.EqualTo(EconState.Surplus));

			// a spend outside Surplus changes nothing
			Assert.That(EconStateCA.Spent(Start, 2100), Is.EqualTo(Start));
		}

		[Test]
		public void OnlySurplusOpensGrowthAndOnlyS8AndS10AreHeld()
		{
			Assert.That(EconStateCA.GrowthOpen(EconState.Surplus), Is.True);
			Assert.That(EconStateCA.GrowthOpen(EconState.Balanced), Is.False);
			Assert.That(EconStateCA.GrowthOpen(EconState.Starved), Is.False);

			var closed = new BaseBuildSnapshot { EconGrowthOpen = false };
			var open = new BaseBuildSnapshot();
			foreach (BaseBuildStage stage in Enum.GetValues(typeof(BaseBuildStage)))
			{
				var growth = stage == BaseBuildStage.S8ProductionCycle || stage == BaseBuildStage.S10Fractions;
				Assert.That(BaseBuildPlanCA.EconHolds(stage, closed), Is.EqualTo(growth), stage.ToString());
				Assert.That(BaseBuildPlanCA.EconHolds(stage, open), Is.False, "the row off (default true) holds nothing");
			}
		}

		[Test]
		public void TheMachineReadsTheBankRiseAndTheIncomeOverTheWindow()
		{
			var m = new EconStateMachine();
			Assert.That(m.SampleDue(0), Is.True);
			var r = m.Sample(0, 1000, 0, true, 750);
			Assert.That(r.FullWindow, Is.False);
			for (var t = 25; t < 750; t += 25)
				Assert.That(m.Sample(t, 1000 + t, t * 2, true, 750).FullWindow, Is.False, t.ToString());

			Assert.That(m.SampleDue(749), Is.False, "the perf budget: at most one sample per 25 ticks");
			r = m.Sample(775, 1775, 1550, true, 750);
			Assert.That(r.FullWindow, Is.True);
			Assert.That(r.BankRise, Is.EqualTo(1775 - 1025), "the newest sample at least one window old is t=25");
			Assert.That(r.Income, Is.EqualTo(1550 - 50));

			// the ring keeps working past its size
			for (var t = 800; t < 800 + 25 * 300; t += 25)
				r = m.Sample(t, 5000, 9000, false, 3000);

			Assert.That(r.FullWindow, Is.True);
			Assert.That(r.BankRise, Is.EqualTo(0));
		}

		[Test]
		public void TheMachineStartsBalancedAndReportsEveryChange()
		{
			var m = new EconStateMachine();
			Assert.That(m.Current.State, Is.EqualTo(EconState.Balanced));
			Assert.That(m.Step(P, R(500, 2000, true), 2000), Is.True);
			Assert.That(m.Current.State, Is.EqualTo(EconState.Surplus));
			Assert.That(m.Step(P, R(500, 2000, true), 2100), Is.False);
			Assert.That(m.Spend(2100), Is.True);
			Assert.That(m.Spend(2101), Is.False);
		}

		[Test]
		public void ThePlannerAndTheRescueAskTheStateAndAGrowthStartSpendsIt()
		{
			var plan = Source(Logic + "BaseBuildPlanCA.cs");
			var hold = plan.IndexOf("if (stage == BaseBuildStage.S10Fractions && S8CashHoldActive(snapshot))\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			var econ = plan.IndexOf("if (EconHolds(stage, snapshot))\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			var tiers = plan.IndexOf("if (!BaseBuildTiersCA.Open(", econ, StringComparison.Ordinal);
			Assert.That(econ, Is.GreaterThan(hold), "the walk closes S8/S10 after the cash hold, before the tiers and before any candidate test");
			Assert.That(tiers, Is.GreaterThan(econ));
			Assert.That(Source(Logic + "BuildingPickArbiter.cs"), Does.Contain("refusals.Add(new BuildingRefusal(null, stage, BuildingReason.EconHold, RuleOf(stage, s, null)));"));

			var pipeline = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("EconGrowthOpen = EconGrowthOpen(),"));
			Assert.That(pipeline, Does.Contain("rescued = rescue != null && rescue.Value.Stage != BaseBuildStage.S2ExpansionRefinery;"));
			var admitted = pipeline.IndexOf("if (!AdmitPlanned(bot, queue, item))", StringComparison.Ordinal);
			var spent = pipeline.IndexOf("EconGrowthStarted(item, pickStage, rescued);", StringComparison.Ordinal);
			Assert.That(spent, Is.GreaterThan(admitted), "the token is spent only after the order went out (the planner's tests stay side-effect free)");

			var busy = Source(Logic + "BaseBuilderQueueManagerCA.QueueBusy01.cs");
			Assert.That(busy, Does.Contain("if (EconRescueHolds(n, want, snapshot))\n\t\t\t\t\treturn false;"));
			Assert.That(busy, Does.Contain("!snapshot.EconGrowthOpen && name != want && !baseBuilder.Info.PowerTypes.Contains(name);"), "outside Surplus only a power plant or the MCV prerequisite");
			Assert.That(busy, Does.Contain("otherGate ??= \"econ_hold\";"));

			var glue = Source(Logic + "BaseBuilderQueueManagerCA.EconState01.cs");
			Assert.That(glue, Does.Contain("if (!machine.SampleDue(now) || playerResources == null)\n\t\t\t\treturn;"), "one sample per SampleTicks, not per sweep");
			Assert.That(glue, Does.Contain("if (!EconStateOn || baseBuilder.Info.PowerTypes.Contains(started.Name))"), "a power plant never spends the token");
			foreach (var banned in new[] { "Random", "Stopwatch", "QueueOrder", "ProductionCashReserve", "BuildingReserve" })
				Assert.That(glue, Does.Not.Contain(banned), banned);
		}

		[Test]
		public void TheB5BitsAreUnchangedSoTheS8CashHoldStaysInert()
		{
			var armed = CashLedger.PaygoFor(false, false, false, true);
			Assert.That(CashLedger.Has(armed, BaseBuildStage.S8ProductionCycle), Is.True, "no A6 full-cost test comes back on S8");
			Assert.That(CashLedger.Has(armed, BaseBuildStage.S10Fractions), Is.True, "no A6 full-cost test comes back on S10");
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01.cs"), Does.Contain("S8CashHold = baseBuilder.S8CashHoldArmed && !baseBuilder.StageAdmissionB5On,"));
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInGenericWithItsOwnRowAndKnobs()
		{
			Assert.That(AblationIds.EconState01, Is.EqualTo("econ_state_01"));
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("public readonly bool EconState = false;"));
			Assert.That(bb, Does.Contain("public bool EconStateArmed => Info.EconState && switchesActive;"));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.EconState01.cs"),
				Does.Contain("bool EconStateOn => baseBuilder.EconStateArmed && PipelineOn && !ablateEconState.Off(player, AblationIds.EconState01);"));

			var ai = Source("packaging/ai.yaml");
			var generic = ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			const string ArmLine = "\t\tEconState: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(generic), "armed in the @generic block");
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");

			var registry = Source("packaging/learnables.yaml");
			foreach (var knob in new[] { EconStateCA.WindowKnob, EconStateCA.DwellKnob, EconStateCA.GraceKnob, EconStateCA.SurplusEnterKnob,
				EconStateCA.SurplusExitKnob, EconStateCA.StarveEnterKnob, EconStateCA.StarveExitKnob })
				Assert.That(registry, Does.Contain("    " + knob + ":\n"), knob);

			Assert.That(registry, Does.Contain("bounds: min=250,max=3000,safety_floor=250,unit=ticks\n        prior: 750"), "the window bounds are the code clamps");
		}
	}
}
