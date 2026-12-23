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
	// CRAWL-PERF-01 (PT1218 finding 5): the planner's coverage refresh spends one pathfinder probe a tick, and the claims phase of the DEV phase line is split in two.
	[TestFixture]
	public sealed class CrawlPerf01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheCoverageRefreshSpendsOneProbeATickAndTheCeilingsStay()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, Regex.Escape("\t\tCoverageProbesPerTick: 1\n")).Count, Is.EqualTo(1), "one definition of the planner carries the pace");
			Assert.That(Regex.Matches(ai, "CoverageProbesPerTick:").Count, Is.EqualTo(1));
			Assert.That(ai, Does.Not.Contain("CoverageProbeLimit:"), "the refresh ceilings are not touched");
			Assert.That(ai, Does.Not.Contain("CoverageSiteLimit:"));

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly int CoverageSiteLimit = 32;"));
			Assert.That(planner, Does.Contain("public readonly int CoverageProbeLimit = 64;"));
			Assert.That(planner, Does.Contain("new RefineryProbeBudget(Info.CoverageSiteLimit, Info.CoverageProbeLimit, Info.CoverageProbesPerTick)"), "the pace is read through the budget as before");
		}

		[Test]
		public void TheOneProbeBudgetStopsTheTickAfterOneProbeAndResumesTheNext()
		{
			var budget = new RefineryProbeBudget(32, 64, 1);
			Assert.That(budget.TryConsumeProbe(), Is.True);
			Assert.That(budget.TickProbesOpen, Is.False, "the tick's spend is exhausted");
			Assert.That(budget.TryConsumeProbe(), Is.False, "a second probe in the same tick waits");
			Assert.That(budget.RefreshSpent, Is.False, "a tick refusal is not the refresh ceiling: the anchor resumes next tick");
			budget.NewTick();
			Assert.That(budget.TryConsumeProbe(), Is.True);
			Assert.That(budget.ProbesUsed, Is.EqualTo(2));
		}

		[Test]
		public void TheClaimsPhaseIsSplitAndTheMarksStayInCodeOrder()
		{
			var guard = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.SlowCall.cs");
			Assert.That(guard, Does.Contain("const int SlowMarkAnchorClaim = 6;"));
			Assert.That(guard, Does.Contain("const int SlowMarkCrawlWant = 7;"));
			Assert.That(guard, Does.Contain("const int SlowMarkClaims = 8;"));
			Assert.That(guard, Does.Contain("const int SlowMarkMcv = 9;"));
			Assert.That(guard, Does.Contain("\"target\", \"anchorclaim\", \"crawlwant\", \"claims\", \"mcv\" };"), "one name per index, in index order");
			Assert.That(guard, Does.Contain("readonly long[] slowMarks = new long[10];"));

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var target = planner.IndexOf("SlowCallMark(SlowMarkTarget);", StringComparison.Ordinal);
			var anchor = planner.IndexOf("SlowCallMark(SlowMarkAnchorClaim);", StringComparison.Ordinal);
			var want = planner.IndexOf("SlowCallMark(SlowMarkCrawlWant);", StringComparison.Ordinal);
			var claims = planner.IndexOf("SlowCallMark(SlowMarkClaims);", StringComparison.Ordinal);
			Assert.That(anchor, Is.GreaterThan(target));
			Assert.That(want, Is.GreaterThan(anchor));
			Assert.That(claims, Is.GreaterThan(want), "the phase diffs are taken in index order, so the marks sit in the same order in the code");
		}
	}
}
