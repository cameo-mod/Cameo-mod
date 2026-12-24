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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-REACH-03 (row crawl_parity_production_exempt): the pure rule and the wiring (source text) of the production exemption from the army-parity gate (e).
	[TestFixture]
	public sealed class CrawlReach03Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		[Test]
		public void OnlyAProductionLinkWithTheRowOnIsExempt()
		{
			Assert.That(ExpansionPlannerBotModule.ParityExemptsLink(true, true), Is.True);
			Assert.That(ExpansionPlannerBotModule.ParityExemptsLink(true, false), Is.False, "a power plant or a wall is still held by the floor");
			Assert.That(ExpansionPlannerBotModule.ParityExemptsLink(false, true), Is.False, "row off: the floor gates every optional link");
			Assert.That(ExpansionPlannerBotModule.ParityExemptsLink(false, false), Is.False);
		}

		[Test]
		public void TheExemptionSitsAfterTheCoverExemptionAndBeforeBothParityPaths()
		{
			var planner = Planner();
			var cover = planner.IndexOf("if (parityCoverExempt)\n\t\t\t\tparityFloor = 0;", StringComparison.Ordinal);
			var klass = planner.IndexOf("if (!parityCoverExempt && ParityExemptsLink(CrawlParityProductionExemptOn, LinkAddsProduction(link.Info)))", StringComparison.Ordinal);
			var team = planner.IndexOf("if (CrawlParityTeamOn)\n\t\t\t{\n\t\t\t\tvar teamRefusal", StringComparison.Ordinal);
			Assert.That(cover, Is.GreaterThan(0));
			Assert.That(klass, Is.GreaterThan(cover), "the cover reading is made first; the class exemption adds to it");
			Assert.That(team, Is.GreaterThan(klass), "the floor is zero before the team path and the legacy path read it");

			var block = planner.Substring(klass, team - klass);
			Assert.That(block, Does.Contain("parityClassExempt = true;"));
			Assert.That(block, Does.Contain("parityCoverExempt = true;"), "an exempt pass credits nothing to crawl.parity_floor_pct (CrawlFlapGuard)");
			Assert.That(block, Does.Contain("parityFloor = 0;"));
			Assert.That(planner, Does.Contain("parityClassExempt = false;\n\t\t\tif (!parityCoverExempt && ParityExemptsLink("), "reset every plan");
		}

		[Test]
		public void TheLinkClassIsATraitNotAName()
		{
			var reach = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlReach03.cs");
			Assert.That(reach, Does.Contain("link != null && link.HasTraitInfo<ProductionInfo>()"), "no link = no exemption; production by trait");
			Assert.That(reach, Does.Contain("Info.CrawlParityProductionExempt && Info.UseCrawlSafety && !ablateCrawlParityProduction.Off(player, AblationIds.CrawlParityProductionExempt)"));
			Assert.That(reach, Does.Not.Contain("\"barracks\"").And.Not.Contain("\"weap\"").And.Not.Contain(".Name =="), "no fixed type list");
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlAdmission.cs"), Does.Contain(".Bool(\"class_exempt\", gateOn && parityClassExempt)"));
		}

		[Test]
		public void TheRowIsOffInCodeArmedOnceLatchedAndRegistered()
		{
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlParityProductionExempt = false;"), "off in code");
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), Regex.Escape("\t\tCrawlParityProductionExempt: true")).Count, Is.EqualTo(1), "armed once");
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.LatchLoad.cs"), Does.Contain("ablateCrawlParityProduction.Off(player, AblationIds.CrawlParityProductionExempt);"));

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  crawl_parity_production_exempt: [BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_parity_production_exempt: capability"));
			Assert.That(switches, Does.Contain("    ExpansionPlannerBotModule:\n      CrawlParityProductionExempt: true"));
		}
	}
}
