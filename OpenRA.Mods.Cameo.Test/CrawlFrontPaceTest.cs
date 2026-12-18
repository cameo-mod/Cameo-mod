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
	// CRAWL-FRONT-01 F3 (row crawl_front_pace): the pure pace rule is tested here; the wiring is pinned as source text (the behaviour needs the running game).
	[TestFixture]
	public sealed class CrawlFrontPaceTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void ANodeIsHeldOnlyWithCoverAndTheThreatShare()
		{
			Assert.That(CrawlFront.NodeHeld(600, 0, 600, 110), Is.True, "no threat: the minimum cover alone");
			Assert.That(CrawlFront.NodeHeld(599, 0, 600, 110), Is.False);
			Assert.That(CrawlFront.NodeHeld(0, 0, 600, 110), Is.False, "an empty node is never held");
			Assert.That(CrawlFront.NodeHeld(660, 600, 600, 110), Is.True, "660 x 100 = 66000 >= 600 x 110");
			Assert.That(CrawlFront.NodeHeld(659, 600, 600, 110), Is.False, "65900 < 66000");
		}

		[Test]
		public void TheHeldIndexStopsAtTheFirstGap()
		{
			var route = new[] { 0, 4, 8, 12 };
			var threat = new[] { 0, 0, 0, 0 };
			Assert.That(CrawlFront.HeldIndex(route, new[] { 700, 700, 100, 900 }, threat, 4, 600, 110), Is.EqualTo(4), "node 8 is unheld, so node 12 beyond it does not count");
			Assert.That(CrawlFront.HeldIndex(route, new[] { 700, 700, 700, 700 }, threat, 4, 600, 110), Is.EqualTo(12));
			Assert.That(CrawlFront.HeldIndex(route, new[] { 0, 700, 700, 700 }, threat, 4, 600, 110), Is.EqualTo(-1), "the first node unheld: nothing is held");
			Assert.That(CrawlFront.HeldIndex(route, new[] { 700, 700, 700, 700 }, threat, 2, 600, 110), Is.EqualTo(4), "only count samples are read");
			Assert.That(CrawlFront.HeldIndex(route, new[] { 700, 700, 700, 700 }, new[] { 0, 0, 900, 0 }, 4, 600, 110), Is.EqualTo(4), "700 x 100 < 900 x 110: the third node is threatened beyond the cover");
		}

		[Test]
		public void TheLeadGrowsOneCellPerDecayAndIsClamped()
		{
			Assert.That(CrawlFront.Lead(12, 150, 0), Is.EqualTo(12));
			Assert.That(CrawlFront.Lead(12, 150, 149), Is.EqualTo(12));
			Assert.That(CrawlFront.Lead(12, 150, 150), Is.EqualTo(13));
			Assert.That(CrawlFront.Lead(12, 150, 1500), Is.EqualTo(22));
			Assert.That(CrawlFront.Lead(12, 150, -50), Is.EqualTo(12), "a clock in the future adds nothing");
			Assert.That(CrawlFront.Lead(1, 150, 0), Is.EqualTo(CrawlFront.MinLeadCells), "the cells are clamped");
			Assert.That(CrawlFront.Lead(12, 1, 3000), Is.EqualTo(12 + 3000 / CrawlFront.MinLeadDecay), "the decay is floored at its minimum");
		}

		[Test]
		public void TheGateWaitsThenExitsAndAMovedHeldIndexNeverRestartsIt()
		{
			var clockSince = -1;

			// head 40 cells, held 10: gap 30 against the base lead 12.
			Assert.That(CrawlFront.Admit(40, 10, ref clockSince, 1000, 12, 150, out var lead, out var gap), Is.False, "the first refusal starts the clock");
			Assert.That((gap, lead, clockSince), Is.EqualTo((30, 12, 1000)));

			Assert.That(CrawlFront.Admit(40, 10, ref clockSince, 1000 + 150 * 17, 12, 150, out lead, out _), Is.False, "17 waits: lead 29 < 30");
			Assert.That(lead, Is.EqualTo(29));
			Assert.That(CrawlFront.Admit(40, 10, ref clockSince, 1000 + 150 * 18, 12, 150, out lead, out _), Is.True, "the exit: lead 30 reaches the gap");

			// cover arrives and the held index moves forward to 20 (gap 20): the grown lead (38) still admits, the clock is kept.
			Assert.That(CrawlFront.Admit(40, 20, ref clockSince, 5000, 12, 150, out lead, out gap), Is.True, "arriving cover never turns an admit into a refusal");
			Assert.That((gap, lead, clockSince), Is.EqualTo((20, 12 + (5000 - 1000) / 150, 1000)));

			// within the base lead nothing waits and the wait ends; the next refusal starts a new clock.
			Assert.That(CrawlFront.Admit(30, 20, ref clockSince, 5100, 12, 150, out lead, out gap), Is.True);
			Assert.That((gap, clockSince), Is.EqualTo((10, -1)));
			Assert.That(CrawlFront.Admit(50, 20, ref clockSince, 6000, 12, 150, out lead, out gap), Is.False);
			Assert.That((gap, lead, clockSince), Is.EqualTo((30, 12, 6000)), "a new wait, a new clock");
		}

		[Test]
		public void AFlickeringHeldIndexExitsNoLaterThanAStillOne()
		{
			// held alternates 10 / 11 every plan (gap 30 / 29): the exit is at the same total wait or earlier, never later.
			static int FirstAdmitStep(bool flicker)
			{
				var since = -1;
				for (var k = 0; k < 100; k++)
					if (CrawlFront.Admit(40, flicker && k % 2 == 1 ? 11 : 10, ref since, 1000 + 150 * k, 12, 150, out _, out _))
						return k;

				return -1;
			}

			Assert.That(FirstAdmitStep(false), Is.EqualTo(18), "lead 12 + 18 = 30 reaches gap 30");
			Assert.That(FirstAdmitStep(true), Is.EqualTo(17), "odd step 17: lead 29 reaches gap 29");
		}

		[Test]
		public void TheSampleBoundIsTheCorridorBound()
		{
			Assert.That(CrawlFront.MaxSamples, Is.EqualTo(CrawlAdmissionRule.MaxSampleNodes));
			Assert.That(CrawlFront.ClampLeadCells(0), Is.EqualTo(2));
			Assert.That(CrawlFront.ClampLeadDecay(99999), Is.EqualTo(600));
			Assert.That(CrawlFront.ClampHeldCover(1), Is.EqualTo(100));
			Assert.That(CrawlFront.ClampHeldGuardPct(999), Is.EqualTo(300));
		}

		[Test]
		public void TheWiringIsPinned()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool CrawlFrontPace = false;"), "off in code");
			Assert.That(planner, Does.Contain("\t\t\tif (!CrawlFrontPaceAdmits(guards, defences, out var paceReason))\n\t\t\t\treturn RefuseSafety(paceReason);\n\n\t\t\treturn true;\n"), "the last input of UpdateCrawlSafety");
			Assert.That(Regex.Matches(planner, "CrawlFrontPaceAdmits\\(").Count, Is.EqualTo(1), "called only from the plan-time safety step, never per tick");
			Assert.That(planner, Does.Contain("crawlRefusalRunsClock = !crawlFrontPaceRefused;"), "a pure pace wait holds the stall clock (legacy path)");
			Assert.That(planner, Does.Contain("crawlRefusalRunsClock = !(crawlFrontPaceRefused && allowanceAdmits && commitAdmits);"), "a pure pace wait holds the stall clock (bound path); a spent allowance still runs it");

			var partial = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlFront.cs");
			Assert.That(partial, Does.Contain("new int[CrawlFront.MaxSamples]"), "every array is bounded");
			Assert.That(partial, Does.Contain("MergedRecentThreatAt(node, memory)"), "fog-honest remembered threat only");
			Assert.That(partial, Does.Not.Contain("QueueOrder"), "the gate only decides WHEN; it issues no order");
			Assert.That(partial, Does.Not.Contain("wantedLinkBuilding"), "it never chooses the link");

			var ids = Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.CrawlFront01.cs");
			Assert.That(ids, Does.Contain("CrawlFrontPace = \"crawl_front_pace\""));
			var latch = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.LatchLoad.cs");
			Assert.That(latch, Does.Contain("_ = ablateCrawlFrontPace.Off(player, AblationIds.CrawlFrontPace);"), "resolved at load");
		}

		[Test]
		public void TheRowIsArmedInYamlAndRegistered()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, Regex.Escape("\t\tCrawlFrontPace: true")).Count, Is.EqualTo(1), "armed once");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("  crawl_front_pace: restraint"), "the class row");
			Assert.That(switches, Does.Contain("    ExpansionPlannerBotModule:\n      CrawlFrontPace: true"), "the group maps to the Info field");

			var learnables = Source("packaging/learnables.yaml");
			Assert.That(learnables, Does.Contain("crawl.lead_cells:\n        rank: 371"));
			Assert.That(learnables, Does.Contain("crawl.lead_decay_ticks:\n        rank: 372"));
			Assert.That(learnables, Does.Contain("crawl.held_cover_value:\n        rank: 373"));
			Assert.That(learnables, Does.Contain("crawl.held_guard_pct:\n        rank: 374"));
		}
	}
}
