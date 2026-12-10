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
using Verdict = OpenRA.Mods.CA.Traits.CrawlProbeCA.Verdict;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-LINK-01 (PLAYTEST_20261210_6V6_BEHAV_RCA_01 A): 275 of 447 crawl links of the 12-10 6v6 were placed at a base cell and advanced nothing, and every link was the cheapest power plant.
	// F1 crawl_link_probe_veto: a link the probe proved exhausted is never bought. Pure rules for the decisions, source pins for the wiring and the rows (off in code, armed in ai.yaml, registered).
	[TestFixture]
	public sealed class CrawlLink01Test
	{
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

			Assert.That(probe, Does.Contain("else if (CrawlProbeCA.ParksTarget(refused, started, CrawlProbeVetoOn(law)) && law.WantedLinkBuilding == refused)\n\t\t\t\tlaw.CrawlLinkNoAdvance();"),
				"the park reuses CrawlLinkNoAdvance (CrawlNoAdvanceParkTicks)");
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

		// F2: the rolling per-bot cap counts every paid link, whatever field it was for, and frees a slot when the oldest link leaves the window.
		[Test]
		public void F2_TheCapCountsPaidLinksAcrossFieldsInARollingWindow()
		{
			var cap = new CrawlLinkBotCap();
			Assert.That(cap.Admits(0, 4, 3000), Is.True, "nothing paid yet");

			// four links toward four different fields: TF-1 opened a fresh episode for each, the bot cap does not
			cap.Record(100, 1);
			cap.Record(400, 1);
			cap.Record(900, 2);
			Assert.That(cap.InWindow(1000, 3000), Is.EqualTo(4));
			Assert.That(cap.Admits(1000, 4, 3000), Is.False, "the fifth link inside the window is refused");
			Assert.That(cap.Admits(3099, 4, 3000), Is.False, "the link paid at 100 still counts at 3099");
			Assert.That(cap.Admits(3100, 4, 3000), Is.True, "it leaves the window at 100 + 3000");
			Assert.That(cap.InWindow(3100, 3000), Is.EqualTo(3));

			cap.Record(3100, 0);
			cap.Record(3100, -2);
			Assert.That(cap.InWindow(3100, 3000), Is.EqualTo(3), "no or negative links record nothing");
		}

		[Test]
		public void F2_ACapOrWindowOfZeroIsNoCap()
		{
			var cap = new CrawlLinkBotCap();
			cap.Record(0, 10);
			Assert.That(cap.Admits(1, 0, 3000), Is.True);
			Assert.That(cap.Admits(1, 4, 0), Is.True);
			Assert.That(cap.Admits(1, 4, 3000), Is.False);
		}

		[Test]
		public void F2_TheCapIsChargedWhereTF1PaysAndGatesTheOptionalAdmission()
		{
			var planner = Planner();
			var update = Section(planner, "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			Assert.That(update, Does.Contain("var paidBefore = crawlAllowance.PaidCount;\n\t\t\t\tcrawlAllowance.Reconcile(inflightByOwner, Info.OptionalLinkPendingReplans);\n\t\t\t\tCrawlLinkBotCapPaid(crawlAllowance.PaidCount - paidBefore);"));
			Assert.That(update, Does.Contain("var botCapAdmits = CrawlLinkBotCapAdmits();\n\t\t\tvar admissible = allowanceAdmits && botCapAdmits && safetyAdmits;"));
			Assert.That(update, Does.Contain("if (!OptionalLinkAdmitted(mandatoryPower, admissible))"), "mandatory power bypasses the cap as it bypasses the allowance");
			Assert.That(update, Does.Contain(": allowanceAdmits ? \"bot link cap\""), "the DEV reason of a cap refusal");
			Assert.That(update.IndexOf("crawlAllowance.ForTarget(Target.Value.Center);", StringComparison.Ordinal), Is.GreaterThan(update.IndexOf("CrawlLinkBotCapPaid(", StringComparison.Ordinal)),
				"the paid links are counted before a new target resets the per-target ledger");

			var link = Link01();
			Assert.That(link, Does.Contain("bool CrawlLinkBotCapOn => Info.CrawlLinkBotCap && Info.BoundCrawlLinkSupply && !ablateCrawlLinkBotCap.Off(player, AblationIds.CrawlLinkBotCap);"));
			Assert.That(link, Does.Contain("var admits = crawlLinkBotCap.Admits(world.WorldTick, Info.CrawlLinkBotCapLinks, Info.CrawlLinkBotCapTicks);"));
			Assert.That(link, Does.Contain("if (!CrawlLinkBotCapOn)\n\t\t\t\treturn true;"), "row off: always admits");
		}

		[Test]
		public void F2_OffInCodeArmedInYamlAndRegistered()
		{
			var info = new ExpansionPlannerBotModuleInfo();
			Assert.That(info.CrawlLinkBotCap, Is.False, "off in code");
			Assert.That(info.CrawlLinkBotCapLinks, Is.EqualTo(4));
			Assert.That(info.CrawlLinkBotCapTicks, Is.EqualTo(3000));
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlLinkBotCap = false;"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("\t\tCrawlLinkBotCap: true\n\t\tCrawlLinkBotCapLinks: 4\n\t\tCrawlLinkBotCapTicks: 3000\n"), "armed, both values set in yaml");

			Assert.That(AblationIds.CrawlLinkBotCap, Is.EqualTo("crawl_link_bot_cap"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_link_bot_cap"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_link_bot_cap: restraint"));
			Assert.That(switches, Does.Contain("\n  crawl_link_bot_cap:                # CRAWL-LINK-01 F2"));
			Assert.That(switches, Does.Contain("\n      CrawlLinkBotCap: true\n"));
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
	}
}
