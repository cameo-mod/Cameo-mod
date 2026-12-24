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
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;
using EP = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-FIX-E C3 / X2 crawl_goal_flap_guard (PLAYTEST_20261209E_CRAWL_FIX_DESIGN_01 X2, _02 C3, Fable N3/N4 of _03). Change 1: the challenger comes from the itinerary and is the pick. Change 2: a
	// same-plan re-commit restores the clocks. Change 4: a parity refusal starts the pause clock and holds the stall clock, bounded and keyed on the committed goal. Pure helpers plus a plan-by-plan
	// simulation with the planner's own pure clock functions; the wiring is pinned in the source.
	[TestFixture]
	public sealed class CrawlGoalFlapGuardTest
	{
		const int Margin = 50;
		const int Replan = 250;
		const int Sticky = 3000;
		const int ClearTicks = 2 * Replan;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Goal() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs");

		static string Guard() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlFlapGuard.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		static EP.FieldScore F(int index, double score, int hops = 3) => new(index, new CPos(index * 10, 0), 1000, hops, 1000, 0, score);

		static bool Any(EP.FieldScore f) => true;

		// The planner's judgement of a goal against the itinerary challenger (Judge with the challenger's score, as KeepCommittedGoal does with the row on).
		static CrawlGoalVerdict JudgeWith(EP.FieldScore goal, EP.FieldScore[] itinerary, Func<EP.FieldScore, bool> fits, out int pickAt)
		{
			pickAt = CrawlGoal.ItineraryChallenger(itinerary, goal.Index, fits);
			var challenger = pickAt >= 0 ? itinerary[pickAt].Score : double.NaN;
			return CrawlGoal.Judge(true, goal.Hops, true, goal.Score, challenger, Margin);
		}

		// ---- change 1 ----

		// (a) The itinerary head is the goal: Keep, even when a raw-score rival elsewhere would beat it (the master flap).
		[Test]
		public void A_TheHeadIsTheGoalSoTheGoalIsKept()
		{
			var goal = F(1, 100);
			var itinerary = new[] { goal, F(2, 400) };
			Assert.That(JudgeWith(goal, itinerary, Any, out var at), Is.EqualTo(CrawlGoalVerdict.Keep));
			Assert.That(at, Is.EqualTo(-1));
			Assert.That(CrawlGoal.ItineraryChallenger(Array.Empty<EP.FieldScore>(), 1, Any), Is.EqualTo(-1), "an empty itinerary has no challenger");
		}

		// (b) The head is not the goal and beats it by the margin: release, and the pick is that head.
		[Test]
		public void B_AHeadThatBeatsTheGoalIsReleasedAndPicked()
		{
			var goal = F(1, 100);
			var itinerary = new[] { F(2, 151), F(3, 500) };
			Assert.That(JudgeWith(goal, itinerary, Any, out var at), Is.EqualTo(CrawlGoalVerdict.Beaten));
			Assert.That(itinerary[at].Index, Is.EqualTo(2), "pick == the head");

			var weak = new[] { F(2, 149) };
			Assert.That(JudgeWith(goal, weak, Any, out _), Is.EqualTo(CrawlGoalVerdict.Keep), "inside the margin the goal stands");
		}

		// F4: a head on the way to the goal is skipped; entry 2 beats the goal: release, pick == entry 2. A head in reach (Hops <= 0) is never a challenger.
		[Test]
		public void F4_AHeadOnTheWayOrInReachIsSkippedAndTheChallengerIsThePick()
		{
			var goal = F(1, 100);
			var onTheWay = F(4, 900);
			var itinerary = new[] { onTheWay, F(5, 200), F(6, 300) };
			Assert.That(JudgeWith(goal, itinerary, f => f.Index != onTheWay.Index, out var at), Is.EqualTo(CrawlGoalVerdict.Beaten));
			Assert.That(at, Is.EqualTo(1));
			Assert.That(itinerary[at].Index, Is.EqualTo(5), "the entry that won is the pick, not the head");

			var inReach = new[] { F(7, 900, hops: 0), F(8, 120) };
			Assert.That(CrawlGoal.ItineraryChallenger(inReach, goal.Index, Any), Is.EqualTo(1));
			Assert.That(JudgeWith(goal, inReach, Any, out _), Is.EqualTo(CrawlGoalVerdict.Keep), "the field in reach did not challenge; 120 is inside the margin");

			var noScore = new[] { F(9, double.NaN), F(10, 400) };
			Assert.That(CrawlGoal.ItineraryChallenger(noScore, goal.Index, Any), Is.EqualTo(1), "a field without a score is skipped");
		}

		// (f) The real switches of the log (pick != goal) still release, and the reached / unreachable / lost verdicts are unchanged.
		[Test]
		public void F_RealSwitchesStillReleaseAndTheOtherVerdictsAreUnchanged()
		{
			var goal = F(1, 100);
			Assert.That(JudgeWith(goal, new[] { F(2, 1000), goal }, Any, out var at), Is.EqualTo(CrawlGoalVerdict.Beaten));
			Assert.That(at, Is.EqualTo(0));

			Assert.That(CrawlGoal.Judge(true, 0, true, 100, double.NaN, Margin), Is.EqualTo(CrawlGoalVerdict.Reached));
			Assert.That(CrawlGoal.Judge(true, 3, false, 100, double.NaN, Margin), Is.EqualTo(CrawlGoalVerdict.Unreachable));
			Assert.That(CrawlGoal.Judge(false, 0, false, 0, double.NaN, Margin), Is.EqualTo(CrawlGoalVerdict.Lost));
		}

		[Test]
		public void TheCallerReturnsTheChallengerAndTheReleaseRowNamesThePick()
		{
			var choose = Section(Planner(), "FieldScore? ChooseTarget(List<FieldScore> scores)", "string wantedFrontDefence;");
			Assert.That(choose, Does.Contain("var committedGoal = KeepCommittedGoal(scores, yards, teamClaimCenters, itinerary, out var flapPick);\n\t\t\t\t\tif (committedGoal.HasValue)\n\t\t\t\t\t\treturn committedGoal;"));
			Assert.That(choose, Does.Contain("if (flapPick.HasValue)\n\t\t\t\t\t\treturn flapPick;"), "after a beaten release the challenger is returned, not itinerary[0]");
			Assert.That(choose.IndexOf("return flapPick;", StringComparison.Ordinal), Is.LessThan(choose.IndexOf("if (itinerary.Length > 0)", StringComparison.Ordinal)));

			var keep = Section(Goal(), "FieldScore? KeepCommittedGoal(", "// The goal is committed at the pick");
			Assert.That(keep, Does.Contain("if (flapGuard && verdict == CrawlGoalVerdict.Beaten && challengerAt >= 0)\n\t\t\t\tflapPick = itinerary[challengerAt];"), "only a beaten release picks the challenger");
			Assert.That(keep, Does.Contain("var flapGuard = CrawlGoalFlapGuardOn && itinerary != null;"), "null-provider rule: no itinerary = master's challenger and pick");
			Assert.That(keep, Does.Contain("RecordCrawlGoal(\"crawl_goal_release\", CrawlGoal.ReasonOf(verdict), goalIndex, present ? goal.Hops : -1, challengerIndex, margin, pick);"));
			Assert.That(Goal(), Does.Contain("if (pick != int.MinValue)\n\t\t\t\tline.Int(\"pick\", pick);"));

			Assert.That(Guard(), Does.Contain("return CrawlGoal.ItineraryChallenger(itinerary, goal.Index, f => CrawlGoalEligible(f, yards, teamClaimCenters)\n\t\t\t\t&& !(frontier.HasValue && CrawlGoal.OnTheWay(f.Center, frontier.Value, goal.Center, Info.ReachCells)));"),
				"master's challenger filter, applied to the itinerary");
		}

		// ---- change 2 ----

		// (c) A same-tick re-commit of the released field keeps its clocks; any other commit starts fresh ones.
		[Test]
		public void C_ASameTickRecommitKeepsTheClocks()
		{
			Assert.That(CrawlGoal.SamePlanRecommit(5, 1000, 5, 1000), Is.True);
			Assert.That(CrawlGoal.SamePlanRecommit(5, 1000, 5, 1250), Is.False, "a later plan is a new commit");
			Assert.That(CrawlGoal.SamePlanRecommit(5, 1000, 6, 1000), Is.False, "another field is a new commit");
			Assert.That(CrawlGoal.SamePlanRecommit(-1, 1000, -1, 1000), Is.False);

			var commit = Section(Planner(), "void CommitCrawl(FieldScore f)", "// crawl_sticky_expiry: a commit whose frontier distance");
			Assert.That(commit, Does.Contain("crawlCommitIndex = f.Index;\n\n\t\t\t// CRAWL-FIX-E X2 change 2"));
			Assert.That(commit.IndexOf("if (RestoreRecommit(f.Index))\n\t\t\t\treturn;", StringComparison.Ordinal), Is.LessThan(commit.IndexOf("crawlProgressTick = world.WorldTick;", StringComparison.Ordinal)));

			var restore = Section(Guard(), "bool RestoreRecommit(int index)", "bool ConsumeRecommitRestored()");
			Assert.That(restore, Does.Contain("crawlProgressTick = releasedProgressTick;"));
			Assert.That(restore, Does.Contain("crawlProgressDist = releasedProgressDist;"));
			Assert.That(restore, Does.Contain("crawlPauseSince = releasedPauseSince;"));
			Assert.That(restore, Does.Contain("RecordCrawlGoalRecommit(index);"));
			Assert.That(Guard(), Does.Contain(".Str(\"decision\", \"crawl_goal_recommit\")"));

			Assert.That(Section(Goal(), "void RecordCrawlGoalReleased(string reason)", "string crawlRefusalKey;"), Does.Contain("SaveReleasedCommit(crawlCommitIndex);"), "the belt for the other release paths");
			var pick = Section(Goal(), "void CommitCrawlGoalAtPick()", "// The stall clock of ExpireStalledCrawl");
			Assert.That(pick.IndexOf("if (ConsumeRecommitRestored())\n\t\t\t\treturn;", StringComparison.Ordinal), Is.LessThan(pick.IndexOf("RecordCrawlGoal(\"crawl_goal_commit\"", StringComparison.Ordinal)),
				"a restored re-commit writes crawl_goal_recommit, not crawl_goal_commit");
		}

		// (d) A goal the old code flapped every plan: master re-commit reset the clock and the sticky expiry never fired; with the restore it fires after 3000 ticks without progress.
		[Test]
		public void D_TheStickyExpiryFiresOnAGoalTheOldCodeFlapped()
		{
			Assert.That(FlapExpiry(restore: false), Is.EqualTo(-1), "master: never expires");
			Assert.That(FlapExpiry(restore: true), Is.EqualTo(Sticky), "the guard: expires at 3000");
		}

		static int FlapExpiry(bool restore)
		{
			const int goal = 4;
			var progressTick = 0;
			for (var t = Replan; t <= 20000; t += Replan)
			{
				if (EP.CrawlStalled(t, progressTick, Sticky))
					return t;

				// The same plan releases the goal and re-commits it (no frontier progress ever).
				var released = (Index: goal, Tick: t, Progress: progressTick);
				progressTick = restore && CrawlGoal.SamePlanRecommit(released.Index, released.Tick, goal, t) ? released.Progress : t;
			}

			return -1;
		}

		// ---- change 4 ----

		// One plan every 250 ticks from a commit at tick 0 on goal 7: the stall check of ExpireStalledCrawl (reading the last plan's refusal), then the refusal, the hold and the pause block of UpdateCrawlWant.
		static int Run(int maxPause, Func<int, bool> refused, Func<int, int> target, bool holdOn, bool pauseBoundOn, out string how, int until = 20000)
		{
			const int goal = 7;
			var hold = new CrawlParityHold();
			var progressTick = 0;
			var pauseSince = -1;
			var pauseField = -1;
			var lastParity = false;
			for (var t = 0; t <= until; t += Replan)
			{
				// R4: a held plan freezes the stall clock for the held ticks (the planner's CrawlStallClockHeld), it never resets it
				if (hold.HoldsClock(goal, t, maxPause, lastParity, holdOn, pauseBoundOn))
					progressTick = hold.Freeze(progressTick, t, maxPause);
				else if (EP.CrawlStalled(t, progressTick, Sticky))
				{
					how = "stalled_parked";
					return t;
				}

				var parity = refused(t);
				lastParity = parity && holdOn;
				if (parity && holdOn)
					hold.OnRefusal(goal, t);
				else if (!parity && holdOn)
					hold.OnAdmit(t, ClearTicks);

				if (pauseBoundOn)
				{
					var carry = pauseSince;
					if (pauseField != target(t))
					{
						pauseField = target(t);
						carry = -1;
					}

					pauseSince = EP.CrawlPauseStart(lastParity, carry, t);
					if (EP.CrawlPauseExpired(pauseSince, t, maxPause))
					{
						how = "pause_bound_parked";
						return t;
					}
				}
			}

			how = "none";
			return -1;
		}

		// (e) Parity refused from tick T: no stalled_parked; pause_bound_parked at T + CrawlMaxPauseTicks(); the hold ends by then.
		[Test]
		public void E_AParityRefusalEndsAtThePauseBoundNotTheStallExpiry()
		{
			foreach (var max in new[] { 900, 1500, 2250 })
			{
				var at = Run(max, t => true, t => 1, true, true, out var how);
				Assert.That(how, Is.EqualTo("pause_bound_parked"), "max " + max);
				Assert.That(at, Is.EqualTo(((max + Replan - 1) / Replan) * Replan), "T + CrawlMaxPauseTicks(), on the plan grid");
			}

			var hold = new CrawlParityHold();
			hold.OnRefusal(7, 0);
			Assert.That(hold.HoldsClock(7, 1250, 1500, true, true, true), Is.True);
			Assert.That(hold.HoldsClock(7, 1500, 1500, true, true, true), Is.False, "the hold ends at the bound");
		}

		// (e2) With crawl_parity_clock_hold ablated: master behaviour, the stall clock runs and no pause starts.
		[Test]
		public void E2_WithTheHoldAblatedTheStallClockRunsAsOnMaster()
		{
			var at = Run(1500, t => true, t => 1, false, true, out var how);
			Assert.That(how, Is.EqualTo("stalled_parked"));
			Assert.That(at, Is.EqualTo(Sticky));

			Assert.That(Guard(), Does.Contain("bool CrawlParityClockHoldOn => CrawlGoalFlapGuardOn && !ablateCrawlParityClockHold.Off(player, AblationIds.CrawlParityClockHold);"));
			var note = Section(Guard(), "void NoteParityRefusal()", "// Gate (e) admitted");
			Assert.That(note, Does.Contain("if (!CrawlParityClockHoldOn)\n\t\t\t\treturn;\n\n\t\t\tsafetyParityRefused = true;"), "ablated: the refusal is not a parity pause");
		}

		// (e3) A parity pause asks no escort: the escort request stays in gate (c) alone.
		[Test]
		public void E3_AParityPauseRaisesNoEscortRequest()
		{
			var note = Section(Guard(), "void NoteParityRefusal()", "// Gate (e) admitted");
			Assert.That(note, Does.Not.Contain("protectionRequests"));

			var safety = Section(Planner(), "bool UpdateCrawlSafety(", "bool RefuseSafety(string reason, bool parity = false)");
			var parity = safety.IndexOf("parity: true);", StringComparison.Ordinal);
			var escort = safety.IndexOf("protectionRequests.Add(", StringComparison.Ordinal);
			Assert.That(parity, Is.GreaterThan(0));
			Assert.That(escort, Is.GreaterThan(parity), "the escort is asked only past the parity gate, by the contested front");
			Assert.That(safety.Split("protectionRequests.Add(").Length - 1, Is.EqualTo(1));
			Assert.That(Planner(), Does.Contain("crawlPauseSince = CrawlPauseStart(!mandatoryPower && !safetyAdmits && (safetyThreatRefused || safetyParityRefused), pauseCarry, pauseTick);"));
		}

		// N3 (i): parity refused while Target alternates between two fields every 500 ticks (the pause clock keeps restarting): the goal-keyed hold still ends, and the goal is parked by
		// hold start + CrawlMaxPauseTicks() + CrawlStickyExpiryTicks.
		[Test]
		public void N3i_AnAlternatingTargetCannotHoldTheGoalForever()
		{
			const int max = 1500;
			var at = Run(max, t => true, t => (t / 500) % 2, true, true, out var how);
			Assert.That(how, Is.EqualTo("stalled_parked"), "the pause clock restarts with each Target change, the goal-keyed hold does not");
			Assert.That(at, Is.LessThanOrEqualTo(0 + max + Sticky));
		}

		// N3 (ii): the ratio crosses the floor every 300 ticks: the same bound holds.
		[Test]
		public void N3ii_ARatioThatCrossesTheFloorEvery300TicksKeepsTheSameBound()
		{
			const int max = 1500;
			var at = Run(max, t => (t / 300) % 2 == 0, t => 1, true, true, out var how);
			Assert.That(how, Is.Not.EqualTo("none"));
			Assert.That(at, Is.LessThanOrEqualTo(0 + max + Sticky));
		}

		// N3 (iii): a 600-tick admit clears the hold start; a shorter admit, a Target change or an early return do not.
		[Test]
		public void N3iii_AnAdmitOfTheClearTimeEndsTheHold()
		{
			var hold = new CrawlParityHold();
			hold.OnRefusal(7, 0);
			hold.OnAdmit(250, ClearTicks);
			hold.OnAdmit(500, ClearTicks);
			hold.OnRefusal(7, 750);
			Assert.That(hold.Start, Is.EqualTo(0), "a 250-tick admit keeps the start");

			hold.OnAdmit(1000, ClearTicks);
			hold.OnAdmit(1250, ClearTicks);
			hold.OnAdmit(1600, ClearTicks);
			Assert.That(hold.Start, Is.EqualTo(-1), "an admit of 600 ticks ends it");

			hold.OnRefusal(7, 2000);
			Assert.That(hold.Start, Is.EqualTo(2000), "the next refusal starts a new hold");
			hold.OnRefusal(8, 2250);
			Assert.That((hold.Start, hold.Goal), Is.EqualTo((2250, 8)), "a new committed goal starts its own hold");
			hold.OnRefusal(-1, 2500);
			Assert.That(hold.Start, Is.EqualTo(2250), "no goal committed: nothing changes");

			Assert.That(Guard(), Does.Contain("int ParityHoldClearTicks => 2 * Info.ReplanTicks;"), "derived from the replan cadence, not a knob");
		}

		// R4 (R_CRAWL_FIX_E f0ac74cf, Leader ruling): parity refused for 2000 ticks, admitted for 750 (at least 2 x ReplanTicks, so each admit ends the hold), repeating, with no progress. Before R4 each
		// refusal started a new hold and reset the stall clock, so neither the stall expiry nor the pause bound fired. With the total held budget per goal the goal parks as master parks it.
		[Test]
		public void R4_ARefuse2000Admit750OscillationWithNoProgressParks()
		{
			Func<int, bool> oscillation = t => t % 2750 < 2000;
			foreach (var max in new[] { 2250, 2500, 2700 })
			{
				var at = Run(max, oscillation, t => 1, true, true, out var how);
				Assert.That(how, Is.EqualTo("stalled_parked"), "max " + max);
				Assert.That(at, Is.LessThanOrEqualTo(max + Sticky + Replan), "at most the whole budget held, then the stall expiry (on the plan grid)");
			}

			// master (hold ablated) parks this goal too, at the stall expiry
			var master = Run(2250, oscillation, t => 1, false, true, out var masterHow);
			Assert.That((masterHow, master), Is.EqualTo(("stalled_parked", Sticky)));
		}

		// R4: an admit that ends the hold gives no budget back; only progress does. A held plan moves the no-progress start by the held ticks only.
		[Test]
		public void R4_TheHeldBudgetIsTotalPerGoalAndOnlyProgressRefundsIt()
		{
			var hold = new CrawlParityHold();
			hold.OnRefusal(7, 0);
			Assert.That(hold.Freeze(0, 250, 1000), Is.EqualTo(250), "frozen for the 250 held ticks");
			Assert.That(hold.Freeze(250, 500, 1000), Is.EqualTo(500));
			Assert.That(hold.Freeze(-400, 500, 1000), Is.EqualTo(-400), "nothing new to charge in the same plan");
			Assert.That(hold.Used, Is.EqualTo(500));

			hold.OnAdmit(750, ClearTicks);
			hold.OnAdmit(1250, ClearTicks);
			Assert.That(hold.Start, Is.EqualTo(-1), "the admit of 2 x ReplanTicks ends the hold");
			Assert.That((hold.Goal, hold.Used), Is.EqualTo((7, 500)), "and gives no budget back");

			hold.OnRefusal(7, 1500);
			Assert.That(hold.Freeze(100, 1750, 1000), Is.EqualTo(350), "a stalled clock is shifted, never reset to now");
			Assert.That(hold.Freeze(350, 2500, 1000), Is.EqualTo(600), "only the rest of the budget (1000 - 750) is held");
			Assert.That(hold.Used, Is.EqualTo(1000));
			Assert.That(hold.HoldsClock(7, 2750, 1000, true, true, true), Is.False, "the budget is spent although the hold started at 1500");

			hold.OnProgress(3000);
			Assert.That(hold.Used, Is.EqualTo(0), "progress refunds the budget");
			Assert.That(hold.HoldsClock(7, 3250, 1000, true, true, true), Is.True);

			hold.OnRefusal(8, 3500);
			Assert.That((hold.Goal, hold.Used, hold.Start), Is.EqualTo((8, 0, 3500)), "a new committed goal has its own budget");

			// an admit plan inside a hold is not charged
			var gap = new CrawlParityHold();
			gap.OnRefusal(7, 0);
			gap.OnAdmit(250, ClearTicks);
			gap.OnRefusal(7, 500);
			Assert.That(gap.Freeze(0, 750, 3000), Is.EqualTo(250), "only the refusal from 500 is held");

			var planner = Planner();
			Assert.That(Goal(), Does.Contain("crawlProgressTick = crawlParityHold.Freeze(crawlProgressTick, world.WorldTick, CrawlMaxPauseTicks());"));
			Assert.That(planner, Does.Contain("crawlProgressTick = tick;\n\t\t\t\tcrawlParityHold.OnProgress(tick);"));
			Assert.That(Guard(), Does.Contain("crawlParityHold.Restore(releasedHoldStart, releasedHoldGoal, releasedHoldUsed);"), "a same-plan re-commit keeps the used budget");
		}

		// N4: the hold applies only with the pause bound on and a bounded pause; otherwise the stall clock runs as on master.
		[Test]
		public void N4_WithoutABoundedPauseThereIsNoHold()
		{
			Assert.That(CrawlParityHold.Applies(true, true, 1500), Is.True);
			Assert.That(CrawlParityHold.Applies(true, false, 1500), Is.False, "pause-bound row off");
			Assert.That(CrawlParityHold.Applies(true, true, 0), Is.False, "max 0 = unbounded there");
			Assert.That(CrawlParityHold.Applies(false, true, 1500), Is.False);

			var off = Run(1500, t => true, t => 1, true, false, out var how);
			Assert.That((how, off), Is.EqualTo(("stalled_parked", Sticky)), "pause-bound row off: master");

			var zero = Run(0, t => true, t => 1, true, true, out how);
			Assert.That((how, zero), Is.EqualTo(("stalled_parked", Sticky)), "max 0: master");

			Assert.That(Guard(), Does.Contain("crawlParityHold.HoldsClock(crawlCommitIndex, world.WorldTick, CrawlMaxPauseTicks(), safetyParityRefused, CrawlParityClockHoldOn, CrawlPauseBoundOn);"));
			var held = Section(Goal(), "bool CrawlStallClockHeld()", "string crawlRefusalKey;");
			Assert.That(held.IndexOf("if (CrawlParityHoldsClock())", StringComparison.Ordinal), Is.LessThan(held.IndexOf("CrawlGoal.StallClockRuns(", StringComparison.Ordinal)));
		}

		[Test]
		public void TheRefusalKindIsSetOnlyByTheParityGateAndResetEveryPlan()
		{
			var planner = Planner();
			Assert.That(planner.Split("parity: true);").Length - 1, Is.EqualTo(2), "the team and the legacy parity refusal, nothing else");
			Assert.That(Section(planner, "void UpdateCrawlWant(", "var frontier = FrontierAnchor(buildingTiles, crawlTargetEdge);"), Does.Contain("safetyParityRefused = false;"));
			Assert.That(planner, Does.Contain("// CRAWL-FIX-E X2 change 4: gate (e) admitted this plan (a long enough admit ends the parity hold).\n\t\t\tNoteParityAdmit();"));
		}

		// N2: the credit of crawl.parity_floor_pct lands here (DEV only).
		[Test]
		public void TheFloorCreditStepsAreDevOnlyAndBounded()
		{
			Assert.That(CrawlParityHold.FloorSignal(0, 0), Is.Null, "no evidence keeps the estimate");
			Assert.That(CrawlParityHold.FloorSignal(2, 0), Is.EqualTo(1.0), "links lost after passes: up");
			Assert.That(CrawlParityHold.FloorSignal(0, 3), Is.EqualTo(-1.0), "quiet pauses at the bound: down");
			Assert.That(CrawlParityHold.FloorSignal(1, 1), Is.EqualTo(0.0));
			Assert.That(CrawlParityHold.LossAfterPass(1000, 2500), Is.True);
			Assert.That(CrawlParityHold.LossAfterPass(1000, 2501), Is.False);
			Assert.That(CrawlParityHold.LossAfterPass(-1, 100), Is.False);
			Assert.That(CrawlParityHold.QuietPause(1000, 900), Is.True);
			Assert.That(CrawlParityHold.QuietPause(1000, 1200), Is.False);

			var guard = Guard();
			var dev = guard.IndexOf("#if CAMEO_DEV_LOGGING\n\t// N2", StringComparison.Ordinal);
			Assert.That(dev, Is.GreaterThan(0));
			Assert.That(guard.IndexOf("public partial class ExpansionPlannerBotModule : IBotLearnSignals", StringComparison.Ordinal), Is.GreaterThan(dev), "the release build compiles no signal");
			Assert.That(guard, Does.Contain("into.Add(new LearnSignal(CrawlParityTeam.FloorKnob, LearnRule.Balance(parityFloorUp, parityFloorDown, CrawlParityHold.MinSignalEvents), (parityFloorUp, parityFloorDown)));"));
			Assert.That(Planner(), Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\t\tif (safetyParityRefused)\n\t\t\t\t\t\tNoteParityPauseBound(crawlPauseSince);\n#endif"));
			Assert.That(Planner(), Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tif (worst > 0)\n\t\t\t\t\tNoteParityCorridorLoss(tick);\n#endif"));
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndRegistered()
		{
			Assert.That(AblationIds.CrawlGoalFlapGuard, Is.EqualTo("crawl_goal_flap_guard"));
			Assert.That(AblationIds.CrawlParityClockHold, Is.EqualTo("crawl_parity_clock_hold"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_goal_flap_guard"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_parity_clock_hold"));
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlGoalFlapGuard = false;"), "off in code");
			Assert.That(Guard(), Does.Contain("bool CrawlGoalFlapGuardOn => Info.CrawlGoalFlapGuard && CrawlGoalCommitOn && !ablateCrawlGoalFlapGuard.Off(player, AblationIds.CrawlGoalFlapGuard);"));

			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlGoalFlapGuard: true\n"));
			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_goal_flap_guard: [crawl_goal_commit]"));
			Assert.That(switches, Does.Contain("\n  crawl_goal_flap_guard: restraint"));
			Assert.That(switches, Does.Contain("      CrawlGoalFlapGuard: true"));

			// review R5: the sub-row has its full row (needs, effect class, group)
			Assert.That(switches, Does.Contain("\n  crawl_parity_clock_hold: [crawl_goal_flap_guard, BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_parity_clock_hold: restraint"));
			Assert.That(switches, Does.Contain("\n  crawl_parity_clock_hold:           # CRAWL-FIX-E X2 change 4"));
		}
	}
}
