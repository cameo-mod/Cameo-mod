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
	// CRAWL-LEARN-01 F6b OBSERVED PRESENCE (Orchestrator FIX_PLAN_20261209B_01 F6; ablation row crawl_presence): the 12-09 playtest kept the middle gold as the crawl goal for 1750 ticks after the USER built a refinery on
	// it. These tests pin the pure threat the observed economy puts on a field (CrawlPresence), what it does to the field's score, the commit judge and the rolling route, the fog-honest source (the observed-enemy seam
	// and nothing else), the planner wiring and the registry rows.
	[TestFixture]
	public sealed class CrawlLearn01F6bTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Presence() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlPresence.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		static CrawlPresenceSighting[] Sightings(params (int X, int Y, int Value)[] list) =>
			list.Select(s => new CrawlPresenceSighting(new CPos(s.X, s.Y), s.Value)).ToArray();

		// ---- 1. The pure threat ----

		[Test]
		public void ASightingInsideTheClaimRadiusIsThreatAtTheFieldAndOneOutsideIsNot()
		{
			var center = new CPos(45, 32);
			var near = Sightings((47, 33, 2000));
			var far = Sightings((60, 32, 2000));
			Assert.That(CrawlPresence.ThreatAt(center, 8, near, 100), Is.EqualTo(2000), "a refinery 2 cells away");
			Assert.That(CrawlPresence.ThreatAt(center, 8, far, 100), Is.EqualTo(0), "15 cells away is another field");
			Assert.That(CrawlPresence.ThreatAt(center, 8, Sightings((53, 32, 2000)), 100), Is.EqualTo(2000), "exactly the radius counts");
			Assert.That(CrawlPresence.ThreatAt(center, 8, Sightings((54, 32, 2000)), 100), Is.EqualTo(0), "one cell past it does not");
		}

		[Test]
		public void SeveralSightingsAddUpAndTheLearnedWeightScalesThemWithinItsBounds()
		{
			var center = new CPos(10, 10);
			var both = Sightings((11, 10, 2000), (10, 12, 700), (40, 40, 5000));
			Assert.That(CrawlPresence.ThreatAt(center, 8, both, 100), Is.EqualTo(2700), "a refinery and a harvester; the far one is not counted");
			Assert.That(CrawlPresence.ThreatAt(center, 8, both, 50), Is.EqualTo(1350));
			Assert.That(CrawlPresence.ThreatAt(center, 8, both, 200), Is.EqualTo(5400));
			Assert.That(CrawlPresence.ThreatAt(center, 8, both, 1), Is.EqualTo(270), "below the bound: clamped to 10 %");
			Assert.That(CrawlPresence.ThreatAt(center, 8, both, 100000), Is.EqualTo(10800), "above the bound: clamped to 400 %");
			Assert.That(CrawlPresence.ClampWeightPct(0), Is.EqualTo(10));
			Assert.That(CrawlPresence.ClampWeightPct(100), Is.EqualTo(100));
			Assert.That(CrawlPresence.ClampWeightPct(9999), Is.EqualTo(400));
			Assert.That(CrawlPresence.WeightKnob, Is.EqualTo("crawl.presence_weight_pct"));
		}

		[Test]
		public void NothingObservedIsNoThreatAndNeverANegativeOrOverflowingOne()
		{
			var center = new CPos(10, 10);
			Assert.That(CrawlPresence.ThreatAt(center, 8, null, 100), Is.EqualTo(0));
			Assert.That(CrawlPresence.ThreatAt(center, 8, Array.Empty<CrawlPresenceSighting>(), 100), Is.EqualTo(0));
			Assert.That(CrawlPresence.ThreatAt(center, 8, Sightings((10, 10, -500), (10, 11, 0)), 100), Is.EqualTo(0), "a value that is not positive stands for nothing");
			Assert.That(CrawlPresence.ThreatAt(center, -3, Sightings((10, 10, 100)), 100), Is.EqualTo(100), "a negative radius is a zero radius: the centre cell itself");
			Assert.That(CrawlPresence.ThreatAt(center, 8, Sightings((10, 10, int.MaxValue), (10, 11, int.MaxValue)), 400), Is.EqualTo(int.MaxValue), "clamped, never wrapped");
		}

		[Test]
		public void TheObservedPresenceAndTheRememberedThreatMergeByTheStrongestReadingNeverTheSum()
		{
			Assert.That(CrawlPresence.Merged(400, 2000), Is.EqualTo(2000));
			Assert.That(CrawlPresence.Merged(3000, 2000), Is.EqualTo(3000), "the remembered threat already covers it");
			Assert.That(CrawlPresence.Merged(0, 0), Is.EqualTo(0), "unknown stays unknown");
			Assert.That(CrawlPresence.Merged(-5, 700), Is.EqualTo(700));
		}

		[Test]
		public void AHarvesterSightingExpiresAndAZeroWindowKeepsEverySighting()
		{
			Assert.That(CrawlPresence.Fresh(1000, 1500, 1500), Is.True);
			Assert.That(CrawlPresence.Fresh(1000, 2500, 1500), Is.True, "exactly the window");
			Assert.That(CrawlPresence.Fresh(1000, 2501, 1500), Is.False, "a harvester seen long ago has moved on");
			Assert.That(CrawlPresence.Fresh(1000, 99999, 0), Is.True);
		}

		// ---- 2. What it does to the crawl ----

		[Test]
		public void AFieldTheEnemyHasSettledScoresFarBelowTheSameFieldEmptyAndTheCommitJudgeLetsAFreeFieldTakeTheGoalOver()
		{
			const int value = 4000;
			const int guard = 400;
			double ScoreOf(int threat) => ExpansionPlannerBotModule.Score(value, threat, guard, 3000, 0.5, 5, 400, 750, 600, out _);

			var empty = ScoreOf(0);
			var settled = ScoreOf(CrawlPresence.Merged(0, CrawlPresence.ThreatAt(new CPos(45, 32), 8, Sightings((45, 32, 2000)), 100)));
			Assert.That(settled, Is.LessThan(empty / 4), "2000 observed against 400 of own guard: the safety falls to a sixth");

			// 12-09: the committed goal was the middle gold; a free field of the same value elsewhere takes it over at once, far inside the margin of 50 %.
			Assert.That(CrawlGoal.Judge(true, 5, true, settled, empty, 50), Is.EqualTo(CrawlGoalVerdict.Beaten), "beaten_by_margin at the next plan");
			Assert.That(CrawlGoal.Judge(true, 5, true, empty, empty, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "an unmarked goal stays");
			Assert.That(CrawlGoal.Judge(true, 5, true, settled, double.NaN, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "honest: with no other field to crawl to the goal stays");
		}

		[Test]
		public void TheRollingRouteTakesTheFreeFieldBeforeTheSettledOneOfTheSameValueAndDistance()
		{
			const int guard = 400;
			double Income(int value, int threat) => value * ExpansionPlannerBotModule.Safety(threat, guard);

			var candidates = new[]
			{
				new CrawlWindowCandidate(1, Income(4000, 2000)), // the middle gold the USER settled
				new CrawlWindowCandidate(2, Income(4000, 0)), // the same value on the free flank
			};

			var plan = CrawlWindow.Best(candidates, (from, to) => 20, 0.015, out _);
			Assert.That(plan, Is.Not.Null);
			Assert.That(plan.Order[0], Is.EqualTo(2), "the free field is first");
		}

		// ---- 3. The planner ----

		[Test]
		public void TheEnemyEconomyIsReadOnlyThroughTheObservedEnemySeamAndNothingElse()
		{
			var presence = Presence();
			Assert.That(presence, Does.Contain("self.TraitsImplementing<IBotObservedEnemyProvider>().ToArray()"));
			Assert.That(presence, Does.Contain("provider.ObservedEnemyEconomy()"));
			foreach (var forbidden in new[] { "world.Players", "GetActorById", "FrozenActorLayer", "ActorsWithTrait", "world.Actors", "Shroud", "fogMemory" })
				Assert.That(presence, Does.Not.Contain(forbidden), "fog-honest: " + forbidden);

			Assert.That(presence, Does.Not.Contain(".Owner"), "an enemy's traits, conditions and internals are never read");
		}

		[Test]
		public void TheObservationIsCollectedOncePerScoringPassAndMergedIntoTheThreatBeforeTheFieldIsScored()
		{
			var planner = Planner();
			Assert.That(Regex.Matches(planner, @"CollectCrawlPresence\(\);").Count, Is.EqualTo(1), "once per scoring pass");
			var collect = planner.IndexOf("CollectCrawlPresence();", StringComparison.Ordinal);
			var loop = planner.IndexOf("for (var i = 0; i < resourceMap.GetIndicesLength(); i++)", collect, StringComparison.Ordinal);
			var threat = planner.IndexOf("var threat = threatProviders.MergedThreatAt(center);", loop, StringComparison.Ordinal);
			var guard = planner.IndexOf(".Sum(g => g.Value);", threat, StringComparison.Ordinal);
			var merge = planner.IndexOf("threat = CrawlFieldThreat(i, center, threat, guardValue);", guard, StringComparison.Ordinal);
			var score = planner.IndexOf("var score = Score(value, threat, guardValue, cost, incomePerTick, hops, link.BuildTicks, refinery.BuildTicks,", merge, StringComparison.Ordinal);
			Assert.That(collect, Is.GreaterThan(0));
			Assert.That(loop, Is.GreaterThan(collect));
			Assert.That(threat, Is.GreaterThan(loop));
			Assert.That(merge, Is.GreaterThan(guard), "after the own guard of the field is known");
			Assert.That(score, Is.GreaterThan(merge), "the score and the safety read the merged threat");
			Assert.That(planner, Does.Contain("scores.Add(new FieldScore(i, center, value, hops, payback, threat, score, Safety(threat, guardValue)));"));
		}

		[Test]
		public void TheRowOffReadsNothingAndLeavesTheProviderThreatAsItWas()
		{
			var presence = Presence();
			Assert.That(presence, Does.Contain("bool CrawlPresenceOn => Info.CrawlPresence && !ablateCrawlPresence.Off(player, AblationIds.CrawlPresence);"));
			var collect = Section(presence, "void CollectCrawlPresence()", "// The threat of a field");
			Assert.That(collect, Does.Contain("crawlPresenceSightings.Clear();\n\t\t\tif (!CrawlPresenceOn)\n\t\t\t\treturn;"), "row off: the list is empty and no provider is read");
			var threat = Section(presence, "int CrawlFieldThreat(", "// The decision row");
			Assert.That(threat, Does.Contain("if (!CrawlPresenceOn || crawlPresenceSightings.Count == 0)\n\t\t\t\treturn providerThreat;"));
			Assert.That(threat, Does.Contain("var presence = CrawlPresence.ThreatAt(center, Info.ClaimRadiusCells, crawlPresenceSightings, CrawlPresenceWeightLearned);"));
			Assert.That(threat, Does.Contain("return CrawlPresence.Merged(providerThreat, counted);"), "F6d: the presence that counts is all of it (yield) or none (contest); with crawl_contest off it is all of it");
		}

		[Test]
		public void AHarvesterCountsOnlyWhileFreshAndARefineryAlways()
		{
			var collect = Section(Presence(), "void CollectCrawlPresence()", "// The threat of a field");
			Assert.That(collect, Does.Contain("if (seen.Refinery)\n\t\t\t\t\t\tcrawlPresenceSightings.Add(new CrawlPresenceSighting(seen.Location, Info.CrawlPresenceRefineryValue));"));
			Assert.That(collect, Does.Contain("else if (seen.Harvester && CrawlPresence.Fresh(seen.LastSeenTick, tick, Info.CrawlPresenceFreshTicks))"));
		}

		[Test]
		public void TheWeightIsReadThroughTheLearnedKnobSeamAndTheDecisionRowIsObservationOnly()
		{
			var presence = Presence();
			Assert.That(presence, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, CrawlPresence.WeightKnob, CrawlPresence.ClampWeightPct(Info.CrawlPresenceWeightPct),"));
			var record = Section(presence, "void RecordCrawlPresence(", "\n\t\t}\n\t}\n}");
			Assert.That(record, Does.Contain("if (!CrawlDecisionLogOn)\n\t\t\t\treturn;"));
			Assert.That(record, Does.Contain(".Str(\"decision\", \"crawl_presence\")"));
			foreach (var column in new[] { "field", "presence", "provider_threat", "guard", "weight_pct", "commit" })
				Assert.That(record, Does.Contain($".Int(\"{column}\""), column);

			Assert.That(record, Does.Not.Contain("CrawlPresenceOn"), "the log reads the state, it never decides");
			Assert.That(record, Does.Not.Contain(".Dbl("), "whole numbers only");
			Assert.That(presence, Does.Not.Contain("crawlCommitIndex ="), "never sets or clears the commit: the judge decides on the scores");
			Assert.That(presence, Does.Not.Contain("wantedLinkBuilding"));
		}

		// ---- 4. Registration ----

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndHasItsAblationIdSwitchGroupAndEffectClass()
		{
			Assert.That(AblationIds.CrawlPresence, Is.EqualTo("crawl_presence"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_presence"), "the dev ablation switch can name the row");
			var planner = Planner();
			Assert.That(planner, Does.Contain("public readonly bool CrawlPresence = false;"), "off in code, armed in ai.yaml");
			Assert.That(planner, Does.Contain("public readonly int CrawlPresenceRefineryValue = 2000;"));
			Assert.That(planner, Does.Contain("public readonly int CrawlPresenceHarvesterValue = 700;"));
			Assert.That(planner, Does.Contain("public readonly int CrawlPresenceFreshTicks = 1500;"));
			Assert.That(planner, Does.Contain("public readonly int CrawlPresenceWeightPct = 100;"));

			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlPresence: true\n"), "armed for the generic bots");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_presence:"), "the group");
			Assert.That(switches, Does.Contain("\n  crawl_presence: restraint"), "the effect class: it lowers what the crawl and the MCV planner see of an enemy-settled field");
			Assert.That(switches, Does.Contain("      CrawlPresence: true"));
			Assert.That(Regex.Matches(switches, @"\n  crawl_presence:").Count, Is.EqualTo(2), "effect class and group; no co-arm dependency");
		}

		[Test]
		public void TheWeightKnobIsRegisteredWithItsBoundsAndPrior()
		{
			Assert.That(CrawlPresence.MinWeightPct, Is.EqualTo(10));
			Assert.That(CrawlPresence.MaxWeightPct, Is.EqualTo(400));

			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    crawl.presence_weight_pct:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("\n        rank: 87\n"));
			Assert.That(row, Does.Contain("knob: CrawlPresenceWeightPct"));
			Assert.That(row, Does.Contain("bounds: min=10,max=400,safety_floor=10,unit=percent"));
			Assert.That(row, Does.Contain("\n        prior: 100\n"));
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(row, Does.Contain("scope_keys: faction,matchup,doctrine"));
			Assert.That(Regex.Matches(registry, @"\n        rank: 87\n").Count, Is.EqualTo(1), "rank 87 is used once");
		}
	}
}
