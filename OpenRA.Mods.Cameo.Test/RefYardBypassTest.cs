#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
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
using V = OpenRA.Mods.CA.Traits.RefineryFieldGateCA.EconomyVerdict;
using Y = OpenRA.Mods.CA.Traits.RefineryFieldGateCA.YardState;

namespace OpenRA.Mods.Cameo.Test
{
	// REF-YARD-01 (RCA-R03, game P0-PT-R3-6V6-S100775, seat_6 ra1_soviets: 8 refineries before the first war factory at 14776; seat_7 japan: 10 refineries, war factory 9161
	// even in J3). The economy rung's bypass for "a yard with no refinery within 14 cells" held for the MAIN yard for good (seat_6: yard 18,95, ref1 21,109 = 14.3 cells; ref2
	// claimed on 11,70), so every refinery skipped ref1 -> war factory -> ref2, the interval and the first-copy yield, and pipeline stage S2 (above S3 Opening) kept yielding refineries.
	// With the row ref_yard_fix on, the bypass belongs to an EXPANSION yard only; the main yard keeps only the very first refinery ahead of the opening. Off (code default, classic) = the old rule.
	[TestFixture]
	public sealed class RefYardBypassTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";
		const long Main = 10;

		[Test]
		public void TheMainYardIsNeverAnExpansionYardWhateverItsRefineries()
		{
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved([new Y(Main, false)], Main), Is.False, "one yard: the main yard, unserved by its first refineries (seat_6)");
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved([new Y(Main, true)], Main), Is.False);
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved([], Main), Is.False, "no yard, no bypass");
		}

		[Test]
		public void AnUnservedExpansionYardKeepsTheBypassWhateverTheListOrder()
		{
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved([new Y(Main, true), new Y(55, false)], Main), Is.True, "the second yard has no refinery yet");
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved([new Y(55, false), new Y(Main, true)], Main), Is.True, "the main yard is named by its id, not by its place in the list");
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved([new Y(Main, true), new Y(55, true)], Main), Is.False, "both served");
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved([new Y(55, true), new Y(Main, false)], Main), Is.False, "only the main yard is unserved: no bypass");
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved([new Y(Main, false), new Y(55, true), new Y(70, false)], Main), Is.True, "a third yard counts too");
		}

		[Test]
		public void TheMainYardIsTheFirstYardSeenAndStaysMainAfterItIsLost()
		{
			Assert.That(RefineryFieldGateCA.MainYardId([new Y(55, false), new Y(Main, true)], -1), Is.EqualTo(Main), "none known: the lowest id");
			Assert.That(RefineryFieldGateCA.MainYardId([], -1), Is.EqualTo(-1), "no yard yet");
			Assert.That(RefineryFieldGateCA.MainYardId([new Y(55, false)], Main), Is.EqualTo(Main), "the remembered main yard wins after it is lost (Haiku nit)");

			// The main yard is lost; the surviving expansion yard (id 55, no refinery in reach) keeps its bypass: its refinery is next.
			var survivors = new[] { new Y(55, false) };
			var main = RefineryFieldGateCA.MainYardId(survivors, Main);
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved(survivors, main), Is.True);
			Assert.That(RefineryFieldGateCA.YardWantsFirstRefinery(survivors, main, 3), Is.True);

			// Without the memory the lowest-id rule would have crowned it main and taken the bypass away: the memory is the fix.
			Assert.That(RefineryFieldGateCA.ExpansionYardUnserved(survivors, RefineryFieldGateCA.MainYardId(survivors, -1)), Is.False);
		}

		[Test]
		public void StageS2WantsTheFirstRefineryOfAnyYardThenOnlyAnExpansionYard()
		{
			Assert.That(RefineryFieldGateCA.YardWantsFirstRefinery([new Y(Main, false)], Main, 0), Is.True, "no refinery stands: the very first one goes first, as before");
			Assert.That(RefineryFieldGateCA.YardWantsFirstRefinery([new Y(Main, false)], Main, 1), Is.False, "one stands beyond the radius: the opening and S7 take over (R3 seat_6)");
			Assert.That(RefineryFieldGateCA.YardWantsFirstRefinery([new Y(Main, false)], Main, 5), Is.False);
			Assert.That(RefineryFieldGateCA.YardWantsFirstRefinery([new Y(Main, true), new Y(55, false)], Main, 3), Is.True, "a new yard: its refinery is next");
			Assert.That(RefineryFieldGateCA.YardWantsFirstRefinery([new Y(Main, true)], Main, 2), Is.False);
			Assert.That(RefineryFieldGateCA.YardWantsFirstRefinery([], Main, 0), Is.False);
		}

		[Test]
		public void WithTheRowOffTheOldRuleHoldsForEveryYard()
		{
			// The module calls AnyYardUnserved for both the economy rung and S2 while RefYardFixArmed is false: any live yard without a refinery in reach, the main yard included.
			Assert.That(RefineryFieldGateCA.AnyYardUnserved([new Y(Main, false)]), Is.True, "the old rule: the unserved main yard skips the gate");
			Assert.That(RefineryFieldGateCA.AnyYardUnserved([new Y(Main, true), new Y(55, false)]), Is.True);
			Assert.That(RefineryFieldGateCA.AnyYardUnserved([new Y(Main, true), new Y(55, true)]), Is.False);
			Assert.That(RefineryFieldGateCA.AnyYardUnserved([]), Is.False);

			// ... and through the rung: the old input Allow at tick 1864 (ref3 queued instead of the war factory), exactly the recorded R3 behaviour.
			Assert.That(RefineryFieldGateCA.Economy(true, 2, RefineryFieldGateCA.AnyYardUnserved([new Y(100, false)]), true, false, false, 1864, 1852, 1500, false, -1, 1500), Is.EqualTo(V.Allow));
		}

		[Test]
		public void TheMainYardOutsideTheRadiusOfItsFirstRefineryWaitsForTheFirstWarFactory()
		{
			// R3 seat_6: ref1 placed at 1084, no war factory owned or queued, one yard, served = false (21,109 is 14.3 cells from 18,95). Hard: wait 1500 after the first refinery stood.
			var yards = new[] { new Y(100, false) };
			var expansion = RefineryFieldGateCA.ExpansionYardUnserved(yards, RefineryFieldGateCA.MainYardId(yards, -1));
			for (var now = 1100; now < 1084 + 1500; now += 25)
				Assert.That(RefineryFieldGateCA.Economy(true, 2, expansion, true, false, false, now, 1084, 1500, false, -1, 1500), Is.EqualTo(V.WaitFactory),
					"ref3 waits for the war factory at tick " + now);

			// The wait still never deadlocks: released 1500 ticks after the first refinery stood, or once the war factory is queued.
			Assert.That(RefineryFieldGateCA.Economy(true, 2, expansion, true, false, true, 2700, 1084, 1500, false, -1, 1500), Is.EqualTo(V.Allow));
			Assert.That(RefineryFieldGateCA.Economy(true, 2, expansion, true, true, false, 1900, 1852, 1500, false, -1, 1500), Is.EqualTo(V.WaitInterval), "war factory queued: the interval paces the next refinery");
		}

		[Test]
		public void AnExpansionYardStillGetsItsRefineryBeforeTheWarFactoryWait()
		{
			var yards = new[] { new Y(100, true), new Y(400, false) };
			Assert.That(RefineryFieldGateCA.Economy(true, 3, RefineryFieldGateCA.ExpansionYardUnserved(yards, 100), true, false, false, 1000, 990, 1500, true, 1000, 1500), Is.EqualTo(V.Allow),
				"expansion refinery first, unchanged");
		}

		[Test]
		public void AMainYardChainOfRefineriesIsPacedUntilTheWarFactoryIsQueued()
		{
			// A pure walk of the R3 seat_6 timeline: every 25 ticks the rung is asked; a refinery is started whenever it answers Allow. The yard stays unserved throughout (every
			// claim lands beyond the radius), and no war factory is ever queued: the wait ends 1500 ticks after the first refinery stood and the chain is then interval-paced.
			var yards = new[] { new Y(100, false) };
			var expansion = RefineryFieldGateCA.ExpansionYardUnserved(yards, 100);
			var count = 1;
			var lastRise = 1084;
			var firstStood = 1084;
			var startedBeforeRelease = 0;
			var startedTotal = 0;
			for (var now = 1100; now < 6000; now += 25)
			{
				var released = RefineryFieldGateCA.FactoryWaitReleased(false, false, now, firstStood, 1500);
				var verdict = RefineryFieldGateCA.Economy(true, count, expansion, true, false, released, now, lastRise, 1500, false, -1, 1500);
				if (verdict != V.Allow)
					continue;

				count++;
				lastRise = now;
				startedTotal++;
				if (!released)
					startedBeforeRelease++;
			}

			Assert.That(startedBeforeRelease, Is.EqualTo(0), "no refinery starts while the war factory is awaited");
			Assert.That(startedTotal, Is.LessThanOrEqualTo(4), "after the release one refinery per interval, not one per visit (the old bypass started one per visit)");

			// The same walk with the old input: every visit Allow, the chain is unbounded.
			count = 1;
			lastRise = 1084;
			var old = 0;
			for (var now = 1100; now < 6000; now += 25)
				if (RefineryFieldGateCA.Economy(true, count, RefineryFieldGateCA.AnyYardUnserved(yards), true, false, false, now, lastRise, 1500, false, -1, 1500) == V.Allow)
				{
					count++;
					lastRise = now;
					old++;
				}

			Assert.That(old, Is.GreaterThan(100), "the old bypass never held");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedOnlyInTheGenericBlockAndHasItsAblationRow()
		{
			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool RefYardMainOnly = false;"), "off in code");
			Assert.That(module, Does.Contain("public bool RefYardFixArmed => Info.RefYardMainOnly && switchesActive && !ablateRefYardFix.Off(player, AblationIds.RefYardFix);"));
			Assert.That(AblationIds.RefYardFix, Is.EqualTo("ref_yard_fix"));

			var yaml = Source("packaging/ai.yaml");
			var generic = yaml.IndexOf("\tBaseBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			var classic = yaml.IndexOf("\tBaseBuilderBotModuleCA@classic:", StringComparison.Ordinal);
			var armed = yaml.IndexOf("RefYardMainOnly: true", StringComparison.Ordinal);
			Assert.That(generic, Is.GreaterThan(0));
			Assert.That(armed, Is.GreaterThan(generic), "armed in the generic block");
			Assert.That(armed, Is.LessThan(classic), "not in the classic block");
			Assert.That(yaml.IndexOf("RefYardMainOnly", armed + 1, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");
		}

		[Test]
		public void TheCallSitesGoThroughTheSwitchedPredicatesAndTheOffPathIsTheOldRule()
		{
			var qm = Source(Dir + "BaseBuilderQueueManagerCA.cs");
			Assert.That(qm, Does.Contain("var yardWithoutRefinery = count > 0 && baseBuilder.YardBypassesEconomyGate();"));
			Assert.That(qm, Does.Not.Contain("baseBuilder.YardWithoutRefinery()"));

			var stages = Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01Stages.cs");
			Assert.That(stages, Does.Contain("if (baseBuilder.YardWantsFirstRefinery())"));
			Assert.That(stages, Does.Not.Contain("baseBuilder.YardWithoutRefinery()"));

			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("yardStates.Add(new RefineryFieldGateCA.YardState(yard.ActorID, served));"));
			Assert.That(module, Does.Contain("mainYardId = RefineryFieldGateCA.MainYardId(yardStates, mainYardId);"));
			Assert.That(module, Does.Contain("public bool YardBypassesEconomyGate() => RefYardFixArmed ? RefineryFieldGateCA.ExpansionYardUnserved(YardStates(), mainYardId) : RefineryFieldGateCA.AnyYardUnserved(YardStates());"));
			Assert.That(module, Does.Contain("public bool YardWantsFirstRefinery() => RefYardFixArmed ? RefineryFieldGateCA.YardWantsFirstRefinery(YardStates(), mainYardId, AIUtils.CountActorByCommonName(RefineryBuildings)) : RefineryFieldGateCA.AnyYardUnserved(YardStates());"));
			Assert.That(module, Does.Not.Contain("public bool YardWithoutRefinery()"));
		}
	}
}
