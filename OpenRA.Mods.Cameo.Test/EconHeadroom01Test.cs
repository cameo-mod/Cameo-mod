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
	// PROD-OPENER-01 (USER 12-18; Orchestrator design GO; row econ_headroom_01): the production headroom opens the economy state's Surplus. Pure tests of EconStateCA /
	// EconStateMachine (the 12-17 NW shape: bank high but flat, queues busy, income far above what the queues spend) and source pins of the wiring.
	[TestFixture]
	public sealed class EconHeadroom01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";

		// the PROD-FIX-01 priors plus the headroom: enter 1250 (USER 12-18: spend aggressively), exit 1000, pending weight 1000, own grace 0
		static readonly EconStateCA.Policy On = new(750, 250, 1500, 250, 250, 300, 900, 4500, 1250, 1000, 1000, 0);
		static readonly EconStateCA.Policy Off = new(750, 250, 1500, 250, 250, 300, 900, 4500);

		static EconStateCA.Result Start => new(EconState.Balanced, -1, null);

		// income and bank flat (rise 0), queues busy; supply and capacity are credits per window
		static EconStateCA.Reading R(long supply, long capacity, long income = 2000, bool busy = true, long rise = 0, bool full = true) =>
			new(full, rise, income, busy, 750, supply, capacity);

		[Test]
		public void TheNwShapeOpensSurplusWithHeadroomWhereTodayItDoesNot()
		{
			// bank flat at 15k (rise 0), every queue busy, supply 6000 against a capacity of 1500 (4x)
			var reading = R(6000, 1500);
			Assert.That(EconStateCA.Step(Start, Off, reading, 2000).State, Is.EqualTo(EconState.Balanced), "today: no bank rise, no Surplus");
			var next = EconStateCA.Step(Start, On, reading, 2000);
			Assert.That(next.State, Is.EqualTo(EconState.Surplus));
			Assert.That(next.Reason, Is.EqualTo("production_headroom"));
		}

		// Fable F1 on 0ac041a2: a window that meets both entries keeps the PROD-FIX-01 label, so its bank_draining exit and not headroom_lost applies.
		[Test]
		public void AWindowThatMeetsBothEntriesTakesTheClassicLabelFirst()
		{
			var both = R(6000, 1500, rise: 400);
			Assert.That(EconStateCA.Step(Start, Off, both, 2000).Reason, Is.EqualTo("bank_rising_queues_busy"), "row off: the classic entry");
			var next = EconStateCA.Step(Start, On, both, 2000);
			Assert.That(next.State, Is.EqualTo(EconState.Surplus));
			Assert.That(next.Reason, Is.EqualTo("bank_rising_queues_busy"), "row on: the same label, the headroom adds only openings");
			Assert.That(EconStateCA.Step(next, On, R(1400, 1500, rise: 400), 2500).State, Is.EqualTo(EconState.Surplus), "no headroom_lost for a bank-opened Surplus while the bank rises");
			Assert.That(EconStateCA.Step(Start, On, R(6000, 1500, rise: 100), 2000).Reason, Is.EqualTo("production_headroom"), "a rise under the entry value: the headroom opens");

			var econ = Source(Logic + "EconStateCA.cs");
			Assert.That(econ.IndexOf("Reason = \"bank_rising_queues_busy\" };", StringComparison.Ordinal), Is.LessThan(econ.IndexOf("Reason = HeadroomReason };", econ.IndexOf("\t\t\t\tdefault:\n", StringComparison.Ordinal), StringComparison.Ordinal)),
				"the classic entry is tested before the headroom in the Balanced case");
		}

		[Test]
		public void TheLogRowAndItsStateAreDevOnly()
		{
			var glue = Source(Logic + "BaseBuilderQueueManagerCA.EconHeadroom01.cs");
			foreach (var dev in new[] { "readonly BotDecisionReasonTracker econHeadroomLog", "econHeadroomTypeRates[q.Trait.Info.Type] =", "void EconHeadroomLogRow(" })
			{
				var at = glue.IndexOf(dev, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(0), dev);
				var open = glue.LastIndexOf("#if CAMEO_DEV_LOGGING", at, StringComparison.Ordinal);
				Assert.That(open, Is.GreaterThanOrEqualTo(0), dev);
				Assert.That(glue.IndexOf("#endif", open, StringComparison.Ordinal), Is.GreaterThan(at), dev + " sits inside the DEV block");
			}

			var econ = Source(Logic + "BaseBuilderQueueManagerCA.EconState01.cs");
			var call = econ.IndexOf("EconHeadroomLogRow(policy, reading, now);", StringComparison.Ordinal);
			var callOpen = econ.LastIndexOf("#if CAMEO_DEV_LOGGING", call, StringComparison.Ordinal);
			Assert.That(econ.IndexOf("#endif", callOpen, StringComparison.Ordinal), Is.GreaterThan(call), "the call sits inside the DEV block");
		}

		[Test]
		public void TheRatioDecidesAtTheEnterValue()
		{
			Assert.That(EconStateCA.Step(Start, On, R(1874, 1500), 2000).State, Is.EqualTo(EconState.Balanced), "1249 permille");
			Assert.That(EconStateCA.Step(Start, On, R(1875, 1500), 2000).State, Is.EqualTo(EconState.Surplus), "1250 permille");
		}

		[Test]
		public void NoHeadroomWithIdleQueuesStarvedIncomeNoCapacityOrNoFullWindow()
		{
			Assert.That(EconStateCA.Step(Start, On, R(6000, 1500, busy: false), 2000).State, Is.EqualTo(EconState.Balanced), "an idle queue is the unit builder's to fill first");
			Assert.That(EconStateCA.Step(Start, On, R(6000, 1500, income: 299), 2000).State, Is.EqualTo(EconState.Starved), "Starved keeps priority");
			Assert.That(EconStateCA.Step(Start, On, R(6000, 0), 2000).State, Is.EqualTo(EconState.Balanced), "no busy capacity measured: no reading");
			Assert.That(EconStateCA.Step(Start, On, R(6000, 1500, full: false), 2000).State, Is.EqualTo(EconState.Balanced));
		}

		[Test]
		public void TheHeadroomHasItsOwnEarlierGraceAndStillWaitsTheDwell()
		{
			Assert.That(EconStateCA.Step(Start, Off, R(6000, 1500), 800).State, Is.EqualTo(EconState.Balanced), "inside the general grace nothing changes without the row");
			Assert.That(EconStateCA.Step(Start, On, R(6000, 1500), 800).State, Is.EqualTo(EconState.Surplus), "the opening gets its next production building before tick 1500");

			var later = On with { HeadroomGraceTicks = 900 };
			Assert.That(EconStateCA.Step(Start, later, R(6000, 1500), 800).State, Is.EqualTo(EconState.Balanced), "the headroom grace is a learned tick");
			Assert.That(EconStateCA.Step(Start, later, R(6000, 1500), 900).State, Is.EqualTo(EconState.Surplus));

			var justChanged = new EconStateCA.Result(EconState.Balanced, 700, "growth_started", 700);
			Assert.That(EconStateCA.Step(justChanged, On, R(6000, 1500), 800).State, Is.EqualTo(EconState.Balanced), "dwell 250 not over");
			Assert.That(EconStateCA.Step(justChanged, On, R(6000, 1500), 950).State, Is.EqualTo(EconState.Surplus));
		}

		[Test]
		public void AHeadroomSurplusHoldsThroughItsOwnSpendingAndEndsWhenTheHeadroomIsLost()
		{
			var open = new EconStateCA.Result(EconState.Surplus, 2000, "production_headroom", 1000);
			var draining = R(2000, 1500, rise: -5000);
			Assert.That(EconStateCA.Step(open, On, draining, 2500).State, Is.EqualTo(EconState.Surplus), "1333 permille >= exit 1000: the bank falls because of the spending it asked for");
			var lost = EconStateCA.Step(open, On, R(1400, 1500, rise: -5000), 2500);
			Assert.That(lost.State, Is.EqualTo(EconState.Balanced));
			Assert.That(lost.Reason, Is.EqualTo("headroom_lost"));

			var plain = new EconStateCA.Result(EconState.Surplus, 2000, "bank_rising_queues_busy", 1000);
			Assert.That(EconStateCA.Step(plain, On, draining, 2500).Reason, Is.EqualTo("bank_draining"), "a Surplus the bank opened keeps its own exit");
			Assert.That(EconStateCA.Step(open, On, R(6000, 1500, busy: false), 2500).Reason, Is.EqualTo("queue_idle"));
			Assert.That(EconStateCA.Step(open, On, R(6000, 1500, income: 100), 2500).State, Is.EqualTo(EconState.Starved));
		}

		[Test]
		public void OneStartPerAdmissionAndAPendingProducerCountsOnce()
		{
			var spent = EconStateCA.Spent(new EconStateCA.Result(EconState.Surplus, 2000, "production_headroom", 1000), 2100);
			Assert.That(spent.State, Is.EqualTo(EconState.Balanced));
			Assert.That(EconStateCA.Step(spent, On, R(6000, 1500), 2200).State, Is.EqualTo(EconState.Balanced), "dwell: no burst");

			// supply 2000 per window (no bank): against 1500 of busy capacity it opens (1333 permille); with one production building in flight the expected capacity is 2250
			// (1500 + one average queue of 750) and it does not, so a building that is not up yet does not invite a second.
			var none = EconStateCA.Headroom(2000, 0, 750, new EconStateCA.HeadroomInput(2000, 2, 0, 1000, 1000));
			Assert.That(none, Is.EqualTo((2000L, 1500L)));
			Assert.That(EconStateCA.Step(Start, On, R(none.Supply, none.Capacity), 2000).State, Is.EqualTo(EconState.Surplus));
			var one = EconStateCA.Headroom(2000, 0, 750, new EconStateCA.HeadroomInput(2000, 2, 1, 1000, 1000));
			Assert.That(one.Capacity, Is.EqualTo(1500 + 750), "one pending producer = one more average queue");
			Assert.That(EconStateCA.Step(Start, On, R(one.Supply, one.Capacity), 2000).State, Is.EqualTo(EconState.Balanced), "a building already in flight stops the next admission");
		}

		[Test]
		public void TheHeadroomMathHandlesZeroInputsAndWeights()
		{
			Assert.That(EconStateCA.Headroom(5000, 9000, 750, default), Is.EqualTo((0L, 0L)), "no horizon = no reading");
			var noWeight = EconStateCA.Headroom(1000, 0, 750, new EconStateCA.HeadroomInput(2000, 2, 3, 1000, 0));
			Assert.That(noWeight.Capacity, Is.EqualTo(1500), "weight 0 ignores pending producers");
			var noBusy = EconStateCA.Headroom(1000, -500, 750, new EconStateCA.HeadroomInput(0, 0, 2, 1000, 1000));
			Assert.That(noBusy, Is.EqualTo((1000L, 0L)), "a negative bank is no supply and nothing busy gives no capacity");
		}

		[Test]
		public void TheClampsKeepTheValuesInsideTheirBoundsAndZeroMeansOff()
		{
			Assert.That(Off.Clamped().HeadroomEnterPermille, Is.EqualTo(0));
			Assert.That(Off.Clamped().HeadroomExitPermille, Is.EqualTo(0));
			var low = (On with { HeadroomEnterPermille = 200, HeadroomExitPermille = 9000, HeadroomPendingWeightPermille = 9000, HeadroomGraceTicks = 99999 }).Clamped();
			Assert.That(low.HeadroomEnterPermille, Is.EqualTo(EconStateCA.MinHeadroomEnter));
			Assert.That(low.HeadroomExitPermille, Is.EqualTo(EconStateCA.MinHeadroomEnter), "the exit never exceeds the enter value");
			Assert.That(low.HeadroomPendingWeightPermille, Is.EqualTo(EconStateCA.MaxHeadroomPendingWeight));
			Assert.That(low.HeadroomGraceTicks, Is.EqualTo(EconStateCA.MaxHeadroomGrace));
			Assert.That((On with { HeadroomEnterPermille = 99999 }).Clamped().HeadroomEnterPermille, Is.EqualTo(EconStateCA.MaxHeadroomEnter));
		}

		[Test]
		public void TheMachineBuildsTheHeadroomReadingFromItsSamples()
		{
			var machine = new EconStateMachine();
			var input = new EconStateCA.HeadroomInput(2000, 2, 0, 1000, 1000);
			machine.Sample(0, 15000, 0, true, 750, input);
			var reading = machine.Sample(750, 15000, 3000, true, 750, input);
			Assert.That(reading.FullWindow, Is.True);
			Assert.That(reading.BankRise, Is.EqualTo(0));
			Assert.That(reading.Income, Is.EqualTo(3000));
			Assert.That(reading.HeadroomCapacity, Is.EqualTo(1500));
			Assert.That(reading.HeadroomSupply, Is.EqualTo(3000 + 15000 * 750 / 1000));
			Assert.That(EconStateCA.HeadroomOpens(On.Clamped(), reading, 750), Is.True);
			Assert.That(machine.Sample(800, 15000, 3100, true, 750).HeadroomSupply, Is.EqualTo(0), "no input = no reading, so the row off changes no Reading field");
		}

		[Test]
		public void TheRowIsOffInCodeArmedOnceInGenericAndRegistered()
		{
			Assert.That(AblationIds.EconHeadroom01, Is.EqualTo("econ_headroom_01"));
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("public readonly bool EconHeadroom = false;"));
			Assert.That(bb, Does.Contain("public bool EconHeadroomArmed => Info.EconHeadroom && switchesActive;"));
			Assert.That(bb, Does.Contain("public readonly int EconHeadroomEnterPermille = 1250;"));
			Assert.That(bb, Does.Contain("public readonly int EconHeadroomExitPermille = 1000;"));
			Assert.That(bb, Does.Contain("public readonly int EconHeadroomPendingWeightPermille = 1000;"));
			Assert.That(bb, Does.Contain("public readonly int EconHeadroomGraceTicks = 0;"));

			var glue = Source(Logic + "BaseBuilderQueueManagerCA.EconHeadroom01.cs");
			Assert.That(glue, Does.Contain("bool EconHeadroomOn => EconStateOn && baseBuilder.EconHeadroomArmed && !ablateEconHeadroom.Off(player, AblationIds.EconHeadroom01);"));
			Assert.That(glue, Does.Contain("ProdCapCA.RateMilli(item.TotalCost, QueueForecastCA.TotalTicks(q.Trait, item))"), "one rate definition with PROD-CAP-01");
			Assert.That(glue, Does.Contain("ProdCapCA.HorizonKnob"), "the bank horizon is the prod_cap knob");
			foreach (var banned in new[] { "QueueOrder", "ProductionCashReserve", "BuildingReserve", "Random" })
				Assert.That(glue, Does.Not.Contain(banned), banned);

			var econ = Source(Logic + "BaseBuilderQueueManagerCA.EconState01.cs");
			Assert.That(econ, Does.Contain("busy, policy.WindowTicks, EconHeadroomRead(policy));"), "read inside the one economy sample, no extra scan");
			Assert.That(econ, Does.Contain("EconHeadroomLogRow(policy, reading, now);"));

			var ai = Source("packaging/ai.yaml");
			var generic = ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			const string ArmLine = "\t\tEconHeadroom: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(generic));
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("    bb.prod_headroom_enter_permille:\n        rank: 341\n"));
			Assert.That(registry, Does.Contain("    bb.prod_headroom_exit_permille:\n        rank: 342\n"));
			Assert.That(registry, Does.Contain("    bb.prod_headroom_pending_weight_permille:\n        rank: 343\n"));
			Assert.That(registry, Does.Contain("    bb.prod_headroom_grace_ticks:\n        rank: 344\n"));
			Assert.That(registry, Does.Contain("bounds: min=1000,max=4000,safety_floor=1000,unit=permille\n        prior: 1250"), "the enter bounds are the code clamps");
		}
	}
}
