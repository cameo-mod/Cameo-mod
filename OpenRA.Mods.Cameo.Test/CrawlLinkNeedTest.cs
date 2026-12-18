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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-FRONT-01 F1 (row crawl_link_need; USER 12-18: barracks are preferred crawl links, cheap and they add unit capacity). The scored filler rule is pure and tested here;
	// the wiring is pinned as source text (the behaviour needs the running game).
	[TestFixture]
	public sealed class CrawlLinkNeedTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// RA-like numbers: barracks 300 credits on 6 cells with one queue; power plant 300 on 4 cells; tech link 1500 on 9 cells with no queue.
		const int Open = CrawlLinkNeed.HeadroomFull;
		static readonly CrawlLinkNeed.Candidate Barracks = new("barracks", 300, 6, 1);
		static readonly CrawlLinkNeed.Candidate PowerNeeded = new("power", 300, 4, 0, 1);
		static readonly CrawlLinkNeed.Candidate PowerNotNeeded = new("power", 300, 4, 0);
		static readonly CrawlLinkNeed.Candidate TechLink = new("tech", 1500, 9, 0);
		static readonly CrawlLinkNeed.Candidate WarFactory = new("factory", 2000, 12, 1);

		static string Pick(int headroom, params CrawlLinkNeed.Candidate[] c) => CrawlLinkNeed.Choose(c, headroom, 1000, 1000)?.Name;

		[Test]
		public void ABarracksWinsWithTheHeadroomOpen()
		{
			Assert.That(Pick(Open, PowerNotNeeded, TechLink, Barracks), Is.EqualTo("barracks"));
			Assert.That(CrawlLinkNeed.Score(Barracks, Open, 1000, 1000), Is.GreaterThan(CrawlLinkNeed.Score(PowerNotNeeded, Open, 1000, 1000)));
			Assert.That(CrawlLinkNeed.Score(Barracks, Open, 1000, 1000), Is.GreaterThan(CrawlLinkNeed.Score(TechLink, Open, 1000, 1000)));
			Assert.That(CrawlLinkNeed.Score(Barracks, Open, 1000, 1000), Is.GreaterThan(CrawlLinkNeed.Score(WarFactory, Open, 1000, 1000)), "cheap per reach beats an expensive producer");
		}

		[Test]
		public void ABarracksLosesToANeededOrCheaperLinkWithTheHeadroomClosed()
		{
			// The production term is zero: a needed power plant, then the best reach per cost among the non-producers.
			Assert.That(CrawlLinkNeed.Score(Barracks, 0, 1000, 1000), Is.EqualTo(20_000), "6 cells x 1000 / 300 credits, no production term");
			Assert.That(Pick(0, Barracks, PowerNeeded, TechLink), Is.EqualTo("power"), "the needed power plant");
			Assert.That(Pick(0, Barracks, PowerNotNeeded, TechLink), Is.EqualTo("power"), "the cheaper reach per cost, never the barracks, while another legal link exists");
			Assert.That(Pick(0, Barracks, TechLink), Is.EqualTo("tech"), "even an expensive non-producer: no production without the money for it");
			Assert.That(Pick(0, Barracks, WarFactory), Is.EqualTo("barracks"), "only producers exist: a link must still be bought, the best of them");
		}

		[Test]
		public void TheHeadroomIsGradedNotAFlag()
		{
			var half = CrawlLinkNeed.Score(Barracks, 500, 1000, 1000);
			Assert.That(half, Is.GreaterThan(CrawlLinkNeed.Score(Barracks, 0, 1000, 1000)));
			Assert.That(half, Is.LessThan(CrawlLinkNeed.Score(Barracks, Open, 1000, 1000)));
			Assert.That(CrawlLinkNeed.Score(Barracks, 5000, 1000, 1000), Is.EqualTo(CrawlLinkNeed.Score(Barracks, Open, 1000, 1000)), "clamped");
		}

		[Test]
		public void ANeededPowerPlantRanksAboveAnExpensiveProducerAndATechLink()
		{
			Assert.That(Pick(Open, WarFactory, PowerNeeded, TechLink), Is.EqualTo("power"));
			Assert.That(CrawlLinkNeed.Score(PowerNeeded, Open, 1000, 1000), Is.GreaterThan(CrawlLinkNeed.Score(TechLink, Open, 1000, 1000)));
		}

		[Test]
		public void TheWeightsMoveTheChoiceAndAreNotNames()
		{
			Assert.That(CrawlLinkNeed.Choose(new[] { PowerNeeded, Barracks }, Open, 1000, 0)?.Name, Is.EqualTo("barracks"), "6 cells for 300 beats 4 cells for 300");
			Assert.That(CrawlLinkNeed.Choose(new[] { TechLink, Barracks }, Open, 0, 1000)?.Name, Is.EqualTo("barracks"));
			Assert.That(CrawlLinkNeed.Choose(new[] { PowerNeeded, Barracks }, Open, 0, 1000)?.Name, Is.EqualTo("barracks"), "both are worth one queue at reach weight 0; the tie is the cheaper, then the name");
		}

		[Test]
		public void NoCandidateIsNoLinkAndTiesAreDeterministic()
		{
			Assert.That(CrawlLinkNeed.Choose(new List<CrawlLinkNeed.Candidate>(), Open, 1000, 1000), Is.Null);
			var a = new CrawlLinkNeed.Candidate("b_link", 300, 6, 1);
			var b = new CrawlLinkNeed.Candidate("a_link", 300, 6, 1);
			Assert.That(Pick(Open, a, b), Is.EqualTo("a_link"));
			Assert.That(Pick(Open, b, a), Is.EqualTo("a_link"));
			Assert.That(CrawlLinkNeed.ClampWeight(-5), Is.EqualTo(0));
			Assert.That(CrawlLinkNeed.ClampWeight(99999), Is.EqualTo(CrawlLinkNeed.MaxWeight));
			Assert.That(CrawlLinkNeed.Score(new CrawlLinkNeed.Candidate("free", 0, 4, 0), Open, 1000, 1000), Is.GreaterThanOrEqualTo(0), "a zero cost does not divide by zero");
		}

		[Test]
		public void TheWiringIsPinned()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("\t\t\tif (CrawlLinkNeedOn)\n\t\t\t\tcrawlLink = ApplyCrawlLinkNeed();\n"), "the pick is replaced in Replan, UpdateCrawlWant is unchanged");
			Assert.That(planner, Does.Contain("crawlLinkLegal.Clear();"), "the legal links come from CheapestBuildables' own scan");

			var need = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlLinkNeed.cs");
			Assert.That(need, Does.Contain("bb.PowerPlantFitsTarget(entry.Info)"), "a plant the target does not admit is no candidate");
			Assert.That(need, Does.Contain("EconState.Surplus"), "the headroom reads the economy state, never writes it");
			Assert.That(need, Does.Not.Contain("EconMachine.Step"), "read-only on the economy state");

			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("if (RefineryLawProvider()?.CrawlLinkNeed == true)\n\t\t\t\treturn false;"), "the exemption stands down while the row is on");

			var queue = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("(law.CrawlLinkNeed || actorInfo.HasTraitInfo<ProductionInfo>()) && RefineryLawCrawlRoll.LegalLink(true, actorInfo)"), "every legal link, not only production, takes the crawl placement");
		}

		[Test]
		public void TheRowIsOffInCodeArmedInYamlAndRegistered()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool CrawlLinkNeed = false;"));
			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, Regex.Escape("\t\tCrawlLinkNeed: true")).Count, Is.EqualTo(1), "armed once");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("  crawl_link_need: restraint"), "the class row");
			Assert.That(switches, Does.Contain("    ExpansionPlannerBotModule:\n      CrawlLinkNeed: true"), "the group maps to the Info field");

			var learnables = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "learnables.yaml")).Replace("\r\n", "\n");
			Assert.That(learnables, Does.Contain("crawl.link_reach_weight:\n        rank: 369"));
			Assert.That(learnables, Does.Contain("crawl.link_prod_weight:\n        rank: 370"));
		}
	}
}
