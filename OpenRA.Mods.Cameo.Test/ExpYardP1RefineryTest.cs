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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using Step = OpenRA.Mods.CA.Traits.ExpYardP1RefineryCA.Step;
using Threat = OpenRA.Mods.CA.Traits.ExpYardP1RefineryCA.Threat;
using Want = OpenRA.Mods.CA.Traits.ExpYardP1RefineryCA.Want;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// EXP-FOLLOWUP-01 (c) (row exp_yard_p1_refinery; EXP_FOLLOWUP_01_RULING A1 + A2). Playtest E: 14 expansion yards, none with a refinery ordered; 7 stuck on
	/// picked_in_queue because the A6 full-price cash test dropped the pick. The yard's own refinery now starts at once (A1) and only a TRULY unsafe site holds it (A2).
	/// </summary>
	[TestFixture]
	public sealed class ExpYardP1RefineryTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// Armed, the yard wants its refinery, none queued, none prebuilt, no restart guard, producible, the engine admits it.
		static readonly Want Ready = new(true, true, false, false, false, true, true);

		// Providers present; an enemy group of 2000 seen inside the site radius (arrives now).
		static readonly Threat Strong = new(true, 0, 2000, true, 0, -1);

		[Test]
		public void LowCashStillStartsTheRefinery()
		{
			// Cash is no input of the want: the playtest seats deployed with a bank under 900 (9 of 14), and the engine pays as it goes.
			var quiet = ExpYardP1RefineryCA.TrulyUnsafe(new Threat(true, 0, 0, false, 0, -1), 0, 150, ExpYardP1RefineryCA.RefineryEtaTicks(750, 2000, 0, 2));
			Assert.That(quiet.Hold, Is.False);
			Assert.That(ExpYardP1RefineryCA.Decide(Ready, quiet), Is.EqualTo(Step.Start), "bank 0 still starts");

			// Low cash only lengthens the ETA the threat is measured against: 2000 short at 2 credits per tick = 1000 ticks, longer than the 750 build.
			Assert.That(ExpYardP1RefineryCA.RefineryEtaTicks(750, 2000, 0, 2), Is.EqualTo(1000));
			Assert.That(ExpYardP1RefineryCA.RefineryEtaTicks(750, 2000, 1500, 2), Is.EqualTo(750), "500 short covers in 250 ticks: the build time wins");
			Assert.That(ExpYardP1RefineryCA.RefineryEtaTicks(750, 2000, 5000, 2), Is.EqualTo(750), "the bank covers it");
			Assert.That(ExpYardP1RefineryCA.RefineryEtaTicks(750, 2000, 0, 0), Is.EqualTo(750), "no income measured: an unknown never lengthens the ETA");
			Assert.That(ExpYardP1RefineryCA.RefineryEtaTicks(750, 2001, 0, 2), Is.EqualTo(1001), "rounded up");
			Assert.That(ExpYardP1RefineryCA.RefineryEtaTicks(-5, -5, -5, -5), Is.Zero);
		}

		[Test]
		public void OnlyTheKeptChecksStopTheStart()
		{
			Assert.That(ExpYardP1RefineryCA.Wants(Ready), Is.True);
			Assert.That(ExpYardP1RefineryCA.Wants(Ready with { HandoffWanted = false }), Is.False, "no yard wants it (served, order out, no field)");
			Assert.That(ExpYardP1RefineryCA.Wants(Ready with { RefineryQueued = true }), Is.False, "one refinery per yard: its own is already in the queue");
			Assert.That(ExpYardP1RefineryCA.Wants(Ready with { PrebuiltElsewhere = true }), Is.False, "a demand already paid for it at another producer");
			Assert.That(ExpYardP1RefineryCA.Wants(Ready with { RestartGuarded = true }), Is.False, "a start that never reached the queue is not repeated every sweep");
			Assert.That(ExpYardP1RefineryCA.Wants(Ready with { Producible = false }), Is.False, "producibility stays");
			Assert.That(ExpYardP1RefineryCA.Wants(Ready with { EngineAdmits = false }), Is.False, "the engine's BuildLimit stays");
		}

		[Test]
		public void TrulyUnsafeHoldsOnlyWhenAllThreeHold()
		{
			// All three: 2000 seen in the radius, nothing defends, it is there now.
			var all = ExpYardP1RefineryCA.TrulyUnsafe(Strong, 0, 150, 750);
			Assert.That(all.Hold, Is.True);
			Assert.That(all.Reason, Is.EqualTo("truly_unsafe"));
			Assert.That((all.Enemy, all.Friendly, all.Eta, all.BuildEta), Is.EqualTo((2000, 0, 0, 750)), "the exp_ref_unsafe row values");
			Assert.That(ExpYardP1RefineryCA.Decide(Ready, all), Is.EqualTo(Step.Hold));

			// (1) false: a lone scout or one infantry unit is no threat.
			var scout = ExpYardP1RefineryCA.TrulyUnsafe(Strong with { VisibleEnemy = 100 }, 0, 150, 750);
			Assert.That(scout.Hold, Is.False);
			Assert.That(scout.Reason, Is.EqualTo("weak"));
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(Strong with { VisibleEnemy = ExpYardP1RefineryCA.MinThreatValue - 1 }, 0, 150, 750).Hold, Is.False);
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(Strong with { VisibleEnemy = ExpYardP1RefineryCA.MinThreatValue }, 0, 150, 750).Hold, Is.True);

			// (2) false: harassment the defences can handle. 2000 x 100 <= friendly x 150 from friendly 1334 on.
			var defended = ExpYardP1RefineryCA.TrulyUnsafe(Strong, 1334, 150, 750);
			Assert.That(defended.Hold, Is.False);
			Assert.That(defended.Reason, Is.EqualTo("defended"));
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(Strong, 1333, 150, 750).Hold, Is.True, "one credit short of the margin");
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(Strong, 1000, 200, 750).Hold, Is.False, "the margin is the learned engage margin, not a constant");
			Assert.That(ExpYardP1RefineryCA.Friendly(800, 0, 600), Is.EqualTo(1400), "standing cover and units plus the queued P2 defences that finish first");
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(Strong, ExpYardP1RefineryCA.Friendly(800, 0, 600), 150, 750).Hold, Is.False);

			// (3) false: a threat that is still far away (predicted to arrive after the refinery completes).
			var far = new Threat(true, 0, 0, false, 0, 1200);
			var late = ExpYardP1RefineryCA.TrulyUnsafe(far with { PredictedValue = 3000 }, 0, 150, 750);
			Assert.That(late.Hold, Is.False);
			Assert.That(late.Reason, Is.EqualTo("arrives_late"));
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(far with { PredictedValue = 3000, PredictedEta = 750 }, 0, 150, 750).Hold, Is.True, "arriving at completion counts");

			// A strong remembered region threat with no arrival (nothing seen in the radius, no prediction) is not proven.
			var remembered = ExpYardP1RefineryCA.TrulyUnsafe(new Threat(true, 5000, 0, false, 0, -1), 0, 150, 750);
			Assert.That(remembered.Hold, Is.False);
			Assert.That(remembered.Memory, Is.EqualTo(5000), "logged on the row");
		}

		[Test]
		public void ARememberedArmyPlusOneScoutInViewIsNoHold()
		{
			// (c3, review X2): strength and arrival must come from the same enemies. The remembered region army (5000) has no arrival time; the one unit in view
			// (300, under the floor) is all that arrives, and no prediction comes in.
			var v = ExpYardP1RefineryCA.TrulyUnsafe(new Threat(true, 5000, 300, true, 0, -1), 0, 150, 750);
			Assert.That(v.Hold, Is.False);
			Assert.That(v.Reason, Is.EqualTo("weak"));
			Assert.That(v.Enemy, Is.EqualTo(300), "the decision reads the arriving strength");
			Assert.That(v.Memory, Is.EqualTo(5000), "the remembered threat stays on the exp_ref_unsafe row as its own field");

			// The memory never raises the arriving strength: 2000 in view against a defended site is decided on 2000, however large the memory.
			var withMemory = ExpYardP1RefineryCA.TrulyUnsafe(Strong with { MemoryThreat = 50000 }, 1400, 150, 750);
			Assert.That(withMemory.Hold, Is.False, "2000 arriving vs 1400 x 1.5 = 2100 defended, whatever the memory says");
			Assert.That(withMemory.Enemy, Is.EqualTo(2000));
		}

		[Test]
		public void AlliedDefendersCountForTheSite()
		{
			// (c3, review X3): own and allied armed actors in the radius defend the site; an enemy counts only while seen.
			Assert.That(ExpYardP1RefineryCA.SideOf(true, false, false, false), Is.EqualTo(ExpYardP1RefineryCA.Side.Friendly), "own");
			Assert.That(ExpYardP1RefineryCA.SideOf(false, true, false, false), Is.EqualTo(ExpYardP1RefineryCA.Side.Friendly), "a team-mate's garrison");
			Assert.That(ExpYardP1RefineryCA.SideOf(false, false, true, true), Is.EqualTo(ExpYardP1RefineryCA.Side.Enemy));
			Assert.That(ExpYardP1RefineryCA.SideOf(false, false, true, false), Is.EqualTo(ExpYardP1RefineryCA.Side.None), "an enemy under fog is not seen");
			Assert.That(ExpYardP1RefineryCA.SideOf(false, false, false, true), Is.EqualTo(ExpYardP1RefineryCA.Side.None), "neutral");

			// A fresh yard with no own defences, an ally's 1400 in range: 2000 arriving is defended (2000 x 100 <= 1400 x 150).
			Assert.That(ExpYardP1RefineryCA.Friendly(0, 1400, 0), Is.EqualTo(1400));
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(Strong, ExpYardP1RefineryCA.Friendly(0, 1400, 0), 150, 750).Hold, Is.False);
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(Strong, ExpYardP1RefineryCA.Friendly(0, 0, 0), 150, 750).Hold, Is.True, "without the ally the same site holds");
			Assert.That(ExpYardP1RefineryCA.Friendly(500, 400, 300), Is.EqualTo(1200), "own + allied + queued");
		}

		[Test]
		public void PredictionsCountOnlyNearTheSiteAndBeforeCompletion()
		{
			var radiusSq = 12L * 12;
			var (value, eta) = ExpYardP1RefineryCA.FoldPredictions(new[]
			{
				(100L, 300, 1500), // near, arrives in time
				(100L, 900, 4000), // near, too late: its value does not count, its arrival is not the earliest
				(200L * 200, 10, 9000), // another asset: ignored
			}, radiusSq, 750);
			Assert.That((value, eta), Is.EqualTo((1500, 300)));

			Assert.That(ExpYardP1RefineryCA.FoldPredictions(Array.Empty<(long, int, int)>(), radiusSq, 750), Is.EqualTo((0, -1)));
			Assert.That(ExpYardP1RefineryCA.FoldPredictions(null, radiusSq, 750), Is.EqualTo((0, -1)));

			// The prediction's ETA was taken at PredictedAtTick: it shrinks with the ticks since.
			Assert.That(ExpYardP1RefineryCA.RemainingEta(600, 1000, 1250), Is.EqualTo(350));
			Assert.That(ExpYardP1RefineryCA.RemainingEta(600, 1000, 2000), Is.Zero);
			Assert.That(ExpYardP1RefineryCA.RemainingEta(600, 1000, 900), Is.EqualTo(600), "a clock before the prediction never adds time");

			// Arriving predicted strength plus what is seen is what the site faces.
			var v = ExpYardP1RefineryCA.TrulyUnsafe(new Threat(true, 0, 400, false, value, eta), 1000, 150, 750);
			Assert.That(v.Hold, Is.True, "400 seen + 1500 predicted = 1900 > 1000 x 1.5, arriving at 300 <= 750");
			Assert.That(v.Eta, Is.EqualTo(300));
		}

		[Test]
		public void AMissingProviderMeansTheThreatIsNotProvenAndNothingHolds()
		{
			var v = ExpYardP1RefineryCA.TrulyUnsafe(Strong with { ProvidersPresent = false, MemoryThreat = 50000, VisibleEnemy = 50000 }, 0, 150, 750);
			Assert.That(v.Hold, Is.False);
			Assert.That(v.Reason, Is.EqualTo("no_provider"));
			Assert.That(ExpYardP1RefineryCA.Decide(Ready, v), Is.EqualTo(Step.Start));
		}

		[Test]
		public void TheStartTakesTheSweepsStartOnASharedQueue()
		{
			// A shared queue (home yard and expansion on one queue) busy with a home building: the busy queue is no input, the refinery is appended at once.
			var step = ExpYardP1RefineryCA.Decide(Ready, ExpYardP1RefineryCA.NoHold);
			Assert.That(step, Is.EqualTo(Step.Start));
			Assert.That(ExpYardP1RefineryCA.OtherStartAllowed(step), Is.False, "no home-yard building starts on that queue in the same sweep");

			// A hold or a pass leaves the sweep to the ordinary path (the home base keeps building; the held refinery is not started by it).
			Assert.That(ExpYardP1RefineryCA.OtherStartAllowed(Step.Hold), Is.True);
			Assert.That(ExpYardP1RefineryCA.OtherStartAllowed(Step.Pass), Is.True);
		}

		[Test]
		public void TheSwitchOffChangesNothing()
		{
			var off = Ready with { Armed = false };
			Assert.That(ExpYardP1RefineryCA.Wants(off), Is.False);
			Assert.That(ExpYardP1RefineryCA.Decide(off, ExpYardP1RefineryCA.NoHold), Is.EqualTo(Step.Pass));
			Assert.That(ExpYardP1RefineryCA.Decide(off, ExpYardP1RefineryCA.TrulyUnsafe(Strong, 0, 150, 750)), Is.EqualTo(Step.Pass), "off never holds either");
			Assert.That(ExpYardP1RefineryCA.OtherStartAllowed(Step.Pass), Is.True);
			Assert.That(AblationIds.ExpYardP1Refinery, Is.EqualTo("exp_yard_p1_refinery"));
		}

		[Test]
		public void TheFractionRollRespectsTheA2HoldLikeS2AndS7()
		{
			// (c2): a refinery rolled by the S10 cap path or the classic roll for a yard under the A2 hold this sweep is skipped.
			Assert.That(ExpYardP1RefineryCA.RollHolds(true, true, true, true, false), Is.True, "held this sweep");
			Assert.That(ExpYardP1RefineryCA.RollHolds(true, true, true, false, true), Is.True, "the P1 start is in flight: no second refinery from the roll");

			// Everything else rolls as before.
			Assert.That(ExpYardP1RefineryCA.RollHolds(true, true, true, false, false), Is.False, "no hold, no start in flight");
			Assert.That(ExpYardP1RefineryCA.RollHolds(true, false, true, true, true), Is.False, "not a refinery");
			Assert.That(ExpYardP1RefineryCA.RollHolds(true, true, false, true, true), Is.False, "the yard no longer wants its refinery");
			Assert.That(ExpYardP1RefineryCA.RollHolds(false, true, true, true, true), Is.False, "switch off: the roll is unchanged");
		}

		[Test]
		public void FriendlyStrengthIsReadThroughTheSiteDefenceAccessorWhichIsValuedCostToday()
		{
			// ORCH K2: one allocator-owned accessor; until T4 it is the type's ValuedCost, for a standing (own or allied) actor and a queued item alike.
			var valued = new ValuedInfo();
			FieldLoader.LoadFieldOrProperty(valued, "Cost", "800");
			var turret = new ActorInfo("test_turret", new BuildingInfo(), valued);
			Assert.That(SiteDefenceValue.Friendly(turret), Is.EqualTo(800), "queued (committed)");
			Assert.That(SiteDefenceValue.Friendly(turret, null), Is.EqualTo(800));
			Assert.That(SiteDefenceValue.Friendly(new ActorInfo("test_free", new BuildingInfo())), Is.Zero, "no ValuedInfo = 0, as ValuedCost");
			Assert.That(SiteDefenceValue.Friendly(null), Is.Zero);

			// The EXP friendly sums (own, allied, queued) call only the accessor; ValuedCost stays for the enemy side and the refinery pick.
			var exp = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ExpYardP1.cs");
			// S19-R2: the queued item's value is collected with its predicted finish ("(finish, SiteDefenceValue.Friendly(") and summed later only if timely.
			Assert.That(Regex.Matches(exp, @"((own|allied) \+= |\(finish, )SiteDefenceValue\.Friendly\(").Count, Is.EqualTo(3));
			Assert.That(Regex.Matches(exp, @"(own|allied|sum) \+= ValuedCost\(").Count, Is.Zero);
		}

		[Test]
		public void ThePreStepRunsAfterTheRelocationHoldAndBeforeTheBusyTest()
		{
			var qm = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var tick = qm.Substring(qm.IndexOf("bool TickQueue(IBot bot, ProductionQueue queue)", StringComparison.Ordinal));
			var hold = tick.IndexOf("if (queue.Actor == baseBuilder.RelocationHoldConyard)", StringComparison.Ordinal);
			var hook = tick.IndexOf("if (ExpYardP1Refinery(bot, queue))\n\t\t\t\treturn true;", StringComparison.Ordinal);
			var busy = tick.IndexOf("var currentBuilding = queue.AllQueued().FirstOrDefault();", StringComparison.Ordinal);
			Assert.That(hold, Is.GreaterThanOrEqualTo(0));
			Assert.That(hook, Is.GreaterThan(hold));
			Assert.That(busy, Is.GreaterThan(hook));
		}
	}
}
