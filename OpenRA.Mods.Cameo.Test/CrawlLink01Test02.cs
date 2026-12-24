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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;
using Verdict = OpenRA.Mods.CA.Traits.CrawlProbeCA.Verdict;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-LINK-01 (PLAYTEST_20261210_6V6_BEHAV_RCA_01 A): 275 of 447 crawl links of the 12-10 6v6 were placed at a base cell and advanced nothing, and every link was the cheapest power plant.
	// F1 crawl_link_probe_veto: a link the probe proved exhausted is never bought. Pure rules for the decisions, source pins for the wiring and the rows (off in code, armed in ai.yaml, registered).
	[TestFixture]
	public sealed class CrawlLink01Test02
	{
		// GATE-FIX e738fb65 successor: source shape changed in reviewed commit 23630565c; pinned original remains unedited.
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Probe() => Source(Dir + "BaseBuilderQueueManagerCA.CrawlProbe.cs");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Link01() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlLink01.cs");

		static string Section(string src, string from, string to)
		{
			var start = src.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = src.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return src.Substring(start, end - start);
		}

		// F1: only a proven exhaustion is refused, and with the veto K1 never starts it; found and pending links are never refused and start as today.
		[Test]
		public void F1_TheVetoMapsOnlyTheExhaustedVerdictToNoStart()
		{
			Assert.That(CrawlProbeCA.NoAlternativeMayStart(true, Verdict.Exhausted), Is.False, "veto on: an exhausted link is never bought");
			Assert.That(CrawlProbeCA.NoAlternativeMayStart(false, Verdict.Exhausted), Is.True, "veto off: K1 as before");
			Assert.That(CrawlProbeCA.NoAlternativeMayStart(true, Verdict.Found), Is.True, "a link that really advances is kept");
			Assert.That(CrawlProbeCA.NoAlternativeMayStart(true, Verdict.Pending), Is.True);

			Assert.That(CrawlProbeCA.Refuses(true, true, true, Verdict.Found), Is.False, "found: never refused, so the veto never sees it");
			Assert.That(CrawlProbeCA.Refuses(true, true, true, Verdict.Pending), Is.False);
			Assert.That(CrawlProbeCA.Refuses(true, true, true, Verdict.Exhausted), Is.True);
		}

		[Test]
		public void F1_WithTheVetoTheTargetParksAtTheClaimWhateverTookTheLane()
		{
			Assert.That(CrawlProbeCA.ParksTarget("powr", null, true), Is.True, "an idle lane parks too: no K1 start follows");
			Assert.That(CrawlProbeCA.ParksTarget("powr", "barr", true), Is.True, "the rescue may still start a non-link item");
			Assert.That(CrawlProbeCA.ParksTarget(null, "barr", true), Is.False, "no refusal on this sweep");
			Assert.That(CrawlProbeCA.ParksTarget(null, null, true), Is.False);

			// veto off: exactly the X6 rule
			Assert.That(CrawlProbeCA.ParksTarget("powr", null, false), Is.EqualTo(CrawlProbeCA.ParksTarget("powr", null)));
			Assert.That(CrawlProbeCA.ParksTarget("powr", "barr", false), Is.EqualTo(CrawlProbeCA.ParksTarget("powr", "barr")));
			Assert.That(CrawlProbeCA.ParksTarget("powr", "powr", false), Is.EqualTo(CrawlProbeCA.ParksTarget("powr", "powr")));
		}

		[Test]
		public void F1_K1ReturnsNoStartUnderTheVetoAndTheSettleParks()
		{
			var probe = Probe();
			Assert.That(probe, Does.Contain("bool CrawlProbeVetoOn(IBotExpansionTargetProvider law) => CrawlKeepCashOn(law) && law.CrawlLinkProbeVeto;"));

			var k1 = Section(probe, "CrawlProbeNoAlternative(ProductionQueue queue", "bool CrawlProbeNoAlternativeAdmits(");
			var veto = k1.IndexOf("if (!CrawlProbeCA.NoAlternativeMayStart(CrawlProbeVetoOn(law), crawlProbe.Item == link ? crawlProbe.Verdict : CrawlProbeCA.Verdict.Exhausted))", StringComparison.Ordinal);
			Assert.That(veto, Is.GreaterThan(k1.IndexOf("var link = crawlProbeRefused;", StringComparison.Ordinal)));
			Assert.That(veto, Is.LessThan(k1.IndexOf("return CrawlProbeNoAlternativeAdmits(", StringComparison.Ordinal)), "the veto comes before any K1 test (no claim, no base-cell walk)");
			Assert.That(k1, Does.Contain("crawlProbeVetoed = link;\n\t\t\t\treturn null;"));
			Assert.That(k1, Does.Contain("crawlProbeVetoed = null;"), "reset each sweep");

			Assert.That(probe, Does.Contain("else if (law != null && CrawlProbeCA.ParksTarget(refused, started, CrawlProbeVetoOn(law)) && law.WantedLinkBuilding == refused)\n\t\t\t\tlaw.CrawlLinkNoAdvance();"),
				"the park reuses CrawlLinkNoAdvance (CrawlNoAdvanceParkTicks); the law null-guard comes first (Fable F1: a null law with another item started must not dereference, row on or off)");
			var settle = Section(probe, "void CrawlProbeSettle(", "CrawlProbeObserved(refused,");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(settle, @"law\.WantedLinkBuilding").Count,
				Is.EqualTo(System.Text.RegularExpressions.Regex.Matches(settle, @"law != null && ").Count), "every law dereference in the settle is null-guarded");
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.QueueBusy01.cs"), Does.Contain("else if (info.Name == crawlProbeVetoed) // CRAWL-LINK-01 F1"), "the vetoed link counts as no_legal_space");
		}

		[Test]
		public void F1_OffInCodeArmedInYamlAndRegistered()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlLinkProbeVeto, Is.False, "off in code");
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlLinkProbeVeto = false;"));
			Assert.That(Source("mods/CA/Traits/BotModules/IBotExpansionTargetProvider.cs"), Does.Contain("bool CrawlLinkProbeVeto => false;"), "every other provider: off");
			Assert.That(Link01(), Does.Contain("bool CrawlLinkProbeVetoOn => Info.CrawlLinkProbeVeto && CrawlExhaustedKeepCashOn && !ablateCrawlLinkProbeVeto.Off(player, AblationIds.CrawlLinkProbeVeto);"));
			Assert.That(Link01(), Does.Contain("bool IBotExpansionTargetProvider.CrawlLinkProbeVeto => CrawlLinkProbeVetoOn;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlExhaustedKeepCash: true\n\t\t# CRAWL-LINK-01 F1 PROBE VETO"), "next to the probe row");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlLinkProbeVeto: true\n"));

			Assert.That(AblationIds.CrawlLinkProbeVeto, Is.EqualTo("crawl_link_probe_veto"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_link_probe_veto"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_link_probe_veto: [crawl_link_probe]"));
			Assert.That(switches, Does.Contain("\n  crawl_link_probe_veto: restraint"));
			Assert.That(switches, Does.Contain("\n  crawl_link_probe_veto:             # CRAWL-LINK-01 F1"));
			Assert.That(switches, Does.Contain("\n      CrawlLinkProbeVeto: true\n"));
		}

		// F2 (S21_RULING_01 ruling 6, no hard cap): the per-bot ledger keeps paid links across field switches until progress settles them or they are written off; nothing outstanding always admits.
		[Test]
		public void F2_NothingOutstandingAlwaysAdmitsAndTheAllowanceBoundsTheRest()
		{
			var ledger = new CrawlLinkCommitment();
			Assert.That(ledger.Admits(5000, 0), Is.True, "nothing outstanding: admitted even with an allowance of 0 (the link the crawl needs is never refused)");

			// two links toward two different fields: TF-1 opened a fresh episode for each, the ledger keeps both
			ledger.Paid(600);
			ledger.Paid(700);
			Assert.That(ledger.OutstandingCount, Is.EqualTo(2));
			Assert.That(ledger.OutstandingCost, Is.EqualTo(1300));
			Assert.That(ledger.Admits(700, 2000), Is.True, "1300 + 700 fits 2000");
			Assert.That(ledger.Admits(701, 2000), Is.False, "1300 + 701 does not");
			Assert.That(ledger.Admits(1, 0), Is.False, "allowance 0: one outstanding link at a time");

			ledger.Paid(-50);
			Assert.That(ledger.OutstandingCost, Is.EqualTo(1300), "a negative cost counts as 0");
			Assert.That(ledger.OutstandingCount, Is.EqualTo(3));
		}

		[Test]
		public void F2_ProgressSettlesEveryFieldAndEndsTheStreak()
		{
			var ledger = new CrawlLinkCommitment();
			ledger.Paid(600);
			Assert.That(ledger.Replan(2), Is.EqualTo(0));
			Assert.That(ledger.Replan(2), Is.EqualTo(1), "written off at the second re-plan without progress");
			Assert.That(ledger.Streak, Is.EqualTo(1));
			Assert.That(ledger.OutstandingCost, Is.EqualTo(0));
			Assert.That(ledger.Admits(9999, 0), Is.True, "written off = no longer outstanding: the next link is admitted");

			ledger.Paid(600);
			ledger.Paid(600);
			Assert.That(ledger.Progress(), Is.EqualTo(2));
			Assert.That(ledger.Streak, Is.EqualTo(0), "progress ends the streak");
			Assert.That(ledger.OutstandingCount, Is.EqualTo(0));
			Assert.That(ledger.Settled, Is.EqualTo(2));
			Assert.That(ledger.WrittenOff, Is.EqualTo(1));
		}

		[Test]
		public void F2_EachWriteOffHalvesTheAllowanceButNeverBlocksTheNextLink()
		{
			Assert.That(CrawlLinkCommitment.EffectiveAllowance(2000, 0), Is.EqualTo(2000));
			Assert.That(CrawlLinkCommitment.EffectiveAllowance(2000, 1), Is.EqualTo(1000));
			Assert.That(CrawlLinkCommitment.EffectiveAllowance(2000, 3), Is.EqualTo(250));
			Assert.That(CrawlLinkCommitment.EffectiveAllowance(99999, 0), Is.EqualTo(CrawlLinkCommitment.MaxAllowance), "clamped to the knob bounds");
			Assert.That(CrawlLinkCommitment.EffectiveAllowance(-5, 0), Is.EqualTo(0));
			Assert.That(CrawlLinkCommitment.EffectiveAllowance(CrawlLinkCommitment.MaxAllowance, CrawlLinkCommitment.MaxStreak), Is.EqualTo(0));

			var ledger = new CrawlLinkCommitment();
			for (var i = 0; i < CrawlLinkCommitment.MaxStreak + 5; i++)
			{
				Assert.That(ledger.Admits(600, 2000), Is.True, "after every write-off nothing is outstanding, so one more link is always admitted");
				ledger.Paid(600);
				ledger.Replan(1);
			}

			Assert.That(ledger.Streak, Is.EqualTo(CrawlLinkCommitment.MaxStreak), "the streak saturates");
			ledger.Paid(600);
			Assert.That(ledger.Admits(600, 2000), Is.False, "with a long streak only one link is outstanding at a time");
			Assert.That(ledger.Replan(0), Is.EqualTo(0), "write-off 0 or less: nothing is written off");
		}

		[Test]
		public void F2_TheLedgerIsChargedWhereTF1PaysAgedEveryPlanAndGatesTheOptionalAdmission()
		{
			var planner = Planner();
			var update = Section(planner, "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			Assert.That(update, Does.Contain("crawlAllowance.Reconcile(inflightByOwner, Info.OptionalLinkPendingReplans, crawlLinkPaidPending);"), "paid claims queue, kept over plans that end early");
			Assert.That(update, Does.Contain("CrawlLinkCommitmentReplan(crawlLinkPaidPending);\n\t\t\tcrawlLinkPaidPending.Clear();"));
			var age = update.IndexOf("CrawlLinkCommitmentReplan(", StringComparison.Ordinal);
			Assert.That(age, Is.GreaterThan(update.IndexOf("crawlAllowance.ForTarget(Target.Value.Center);", StringComparison.Ordinal)),
				"Fable N1: aged only at a plan that reaches the TF-1 measure, never on a plan an earlier gate ended");
			Assert.That(age, Is.LessThan(update.IndexOf("if (crawlAllowance.NoteDistance(", StringComparison.Ordinal)), "aged before progress can settle");
			Assert.That(update, Does.Contain("if (crawlAllowance.NoteDistance(distanceSq, crawlTargetEdge, Info.OptionalLinkNonprogressReplans, CrawlGoalCommitOn, distanceSq >= 0 && ConsumeCrawlRouteProgress()))\n\t\t\t\tCrawlLinkCommitmentProgress();"));
			Assert.That(update, Does.Contain("var commitAdmits = CrawlLinkCommitmentAdmits(link.Cost);\n\t\t\tvar admissible = allowanceAdmits && commitAdmits && safetyAdmits;"));
			Assert.That(update, Does.Contain("if (!OptionalLinkAdmitted(mandatoryPower, admissible))"), "mandatory power bypasses the ledger as it bypasses the allowance");
			Assert.That(update, Does.Contain(": allowanceAdmits ? \"outstanding commitment\""), "the DEV reason of a ledger refusal");
			Assert.That(planner, Does.Contain("newlyPaidCosts?.Add(claim.Cost);"), "the ledger records exactly the claims TF-1 marks paid");

			var link = Link01();
			Assert.That(link, Does.Contain("bool CrawlLinkCommitmentOn => Info.CrawlLinkCommitment && Info.BoundCrawlLinkSupply && !ablateCrawlLinkCommitment.Off(player, AblationIds.CrawlLinkCommitment);"));
			Assert.That(link, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, CrawlLinkCommitment.AllowanceKnob, CrawlLinkCommitment.ClampAllowance(Info.CrawlLinkCommitAllowance),"), "the learned knob, clamped");
			Assert.That(link, Does.Contain("if (!CrawlLinkCommitmentOn)\n\t\t\t\treturn true;"), "row off: always admits");
			Assert.That(CrawlLinkCommitment.AllowanceKnob, Is.EqualTo("crawl.link_commit_allowance"));
		}

		[Test]
		public void F2_TF1NoteDistanceReportsProgress()
		{
			var allowance = new ExpansionPlannerBotModule.CrawlLinkAllowance();
			allowance.ForTarget(new CPos(50, 50));
			var aim = new CPos(40, 40);
			Assert.That(allowance.NoteDistance(100, aim, 6), Is.False, "a new aim is a baseline");
			Assert.That(allowance.NoteDistance(100, aim, 6), Is.False, "no change");
			Assert.That(allowance.NoteDistance(64, aim, 6), Is.True, "closer = progress");
			Assert.That(allowance.NoteDistance(-1, aim, 6), Is.False, "no measure");
		}

		[Test]
		public void F2_OffInCodeArmedInYamlAndRegistered()
		{
			var info = new ExpansionPlannerBotModuleInfo();
			Assert.That(info.CrawlLinkCommitment, Is.False, "off in code");
			Assert.That(info.CrawlLinkCommitAllowance, Is.EqualTo(2000));
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlLinkCommitment = false;"));
			Assert.That(Planner(), Does.Not.Contain("CrawlLinkBotCap"), "the hard per-bot cap is gone (S21 ruling 6)");

			var yaml = Source("packaging/ai.yaml");
			var commitment = yaml.IndexOf("\t\tCrawlLinkCommitment: true\n", StringComparison.Ordinal);
			var allowance = yaml.IndexOf("\t\tCrawlLinkCommitAllowance: 2000\n", StringComparison.Ordinal);
			Assert.That(commitment, Is.GreaterThanOrEqualTo(0), "armed in yaml");
			Assert.That(allowance, Is.GreaterThan(commitment), "the prior allowance remains after the inserted scored-need fields");

			Assert.That(AblationIds.CrawlLinkCommitment, Is.EqualTo("crawl_link_commitment"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_link_commitment"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_link_commitment: restraint"));
			Assert.That(switches, Does.Contain("\n  crawl_link_commitment:             # CRAWL-LINK-01 F2"));
			Assert.That(switches, Does.Contain("\n      CrawlLinkCommitment: true\n"));
			Assert.That(switches, Does.Not.Contain("crawl_link_bot_cap"));
		}

		// F3: the claim reach of ClaimOrder (CVec.Length of the frontier-to-edge distance, at most ReachCells) decides "in reach"; the 12-10 admissions with distSq <= 4 are all in reach.
		[Test]
		public void F3_TheEdgeIsInReachByTheClaimMeasure()
		{
			Assert.That(CrawlLink01.EdgeInReach(1, 6), Is.True, "RCA: 'ADMITTED target 99,104 aim 108,101 distSq 1'");
			Assert.That(CrawlLink01.EdgeInReach(4, 6), Is.True);
			Assert.That(CrawlLink01.EdgeInReach(0, 6), Is.True, "the frontier stands on the edge");
			Assert.That(CrawlLink01.EdgeInReach(36, 6), Is.True, "Length 6 = ReachCells");
			Assert.That(CrawlLink01.EdgeInReach(48, 6), Is.True, "Length is the floor root: 6.9 reads 6, as in ClaimOrder");
			Assert.That(CrawlLink01.EdgeInReach(49, 6), Is.False, "Length 7: a link is still wanted");
			Assert.That(CrawlLink01.EdgeInReach(-1, 6), Is.False, "no frontier evidence");
			Assert.That(CrawlLink01.EdgeInReach(int.MaxValue, 6), Is.False);

			for (var x = 0; x <= 12; x++)
				for (var y = 0; y <= 12; y++)
					Assert.That(CrawlLink01.EdgeInReach(new CVec(x, y).LengthSquared, 6), Is.EqualTo(new CVec(x, y).Length <= 6), "the same measure as CVec.Length <= ReachCells");
		}

		[Test]
		public void F3_AFieldInReachParksBeforeTheRouteAndEveryGate()
		{
			var update = Section(Planner(), "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			var edge = update.IndexOf("crawlTargetEdge = LinkTargetEdge(fields, Target.Value, buildingTiles);", StringComparison.Ordinal);
			var park = update.IndexOf("if (CrawlLinkInReachParks(buildingTiles))\n\t\t\t{\n\t\t\t\tfrontSafety.ResetCorridor();\n\t\t\t\treturn;\n\t\t\t}", StringComparison.Ordinal);
			Assert.That(edge, Is.GreaterThanOrEqualTo(0));
			Assert.That(park, Is.GreaterThan(edge), "the field edge is the measure, not a route waypoint");
			Assert.That(park, Is.LessThan(update.IndexOf("ApplyCrawlRoute(", StringComparison.Ordinal)));
			Assert.That(park, Is.LessThan(update.IndexOf("var mandatoryPower = ", StringComparison.Ordinal)));
			Assert.That(park, Is.LessThan(update.IndexOf("crawlAllowance.ForTarget(", StringComparison.Ordinal)));

			var link = Link01();
			Assert.That(link, Does.Contain("bool CrawlLinkInReachOn => Info.CrawlLinkInReach && CrawlAdvanceOnlyOn && !ablateCrawlLinkInReach.Off(player, AblationIds.CrawlLinkInReach);"));
			var parks = Section(link, "bool CrawlLinkInReachParks(List<CPos> buildingTiles)", "\n\t\t}\n");
			Assert.That(parks, Does.Contain("if (!CrawlLink01.EdgeInReach(frontierSq, Info.ReachCells))"), "the planner's own claim reach");
			Assert.That(parks, Does.Contain("crawlParkedUntil[target.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;"), "the existing target park and duration");
			Assert.That(parks, Does.Contain("RecordCrawlRefusal(\"in_reach_no_link\", target);"), "its own reason");
			Assert.That(parks, Does.Contain("crawlTargetEdge = null;"));
		}

		[Test]
		public void F3_OffInCodeArmedInYamlAndRegistered()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlLinkInReach, Is.False, "off in code");
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlLinkInReach = false;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlLinkInReach: true\n"));

			Assert.That(AblationIds.CrawlLinkInReach, Is.EqualTo("crawl_link_in_reach"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_link_in_reach"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_link_in_reach: [crawl_advance_search]"));
			Assert.That(switches, Does.Contain("\n  crawl_link_in_reach: restraint"));
			Assert.That(switches, Does.Contain("\n  crawl_link_in_reach:               # CRAWL-LINK-01 F3"));
			Assert.That(switches, Does.Contain("\n      CrawlLinkInReach: true\n"));
		}

		// F5 (S21_RULING_01 ruling 6): on one buildable path, a farther attached path cell is progress, also on a detour that takes the aim farther from the goal in a straight line.
		[Test]
		public void F5_ALaterAttachedPathCellIsProgressAndANewPathIsABaseline()
		{
			Assert.That(CrawlLink01.RouteAdvanced(-1, 5, false), Is.False, "the first scan of a path is the baseline");
			Assert.That(CrawlLink01.RouteAdvanced(-1, 5, true), Is.False);
			Assert.That(CrawlLink01.RouteAdvanced(3, 5, false), Is.True, "a later path cell attached");
			Assert.That(CrawlLink01.RouteAdvanced(3, 3, false), Is.False, "same cell");
			Assert.That(CrawlLink01.RouteAdvanced(3, 2, false), Is.False, "a lost link is not progress");
			Assert.That(CrawlLink01.RouteAdvanced(3, -1, true), Is.True, "the goal reached");
			Assert.That(CrawlLink01.RouteAdvanced(CrawlLink01.GoalReachedIndex, 9, true), Is.False, "the goal counts once per path");

			Assert.That(CrawlLink01.BestAttachedAfter(-1, 4, false), Is.EqualTo(4));
			Assert.That(CrawlLink01.BestAttachedAfter(6, 4, false), Is.EqualTo(6), "the best never goes back");
			Assert.That(CrawlLink01.BestAttachedAfter(6, -1, true), Is.EqualTo(CrawlLink01.GoalReachedIndex));
		}

		[Test]
		public void F5_TheAimScanReportsTheFarthestAttachedPathCell()
		{
			var path = new List<CPos>();
			for (var x = 0; x <= 20; x++)
				path.Add(new CPos(x, 0));

			var near = new CrawlRouteAimScan(path, new List<CPos> { new(0, 0) }, 3, 1);
			Assert.That(near.AttachedIndex, Is.EqualTo(-1), "not done yet");
			Assert.That(near.Step(int.MaxValue, out var kind, out _), Is.True);
			Assert.That(kind, Is.EqualTo(CrawlRouteAimKind.Aim));
			Assert.That(near.AttachedIndex, Is.EqualTo(3));

			var farther = new CrawlRouteAimScan(path, new List<CPos> { new(0, 0), new(5, 0) }, 3, 1);
			farther.Step(int.MaxValue, out _, out _);
			Assert.That(farther.AttachedIndex, Is.EqualTo(8));
			Assert.That(CrawlLink01.RouteAdvanced(near.AttachedIndex, farther.AttachedIndex, false), Is.True);
		}

		[Test]
		public void F5_RouteProgressSettlesTF1EvenWhenTheAimIsFartherAway()
		{
			var allowance = new ExpansionPlannerBotModule.CrawlLinkAllowance();
			allowance.ForTarget(new CPos(50, 50));
			Assert.That(allowance.TryClaim("queue", "powr", 300, false, 0, 0), Is.True);
			allowance.NoteDistance(16, new CPos(10, 10), 6);
			Assert.That(allowance.HasClaims, Is.True);

			// the detour: the next waypoint is farther away in a straight line than the last best distance
			Assert.That(allowance.NoteDistance(400, new CPos(30, 0), 6), Is.False, "row off: a moved aim only re-baselines");
			Assert.That(allowance.HasClaims, Is.True);
			Assert.That(allowance.NoteDistance(900, new CPos(40, 0), 6, false, true), Is.True, "row on: route progress");
			Assert.That(allowance.HasClaims, Is.False, "the claim settles");
			Assert.That(allowance.BestDistanceSq, Is.EqualTo(900), "the moved aim is the new baseline");
			Assert.That(allowance.LastAim, Is.EqualTo(new CPos(40, 0)));
		}

		// Fable N2: real route progress also counts on an episode the stall has parked, and lifts the park.
		[Test]
		public void F5_RouteProgressLiftsAStallParkOfTheEpisode()
		{
			var allowance = new ExpansionPlannerBotModule.CrawlLinkAllowance();
			allowance.ForTarget(new CPos(50, 50));
			var aim = new CPos(10, 10);
			Assert.That(allowance.TryClaim("queue", "powr", 300, false, 0, 0), Is.True);
			allowance.NoteDistance(100, aim, 2);
			allowance.NoteDistance(100, aim, 2);
			allowance.NoteDistance(100, aim, 2);
			Assert.That(allowance.Parked, Is.True, "two stalled measures with a claim park the route");
			Assert.That(allowance.NoteDistance(64, aim, 2), Is.False, "row off: a parked episode counts nothing");
			Assert.That(allowance.NoteDistance(400, new CPos(30, 0), 2, false, true), Is.True, "route progress");
			Assert.That(allowance.Parked, Is.False);
			Assert.That(allowance.NoteDistance(-1, aim, 2, false, true), Is.False, "no measured distance: nothing counts (the caller keeps the flag)");
		}

		[Test]
		public void F5_TheRouteProgressIsReadOnThePathAndConsumedByTheTF1Measure()
		{
			var route = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRoute.cs");
			Assert.That(route, Does.Contain("var attachedIndex = crawlRouteAimScan.AttachedIndex;\n\t\t\tcrawlRouteAimScan = null;"));
			Assert.That(route, Does.Contain("NoteCrawlRouteAttached(attachedIndex, false);"));
			Assert.That(route, Does.Contain("NoteCrawlRouteAttached(attachedIndex, true);"));
			Assert.That(route, Does.Contain("crawlRouteBestAttached = -1; // CRAWL-LINK-01 F5"), "a new search is a new baseline");

			var link = Link01();
			Assert.That(link, Does.Contain("bool CrawlLinkRouteProgressOn => Info.CrawlLinkRouteProgress && CrawlRouteOn && !ablateCrawlLinkRouteProgress.Off(player, AblationIds.CrawlLinkRouteProgress);"));
			Assert.That(link, Does.Contain("var advanced = crawlRouteAdvanced && CrawlLinkRouteProgressOn;\n\t\t\tcrawlRouteAdvanced = false;"), "row off: never progress; consumed by the read");
			Assert.That(Section(Planner(), "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence("),
				Does.Contain("CrawlGoalCommitOn, distanceSq >= 0 && ConsumeCrawlRouteProgress()))"), "Fable N2: consumed only with a measured distance");
		}

		[Test]
		public void F5_OffInCodeArmedInYamlAndRegistered()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlLinkRouteProgress, Is.False, "off in code");
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlLinkRouteProgress = false;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlLinkRouteProgress: true\n"));

			Assert.That(AblationIds.CrawlLinkRouteProgress, Is.EqualTo("crawl_link_route_progress"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_link_route_progress"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_link_route_progress: [crawl_route]"));
			Assert.That(switches, Does.Contain("\n  crawl_link_route_progress: capability"));
			Assert.That(switches, Does.Contain("\n  crawl_link_route_progress:         # CRAWL-LINK-01 F5"));
			Assert.That(switches, Does.Contain("\n      CrawlLinkRouteProgress: true\n"));
		}
	}
}
