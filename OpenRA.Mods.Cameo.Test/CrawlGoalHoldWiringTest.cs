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
using Facts = OpenRA.Mods.Cameo.Traits.BotModules.CrawlGoalHold.Facts;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S2 part b: the planner is wired to the D4 rules behind the row crawl_goal_hold. The pure rules are pinned in CrawlGoalHoldTest; this file pins
	// the wiring (source text) and the reasons the wiring can produce.
	[TestFixture]
	public sealed class CrawlGoalHoldWiringTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Goal() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs");

		static string Hold() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoalHold.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndRegistered()
		{
			Assert.That(AblationIds.CrawlGoalHold, Is.EqualTo("crawl_goal_hold"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_goal_hold"));
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlGoalHold = false;"), "off in code");
			Assert.That(Hold(), Does.Contain("bool CrawlGoalHoldOn => Info.CrawlGoalHold && CrawlGoalCommitOn && !ablateCrawlGoalHold.Off(player, AblationIds.CrawlGoalHold);"));

			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlGoalHold: true\n"));
			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_goal_hold: [crawl_goal_commit]"));
			Assert.That(switches, Does.Contain("\n  crawl_goal_hold: restraint"));
			Assert.That(switches, Does.Contain("      CrawlGoalHold: true"));
		}

		[Test]
		public void WithTheRowOnTheJudgeReadsNoChallenger()
		{
			var keep = Section(Goal(), "FieldScore? KeepCommittedGoal(", "void CommitCrawlGoalAtPick()");
			var branch = keep.IndexOf("if (CrawlGoalHoldOn)\n\t\t\t\treturn KeepHeldGoal(goalIndex, present, goal, yards, teamClaimCenters, itinerary);", StringComparison.Ordinal);
			Assert.That(branch, Is.GreaterThan(0), "the row branches to the hold judge");
			Assert.That(branch, Is.LessThan(keep.IndexOf("var flapGuard = CrawlGoalFlapGuardOn && itinerary != null;", StringComparison.Ordinal)), "before any challenger is looked up");
			Assert.That(branch, Is.LessThan(keep.IndexOf("CrawlGoal.Judge(", StringComparison.Ordinal)), "the old judge is not reached");

			var held = Section(Hold(), "FieldScore? KeepHeldGoal(", "string HoldReleaseReason(");
			Assert.That(held, Does.Not.Contain("Challenger"), "no challenger");
			Assert.That(held, Does.Not.Contain("CrawlGoal.Judge"), "no margin judge");
			Assert.That(held, Does.Not.Contain(".Score"), "no score is read");
			Assert.That(held, Does.Contain("var reason = CrawlGoalHold.Release(facts);\n\t\t\tif (reason == null)\n\t\t\t\treturn goal;"), "kept unless the pure rule names a reason");
			Assert.That(held, Does.Contain("SaveReleasedCommit(goalIndex);"), "a release keeps the same-plan recommit clocks, as the row-off release does");
			Assert.That(held, Does.Contain("crawlCommitIndex = -1;"));
		}

		[Test]
		public void RowOffNothingChanges()
		{
			// The only reads of the new state are behind CrawlGoalHoldOn: the judge branch and the reason words.
			Assert.That(Hold(), Does.Contain("if (reason == \"pause_bound_parked\")\n\t\t\t\treturn CrawlGoalHold.ContestedParked;"));
			var goal = Goal();
			Assert.That(goal.Split(new[] { "CrawlGoalHoldOn" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "one read in the goal file: the judge branch");
			Assert.That(Planner(), Does.Not.Contain("CrawlGoalHoldOn"), "the planner file only notes causes; it decides nothing with the row");
		}

		[Test]
		public void TheScoringLoopNotesTheCauseInEveryBuild()
		{
			// The DEV note (NoteCrawlGoalDrop) is compiled away in a release build; the judge needs the cause there too.
			var hold = Hold();
			var note = Section(hold, "void HoldCrawlGoalDrop(int field, string cause)", "readonly Dictionary<int, string> crawlParkWhy");
			Assert.That(note, Does.Not.Contain("#if"), "not DEV only");
			Assert.That(note, Does.Contain("if (field < 0 || field != crawlCommitIndex)\n\t\t\t\treturn;"), "kept for the committed goal only");
			Assert.That(hold, Does.Not.Contain("[System.Diagnostics.Conditional"));

			var planner = Planner();
			foreach (var cause in new[] { "Depleted", "OfTaken(value)", "Parked", "CrawlParked", "TakenAlly" })
				Assert.That(planner, Does.Contain("HoldCrawlGoalDrop(i, CrawlLostCause." + cause + ");"), cause);
		}

		[Test]
		public void AParkedGoalEndsWithTheReasonOfItsPark()
		{
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRoute.cs"),
				Does.Contain("crawlParkedUntil[goal.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;\n\t\t\t\tNoteCrawlParkWhy(goal.Index, CrawlGoalHold.BlockedNoPath);"));
			Assert.That(Planner(),
				Does.Contain("crawlParkedUntil[Target.Value.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;\n\t\t\tNoteCrawlParkWhy(Target.Value.Index, CrawlGoalHold.BlockedNoForward);"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlLink01.cs"),
				Does.Contain("crawlParkedUntil[target.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;\n\t\t\tNoteCrawlParkWhy(target.Index, CrawlGoalHold.InReachParked);"),
				"review N2: the in-reach park is not a no-forward block");
			Assert.That(CrawlGoalHold.InReachParked, Is.EqualTo("in_reach_parked"));
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlGoalHold.InReachParked, false, false, false, false, false, false)), Is.EqualTo("in_reach_parked"));

			// Review N3: a goal an own refinery serves is released as reached and writes no crawl_goal_lost row.
			Assert.That(Hold(), Does.Contain("if (!present && !CrawlGoalHold.IsServed(reason))\n\t\t\t\tRecordCrawlGoalLost(goalIndex);"));

			// A park for another reason (stall, pause bound, lost links) clears the note, so an old reason is never reused.
			Assert.That(Planner(), Does.Contain("crawlParkedUntil[idx] = tick + Info.CrawlStickyExpiryTicks;\n\t\t\tcrawlParkWhy.Remove(idx);"));
			Assert.That(Planner(), Does.Contain("crawlParkedUntil[Target.Value.Index] = pauseTick + Info.CrawlPauseParkTicks;\n\t\t\t\t\tcrawlParkWhy.Remove(Target.Value.Index);"));
			Assert.That(Planner(), Does.Contain("crawlParkedUntil[Target.Value.Index] = tick + Info.LossParkTicks;\n\t\t\t\t\tcrawlParkWhy.Remove(Target.Value.Index);"));

			// The reason travels as the lost cause of a goal the plan no longer scores.
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlGoalHold.BlockedNoPath, false, false, false, false, false, false)), Is.EqualTo("blocked_no_path"));
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlGoalHold.BlockedNoForward, false, false, false, false, false, false)), Is.EqualTo("blocked_no_forward"));
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlLostCause.CrawlParked, false, false, false, false, false, false)), Is.EqualTo("lost_crawl_parked"), "no note (after a load)");
		}

		[Test]
		public void TheReasonsTheWiringCanProduce()
		{
			// kept: present, needs links, crawlable
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, false, false, true, false, false, false)), Is.Null);

			// reached: the centre is in reach (this slice), or an own refinery serves the field
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, true, false, true, false, false, false)), Is.EqualTo("reached"));
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlLostCause.ServedOwn, false, false, false, false, false, false)), Is.EqualTo("reached"));

			// gone
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlLostCause.Depleted, false, false, false, false, false, false)), Is.EqualTo("lost_depleted"));
			Assert.That(CrawlGoalHold.Release(new Facts(false, CrawlLostCause.NotScored, false, false, false, false, false, false)), Is.EqualTo("lost_not_scored"));

			// present but no longer crawlable (an MCV took the site, beyond the cap)
			Assert.That(CrawlGoalHold.Release(new Facts(true, null, false, false, false, false, false, false)), Is.EqualTo("unreachable"));
		}

		[Test]
		public void ReachedStaysTheCentreInReachUntilTheLinkWantCanGoOn()
		{
			// Design D4 wants "an own refinery can stand flush". The link want asks for targetHops > 0, so a goal kept at hops <= 0 would want no link and no clock would end it.
			Assert.That(Hold(), Does.Contain("static bool HoldReached(FieldScore goal) => goal.Hops <= 0;"));
			Assert.That(Planner(), Does.Contain("driveBaseCrawl && linkAvailable && targetHops > 0 && claimableAnchorsInReach == 0;"), "the reason the stricter reading waits");
		}
	}
}
