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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-LEARN-01 F6a FORWARD CRAWL (Orchestrator FIX_PLAN_20261209B_01 F6; ablation row crawl_forward). The 12-09 playtest refused the crawl link 11 times with claimable_anchors_in_reach: while any refinery anchor was
	// claimable in reach no link was wanted, so the chain only grew when a reactor happened to be queued. These tests pin the pure release (CrawlForward), the want it gives through LinkBuildingWanted, the planner wiring
	// (the refinery keeps its place, the unbuildable-refinery bypass keeps its own path) and the registry rows.
	[TestFixture]
	public sealed class CrawlLearn01F6aTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Forward() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlForward.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		// ---- 1. The pure release ----

		[Test]
		public void ACommittedFarGoalIsTheTargetOfThePlanWithTheCommitOnAndLinksStillNeeded()
		{
			Assert.That(CrawlForward.CommittedFarGoal(true, 7, 7, 3), Is.True);
			Assert.That(CrawlForward.CommittedFarGoal(false, 7, 7, 3), Is.False, "the commit row is off");
			Assert.That(CrawlForward.CommittedFarGoal(true, -1, 7, 3), Is.False, "no goal is committed");
			Assert.That(CrawlForward.CommittedFarGoal(true, 7, 4, 3), Is.False, "the target is another field than the committed goal");
			Assert.That(CrawlForward.CommittedFarGoal(true, 7, null, null), Is.False, "no target");
			Assert.That(CrawlForward.CommittedFarGoal(true, 7, 7, 0), Is.False, "the goal is in reach: nothing to crawl");
			Assert.That(CrawlForward.CommittedFarGoal(true, 7, 7, -1), Is.False);
		}

		[Test]
		public void OnlyTheRowOnWithACommittedFarGoalAndALinkBuildingReleasesTheBlock()
		{
			foreach (var blocks in new[] { 0, 1, 3 })
				foreach (var rowOn in new[] { false, true })
					foreach (var committed in new[] { false, true })
						foreach (var link in new[] { false, true })
						{
							var expected = rowOn && committed && link ? 0 : blocks;
							Assert.That(CrawlForward.Blocks(blocks, rowOn, committed, link), Is.EqualTo(expected), $"blocks {blocks} row {rowOn} committed {committed} link {link}");
						}
		}

		[Test]
		public void ARefineryAnchorInReachHoldsTheLinkWithTheRowOffAndNotWithTheRowOn()
		{
			// 12-09 playtest: 3 claimable anchors in reach, the goal 5 hops away, a link building available.
			const int claimable = 3;
			Assert.That(ExpansionPlannerBotModule.LinkBuildingWanted(true, 5, CrawlForward.Blocks(claimable, false, true, true), true), Is.False, "row off: claimable_anchors_in_reach");
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(true, 5, CrawlForward.Blocks(claimable, false, true, true), true), Is.EqualTo("claimable_anchors_in_reach"));
			Assert.That(ExpansionPlannerBotModule.LinkBuildingWanted(true, 5, CrawlForward.Blocks(claimable, true, true, true), true), Is.True, "row on: the committed far goal is crawled toward");
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(true, 5, CrawlForward.Blocks(claimable, true, true, true), true), Is.EqualTo("wanted"));
		}

		[Test]
		public void TheRowNeverWantsALinkTheOtherGatesRefuse()
		{
			// A goal in reach, no link building, no target and the drive-crawl switch off keep their own reasons whatever the row says.
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(true, 0, CrawlForward.Blocks(2, true, CrawlForward.CommittedFarGoal(true, 7, 7, 0), true), true), Is.EqualTo("target_in_reach"),
				"a goal in reach is not a committed FAR goal: nothing is released and the want stays off");
			Assert.That(CrawlForward.Blocks(2, true, CrawlForward.CommittedFarGoal(true, 7, 7, 0), true), Is.EqualTo(2));
			Assert.That(ExpansionPlannerBotModule.LinkBuildingWanted(true, 5, CrawlForward.Blocks(2, true, true, false), false), Is.False, "no link building");
			Assert.That(ExpansionPlannerBotModule.LinkBuildingWanted(false, 5, CrawlForward.Blocks(2, true, true, true), true), Is.False, "the drive-crawl switch is off");
			Assert.That(ExpansionPlannerBotModule.LinkBuildingWanted(true, null, CrawlForward.Blocks(2, true, false, true), true), Is.False, "no target field");
		}

		// ---- 2. The planner ----

		[Test]
		public void TheBlockCountIsReleasedAfterTheUnbuildableBypassAndBeforeTheWantIsJudged()
		{
			var update = Section(Planner(), "var crawlRefineryBlocks = CrawlRefineryBlockCount(claimableAnchorsInReach,", "crawlTargetEdge = LinkTargetEdge(fields, Target.Value, buildingTiles);");
			var count = update.IndexOf("HasRefineryWorkOrOption);", StringComparison.Ordinal);
			var lift = update.IndexOf("crawlRefineryBlocks = CrawlForwardBlocks(crawlRefineryBlocks, link.Info != null);", StringComparison.Ordinal);
			var judge = update.IndexOf("if (!LinkBuildingWanted(Info.DriveBaseCrawl, Target?.Hops, crawlRefineryBlocks, link.Info != null))", StringComparison.Ordinal);
			Assert.That(count, Is.GreaterThan(0));
			Assert.That(lift, Is.GreaterThan(count), "the existing unbuildable-refinery bypass is computed first, the row releases what is left");
			Assert.That(judge, Is.GreaterThan(lift), "the want is judged on the released count");
			Assert.That(update, Does.Contain("crawlWantForward = crawlRefineryBlocks != blocksBeforeForward;"));
			Assert.That(update, Does.Contain("RecordCrawlForward(claimableAnchorsInReach, link.Info?.Name);"));
			Assert.That(update, Does.Contain("RecordCrawlRefusal(LinkWantOffReason(Info.DriveBaseCrawl, Target?.Hops, crawlRefineryBlocks, link.Info != null), Target);"), "the refusal row reads the same count");
		}

		[Test]
		public void AForwardWantIsNotTheUnbuildableRefineryBypass()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("crawlWantBypassedRefineryGate = claimableAnchorsInReach > 0 && crawlRefineryBlocks == 0 && !crawlWantForward;"),
				"the bypass flag (claim-time check, power reclassification) stays for the unbuildable-refinery path only");
			var claim = Section(planner, "bool IBotExpansionTargetProvider.TryClaimCrawlLink(object owner, string item, int cost)", "// CRAWL-SAFETY (S3): the front-defence want");
			Assert.That(claim, Does.Contain("if (currentCrawlIntent && crawlWantBypassedRefineryGate)"), "the claim path is untouched");
			Assert.That(claim, Does.Not.Contain("crawlWantForward"), "a forward want rides the ordinary admission: the TF-1 allowance, the safety gates and the queue's own rules");
		}

		[Test]
		public void TheRefineryKeepsItsPlaceInTheQueueAndTheReleaseNeedsTheCommit()
		{
			var forward = Forward();
			Assert.That(forward, Does.Contain("bool CrawlForwardOn => Info.CrawlForward && CrawlGoalCommitOn && !ablateCrawlForward.Off(player, AblationIds.CrawlForward);"));
			Assert.That(forward, Does.Contain("CrawlForward.CommittedFarGoal(CrawlGoalCommitOn, crawlCommitIndex, Target?.Index, Target?.Hops)"));
			Assert.That(forward, Does.Not.Contain("wantedLinkBuilding"), "the release sets no want of its own");
			Assert.That(forward, Does.Not.Contain("crawlCommitIndex ="), "and never sets or clears the commit");

			// The queue manager serves the expansion refinery before the planner's wants (stage S2), the property the release relies on.
			var stages = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Stages.cs");
			var refinery = stages.IndexOf("var refinery = ChooseWantedRefinery(queue, buildable, power);", StringComparison.Ordinal);
			var wants = stages.IndexOf("PlannerWantsCA.Order(law.WantedMcvPrerequisite, law.WantedFrontDefence, law.WantedLinkBuilding)", StringComparison.Ordinal);
			Assert.That(refinery, Is.GreaterThan(0));
			Assert.That(wants, Is.GreaterThan(refinery), "the refinery is asked for before the planner's wants");
		}

		[Test]
		public void TheDecisionRowIsObservationOnlyAndWrittenOncePerGoal()
		{
			var record = Section(Forward(), "void RecordCrawlForward(", "\n\t\t}\n\t}\n}");
			Assert.That(record, Does.Contain("if (!CrawlDecisionLogOn || Target is not FieldScore target || crawlForwardLoggedField == target.Index)\n\t\t\t\treturn;"));
			Assert.That(record, Does.Contain(".Str(\"decision\", \"crawl_forward\")"));
			foreach (var column in new[] { "field", "hops", "anchors" })
				Assert.That(record, Does.Contain($".Int(\"{column}\""), column);

			Assert.That(record, Does.Contain(".Str(\"link\", linkName ?? string.Empty)"));
			Assert.That(record, Does.Not.Contain("CrawlForwardOn"), "the log reads the state, it never decides");
		}

		// ---- 3. Registration ----

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndHasItsAblationIdSwitchGroupEffectClassAndDependency()
		{
			Assert.That(AblationIds.CrawlForward, Is.EqualTo("crawl_forward"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_forward"), "the dev ablation switch can name the row");
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlForward = false;"), "off in code, armed in ai.yaml");

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\t\tCrawlForward: true\n"), "armed for the generic bots");
			Assert.That(ai.IndexOf("\t\tCrawlForward: true\n", StringComparison.Ordinal), Is.GreaterThan(ai.IndexOf("\t\tCrawlGoalCommit: true\n", StringComparison.Ordinal)), "after the commit it needs");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_forward:"), "the group");
			Assert.That(switches, Does.Contain("\n  crawl_forward: capability"), "the effect class");
			Assert.That(switches, Does.Contain("      CrawlForward: true"));
			Assert.That(switches, Does.Contain("\n  crawl_forward: [crawl_goal_commit]"), "the co-arm dependency the applier enforces: CrawlForwardOn needs the commit");
			Assert.That(Regex.Matches(switches, @"\n  crawl_forward:").Count, Is.EqualTo(3), "needs, effect class, group");
		}
	}
}
