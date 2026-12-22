#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-POWER-01 (row crawl_power_exempt): the planner's active crawl link may start above the power target, bounded per crawl episode.
	// These are source pins only. The behaviour cases (above target with the crawl unfinished is admitted; above target with no crawl, or a
	// finished crawl, is vetoed; the bound holds) need the running game and are not run here.
	[TestFixture]
	public sealed class CrawlPowerExemptTest
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";
		const string Base = "mods/CA/Traits/BotModules/";

		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheSwitchIsOffInCodeAndTheBoundIsFive()
		{
			var src = Source(Base + "BaseBuilderBotModuleCA.cs");
			Assert.That(src, Does.Contain("public readonly bool CrawlPowerExempt = false;"), "off in code");
			Assert.That(src, Does.Contain("const int CrawlPowerExemptCap = 5;"), "the cap per crawl episode");
			Assert.That(src, Does.Contain("public bool CrawlPowerExemptOn => Info.CrawlPowerExempt && switchesActive && !ablateCrawlPowerExempt.Off(player, AblationIds.CrawlPowerExempt);"));
		}

		[Test]
		public void TheAdmissionIsTheActiveCrawlLinkOnly()
		{
			var src = Source(Base + "BaseBuilderBotModuleCA.cs");
			Assert.That(src, Does.Contain("var want = RefineryLawProvider()?.WantedLinkBuilding;"), "the planner's wanted link");
			Assert.That(src, Does.Contain("if (want == null)"), "no crawl wanted: no exemption");
			Assert.That(src, Does.Contain("if (want != plant.Name)"), "only the wanted link is exempt");
		}

		[Test]
		public void TheBoundIsPerEpisodeAndAtMostOneQueuedAtATime()
		{
			var src = Source(Base + "BaseBuilderBotModuleCA.cs");
			Assert.That(src, Does.Contain("crawlPowerEpisodeBase = owned + queued;"), "the episode starts from a count");
			Assert.That(src, Does.Contain("var admitted = queued == 0 && owned + queued - crawlPowerEpisodeBase < CrawlPowerExemptCap;"),
				"at most one queued, and at most five started since the episode began");
			Assert.That(src, Does.Contain("crawlPowerEpisodeLink = null;"), "the episode ends when the want ends");
		}

		[Test]
		public void TheEpisodeEndsOnTheTickTheWantLeavesItsLinkEvenWithNoVeto()
		{
			// Admits is reached only on a veto, so the reset must also run on every tick (F2).
			var src = Source(Base + "BaseBuilderBotModuleCA.cs");
			var tick = src.IndexOf("void BotTickVisit(IBot bot)", StringComparison.Ordinal);
			Assert.That(tick, Is.GreaterThanOrEqualTo(0), "the tick visit exists");
			var body = src.Substring(tick, Math.Min(1200, src.Length - tick));
			Assert.That(body, Does.Contain("if (RefineryLawProvider()?.WantedLinkBuilding != crawlPowerEpisodeLink)"), "the tick compares want to the episode link");
			Assert.That(body, Does.Contain("crawlPowerEpisodeLink = null;"), "and ends the episode on a change");
		}

		[Test]
		public void OneExemptStartPerTickByTheSameLatchAsThePowerTarget()
		{
			// The exemption must not bypass powerTargetPlantIssuedThisBotTick (F3).
			var src = Source(Base + "BaseBuilderBotModuleCA.cs");
			Assert.That(src, Does.Contain("if (powerTargetPlantIssuedThisBotTick)\n\t\t\t\treturn false;"), "Admits returns false once a plant was issued this tick");
		}

		[Test]
		public void ArmedPipelineNeverUsesTimeoutAsPowerEvidence()
		{
			var pipeline = Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			var queue = Source(Dir + "BaseBuilderQueueManagerCA.cs");
			var pattern = new Regex(Regex.Escape("&& !baseBuilder.CrawlPowerExemptAdmits("));
			Assert.That(pattern.Matches(pipeline).Count, Is.Zero);
			Assert.That(pipeline, Does.Contain("PowerAllowsPick(queue, start, start == info ? null : info)"));
			var owner = Source(Base + "BaseBuilderBotModuleCA.cs");
			var gate = owner.Substring(owner.IndexOf("public bool CrawlPowerExemptAdmits(", StringComparison.Ordinal));
			Assert.That(gate.IndexOf("if (HardFloorActive)", StringComparison.Ordinal), Is.InRange(0, gate.IndexOf("if (powerTargetPlantIssuedThisBotTick)", StringComparison.Ordinal)));
			Assert.That(pattern.Matches(queue).Count, Is.EqualTo(2), "the queue manager has two veto sites");
		}

		[Test]
		public void TheExemptionIsDevLoggedAndCompiledOnlyInDev()
		{
			var src = Source(Base + "BaseBuilderBotModuleCA.cs");
			Assert.That(src, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tAIUtils.BotDebug($\"{player} crawl_power_exempt"), "the DEV row");
		}

		[Test]
		public void TheSwitchRowAndTheArmingAreInTheYaml()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, Regex.Escape("\t\tCrawlPowerExempt: true")).Count, Is.EqualTo(1), "armed once in the cameo ai.yaml");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("  crawl_power_exempt: capability"), "the class row");
			Assert.That(switches, Does.Contain("  crawl_power_exempt:"), "the group");
			Assert.That(switches, Does.Contain("    BaseBuilderBotModuleCA:\n      CrawlPowerExempt: true"), "the group maps to the Info field");
		}
	}
}
