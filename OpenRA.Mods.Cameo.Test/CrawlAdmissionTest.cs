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
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7): the DEV row crawl_admission. Log only: what the contested-front gates read and decided for a crawl plan, next to the D5 inputs
	// (threat along the route, cover at the aim). The row changes no decision and a release build has none of it.
	[TestFixture]
	public sealed class CrawlAdmissionTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheVerdictNamesGateOffAdmitBypassAndRefuse()
		{
			Assert.That(CrawlAdmission.Verdict(false, true, false), Is.EqualTo("gate_off"));
			Assert.That(CrawlAdmission.Verdict(true, true, false), Is.EqualTo("admit"));
			Assert.That(CrawlAdmission.Verdict(true, true, true), Is.EqualTo("admit"));
			Assert.That(CrawlAdmission.Verdict(true, false, true), Is.EqualTo("bypass_power"), "mandatory power wants the link although the gate refused");
			Assert.That(CrawlAdmission.Verdict(true, false, false), Is.EqualTo("refuse"));
		}

		[TestCase(null, "none")]
		[TestCase("", "none")]
		[TestCase("route farmed", "farmed")]
		[TestCase("army parity 80<120", "parity")]
		[TestCase("army parity team 80<120", "parity")]
		[TestCase("aim unscouted", "unscouted")]
		[TestCase("front uncovered (0<600)", "uncovered")]
		[TestCase("front contested (guard 3790 vs 7360)", "contested")]
		[TestCase("something new", "other")]
		public void TheDecidingGateIsReadFromTheRefusalText(string refusal, string expected)
		{
			Assert.That(CrawlAdmission.Deciding(refusal), Is.EqualTo(expected));
		}

		// The texts above are the ones the safety gate writes; a reworded refusal must move this test with it.
		[Test]
		public void TheRefusalTextsAreTheGatesOwn()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			foreach (var text in new[] { "RefuseSafety(\"route farmed\")", "RefuseSafety($\"army parity ", "RefuseSafety(\"aim unscouted\")", "RefuseSafety($\"front uncovered (", "RefuseSafety($\"front contested (" })
				Assert.That(planner, Does.Contain(text), text);

			Assert.That(Source("mods/Cameo/Traits/BotModules/CrawlParityTeam.cs"), Does.Contain("army parity team "));
		}

		[Test]
		public void TheRouteSamplesSpreadFromTheAttachedNodeToTheGoal()
		{
			// 30 nodes, attached at 2, eight samples: both ends included, strictly rising.
			var last = -1;
			for (var k = 0; k < 8; k++)
			{
				var i = CrawlAdmission.SampleIndex(2, 30, 8, k);
				Assert.That(i, Is.GreaterThan(last));
				last = i;
			}

			Assert.That(CrawlAdmission.SampleIndex(2, 30, 8, 0), Is.EqualTo(2));
			Assert.That(CrawlAdmission.SampleIndex(2, 30, 8, 7), Is.EqualTo(29));
			Assert.That(CrawlAdmission.SampleIndex(2, 30, 8, 8), Is.EqualTo(-1));

			// A short tail: every node once, then no more samples.
			Assert.That(CrawlAdmission.SampleIndex(27, 30, 8, 0), Is.EqualTo(27));
			Assert.That(CrawlAdmission.SampleIndex(27, 30, 8, 1), Is.EqualTo(28));
			Assert.That(CrawlAdmission.SampleIndex(27, 30, 8, 2), Is.EqualTo(29));
			Assert.That(CrawlAdmission.SampleIndex(27, 30, 8, 3), Is.EqualTo(-1));

			// No attached node yet (-1) starts at the first; an index past the end reads the last; an empty path has no sample.
			Assert.That(CrawlAdmission.SampleIndex(-1, 5, 8, 0), Is.EqualTo(0));
			Assert.That(CrawlAdmission.SampleIndex(99, 5, 8, 0), Is.EqualTo(4));
			Assert.That(CrawlAdmission.SampleIndex(99, 5, 8, 1), Is.EqualTo(-1));
			Assert.That(CrawlAdmission.SampleIndex(0, 0, 8, 0), Is.EqualTo(-1));
			Assert.That(CrawlAdmission.SampleIndex(0, 5, 8, -1), Is.EqualTo(-1));
		}

		[Test]
		public void ARowIsDueOnAChangeElseEvery750Ticks()
		{
			Assert.That(CrawlAdmission.RowDue(null, int.MinValue / 2, "3|admit|none", 100), Is.True, "the first row");
			Assert.That(CrawlAdmission.RowDue("3|admit|none", 100, "3|admit|none", 849), Is.False);
			Assert.That(CrawlAdmission.RowDue("3|admit|none", 100, "3|admit|none", 850), Is.True);
			Assert.That(CrawlAdmission.RowDue("3|admit|none", 100, "3|refuse|contested", 101), Is.True);
			Assert.That(CrawlAdmission.RowDue("3|admit|none", 100, "4|admit|none", 101), Is.True);
		}

		[Test]
		public void TheRowIsWrittenOncePerPlanAfterTheGateAndIsDevOnly()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("|| UpdateCrawlSafety(link, defence, frontier, buildingCells, guards, defences);\n\t\t\tNoteCrawlAdmission(safetyAdmits, mandatoryPower, frontier, guards, defences);"));
			Assert.That(planner.Split(new[] { "NoteCrawlAdmission(" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "one call site");

			var row = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlAdmission.cs");
			Assert.That(row, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid NoteCrawlAdmission("), "a release build compiles the call away");
			Assert.That(row, Does.Contain("void NoteCrawlAdmission(bool gateAdmits, bool mandatoryPower, CPos? frontier, List<(CPos Cell, int Value)> guards, List<(CPos Cell, int Value)> defences)\n\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\tif (!CrawlDecisionLogOn || Target == null)\n\t\t\t\treturn;"));
			Assert.That(row, Does.Contain(".Str(\"decision\", \"crawl_admission\")"));
			foreach (var field in new[] { "threat_frontier", "threat_aim", "corridor_max", "corridor_x", "corridor_nodes", "guard", "cover_frontier", "cover_aim", "cover_exempt", "cover_exempt_by_aim", "enemy_remembered", "ratio", "team_ratio", "presence_mode", "verdict", "detail" })
				Assert.That(row, Does.Contain("(\"" + field + "\", "), field);

			// Observation only: the partial writes its own two fields and one log row. It never touches a gate's state, a park, a request or a draw.
			foreach (var forbidden in new[] { "safetyRefusal =", "safetyThreatRefused =", "safetyParityRefused =", "parityCoverExempt =", "protectionRequests", "scoutInterestCells", "wantedFrontDefence", "frontDefenceCell", "frontSafety", "crawlParkedUntil", "Random", "RefuseSafety(", "UpdateCrawlSafety(", "CrawlParityFloorLearned(" })
				Assert.That(row, Does.Not.Contain(forbidden), forbidden);
		}
	}
}
