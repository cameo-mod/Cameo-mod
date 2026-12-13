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
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// CRAWL-ALLYREF-01: an allied refinery serves a crawl field only when a harvester can reach it within the path bound (row crawl_allyref_01).
	/// The walk is pure, so the cliff, the bound and the probe cap are pinned without a world; the cache and wiring are static pins.
	/// </summary>
	[TestFixture]
	public sealed class CrawlAllyRef01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + System.AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static bool Open(CPos c) => true;

		// A finite pocket: x in -3..3, y in -3..3, with a wall across column x = 2.
		static bool WalledPocket(CPos c) => Math.Abs(c.X) <= 3 && Math.Abs(c.Y) <= 3 && c.X != 2;

		static AllyReachVerdict Walk(CPos from, CPos refinery, int bound, Func<CPos, bool> passable, int probes = AllyRefineryReach.ProbeCap)
		{
			var left = probes;
			return AllyRefineryReach.Reaches(from, refinery, bound, passable, ref left);
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInAiYaml()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlAllyRefineryReach, Is.False);
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tCrawlAllyRefineryReach: true$").Count, Is.EqualTo(1));
		}

		[Test]
		public void AnOpenFieldWithTheRefineryInsideTheBoundIsReached()
		{
			Assert.That(Walk(new CPos(0, 0), new CPos(3, 0), 8, Open), Is.EqualTo(AllyReachVerdict.Reached));
		}

		[Test]
		public void ACliffBetweenTheFieldAndTheRefineryLeavesTheFieldUnserved()
		{
			// The refinery at x = 4 is inside the claim radius, but the wall at x = 2 leaves the field's side of the pocket with no harvester path to it.
			Assert.That(Walk(new CPos(0, 0), new CPos(4, 0), 20, WalledPocket), Is.EqualTo(AllyReachVerdict.Unreached));
		}

		[Test]
		public void ARefineryBeyondThePathBoundIsNotReached()
		{
			// The goal ring starts at x = 10, ten steps from the field: outside a bound of 8, inside a bound of 10.
			Assert.That(Walk(new CPos(0, 0), new CPos(12, 0), 8, Open), Is.EqualTo(AllyReachVerdict.Unreached));
			Assert.That(Walk(new CPos(0, 0), new CPos(12, 0), 10, Open), Is.EqualTo(AllyReachVerdict.Reached));
		}

		[Test]
		public void AWalkThatRunsOutOfProbesIsOutOfBudgetAndNeverReached()
		{
			// The open field reaches a refinery 3 cells away after 8 probes; five probes end the walk first. That verdict must not read as served.
			var left = 5;
			var verdict = AllyRefineryReach.Reaches(new CPos(0, 0), new CPos(3, 0), 8, Open, ref left);
			Assert.That(verdict, Is.EqualTo(AllyReachVerdict.OutOfBudget));
			Assert.That(left, Is.EqualTo(0));
			Assert.That(verdict == AllyReachVerdict.Reached, Is.False);
		}

		[Test]
		public void TheProbeCapIsAFixedCountAndEachCallSpendsItsOwn()
		{
			Assert.That(AllyRefineryReach.ProbeCap, Is.EqualTo(512));
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlTeamGoalClaim.cs");
			Assert.That(src, Does.Contain("var probesLeft = AllyRefineryReach.ProbeCap;"));
			Assert.That(src, Does.Contain("if (verdict == AllyReachVerdict.OutOfBudget)"));
			Assert.That(src, Does.Contain("continue; // not cached: the next pass walks again with a fresh budget"));
		}

		[Test]
		public void TheVerdictCacheIsKeyedByFieldAndRefineryAndDroppedWhenTheRefineryChanges()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlTeamGoalClaim.cs");
			Assert.That(src, Does.Contain("readonly Dictionary<(CPos Field, uint Refinery), (int Bound, bool Reached)> allyRefineryReachCache = new();"));
			Assert.That(src, Does.Contain("var key = (center, refinery.ActorID);"));
			Assert.That(src, Does.Contain("allyRefineryReachCache.TryGetValue(key, out var known) && known.Bound == bound"));
			Assert.That(src, Does.Contain("allyRefineryReachCache[key] = (bound, verdict == AllyReachVerdict.Reached);"));
			Assert.That(src, Does.Contain("if (!allyRefineryReachIds.Contains(id))"));
			Assert.That(src, Does.Contain("if (!current.Contains(id))"));
			Assert.That(src, Does.Contain("ForgetAllyRefineryVerdicts(id);"));
		}

		[Test]
		public void TheBoundHasItsLearnablesRowAtRank313()
		{
			var text = RepoFile("tools/ai/learnables.yaml");
			Assert.That(Regex.IsMatch(text, @"\n    crawl\.allyref_path_bound:\n        rank: 313\n(        [^\n]*\n)*?        knob: AllyRefineryPathBound\n"), Is.True);
			Assert.That(Regex.IsMatch(text, @"\n    crawl\.allyref_path_bound:\n(        [^\n]*\n)*?        bounds: min=1,max=64,safety_floor=1,unit=cells\n"), Is.True);
			Assert.That(Regex.IsMatch(text, @"\n    crawl\.allyref_path_bound:\n(        [^\n]*\n)*?        prior: 8\n"), Is.True);
			Assert.That(Regex.Matches(text, @"\n        rank: 313\n").Count, Is.EqualTo(1));
		}

		[Test]
		public void TheFillIsGatedByTheSwitchAndTheRowAndKeepsTheRadialTest()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlTeamGoalClaim.cs");
			Assert.That(src, Does.Contain("Info.CrawlAllyRefineryReach && !ablateCrawlAllyRefineryReach.Off(player, AblationIds.CrawlAllyRefineryReach)"));
			Assert.That(src, Does.Contain("AllyRefineryReach.Reaches(center, refinery.Location, bound, passable, ref probesLeft)"));
			Assert.That(src, Does.Contain("if (locomotor == null)"));
			Assert.That(src, Does.Contain("if ((cell - center).LengthSquared <= radiusSq)"));
		}

		[Test]
		public void TheAblationRowIsCrawlAllyRefineryReachAndIsInTheRegistry()
		{
			Assert.That(AblationIds.CrawlAllyRefineryReach, Is.EqualTo("crawl_allyref_01"));
			Assert.That(AblationSpec.RegistryIds().Contains("crawl_allyref_01"), Is.True);
		}

		[Test]
		public void TheSpecRowIsInTheIncrementCatalogue()
		{
			var inc = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(inc, Does.Contain("crawl_allyref_01: capability"));
			Assert.That(inc, Does.Contain("CrawlAllyRefineryReach: true"));
		}
	}
}
