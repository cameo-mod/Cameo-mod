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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL FULL COMMIT S2-d (audit triage item 14, review R_CRAWL_S2B N4): a repeated own-queue refusal is starvation, not progress. The pure account and its wiring (source text).
	[TestFixture]
	public sealed class CrawlStarveClockTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		[Test]
		public void ARefusedPlanFreezesTheClockForTheHeldTicksOnly()
		{
			var clock = new CrawlStarveClock();

			// The first refused plan of a run charges nothing: the ticks before it ran the clock.
			Assert.That(clock.Freeze(7, 1000, 1250, 600), Is.EqualTo(1000));
			Assert.That(clock.Used, Is.EqualTo(0));

			// The next refused plan moves the no-progress start by the held ticks: the stall age stays what it was.
			Assert.That(clock.Freeze(7, 1000, 1500, 600), Is.EqualTo(1250));
			Assert.That(clock.Used, Is.EqualTo(250));
			Assert.That(clock.Starved(7, 600), Is.False);
		}

		[Test]
		public void ARepeatedRefusalRunsOutOfBudgetAndThenTheClockRuns()
		{
			var clock = new CrawlStarveClock();
			var progress = 0;
			for (var tick = 0; tick <= 1000; tick += 250)
				progress = clock.Freeze(3, progress, tick, 600);

			// 4 held intervals of 250 = 1000 ticks, the budget pays for 600: the clock ran for the other 400.
			Assert.That(clock.Used, Is.EqualTo(600));
			Assert.That(progress, Is.EqualTo(600));
			Assert.That(clock.Starved(3, 600), Is.True);

			// From here every held tick runs the clock.
			Assert.That(clock.Freeze(3, progress, 1250, 600), Is.EqualTo(600));
			Assert.That(clock.Starved(4, 600), Is.False, "the account is the committed goal's only");
			Assert.That(clock.Starved(3, 0), Is.False, "no budget, no starvation verdict");
		}

		[Test]
		public void AnAcceptedClaimGivesNoBudgetBackOnlyProgressOrAnotherGoalDoes()
		{
			var clock = new CrawlStarveClock();
			clock.Freeze(3, 0, 0, 600);
			clock.Freeze(3, 0, 400, 600);
			Assert.That(clock.Used, Is.EqualTo(400));

			// An accepted plan (the clock runs), then refused again: the gap is not charged and nothing is refunded.
			clock.NotHeld();
			Assert.That(clock.Freeze(3, 400, 900, 600), Is.EqualTo(400));
			Assert.That(clock.Freeze(3, 400, 1150, 600), Is.EqualTo(600), "only the 200 ticks left of the budget freeze the clock");
			Assert.That(clock.Starved(3, 600), Is.True);

			clock.OnProgress();
			Assert.That(clock.Used, Is.EqualTo(0));
			Assert.That(clock.Starved(3, 600), Is.False);

			clock.NotHeld();
			clock.Freeze(3, 0, 2000, 600);
			clock.Freeze(3, 0, 2100, 600);
			Assert.That(clock.Used, Is.EqualTo(100));
			clock.Freeze(5, 0, 2200, 600);
			Assert.That(clock.Goal, Is.EqualTo(5));
			Assert.That(clock.Used, Is.EqualTo(0), "another goal starts with the whole budget");
		}

		[Test]
		public void OwnWorkWithNoLinkWantedIsCountedAndNeverCharged()
		{
			var clock = new CrawlStarveClock();
			clock.NoteOwnWork(2, 100);
			clock.NoteOwnWork(2, 350);
			clock.NoteOwnWork(2, 600);
			Assert.That(clock.OwnWorkHeld, Is.EqualTo(500));
			Assert.That(clock.Used, Is.EqualTo(0));

			// A run of another kind in between breaks the count: the gap belongs to neither.
			clock.Freeze(2, 0, 850, 600);
			clock.NoteOwnWork(2, 1100);
			Assert.That(clock.OwnWorkHeld, Is.EqualTo(500));
			Assert.That(clock.Used, Is.EqualTo(0));

			clock.NoteOwnWork(-1, 1200);
			Assert.That(clock.Goal, Is.EqualTo(-1));
			Assert.That(clock.OwnWorkHeld, Is.EqualTo(0));
		}

		[Test]
		public void TheWiringIsBehindTheHoldRowAndAddsNoNumber()
		{
			var hold = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoalHold.cs");
			var bounded = Section(hold, "bool CrawlOwnQueueRefusalBounded()", "void RecordCrawlOwnStall(");
			Assert.That(bounded, Does.Contain("if (!CrawlGoalHoldOn || wantedLinkBuilding == null || !crawlOwnQueueRefused || crawlRefusalRunsClock)\n\t\t\t\treturn false;"),
				"row off: master's clock; a budget refusal already runs the clock");
			Assert.That(bounded, Does.Contain("crawlProgressTick = crawlStarveClock.Freeze(crawlCommitIndex, crawlProgressTick, world.WorldTick, CrawlMaxPauseTicks());"),
				"the budget is the existing pause bound: no new number");

			var goal = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs");
			var held = Section(goal, "bool CrawlStallClockHeld()", "void RecordCrawlGoalReleased(");
			var parity = held.IndexOf("if (CrawlParityHoldsClock())", StringComparison.Ordinal);
			var own = held.IndexOf("if (CrawlOwnQueueRefusalBounded())\n\t\t\t\treturn false;", StringComparison.Ordinal);
			var runs = held.IndexOf("CrawlGoal.StallClockRuns(", StringComparison.Ordinal);
			Assert.That(parity, Is.GreaterThanOrEqualTo(0));
			Assert.That(own, Is.GreaterThan(parity), "the parity hold keeps its own budget and goes first");
			Assert.That(runs, Is.GreaterThan(own), "the bounded freeze is read before the restart");
			Assert.That(held, Does.Contain("crawlStarveClock.NoteOwnWork(crawlCommitIndex, world.WorldTick);\n\t\t\tcrawlProgressTick = world.WorldTick;"), "own work with no link wanted: counted, restarted as before");

			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"),
				Does.Contain("crawlParityHold.OnProgress(tick); // R4: only progress gives the parity hold its budget back\n\t\t\t\tcrawlStarveClock.OnProgress();"));
		}

		[Test]
		public void AStallParkAfterTheBudgetIsNamedStarvationAndTheHeldTicksAreLogged()
		{
			Assert.That(CrawlStarveClock.StarvedParked, Is.EqualTo("own_queue_starved_parked"));
			var hold = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoalHold.cs");
			Assert.That(hold, Does.Contain("return reason == \"stalled_parked\" && crawlStarveClock.Starved(crawlCommitIndex, CrawlMaxPauseTicks()) ? CrawlStarveClock.StarvedParked : reason;"));
			Assert.That(hold, Does.Contain("if (reason == \"pause_bound_parked\")\n\t\t\t\treturn CrawlGoalHold.ContestedParked;"));

			var row = Section(hold, "void RecordCrawlOwnStall(int goalIndex)", "\n\t}\n}");
			Assert.That(row, Does.Contain("if (!CrawlGoalHoldOn || !CrawlDecisionLogOn || goalIndex < 0 || crawlStarveClock.Goal != goalIndex"), "DEV decision log only");
			Assert.That(row, Does.Contain(".Str(\"decision\", \"crawl_goal_own_stall\")"));
			Assert.That(row, Does.Contain(".Int(\"own_queue_held\", crawlStarveClock.Used)"));
			Assert.That(row, Does.Contain(".Int(\"own_work_held\", crawlStarveClock.OwnWorkHeld)"));

			var goal = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs");
			Assert.That(Section(goal, "void RecordCrawlGoalReleased(string reason)", "string crawlRefusalKey;"), Does.Contain("RecordCrawlOwnStall(crawlCommitIndex);"));
			Assert.That(Section(hold, "FieldScore? KeepHeldGoal(", "string HoldReleaseReason("), Does.Contain("RecordCrawlOwnStall(goalIndex);"));
		}
	}
}
