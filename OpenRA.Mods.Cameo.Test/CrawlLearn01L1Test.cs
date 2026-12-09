#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-LEARN-01 L1 COMMIT (plan CRAWL_LEARN_01_PLAN_03, triage #4; ablation row crawl_goal_commit). The 12-09 playtest stalled after the 4th link: the committed far goal was refused silently by the hop-window
	// start gate, the aim drifted, and the stall expiry would have parked it. These tests pin the pure goal rule (CrawlGoal), the wiring of the row in the planner and the registry rows.
	[TestFixture]
	public sealed class CrawlLearn01L1Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Goal() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		sealed class Knobs : IBotLearnedKnobs
		{
			readonly int value;
			public Knobs(int value) { this.value = value; }
			public bool TryResolvePermille(string knob, out int permille) { permille = value; return true; }
		}

		// ---- 1. The verdict ----

		[Test]
		public void TheVerdictOrderIsLostThenReachedThenUnreachableThenBeatenElseKeep()
		{
			const double NoChallenger = double.NaN;
			Assert.That(CrawlGoal.Judge(false, 5, true, 10, NoChallenger, 50), Is.EqualTo(CrawlGoalVerdict.Lost), "a goal that is no longer a field of this plan");
			Assert.That(CrawlGoal.Judge(false, 0, false, 10, 99, 50), Is.EqualTo(CrawlGoalVerdict.Lost), "lost beats every other term");
			Assert.That(CrawlGoal.Judge(true, 0, true, 10, NoChallenger, 50), Is.EqualTo(CrawlGoalVerdict.Reached), "no links needed any more");
			Assert.That(CrawlGoal.Judge(true, -1, false, 10, 99, 50), Is.EqualTo(CrawlGoalVerdict.Reached), "reached beats unreachable and beaten");
			Assert.That(CrawlGoal.Judge(true, 3, false, 10, NoChallenger, 50), Is.EqualTo(CrawlGoalVerdict.Unreachable), "parked, reserved or beyond the cap");
			Assert.That(CrawlGoal.Judge(true, 3, false, 10, 99, 50), Is.EqualTo(CrawlGoalVerdict.Unreachable), "unreachable beats beaten");
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 99, 50), Is.EqualTo(CrawlGoalVerdict.Beaten));
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, NoChallenger, 50), Is.EqualTo(CrawlGoalVerdict.Keep));
		}

		[Test]
		public void AChallengerMustExceedTheGoalByTheMarginNotMerelyEqualIt()
		{
			// Margin 50 %: a goal of 10 is beaten only above 15.
			Assert.That(CrawlGoal.Threshold(10, 50), Is.EqualTo(15).Within(1e-9));
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 15, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "exactly at the threshold keeps the goal");
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 15.0001, 50), Is.EqualTo(CrawlGoalVerdict.Beaten));
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 11, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "a slightly better field does not take the aim");
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 10, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "an equal field never does");
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, double.NegativeInfinity, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "no challenger");
		}

		[Test]
		public void TheMarginScalesWithTheMagnitudeOfTheGoalScoreAndIsClamped()
		{
			Assert.That(CrawlGoal.Threshold(0, 50), Is.EqualTo(0).Within(1e-9), "a zero score is beaten by anything positive");
			Assert.That(CrawlGoal.Judge(true, 3, true, 0, 0.001, 50), Is.EqualTo(CrawlGoalVerdict.Beaten));
			Assert.That(CrawlGoal.Threshold(-10, 50), Is.EqualTo(-5).Within(1e-9), "a negative goal score is beaten once the challenger is past half of its magnitude above it");
			Assert.That(CrawlGoal.Threshold(10, 1), Is.EqualTo(CrawlGoal.Threshold(10, CrawlGoal.MinMarginPct)), "below the floor the floor applies");
			Assert.That(CrawlGoal.Threshold(10, 100000), Is.EqualTo(CrawlGoal.Threshold(10, CrawlGoal.MaxMarginPct)), "above the cap the cap applies");
			Assert.That(CrawlGoal.ClampMarginPct(-5), Is.EqualTo(10));
			Assert.That(CrawlGoal.ClampMarginPct(50), Is.EqualTo(50));
			Assert.That(CrawlGoal.ClampMarginPct(9999), Is.EqualTo(300));
		}

		[Test]
		public void TwoFieldsWithinTheMarginNeverSwapTheAimBackAndForth()
		{
			// The lookahead head flips between A and B as scores drift by a few percent; the committed goal must not follow.
			var goal = 'A';
			var scoreA = 10.0;
			var scoreB = 10.0;
			var switches = 0;
			for (var step = 0; step < 100; step++)
			{
				scoreA = 10 + (step % 2 == 0 ? 0.8 : -0.8);
				scoreB = 10 + (step % 2 == 0 ? -0.8 : 0.8);
				var committed = goal == 'A' ? scoreA : scoreB;
				var other = goal == 'A' ? scoreB : scoreA;
				if (CrawlGoal.Judge(true, 3, true, committed, other, 50) == CrawlGoalVerdict.Beaten)
				{
					goal = goal == 'A' ? 'B' : 'A';
					switches++;
				}
			}

			Assert.That(switches, Is.EqualTo(0));
		}

		[Test]
		public void ALearnedMarginMovesTheSwitchPoint()
		{
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 12, 10), Is.EqualTo(CrawlGoalVerdict.Beaten), "a 10 % margin switches at 12");
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 12, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "the prior 50 % keeps it");
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 25, 300), Is.EqualTo(CrawlGoalVerdict.Keep), "a 300 % margin keeps it until 40");
			Assert.That(CrawlGoal.Judge(true, 3, true, 10, 40.5, 300), Is.EqualTo(CrawlGoalVerdict.Beaten));
		}

		[Test]
		public void TheFarGoalOfThePlaytestStaysCommittedWhileItIsCrawlableAndNoOneBeatsIt()
		{
			// 12-09: field (45, 32), about 40 cells from the frontier, hops 6; the only other field scores a little higher. The goal stays; it is released only when it is reached, lost or no longer crawlable.
			Assert.That(CrawlGoal.Judge(true, 6, true, 12, 13, 50), Is.EqualTo(CrawlGoalVerdict.Keep));
			Assert.That(CrawlGoal.Judge(true, 4, true, 12, double.NaN, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "links placed, hops fell, still the goal");
			Assert.That(CrawlGoal.Judge(true, 0, true, 12, double.NaN, 50), Is.EqualTo(CrawlGoalVerdict.Reached), "reached: the commit ends");
		}

		[Test]
		public void TheReleaseReasonsAreNamedForTheDecisionLog()
		{
			Assert.That(CrawlGoal.ReasonOf(CrawlGoalVerdict.Reached), Is.EqualTo("reached"));
			Assert.That(CrawlGoal.ReasonOf(CrawlGoalVerdict.Unreachable), Is.EqualTo("unreachable"));
			Assert.That(CrawlGoal.ReasonOf(CrawlGoalVerdict.Lost), Is.EqualTo("lost"));
			Assert.That(CrawlGoal.ReasonOf(CrawlGoalVerdict.Beaten), Is.EqualTo("beaten_by_margin"));
			Assert.That(CrawlGoal.ReasonOf(CrawlGoalVerdict.Keep), Is.EqualTo("keep"));
		}

		// ---- 2. The stall clock ----

		[Test]
		public void AStallWithNoLinkWantedIsOurOwnAndItsClockDoesNotRun()
		{
			Assert.That(CrawlGoal.StallClockRuns(true), Is.True, "a link was wanted and no progress came: the stall counts");
			Assert.That(CrawlGoal.StallClockRuns(false), Is.False, "no link wanted: a refusal, a hold or a busy queue; the goal is never expired by it");
		}

		// ---- 3. The refusal record ----

		[Test]
		public void ARefusalIsLoggedOnAChangeAndAgainOnlyAfterTheRepeatPeriod()
		{
			const int Repeat = 600;
			Assert.That(CrawlGoal.ShouldLogRefusal("outside_start_window", 7, null, -1, int.MinValue, 100, Repeat), Is.True, "the first one");
			Assert.That(CrawlGoal.ShouldLogRefusal("outside_start_window", 7, "outside_start_window", 7, 100, 350, Repeat), Is.False, "the same pair again, too soon");
			Assert.That(CrawlGoal.ShouldLogRefusal("outside_start_window", 7, "outside_start_window", 7, 100, 700, Repeat), Is.True, "the same pair after the period");
			Assert.That(CrawlGoal.ShouldLogRefusal("allowance spent", 7, "outside_start_window", 7, 100, 350, Repeat), Is.True, "a new reason at once");
			Assert.That(CrawlGoal.ShouldLogRefusal("outside_start_window", 9, "outside_start_window", 7, 100, 350, Repeat), Is.True, "a new field at once");
		}

		[Test]
		public void TheRefusalKeyDropsDigitsSoANumberThatDriftsIsOneReason()
		{
			Assert.That(CrawlGoal.RefusalKey("army parity 3<5"), Is.EqualTo(CrawlGoal.RefusalKey("army parity 4<5")));
			Assert.That(CrawlGoal.RefusalKey("army parity 3<5"), Is.EqualTo("army parity <"));
			Assert.That(CrawlGoal.RefusalKey("route farmed"), Is.EqualTo("route farmed"), "no digit: unchanged");
			Assert.That(CrawlGoal.RefusalKey(null), Is.EqualTo(""));
			Assert.That(CrawlGoal.RefusalKey(""), Is.EqualTo(""));
			Assert.That(CrawlGoal.RefusalKey("army parity 3<5"), Is.Not.EqualTo(CrawlGoal.RefusalKey("route farmed")));
		}

		// ---- 4. The learned margin ----

		[Test]
		public void TheMarginKnobStartsAtItsPriorAndIsBoundedByTheLearnedFactor()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlCommitMarginPct, Is.EqualTo(50));
			Assert.That(CrawlGoal.MarginKnob, Is.EqualTo("crawl.commit_margin_pct"));
			Assert.That(RefineryLearn.Resolve(null, CrawlGoal.MarginKnob, 50, CrawlGoal.MinMarginPct, CrawlGoal.MaxMarginPct), Is.EqualTo(50), "no provider: the prior");
			Assert.That(RefineryLearn.Resolve(new Knobs(1000), CrawlGoal.MarginKnob, 50, 10, 300), Is.EqualTo(50), "a factor of 1.0 is the prior");
			Assert.That(RefineryLearn.Resolve(new Knobs(2000), CrawlGoal.MarginKnob, 50, 10, 300), Is.EqualTo(100));
			Assert.That(RefineryLearn.Resolve(new Knobs(0), CrawlGoal.MarginKnob, 50, 10, 300), Is.EqualTo(10), "never below the floor");
			Assert.That(RefineryLearn.Resolve(new Knobs(int.MaxValue), CrawlGoal.MarginKnob, 50, 10, 300), Is.EqualTo(300), "never above the cap");
		}

		// ---- 5. Wiring in the planner ----

		[Test]
		public void TheSwitchNeedsStickyAndLookaheadAndHasItsAblationLatch()
		{
			Assert.That(AblationIds.CrawlGoalCommit, Is.EqualTo("crawl_goal_commit"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_goal_commit"));
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlGoalCommit, Is.False, "off in code, armed in ai.yaml");
			Assert.That(Goal(), Does.Contain("bool CrawlGoalCommitOn => Info.CrawlGoalCommit && CrawlTargetStickyOn && CrawlFieldLookaheadOn && !ablateCrawlGoalCommit.Off(player, AblationIds.CrawlGoalCommit);"));
		}

		[Test]
		public void TheGoalIsAdmittedByTheCapAndTheParksNotByTheHopWindow()
		{
			var goal = Goal();
			var eligible = Section(goal, "bool CrawlGoalEligible(", "bool CrawlGoalAdmits(");
			Assert.That(eligible, Does.Contain("!CrawlFieldParkedNow(field.Index)"));
			Assert.That(eligible, Does.Contain("!CrawlDestinationReserved(field.Center, teamClaimCenters)"));
			Assert.That(eligible, Does.Contain("CrawlBeyondCap(field.Center"));
			Assert.That(eligible, Does.Not.Contain("CrawlStartEligible"), "the hop window is not a term of the goal");
			Assert.That(eligible, Does.Not.Contain("CrawlStartHopsLearned"));
			Assert.That(goal, Does.Contain("bool CrawlGoalAdmits(FieldScore field) => CrawlGoalCommitOn && CrawlGoalEligible(field, null, null);"), "row off admits nothing");

			var parked = Section(goal, "bool CrawlFieldParkedNow(int index)", "// A goal may be crawled toward");
			Assert.That(parked, Does.Contain("CrawlRefineryWaitParked(index)"));
			Assert.That(parked, Does.Contain("crawlParkedUntil.TryGetValue(index"));
			Assert.That(parked, Does.Contain("parkedUntil.TryGetValue(index"));
		}

		[Test]
		public void TheStartGateTheActiveCrawlAndTheLinkClaimAllAdmitTheGoal()
		{
			var planner = Planner();
			var update = Section(planner, "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			var gate = Section(update, "if (CrawlFieldLookaheadOn && Target is FieldScore proposed && !CrawlLookaheadEligible(proposed))", "var crawlRefineryBlocks");
			Assert.That(gate, Does.Contain("if (!CrawlGoalAdmits(proposed))"), "a goal inside the cap passes the start gate");
			Assert.That(gate, Does.Contain("RecordCrawlRefusal(CrawlStartRefusalReason(proposed), proposed)"));
			Assert.That(gate.IndexOf("CrawlGoalAdmits(proposed)", StringComparison.Ordinal), Is.LessThan(gate.IndexOf("frontSafety.ResetCorridor();", StringComparison.Ordinal)));

			var active = Section(planner, "FieldScore? ActiveCrawlField()", "bool ActiveCrawlDestination(CPos center) =>");
			Assert.That(active, Does.Contain("if (!CrawlGoalAdmits(crawl))"), "the MCV planner leaves a committed far goal alone");

			var claim = Section(planner, "bool IBotExpansionTargetProvider.TryClaimCrawlLink", "// CRAWL-SAFETY (S3)");
			Assert.That(claim, Does.Contain("(CrawlLookaheadEligible(current) || CrawlGoalAdmits(current))"), "the link may be spent toward the goal");
		}

		[Test]
		public void TheCommittedGoalIsJudgedAfterTheItineraryAndBeforeTheHeadIsReturned()
		{
			var planner = Planner();
			var choose = Section(planner, "FieldScore? ChooseTarget(List<FieldScore> scores)", "string wantedFrontDefence;");
			var itinerary = choose.IndexOf("crawlItinerary = itinerary.Select(f => f.Index).ToArray();", StringComparison.Ordinal);
			var keep = choose.IndexOf("KeepCommittedGoal(scores, itinerary, yards, teamClaimCenters)", StringComparison.Ordinal);
			var head = choose.IndexOf("if (itinerary.Length > 0)", StringComparison.Ordinal);
			Assert.That(itinerary, Is.GreaterThanOrEqualTo(0));
			Assert.That(keep, Is.GreaterThan(itinerary), "after the itinerary is stored");
			Assert.That(head, Is.GreaterThan(keep), "before the head is returned");
			Assert.That(choose, Does.Contain("if (CrawlGoalCommitOn)\n\t\t\t\t{\n\t\t\t\t\tvar committedGoal = KeepCommittedGoal"));

			Assert.That(choose, Does.Contain("if (!CrawlGoalCommitOn || crawlCommitIndex == reached)\n\t\t\t\t\t\tcrawlCommitIndex = -1;"),
				"a reached nearer field ends only its own commit; the farther goal stands");

			var keepBody = Section(Goal(), "FieldScore? KeepCommittedGoal(", "// The goal is committed at the pick");
			Assert.That(keepBody, Does.Contain("CrawlGoal.Judge(present, present ? goal.Hops : 0, present && CrawlGoalEligible(goal, yards, teamClaimCenters),"));
			Assert.That(keepBody, Does.Contain("itinerary[0].Index != goalIndex && itinerary[0].Hops > 0"), "the lookahead head is the challenger, never the goal itself and never a field in reach");
			Assert.That(keepBody, Does.Contain("RecordCrawlGoal(\"crawl_goal_release\""));
			Assert.That(keepBody, Does.Contain("crawlCommitIndex = -1;"));
		}

		[Test]
		public void TheGoalIsCommittedAtThePickAndNotOnlyWhenALinkIsWanted()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("Target = ChooseTarget(scores);\n\t\t\tCommitCrawlGoalAtPick();"));
			Assert.That(planner, Does.Contain("if (CrawlTargetStickyOn && wantedLinkBuilding != null && Target != null)\n\t\t\t\t\tCommitCrawl(Target.Value);"), "the old commit stays for the row-off path");

			var pick = Section(Goal(), "void CommitCrawlGoalAtPick()", "// The stall clock of ExpireStalledCrawl");
			Assert.That(pick, Does.Contain("!CrawlGoalCommitOn"));
			Assert.That(pick, Does.Contain("pick.Hops <= 0"), "a field in reach is never a goal");
			Assert.That(pick, Does.Contain("!CrawlTargetAdmitted(pick)"), "a target the start gate would refuse is not committed");
			Assert.That(pick, Does.Contain("CommitCrawl(pick);"));
			Assert.That(pick, Does.Contain("RecordCrawlGoal(\"crawl_goal_commit\""));
		}

		[Test]
		public void TheStallExpiryDoesNotRunWhileNoLinkWasWanted()
		{
			var planner = Planner();
			var expire = Section(planner, "void ExpireStalledCrawl(List<FieldScore> scores)", "readonly CrawlRefineryWait crawlRefineryWait");
			var held = expire.IndexOf("if (CrawlStallClockHeld())", StringComparison.Ordinal);
			Assert.That(held, Is.GreaterThanOrEqualTo(0));
			Assert.That(held, Is.LessThan(expire.IndexOf("crawlParkedUntil[idx] = tick + Info.CrawlStickyExpiryTicks;", StringComparison.Ordinal)), "before the park");
			Assert.That(held, Is.LessThan(expire.IndexOf("CrawlStalled(tick, crawlProgressTick", StringComparison.Ordinal)));

			var hold = Section(Goal(), "bool CrawlStallClockHeld()", "string crawlRefusalKey;");
			Assert.That(hold, Does.Contain("!CrawlGoalCommitOn || CrawlGoal.StallClockRuns(wantedLinkBuilding != null)"));
			Assert.That(hold, Does.Contain("crawlProgressTick = world.WorldTick;"), "the clock restarts");
		}

		[Test]
		public void EveryRefusalOfTheCrawlWantWritesItsReasonToTheDecisionLog()
		{
			var update = Section(Planner(), "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			Assert.That(Regex.Matches(update, @"RecordCrawlRefusal\(").Count, Is.EqualTo(6), "start gate, want off, beyond cap, pause bound, legacy supply, TF-1");
			Assert.That(update, Does.Contain("RecordCrawlRefusal(LinkWantOffReason(Info.DriveBaseCrawl, Target?.Hops, crawlRefineryBlocks, link.Info != null), Target);"));
			Assert.That(update, Does.Contain("RecordCrawlRefusal(\"beyond_crawl_cap\", Target);"));
			Assert.That(update, Does.Contain("RecordCrawlRefusal(\"pause_bound_parked\", Target);"));
			Assert.That(update, Does.Contain("RecordCrawlRefusal(safetyRefusal ?? \"optional_link_refused\", Target);"));
			Assert.That(update, Does.Contain("RecordCrawlRefusal(reason ?? \"safety_refused\", Target);"));

			var goal = Goal();
			var record = Section(goal, "void RecordCrawlRefusal(", "void RecordCrawlGoal(");
			Assert.That(record, Does.Contain("if (!CrawlDecisionLogOn)\n\t\t\t\treturn;"), "nothing is built or written with the log off");
			Assert.That(record, Does.Contain("CrawlGoal.ShouldLogRefusal(key, field, crawlRefusalKey, crawlRefusalField, crawlRefusalTick, tick, CrawlRefusalRepeatTicks)"));
			Assert.That(record, Does.Contain(".Str(\"decision\", \"crawl_refused\")"));
			Assert.That(goal, Does.Contain("bool CrawlDecisionLogOn => decisionHub?.Decisions.Enabled == true;"));
			Assert.That(goal, Does.Contain("const int CrawlRefusalRepeatTicks = 600;"));

			// The row never gates the observation: the refusal is recorded whatever crawl_goal_commit says.
			Assert.That(record, Does.Not.Contain("CrawlGoalCommitOn"));
		}

		[Test]
		public void TheOldLookaheadEligibilityIsUnchanged()
		{
			var planner = Planner();
			var eligible = Section(planner, "bool CrawlLookaheadEligible(", "// CRAWL-REACH-02 slice A: the yard rule");
			Assert.That(eligible, Does.Contain("!CrawlRefineryWaitParked(field.Index)"));
			Assert.That(eligible, Does.Contain("crawlParkedUntil.TryGetValue(field.Index, out var crawlUntil)"));
			Assert.That(eligible, Does.Contain("parkedUntil.TryGetValue(field.Index, out var fieldUntil)"));
			Assert.That(eligible, Does.Contain("CrawlStartEligible(field, yards ??= CrawlAnchorCells(), teamClaimCenters)"));
			Assert.That(eligible, Does.Not.Contain("CrawlGoal"), "the lookahead candidates are exactly what they were; only the start, active-crawl and claim sites admit the goal");
		}

		// ---- 6. Registration ----

		[Test]
		public void TheRowIsArmedInTheGenericYamlAndHasItsSwitchGroupAndEffectClass()
		{
			var ai = Source("packaging/ai.yaml").Replace("\r\n", "\n");
			Assert.That(ai, Does.Contain("\t\tCrawlGoalCommit: true\n"), "armed for the generic bots");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_goal_commit:"), "the group");
			Assert.That(switches, Does.Contain("\n  crawl_goal_commit: capability"), "the effect class");
			Assert.That(switches, Does.Contain("      CrawlGoalCommit: true"));
		}

		[Test]
		public void TheMarginKnobIsRegisteredWithItsBoundsAndSeed()
		{
			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    crawl.commit_margin_pct:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);

			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("\n        rank: 63\n"));
			Assert.That(row, Does.Contain("knob: CrawlCommitMarginPct"));
			Assert.That(row, Does.Contain("bounds: min=10,max=300,safety_floor=10,unit=percent"));
			Assert.That(row, Does.Contain("\n        prior: 50\n"));
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(row, Does.Contain("scope_keys: faction,matchup,doctrine"));
			Assert.That(row, Does.Contain("state: wired_inert_without_provider"));
			Assert.That(Regex.Matches(registry, @"\n        rank: 63\n").Count, Is.EqualTo(1), "rank 63 is used once");
		}
	}
}
