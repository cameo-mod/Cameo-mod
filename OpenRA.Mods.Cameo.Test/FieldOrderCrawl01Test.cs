#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// FIELD-ORDER-VALUE-01 stage S2a (row field_order_crawl_01; Orchestrator 12-22: no west side took the blue early). The worth rule is tested directly; the
	// wiring, the arm and the switch row by pins.
	[TestFixture]
	public sealed class FieldOrderCrawl01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheCheapestResourceKeepsItsCellCount()
		{
			Assert.That(FieldScoreCA.WorthPermille(25, 25), Is.EqualTo(1000));
			Assert.That(FieldScoreCA.WorthPermille(0, 25), Is.EqualTo(1000), "no resource read: no change");
			Assert.That(FieldScoreCA.WorthPermille(40, 0), Is.EqualTo(1000), "no base value: no change");
			Assert.That(FieldScoreCA.Worth(34, 1000, 100), Is.EqualTo(34));
			Assert.That(FieldScoreCA.Worth(34, 1000, 200), Is.EqualTo(34));
		}

		[Test]
		public void ARicherResourceCountsByItsValue()
		{
			Assert.That(FieldScoreCA.WorthPermille(50, 25), Is.EqualTo(2000));
			Assert.That(FieldScoreCA.WorthPermille(35, 25), Is.EqualTo(1400));
			Assert.That(FieldScoreCA.Worth(34, 2000, 100), Is.EqualTo(68));
			Assert.That(FieldScoreCA.Worth(34, 1400, 100), Is.EqualTo(47), "34 x 1.4 = 47.6, rounded down");
			Assert.That(FieldScoreCA.Worth(20, 2000, 100), Is.GreaterThan(FieldScoreCA.Worth(34, 1000, 100)), "a small rich field outranks a larger poor one");
		}

		[Test]
		public void TheWeightIsLearnedAndBounded()
		{
			Assert.That(FieldScoreCA.Worth(34, 2000, 0), Is.EqualTo(34), "weight 0 = cells only");
			Assert.That(FieldScoreCA.Worth(34, 2000, 50), Is.EqualTo(51));
			Assert.That(FieldScoreCA.Worth(34, 2000, 200), Is.EqualTo(102));
			Assert.That(FieldScoreCA.Worth(34, 2000, 900), Is.EqualTo(102), "clamped at 200");
			Assert.That(FieldScoreCA.Worth(34, 2000, -5), Is.EqualTo(34), "clamped at 0");
			Assert.That(FieldScoreCA.WorthPermille(1000000, 1), Is.EqualTo(FieldScoreCA.MaxWorthPermille));
			Assert.That(FieldScoreCA.Worth(0, 2000, 100), Is.EqualTo(0));
			Assert.That(FieldScoreCA.Worth(int.MaxValue, 10000, 200), Is.EqualTo(int.MaxValue), "no overflow");
		}

		[Test]
		public void TheFieldLoopScoresTheWorthAndTheOldLinesStay()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var merge = planner.IndexOf("threat = CrawlFieldThreat(i, center, threat, guardValue);", StringComparison.Ordinal);
			var worth = planner.IndexOf("value = FieldWorth(i, initialCenters[i], value);", merge, StringComparison.Ordinal);
			var score = planner.IndexOf("var score = Score(value, threat, guardValue, cost, incomePerTick, hops, link.BuildTicks, refinery.BuildTicks,", merge, StringComparison.Ordinal);
			Assert.That(merge, Is.GreaterThan(0));
			Assert.That(worth, Is.GreaterThan(merge));
			Assert.That(score, Is.GreaterThan(worth), "the score reads the worth");
			Assert.That(Regex.Matches(planner, @"FieldWorth\(").Count, Is.EqualTo(1), "one place: the window and the MCV site read FieldScore.Value");
			Assert.That(planner, Does.Contain("scores.Add(new FieldScore(i, center, value, hops, payback, threat, score, Safety(threat, guardValue)));"));

			var glue = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.FieldWorth.cs");
			Assert.That(glue, Does.Contain("if (cells <= 0 || !FieldCrawlValueOn)\n\t\t\t\treturn cells;"), "row off = the cell count");
			Assert.That(glue, Does.Contain("bool FieldCrawlValueOn => Info.FieldOrderCrawlValue && !ablateFieldCrawl.Off(player, AblationIds.FieldOrderCrawl01);"));
			Assert.That(glue, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, FieldScoreCA.CrawlWeightKnob, Info.FieldOrderCrawlWeightPercent,"));
			Assert.That(glue, Does.Contain("map.Resources[c].Type"), "the authored map, not the live layer");
			var mcv = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvSafe.cs");
			Assert.That(mcv, Does.Contain("McvZones(policy, now), FieldWorthMax());"), "the full-field maximum in the scale of the field value");
			Assert.That(mcv, Does.Not.Contain("initialCells.Values.Max()"));
			Assert.That(glue, Does.Contain("initialCenters.TryGetValue(pair.Key, out var centre) ? FieldWorth(pair.Key, centre, pair.Value) : pair.Value;"));
			Assert.That(glue, Does.Not.Contain("Map.Uid"));
			Assert.That(glue, Does.Not.Contain("Map.Title"));
		}

		[Test]
		public void TheRowIsOffInCodeArmedAndRegistered()
		{
			var info = new ExpansionPlannerBotModuleInfo();
			Assert.That(info.FieldOrderCrawlValue, Is.False);
			Assert.That(info.FieldOrderCrawlWeightPercent, Is.EqualTo(100));
			Assert.That(AblationIds.FieldOrderCrawl01, Is.EqualTo("field_order_crawl_01"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, "\n\t\tFieldOrderCrawlValue: true\n").Count, Is.EqualTo(1));
			Assert.That(ai, Does.Contain("\n\t\tFieldOrderValue: true\n"));

			var knob = Source("packaging/learnables.yaml");
			Assert.That(knob, Does.Contain("    " + FieldScoreCA.CrawlWeightKnob + ":\n        rank: 520\n"));
			Assert.That(knob, Does.Contain("bounds: min=" + FieldScoreCA.MinCrawlWeight + ",max=" + FieldScoreCA.MaxCrawlWeight + ",safety_floor=0,unit=percent"));
		}
	}
}
