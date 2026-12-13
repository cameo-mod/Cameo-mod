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
using Inputs = OpenRA.Mods.Cameo.Traits.BotModules.CrawlAdmissionRule.Inputs;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S3 part b: the safety gate is wired to two inputs of design D5 behind the rows crawl_cover_aim and crawl_admission_corridor. The pure rules
	// are pinned in CrawlAdmissionRuleTest; this file pins the wiring (source text), the rows and the learned knob.
	[TestFixture]
	public sealed class CrawlAdmissionGateWiringTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Gate() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlAdmissionGate.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		static string Safety() => Section(Planner(), "bool UpdateCrawlSafety(", "int FrontCoverValue(CPos frontier");

		[Test]
		public void TheRowsAreOffInCodeArmedInTheGenericYamlAndRegistered()
		{
			Assert.That(AblationIds.CrawlCoverAim, Is.EqualTo("crawl_cover_aim"));
			Assert.That(AblationIds.CrawlAdmissionCorridor, Is.EqualTo("crawl_admission_corridor"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_cover_aim"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_admission_corridor"));

			Assert.That(Planner(), Does.Contain("public readonly bool CrawlCoverAim = false;"), "off in code");
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlAdmissionCorridor = false;"), "off in code");
			Assert.That(Gate(), Does.Contain("bool CrawlCoverAimOn => Info.CrawlCoverAim && Info.UseCrawlSafety && !ablateCrawlCoverAim.Off(player, AblationIds.CrawlCoverAim);"));
			Assert.That(Gate(), Does.Contain(
				"bool CrawlAdmissionCorridorOn => Info.CrawlAdmissionCorridor && Info.UseCrawlSafety && !ablateCrawlAdmissionCorridor.Off(player, AblationIds.CrawlAdmissionCorridor);"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("\t\tCrawlCoverAim: true\n"));
			Assert.That(yaml, Does.Contain("\t\tCrawlAdmissionCorridor: true\n"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_cover_aim: [BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_admission_corridor: [BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_cover_aim: restraint"));
			Assert.That(switches, Does.Contain("\n  crawl_admission_corridor: restraint"));
			Assert.That(switches, Does.Contain("      CrawlCoverAim: true"));
			Assert.That(switches, Does.Contain("      CrawlAdmissionCorridor: true"));
		}

		[Test]
		public void TheParityExemptionIsReadAtTheAimOnlyWithTheRowOn()
		{
			var safety = Safety();
			var master = safety.IndexOf("parityCoverExempt = !CrawlParityTeam.GateApplies(Info.CrawlParityCoverExempt, frontier.HasValue, parityCover, Info.FrontCoverMinValue);", StringComparison.Ordinal);
			var row = safety.IndexOf("if (CrawlCoverAimOn)\n\t\t\t\tparityCoverExempt = ParityCoverExemptAtAim(defences);", StringComparison.Ordinal);
			var floor = safety.IndexOf("if (parityCoverExempt)\n\t\t\t\tparityFloor = 0;", StringComparison.Ordinal);
			Assert.That(master, Is.GreaterThanOrEqualTo(0), "row off: the frontier reading, unchanged");
			Assert.That(row, Is.GreaterThan(master), "row on: the aim reading replaces it");
			Assert.That(floor, Is.GreaterThan(row), "before the floor is lifted");

			Assert.That(Gate(), Does.Contain(
				"return !CrawlParityTeam.GateApplies(Info.CrawlParityCoverExempt, aim.HasValue, aim.HasValue ? FrontCoverValue(aim.Value, defences) : 0, Info.FrontCoverMinValue);"));

			// The rule the wiring feeds: a tower at the frontier (cover there) no longer exempts when the aim has none; cover at the aim does; no aim exempts nothing.
			Assert.That(CrawlParityTeam.GateApplies(true, true, 0, 600), Is.True, "aim uncovered: the parity gate applies");
			Assert.That(CrawlParityTeam.GateApplies(true, true, 600, 600), Is.False, "the link lands inside cover: exempt (R-b intent kept)");
			Assert.That(CrawlParityTeam.GateApplies(true, false, 0, 600), Is.True, "no aim: nothing is exempt");
		}

		[Test]
		public void TheContestedFrontReadsTheRouteNodesOnlyWithTheRowOn()
		{
			var safety = Safety();
			var ends = safety.IndexOf("threat = Math.Max(threat, threatProviders.MergedThreatAt(crawlTargetEdge.Value));", StringComparison.Ordinal);
			var corridor = safety.IndexOf("var corridorOn = CrawlAdmissionCorridorOn;\n\t\t\t\tif (corridorOn)\n\t\t\t\t\tthreat = Math.Max(threat, CrawlCorridorThreat());", StringComparison.Ordinal);
			var test = safety.IndexOf("if (threat > 0)", StringComparison.Ordinal);
			Assert.That(ends, Is.GreaterThanOrEqualTo(0));
			Assert.That(corridor, Is.GreaterThan(ends), "the corridor only ever raises the threat the two ends gave");
			Assert.That(test, Is.GreaterThan(corridor));

			var read = Section(Gate(), "int CrawlCorridorThreat()", "bool CrawlCorridorCoverLifts(");
			Assert.That(read, Does.Contain("if (Target == null || crawlRouteSearch == null || crawlRouteGoal != Target.Value.Index)\n\t\t\t\treturn 0;"), "no route for this target: nothing added");
			Assert.That(read, Does.Contain("var index = CrawlAdmission.SampleIndex(crawlRouteBestAttached, path.Count, nodes, k);"), "the same nodes the DEV row crawl_admission samples");
			Assert.That(read, Does.Contain("max = Math.Max(max, threatProviders.MergedThreatAt(path[index]));"), "the fog-honest merged threat grid");
			Assert.That(read, Does.Not.Contain("world.Actors").And.Not.Contain("FindActorsInCircle"), "no world scan");
		}

		[Test]
		public void CoverAtTheAimLiftsTheGuardTestOnlyWithBothRows()
		{
			var safety = Safety();
			var uncovered = safety.IndexOf("return RefuseSafety($\"front uncovered ({cover}<{Info.FrontCoverMinValue})\");", StringComparison.Ordinal);
			var lift = safety.IndexOf("if (corridorOn && CrawlCorridorCoverLifts(threat, defences))\n\t\t\t\t\t\treturn true;", StringComparison.Ordinal);
			var guard = safety.IndexOf("if (!FrontGuardAdmits(guard, threat, Info.FrontGuardPercent))", StringComparison.Ordinal);
			Assert.That(uncovered, Is.GreaterThanOrEqualTo(0));
			Assert.That(lift, Is.GreaterThan(uncovered), "the front-defence demand of an uncovered frontier still comes first");
			Assert.That(guard, Is.GreaterThan(lift));

			var lifts = Section(Gate(), "bool CrawlCorridorCoverLifts(", "\n\t}\n}");
			Assert.That(lifts, Does.Contain("if (!CrawlCoverAimOn || !crawlTargetEdge.HasValue)\n\t\t\t\treturn false;"), "cover at the frontier never lifts it: no relaxation of master without crawl_cover_aim");

			// The pure rule: cover at the aim lifts the corridor test; without cover the guard must outweigh the corridor threat.
			Assert.That(CrawlAdmissionRule.CoveredAtAim(new Inputs(900, 0, 110, 600, 600, false, 0, 0)), Is.True);
			Assert.That(CrawlAdmissionRule.CoveredAtAim(new Inputs(900, 0, 110, 599, 600, false, 0, 0)), Is.False);
			Assert.That(CrawlAdmissionRule.CoveredAtAim(new Inputs(900, 0, 110, 9999, 0, false, 0, 0)), Is.False, "cover min 0 = cover is not used");
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(900, 0, 110, 0, 600, false, 0, 0)), Is.EqualTo(CrawlAdmissionRule.Corridor));
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(900, 0, 110, 600, 600, false, 0, 0)), Is.EqualTo(CrawlAdmissionRule.Admit));
		}

		[Test]
		public void TheSampleCountIsALearnedKnobWithARegistryRow()
		{
			Assert.That(Planner(), Does.Contain("public readonly int CrawlCorridorSampleNodes = 8;"));
			Assert.That(Gate(), Does.Contain(
				"corridorNodes = RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.SampleNodesKnob, CrawlAdmissionRule.ClampSampleNodes(Info.CrawlCorridorSampleNodes),\n\t\t\t\t\t\tCrawlAdmissionRule.MinSampleNodes, CrawlAdmissionRule.MaxSampleNodes);"));
			Assert.That(CrawlAdmissionRule.SampleNodesKnob, Is.EqualTo("crawl.corridor_sample_nodes"));

			var registry = Source("packaging/learnables.yaml");
			var row = Section(registry, "\n    crawl.corridor_sample_nodes:", "\n    crawl.contest_line_permille:");
			Assert.That(row, Does.Contain("        knob: CrawlCorridorSampleNodes\n"));
			Assert.That(row, Does.Contain("        bounds: min=4,max=16,safety_floor=4,unit=nodes\n"));
			Assert.That(row, Does.Contain("        prior: 8\n"));
			Assert.That(CrawlAdmissionRule.MinSampleNodes, Is.EqualTo(4));
			Assert.That(CrawlAdmissionRule.MaxSampleNodes, Is.EqualTo(16));
		}
	}
}
