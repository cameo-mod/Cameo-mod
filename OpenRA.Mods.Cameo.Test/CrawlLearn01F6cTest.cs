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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-LEARN-01 F6c SCOUT THE GOAL (Orchestrator ruling on F6, 12-09; ablation row crawl_goal_scout): the 12-09 playtest never SAW the middle gold the USER settled (enemy_seen_buildings 0 in all 36 rows), so the
	// observed-presence row (F6b) had nothing to read. These tests pin the pure staleness (CrawlGoalScout), the fog-honest source (the bot's own vision), the existing scout seam it uses, the planner wiring and the
	// registry rows.
	[TestFixture]
	public sealed class CrawlLearn01F6cTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Scout() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoalScout.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		// ---- 1. The pure staleness ----

		[Test]
		public void AFieldNeverSeenIsStaleAndOneSeenRecentlyIsNot()
		{
			Assert.That(CrawlGoalScout.Stale(-1, 0, 1500), Is.True, "never seen, even at tick 0: the first plan of a crawl asks for a look");
			Assert.That(CrawlGoalScout.Stale(-1, 99999, 1500), Is.True);
			Assert.That(CrawlGoalScout.Stale(1000, 1000, 1500), Is.False, "seen this tick");
			Assert.That(CrawlGoalScout.Stale(1000, 2499, 1500), Is.False, "one tick inside the window");
			Assert.That(CrawlGoalScout.Stale(1000, 2500, 1500), Is.True, "exactly the window: stale");
			Assert.That(CrawlGoalScout.Stale(0, 100, 1500), Is.False, "seen at tick 0 is a sighting");
		}

		[Test]
		public void TheAgeIsMinusOneBeforeTheFirstSightAndNeverNegativeAfter()
		{
			Assert.That(CrawlGoalScout.AgeTicks(-1, 500), Is.EqualTo(-1));
			Assert.That(CrawlGoalScout.AgeTicks(300, 500), Is.EqualTo(200));
			Assert.That(CrawlGoalScout.AgeTicks(500, 500), Is.EqualTo(0));
			Assert.That(CrawlGoalScout.AgeTicks(900, 500), Is.EqualTo(0), "a clock that went back never reads a negative age");
		}

		[Test]
		public void TheStaleTimeIsClampedToItsBoundsAndNamedForTheRegistry()
		{
			Assert.That(CrawlGoalScout.StaleKnob, Is.EqualTo("crawl.goal_stale_ticks"));
			Assert.That(CrawlGoalScout.ClampStaleTicks(0), Is.EqualTo(300));
			Assert.That(CrawlGoalScout.ClampStaleTicks(1500), Is.EqualTo(1500));
			Assert.That(CrawlGoalScout.ClampStaleTicks(99999), Is.EqualTo(12000));
		}

		[Test]
		public void TheFieldIsLookedAtInItsCentreAndFourCellsAroundIt()
		{
			var points = CrawlGoalScout.SamplePoints(new CPos(45, 32), 3);
			Assert.That(points, Has.Length.EqualTo(5));
			Assert.That(points[0], Is.EqualTo(new CPos(45, 32)), "the centre first");
			Assert.That(points.Skip(1).ToArray(), Is.EquivalentTo(new[] { new CPos(48, 32), new CPos(42, 32), new CPos(45, 35), new CPos(45, 29) }));
			Assert.That(CrawlGoalScout.SamplePoints(new CPos(10, 10), -4).Distinct().Count(), Is.EqualTo(1), "a negative offset is the centre alone");
		}

		// ---- 2. The planner ----

		[Test]
		public void OnlyTheCommittedGoalThatStillNeedsLinksIsLookedAtAndOnlyFromOurOwnVision()
		{
			var scout = Scout();
			var look = Section(scout, "void AddCrawlGoalScoutInterest()", "// The decision row");
			Assert.That(look, Does.Contain("if (!CrawlGoalScoutOn || Target is not FieldScore goal || crawlCommitIndex != goal.Index || goal.Hops <= 0 || player.Shroud == null)\n\t\t\t\treturn;"));
			Assert.That(look, Does.Contain("player.Shroud.IsVisible(cell)"), "the bot's own vision");
			Assert.That(look, Does.Contain("world.Map.Contains(cell)"));
			foreach (var forbidden in new[] { "world.Players", "GetActorById", "FrozenActorLayer", "ActorsWithTrait", "world.Actors", "fogMemory", ".Owner", "IBotObservedEnemyProvider", "RelationshipWith" })
				Assert.That(scout, Does.Not.Contain(forbidden), "fog-honest, and no enemy state at all: " + forbidden);
		}

		[Test]
		public void AStaleFieldIsPublishedThroughTheExistingScoutSeamAndNothingElseIsAsked()
		{
			var look = Section(Scout(), "void AddCrawlGoalScoutInterest()", "// The decision row");
			Assert.That(look, Does.Contain("if (stale)\n\t\t\t\tscoutInterestCells.Add(goal.Center);"), "the field's centre rides to the scout module as interest");
			Assert.That(look, Does.Not.Contain("wantedLinkBuilding"), "no link is wanted or held by the look");
			Assert.That(look, Does.Not.Contain("crawlCommitIndex ="), "the commit is untouched");
			Assert.That(look, Does.Not.Contain("protectionRequests"));
			Assert.That(look, Does.Not.Contain("Order("), "no unit is ordered here: the scout module decides who goes");

			var planner = Planner();
			Assert.That(planner, Does.Contain("IReadOnlyList<CPos> IBotScoutInterestProvider.ScoutInterestCells =>\n\t\t\tLawActive && Info.DriveBaseCrawl && (Info.UseCrawlSafety || CrawlGoalScoutOn) ? scoutInterestCells : Array.Empty<CPos>();"),
				"the seam publishes the list with the row on even without the crawl-safety row");
		}

		[Test]
		public void TheLookRunsRightAfterTheInterestListIsClearedBeforeAnyGateCanEndThePlan()
		{
			var update = Section(Planner(), "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			var clear = update.IndexOf("scoutInterestCells.Clear();", StringComparison.Ordinal);
			var look = update.IndexOf("AddCrawlGoalScoutInterest();", StringComparison.Ordinal);
			var firstGate = update.IndexOf("if (CrawlFieldLookaheadOn && Target is FieldScore proposed && !CrawlLookaheadEligible(proposed))", StringComparison.Ordinal);
			Assert.That(clear, Is.GreaterThan(0));
			Assert.That(look, Is.GreaterThan(clear), "after the list was cleared (the clear would drop it)");
			Assert.That(firstGate, Is.GreaterThan(look), "before the start gate and every refusal return");
			Assert.That(Regex.Matches(update, @"AddCrawlGoalScoutInterest\(\);").Count, Is.EqualTo(1));
			Assert.That(Regex.Matches(update, @"RecordCrawlRefusal\(").Count, Is.EqualTo(6), "the pinned refusal rows of L1 are untouched");
		}

		[Test]
		public void TheStaleTimeIsLearnedThroughTheKnobSeamAndTheDecisionRowIsObservationOnly()
		{
			var scout = Scout();
			Assert.That(scout, Does.Contain("bool CrawlGoalScoutOn => Info.CrawlGoalScout && CrawlGoalCommitOn && !ablateCrawlGoalScout.Off(player, AblationIds.CrawlGoalScout);"));
			Assert.That(scout, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, CrawlGoalScout.StaleKnob, CrawlGoalScout.ClampStaleTicks(Info.CrawlGoalStaleTicks),"));
			var record = Section(scout, "void RecordCrawlGoalScout(", "\n\t\t}\n\t}\n}");
			Assert.That(record, Does.Contain("if (!CrawlDecisionLogOn || (crawlGoalScoutLoggedField == field && crawlGoalScoutLoggedStale == stale))\n\t\t\t\treturn;"), "one row per goal and per flip of the staleness");
			Assert.That(record, Does.Contain(".Str(\"decision\", \"crawl_goal_scout\")"));
			foreach (var column in new[] { "field", "age", "threshold" })
				Assert.That(record, Does.Contain($".Int(\"{column}\""), column);

			Assert.That(record, Does.Contain(".Bool(\"stale\", stale)"));
			Assert.That(record, Does.Not.Contain("CrawlGoalScoutOn"), "the log reads the state, it never decides");
			Assert.That(record, Does.Not.Contain(".Dbl("), "whole numbers only");
		}

		// ---- 3. Registration ----

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndHasItsAblationIdSwitchGroupEffectClassDependencyAndKnob()
		{
			Assert.That(AblationIds.CrawlGoalScout, Is.EqualTo("crawl_goal_scout"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_goal_scout"), "the dev ablation switch can name the row");
			var planner = Planner();
			Assert.That(planner, Does.Contain("public readonly bool CrawlGoalScout = false;"), "off in code, armed in ai.yaml");
			Assert.That(planner, Does.Contain("public readonly int CrawlGoalStaleTicks = 1500;"));
			Assert.That(planner, Does.Contain("public readonly int CrawlGoalScoutSampleCells = 3;"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\t\tCrawlGoalScout: true\n"), "armed for the generic bots");
			Assert.That(ai.IndexOf("\t\tCrawlGoalScout: true\n", StringComparison.Ordinal), Is.GreaterThan(ai.IndexOf("\t\tCrawlGoalCommit: true\n", StringComparison.Ordinal)), "after the commit it needs");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_goal_scout:"), "the group");
			Assert.That(switches, Does.Contain("\n  crawl_goal_scout: capability"), "the effect class");
			Assert.That(switches, Does.Contain("      CrawlGoalScout: true"));
			Assert.That(switches, Does.Contain("\n  crawl_goal_scout: [crawl_goal_commit]"), "the co-arm dependency the applier enforces");
			Assert.That(Regex.Matches(switches, @"\n  crawl_goal_scout:").Count, Is.EqualTo(3), "needs, effect class, group");

			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    crawl.goal_stale_ticks:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("\n        rank: 88\n"));
			Assert.That(row, Does.Contain("knob: CrawlGoalStaleTicks"));
			Assert.That(row, Does.Contain("bounds: min=300,max=12000,safety_floor=300,unit=ticks"));
			Assert.That(row, Does.Contain("\n        prior: 1500\n"));
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(Regex.Matches(registry, @"\n        rank: 88\n").Count, Is.EqualTo(1), "rank 88 is used once");
		}
	}
}
