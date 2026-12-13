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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-LEARN-01 L1 FIX 2 (Leader and Orchestrator rulings after the Code Monkey / Haiku re-review of 5cdc4de8): (1) a wanted link our own queue refused holds the stall clock, (2) the admission of the goal and the
	// keep of the goal read ONE claim snapshot, (3) CrawlReach02SliceATest.cs is a pinned file and stays byte for byte as on master (its DEV-hook pin is satisfied by the planner text, not by an edit of the test).
	// New and changed pins live here, not in the pinned file.
	[TestFixture]
	public sealed class CrawlLearn01L1FixTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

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

		// ---- 1. A wanted link our own queue refused holds the clock ----

		[Test]
		public void AWantedLinkRefusedByOurOwnQueueHoldsTheClockAndAnAcceptedOrUnaskedOneRunsIt()
		{
			// StallClockRuns(lastPlanWantedALink, lastRefusalWasBudget, ownQueueRefused)
			Assert.That(CrawlGoal.StallClockRuns(true, false, true), Is.False, "wanted, but our own queue refused the claim: the bot's own stall, the clock holds");
			Assert.That(CrawlGoal.StallClockRuns(true, false, false), Is.True, "wanted and not refused: no progress means the route is stuck");
			Assert.That(CrawlGoal.StallClockRuns(false, false, true), Is.False, "nothing wanted, an old refusal flag: nothing runs");
			Assert.That(CrawlGoal.StallClockRuns(false, false, false), Is.False, "nothing wanted (own work holds the crawl): the clock holds");
			Assert.That(CrawlGoal.StallClockRuns(true, true, true), Is.True, "a spent allowance is a BUDGET refusal even when the queue also said no: the clock runs");
			Assert.That(CrawlGoal.StallClockRuns(false, true, false), Is.True, "a budget refusal runs the clock whatever else");
		}

		[Test]
		public void TheClaimMarksAnOwnQueueRefusalAndTheAllowanceMarksABudgetRefusal()
		{
			var planner = Planner();
			var claim = Section(planner, "bool IBotExpansionTargetProvider.TryClaimCrawlLink", "// CRAWL-SAFETY (S3)");
			Assert.That(Regex.Matches(claim, @"return RefusedByOwnQueue\(currentCrawlIntent\);").Count, Is.EqualTo(4),
				"the admission policy, the two bypass guards and the bypass admission each refuse through the own-queue mark");
			Assert.That(claim, Does.Not.Contain("return false;"), "no refusal bypasses the mark");
			// CRAWL FULL COMMIT S3 (gate 4 fix-forward): the spent-admission refusal is named too. It changes no mark, and says why (it follows an ACCEPTED claim of the same plan).
			Assert.That(Regex.Matches(claim, @"return RefusedBySpentAdmission\(\);").Count, Is.EqualTo(1));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlAdmissionGate.cs"), Does.Contain("static bool RefusedBySpentAdmission() => false;"));
			Assert.That(claim, Does.Contain("return AcceptedByOwnQueue(currentCrawlIntent);"));
			Assert.That(claim, Does.Contain("if (!allowanceAccepts)\n\t\t\t\tcrawlRefusalRunsClock = true;"), "the TF-1 allowance saying no is a budget refusal, not the own queue holding");
			Assert.That(claim, Does.Contain("allowanceAccepts ? AcceptedByOwnQueue(true) : false"));

			var update = Section(planner, "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			Assert.That(update, Does.Contain("crawlOwnQueueRefused = false;"), "cleared at the top of every plan, after ChooseTarget read it");

			var goal = Goal();
			var mark = Section(goal, "bool crawlOwnQueueRefused;", "bool CrawlStallClockHeld()");
			Assert.That(mark, Does.Contain("if (currentCrawlIntent)\n\t\t\t\tcrawlOwnQueueRefused = true;"), "only the refusal of the current crawl link counts");
			Assert.That(mark, Does.Contain("if (currentCrawlIntent)\n\t\t\t\tcrawlOwnQueueRefused = false;"), "an accepted claim ends it");
			Assert.That(goal, Does.Contain("CrawlGoal.StallClockRuns(wantedLinkBuilding != null, crawlRefusalRunsClock, crawlOwnQueueRefused)"));
		}

		// ---- 2. One claim snapshot for admission and keep ----

		static readonly CPos Goal45 = new(45, 32);

		// The one rule both the admission at the pick and the keep of the goal evaluate: a goal under a claim of the snapshot may not be crawled toward.
		static bool Crawlable(System.Collections.Generic.IReadOnlyList<CPos> snapshot) =>
			!ExpansionPlannerBotModule.TakenByMcvSite(Goal45, snapshot, 6);

		[Test]
		public void AGoalUnderAnAllyClaimIsJudgedTheSameWayAtAdmissionAndOnKeep()
		{
			var claimed = new[] { new CPos(44, 31) };
			var free = Array.Empty<CPos>();

			// Same snapshot: the claim denies the admission AND the keep (a goal that was never committed is never released as unreachable one plan later).
			var admitted = Crawlable(claimed);
			Assert.That(admitted, Is.False);
			Assert.That(CrawlGoal.Judge(true, 5, Crawlable(claimed), 12, double.NaN, 50), Is.EqualTo(CrawlGoalVerdict.Unreachable));

			// A free snapshot admits it and keeps it.
			Assert.That(Crawlable(free), Is.True);
			Assert.That(CrawlGoal.Judge(true, 5, Crawlable(free), 12, double.NaN, 50), Is.EqualTo(CrawlGoalVerdict.Keep));

			// That admission and keep read the SAME claim list in production is pinned on the call sites by ChooseTargetSeedsTheOneSnapshotAndEveryJudgementOfTheGoalReadsIt below.
		}

		[Test]
		public void ChooseTargetSeedsTheOneSnapshotAndEveryJudgementOfTheGoalReadsIt()
		{
			var planner = Planner();
			var choose = Section(planner, "FieldScore? ChooseTarget(List<FieldScore> scores)", "string wantedFrontDefence;");
			var snapshot = choose.IndexOf("var teamClaimCenters = LiveExpansionClaimCenters();", StringComparison.Ordinal);
			var seed = choose.IndexOf("SeedCrawlGoalContext(yards, teamClaimCenters);", StringComparison.Ordinal);
			var candidates = choose.IndexOf("scores.Where(f => CrawlLookaheadEligible(f, yards, teamClaimCenters))", StringComparison.Ordinal);
			var keep = choose.IndexOf("KeepCommittedGoal(scores, yards, teamClaimCenters, itinerary, out var flapPick)", StringComparison.Ordinal);
			Assert.That(snapshot, Is.GreaterThanOrEqualTo(0));
			Assert.That(seed, Is.GreaterThan(snapshot), "the context is seeded with the very list the candidates are ranked with");
			Assert.That(candidates, Is.GreaterThan(seed));
			Assert.That(keep, Is.GreaterThan(candidates), "and KeepCommittedGoal gets the same list");
			Assert.That(choose.Split("LiveExpansionClaimCenters()", StringSplitOptions.None).Length - 1, Is.EqualTo(1), "still exactly one claim read in the choice");

			var goal = Goal();
			Assert.That(goal, Does.Contain("crawlGoalContextTick = world.WorldTick;\n\t\t\tcrawlGoalYards = yards;\n\t\t\tcrawlGoalClaims = claims;"));

			var admits = Section(goal, "bool CrawlGoalAdmits(FieldScore field, bool fresh = false)", "/// <summary>The crawl target may be crawled toward");
			Assert.That(admits, Does.Contain("CrawlGoalContext(out var yards, out var claims);\n\t\t\treturn CrawlGoalEligible(field, yards, claims);"), "the admission reads the shared snapshot");

			var target = Section(goal, "bool CrawlTargetAdmitted(FieldScore field)", "// The best rival of the goal");
			Assert.That(target, Does.Contain("CrawlLookaheadEligible(field, yards, claims) || CrawlGoalEligible(field, yards, claims)"), "both terms of the pick admission read it");

			// The only read of the claims that is not the snapshot is the spend check, by name.
			Assert.That(Regex.Matches(goal, @"CrawlGoalEligible\(field, null, null\)").Count, Is.EqualTo(1), "the fresh branch of the spend check only");
			Assert.That(planner, Does.Contain("CrawlGoalAdmits(current, true)"));
			Assert.That(Regex.Matches(planner, @"CrawlGoalAdmits\(\w+\)").Count, Is.EqualTo(2), "the start gate and the active crawl read the snapshot");
		}

		// ---- 3. The pinned file is untouched ----

		[Test]
		public void TheSliceADevHookPinIsSatisfiedByThePlannerTextNotByAnEditOfThePinnedTest()
		{
			// The pin of CrawlReach02SliceATest.cs, verbatim: the hook sits directly in the refusal block, four tabs deep.
			Assert.That(Planner(), Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tLogCrawlStartRefusal(proposed, buildingCells);\n#endif\n"));

			var update = Section(Planner(), "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			var gate = Section(update, "if (CrawlFieldLookaheadOn && Target is FieldScore proposed && !CrawlLookaheadEligible(proposed))", "var crawlRefineryBlocks");
			Assert.That(gate.IndexOf("LogCrawlStartRefusal(proposed", StringComparison.Ordinal), Is.LessThan(gate.IndexOf("if (!CrawlGoalAdmits(proposed))", StringComparison.Ordinal)),
				"the DEV line comes first (it states the hop-window numbers), then the goal admission decides");
		}
	}
}
