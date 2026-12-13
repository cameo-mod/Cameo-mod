#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.IO;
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
	/// The walk is pure, so the cliff and bound cases are pinned without a world; the rest are static pins.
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

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInAiYaml()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlAllyRefineryReach, Is.False);
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tCrawlAllyRefineryReach: true$").Count, Is.EqualTo(1));
		}

		[Test]
		public void AnOpenFieldWithTheRefineryInsideTheBoundIsReached()
		{
			Assert.That(AllyRefineryReach.Reaches(new CPos(0, 0), new CPos(3, 0), 8, Open), Is.True);
		}

		[Test]
		public void ACliffBetweenTheFieldAndTheRefineryLeavesTheFieldUnserved()
		{
			// A wall across the whole column x = 2. The refinery at x = 4 is inside the claim radius, but no harvester crosses the wall.
			Assert.That(AllyRefineryReach.Reaches(new CPos(0, 0), new CPos(4, 0), 20, c => c.X != 2), Is.False);
		}

		[Test]
		public void ARefineryBeyondThePathBoundIsNotReached()
		{
			// The goal ring starts at x = 10, ten steps from the field: outside a bound of 8, inside a bound of 10.
			Assert.That(AllyRefineryReach.Reaches(new CPos(0, 0), new CPos(12, 0), 8, Open), Is.False);
			Assert.That(AllyRefineryReach.Reaches(new CPos(0, 0), new CPos(12, 0), 10, Open), Is.True);
		}

		[Test]
		public void TheAblationRowIsCrawlAllyRefineryReachAndIsInTheRegistry()
		{
			Assert.That(AblationIds.CrawlAllyRefineryReach, Is.EqualTo("crawl_allyref_01"));
			Assert.That(AblationSpec.RegistryIds().Contains("crawl_allyref_01"), Is.True);
		}

		[Test]
		public void TheFillIsGatedByTheSwitchAndTheRowAndKeepsTheRadialTest()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlTeamGoalClaim.cs");
			Assert.That(src, Does.Contain("Info.CrawlAllyRefineryReach && !ablateCrawlAllyRefineryReach.Off(player, AblationIds.CrawlAllyRefineryReach)"));
			Assert.That(src, Does.Contain("AllyRefineryReach.Reaches(center, cell, bound,"));
			Assert.That(src, Does.Contain("if ((cell - center).LengthSquared > radiusSq)"));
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
