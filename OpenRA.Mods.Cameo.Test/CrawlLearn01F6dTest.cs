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
	// CRAWL-LEARN-01 F6d CONTEST THE MIDDLE (Orchestrator ruling on Fable N1 of the F6 review; ablation row crawl_contest): an enemy-settled field counts as threat only while the own army is below the engage line over the
	// strength the bot observes there; at or above it the field keeps its score and is published to the army as a contest target. These tests pin the pure verdict (CrawlContest), what it does to the field's score and the
	// commit judge, the planner wiring, the published seam, the decision row's mode, and the registry rows.
	[TestFixture]
	public sealed class CrawlLearn01F6dTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Contest() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlContest.cs");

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

		// ---- 1. The pure verdict ----

		[Test]
		public void TheEngageLineIsTheOutmatchCommitFormulaOnTheDifficultyLadder()
		{
			Assert.That(CrawlContest.EngageLinePermille(0), Is.EqualTo(1120), "noob: 1100 + 20 x 1");
			Assert.That(CrawlContest.EngageLinePermille(5), Is.EqualTo(1220), "hard: 1100 + 20 x 6");
			Assert.That(CrawlContest.EngageLinePermille(10), Is.EqualTo(1320), "cameogod: 1100 + 20 x 11");
			Assert.That(CrawlContest.EngageLinePermille(-4), Is.EqualTo(1120), "a rank below the ladder is the lowest rung");
			Assert.That(CrawlContest.EngageLinePermille(99), Is.EqualTo(1320), "a rank above the ladder is the highest rung");
			Assert.That(CrawlContest.LineKnob, Is.EqualTo("crawl.contest_line_permille"));
			Assert.That(CrawlContest.MinLinePermille, Is.EqualTo(1000));
			Assert.That(CrawlContest.MaxLinePermille, Is.EqualTo(3000));
			Assert.That(CrawlContest.ClampLinePermille(10), Is.EqualTo(1000), "never below parity");
			Assert.That(CrawlContest.ClampLinePermille(99999), Is.EqualTo(3000));
		}

		[Test]
		public void TheRankIsReadFromTheTiersRoleMixLineAndAnUnsetLineTakesTheFallback()
		{
			Assert.That(CrawlContest.TierRank(10, 5), Is.EqualTo(0), "noob");
			Assert.That(CrawlContest.TierRank(15, 3), Is.EqualTo(5), "hard");
			Assert.That(CrawlContest.TierRank(20, 3), Is.EqualTo(10), "cameogod");
			Assert.That(CrawlContest.TierRank(25, 3), Is.EqualTo(10), "never above the ladder");
			Assert.That(CrawlContest.TierRank(-1, 3), Is.EqualTo(3), "no BotLimits line: the fallback rank");
			Assert.That(CrawlContest.TierRank(9, 3), Is.EqualTo(3), "below the base: not a tier line");
			Assert.That(CrawlContest.TierRank(-1, 99), Is.EqualTo(10), "the fallback is clamped too");
		}

		[Test]
		public void TheInfoLineOverridesTheFormulaAndZeroKeepsTheFormula()
		{
			Assert.That(CrawlContest.PriorLinePermille(0, 5), Is.EqualTo(1220));
			Assert.That(CrawlContest.PriorLinePermille(1500, 5), Is.EqualTo(1500));
			Assert.That(CrawlContest.PriorLinePermille(50, 5), Is.EqualTo(1000), "clamped to the bound");
			Assert.That(CrawlContest.PriorLinePermille(-3, 5), Is.EqualTo(1220), "a negative line is not an override");
		}

		[Test]
		public void TheOwnArmyOutmatchesAtExactlyTheLineAndNotOneCreditBelow()
		{
			// 1220 per mille over an enemy of 2000: the own army must be worth 2440.
			Assert.That(CrawlContest.Outmatches(2440, 2000, 1220), Is.True, "exactly the line");
			Assert.That(CrawlContest.Outmatches(2439, 2000, 1220), Is.False, "one credit below it");
			Assert.That(CrawlContest.Outmatches(0, 2000, 1220), Is.False, "no army never outmatches an enemy");
			Assert.That(CrawlContest.Outmatches(0, 0, 1220), Is.True, "nothing observed is outmatched by anything");
			Assert.That(CrawlContest.Outmatches(-50, 2000, 1220), Is.False, "a negative own strength is none");
			Assert.That(CrawlContest.Outmatches(1999, 2000, 100), Is.False, "a line below parity is parity: 1999 against 2000 is still short");
			Assert.That(CrawlContest.Outmatches(2000, 2000, 100), Is.True);
			Assert.That(CrawlContest.Outmatches(long.MaxValue / 4000, 1, 3000), Is.True, "large values do not wrap");
			Assert.That(CrawlContest.Outmatches(int.MaxValue, int.MaxValue / 2, 1220), Is.True);
		}

		[Test]
		public void TheModeAndTheCountedPresenceFollowTheVerdict()
		{
			Assert.That(CrawlContest.Mode(true), Is.EqualTo("contest"));
			Assert.That(CrawlContest.Mode(false), Is.EqualTo("yield"));
			Assert.That(CrawlContest.None, Is.EqualTo("none"), "no observation is a third label, never yield with enemy 0 (CRAWL-FIX-C6 C5)");
			Assert.That(CrawlContest.CountedPresence(0, false), Is.EqualTo(0), "the none path counts the presence exactly as yield did");
			Assert.That(CrawlContest.CountedPresence(2000, false), Is.EqualTo(2000), "yield: all of it is threat");
			Assert.That(CrawlContest.CountedPresence(2000, true), Is.EqualTo(0), "contest: none of it is");
		}

		[Test]
		public void TheContestTargetCarriesTheCellsOfTheSightingsOnTheFieldOnly()
		{
			var center = new CPos(45, 32);
			var cells = CrawlContest.CellsWithin(center, 8, Sightings((47, 33, 2000), (44, 30, 700), (80, 80, 2000), (46, 32, 0)));
			Assert.That(cells, Is.EqualTo(new[] { new CPos(47, 33), new CPos(44, 30) }), "the refinery and the harvester on the field; the far one and the valueless one are not targets");
			Assert.That(CrawlContest.CellsWithin(center, 8, null), Is.Empty);
			Assert.That(CrawlContest.CellsWithin(center, -2, Sightings((45, 32, 100))), Is.EqualTo(new[] { new CPos(45, 32) }), "a negative radius is the centre cell");
		}

		[Test]
		public void ATargetIsReadableForTwoReplanPeriodsAndNeverFromTheFutureOrBeforeThePass()
		{
			Assert.That(CrawlContest.Fresh(1000, 1000, 250), Is.True);
			Assert.That(CrawlContest.Fresh(1000, 1500, 250), Is.True, "exactly two periods");
			Assert.That(CrawlContest.Fresh(1000, 1501, 250), Is.False, "older: the pass did not run again, so the verdict is not current");
			Assert.That(CrawlContest.Fresh(1000, 900, 250), Is.False, "a load from an earlier tick");
			Assert.That(CrawlContest.Fresh(int.MinValue, 100, 250), Is.False, "no pass yet");
			Assert.That(CrawlContest.Fresh(1000, 1001, 0), Is.True, "a zero period is one tick, never a divide or a wrap");
		}

		// ---- 2. What it does to the crawl ----

		[Test]
		public void AContestedFieldScoresLikeTheFieldEmptyAndAYieldedOneStaysMarkedDown()
		{
			const int value = 4000;
			const int guard = 400;
			double ScoreOf(int threat) => ExpansionPlannerBotModule.Score(value, threat, guard, 3000, 0.5, 5, 400, 750, 600, out _);

			var sightings = Sightings((45, 32, 2000));
			var presence = CrawlPresence.ThreatAt(new CPos(45, 32), 8, sightings, 100);
			var line = CrawlContest.EngageLinePermille(5);

			// An own army of 2500 over the observed 2000: 2500 x 1000 >= 2000 x 1220.
			var contest = CrawlContest.Outmatches(2500, presence, line);
			Assert.That(contest, Is.True);
			var contested = ScoreOf(CrawlPresence.Merged(0, CrawlContest.CountedPresence(presence, contest)));
			Assert.That(contested, Is.EqualTo(ScoreOf(0)), "no score drop: the field stays a candidate");

			// An own army of 2400 is short of the line: the field is marked down exactly as F6b did.
			var yields = CrawlContest.Outmatches(2400, presence, line);
			Assert.That(yields, Is.False);
			var yielded = ScoreOf(CrawlPresence.Merged(0, CrawlContest.CountedPresence(presence, yields)));
			Assert.That(yielded, Is.EqualTo(ScoreOf(presence)));
			Assert.That(yielded, Is.LessThan(ScoreOf(0) / 4));
		}

		[Test]
		public void AContestedGoalIsKeptByTheCommitJudgeAndAYieldedOneIsBeaten()
		{
			const int value = 4000;
			const int guard = 400;
			double ScoreOf(int threat) => ExpansionPlannerBotModule.Score(value, threat, guard, 3000, 0.5, 5, 400, 750, 600, out _);

			var empty = ScoreOf(0);
			var settled = ScoreOf(2000);
			Assert.That(CrawlGoal.Judge(true, 5, true, empty, empty, 50), Is.EqualTo(CrawlGoalVerdict.Keep), "contest: the goal's score is the free score, nothing outscores it by the margin");
			Assert.That(CrawlGoal.Judge(true, 5, true, settled, empty, 50), Is.EqualTo(CrawlGoalVerdict.Beaten), "yield: F6b's verdict stands");
		}

		[Test]
		public void TheRememberedRegionThreatStillCountsWhenTheArmyOutmatchesTheEconomy()
		{
			// The gate only drops the observed presence; the merge keeps the remembered region threat (an enemy army the threat map shows there).
			Assert.That(CrawlPresence.Merged(3000, CrawlContest.CountedPresence(2000, true)), Is.EqualTo(3000));
			Assert.That(CrawlPresence.Merged(0, CrawlContest.CountedPresence(2000, true)), Is.EqualTo(0));
			Assert.That(CrawlPresence.Merged(0, CrawlContest.CountedPresence(2000, false)), Is.EqualTo(2000));

			// And the enemy strength the verdict reads is the stronger of the two: an army of 2500 does not outmatch a remembered 3000 even with only 2000 of economy seen.
			Assert.That(CrawlContest.Outmatches(2500, CrawlPresence.Merged(3000, 2000), 1220), Is.False);
		}

		[Test]
		public void TheContestVerdictAndThePublishedStrengthDoNotMoveWithTheLearnedPresenceWeight()
		{
			var center = new CPos(45, 32);
			var sightings = Sightings((47, 33, 2000));
			const int own = 2500;
			var line = CrawlContest.EngageLinePermille(5);

			var observed = CrawlContest.ObservedAt(center, 8, sightings);
			Assert.That(observed, Is.EqualTo(2000), "the observed sum itself");
			var enemy = CrawlContest.EnemyStrength(0, observed);
			var verdict = CrawlContest.Outmatches(own, enemy, line);

			foreach (var weight in new[] { CrawlPresence.MinWeightPct, 50, 100, 250, CrawlPresence.MaxWeightPct })
			{
				// The weighted threat is the yield threat F6b scores with: it moves with the learned weight.
				var weighted = CrawlPresence.ThreatAt(center, 8, sightings, weight);
				Assert.That(weighted, Is.EqualTo(2000 * weight / 100), "the yield threat is scaled by the weight " + weight);

				// The verdict and the strength the army reads do not.
				Assert.That(CrawlContest.ObservedAt(center, 8, sightings), Is.EqualTo(2000), "unscaled at weight " + weight);
				Assert.That(CrawlContest.Outmatches(own, CrawlContest.EnemyStrength(0, CrawlContest.ObservedAt(center, 8, sightings)), line), Is.EqualTo(verdict), "weight " + weight);
			}

			Assert.That(verdict, Is.True, "2500 against 2000 at the hard line");
			Assert.That(CrawlContest.Outmatches(2400, enemy, line), Is.False, "2400 is short of it whatever the weight");
			Assert.That(CrawlContest.ObservedWeightPct, Is.EqualTo(100));

			foreach (var name in new[] { nameof(CrawlContest.ObservedAt), nameof(CrawlContest.EnemyStrength) })
			{
				var parameters = typeof(CrawlContest).GetMethod(name).GetParameters().Select(p => p.Name.ToLowerInvariant()).ToArray();
				Assert.That(parameters.Any(p => p.Contains("weight")), Is.False, name + " takes no weight parameter");
			}

			var gate = Section(Contest(), "int CrawlContestGate(", "// The state the decision row logs");
			Assert.That(gate, Does.Not.Contain("CrawlPresenceWeightLearned"), "the planner's gate never reads the learned weight");
			Assert.That(gate, Does.Not.Contain("ThreatAt("), "the gate reads the observed sum only through CrawlContest.ObservedAt");
			Assert.That(gate, Does.Contain("crawlContestTargets.Add(new BotContestTarget(fieldIndex, center, CrawlContest.CellsWithin(center, Info.ClaimRadiusCells, crawlPresenceSightings), enemy,"), "the published strength is the unscaled one");
		}

		// ---- 3. The planner ----

		[Test]
		public void TheGateIsOnlyReachedWithAPresenceAndTheRowOnAndThePresenceFileKeepsItsFogHonestPins()
		{
			var contest = Contest();
			Assert.That(contest, Does.Contain("bool CrawlContestOn => Info.CrawlContest && CrawlPresenceOn && !ablateCrawlContest.Off(player, AblationIds.CrawlContest);"));
			var gate = Section(contest, "int CrawlContestGate(", "// The state the decision row logs");
			Assert.That(gate, Does.Contain("mode = CrawlContest.Yield;\n\t\t\tcrawlContestEnemy = 0;\n\t\t\tif (!CrawlContestOn)\n\t\t\t\treturn presence;"), "row off: the F6b presence as it was");
			Assert.That(gate, Does.Contain("var observed = CrawlContest.ObservedAt(center, Info.ClaimRadiusCells, crawlPresenceSightings);\n\t\t\tif (observed <= 0)\n\t\t\t{\n\t\t\t\tmode = CrawlContest.None; // no observation on the field: no verdict was formed (CRAWL-FIX-C6 C5, a label only)\n\t\t\t\treturn presence;\n\t\t\t}"), "nothing observed on the field: no verdict (label none), the F6b presence as it was");
			Assert.That(gate, Does.Contain("var enemy = CrawlContest.EnemyStrength(providerThreat, observed);"), "the enemy strength is the strongest observed reading, never the sum");
			Assert.That(gate, Does.Contain("var contest = CrawlContest.Outmatches(crawlContestOwnStrength, enemy, line);"));
			Assert.That(gate, Does.Contain("return CrawlContest.CountedPresence(presence, contest);"));

			var presence = Presence();
			Assert.That(presence, Does.Contain("var counted = CrawlContestGate(fieldIndex, center, providerThreat, presence, out var mode);"));
			Assert.That(presence, Does.Contain("return CrawlPresence.Merged(providerThreat, counted);"));
			foreach (var forbidden in new[] { "world.Players", "GetActorById", "FrozenActorLayer", "ActorsWithTrait", "world.Actors", "Shroud", "fogMemory", ".Owner" })
				Assert.That(presence + contest, Does.Not.Contain(forbidden), "fog-honest: " + forbidden);
		}

		[Test]
		public void TheOwnStrengthIsTheValueOfTheOwnArmedMobileUnitsFromTheOnePassListAndNothingIsOrdered()
		{
			var contest = Contest();
			var begin = Section(contest, "void BeginCrawlContest(", "// The presence the field's threat counts");
			Assert.That(begin, Does.Contain("crawlContestTargets.Clear();\n\t\t\tcrawlContestOwnStrength = 0;\n\t\t\tif (!CrawlContestOn)\n\t\t\t\treturn;"), "row off: nothing kept, nothing published");
			Assert.That(begin, Does.Contain("sum += Math.Max(0, ownArmed[i].Value);"));

			var planner = Planner();
			Assert.That(Regex.Matches(planner, @"BeginCrawlContest\(guards\);").Count, Is.EqualTo(1), "once per scoring pass");
			var presenceCall = planner.IndexOf("CollectCrawlPresence();", StringComparison.Ordinal);
			var beginCall = planner.IndexOf("BeginCrawlContest(guards);", presenceCall, StringComparison.Ordinal);
			var loop = planner.IndexOf("for (var i = 0; i < resourceMap.GetIndicesLength(); i++)", beginCall, StringComparison.Ordinal);
			Assert.That(presenceCall, Is.GreaterThan(0));
			Assert.That(beginCall, Is.GreaterThan(presenceCall), "after the observation");
			Assert.That(loop, Is.GreaterThan(beginCall), "before any field is scored");

			foreach (var order in new[] { "IssueOrder", "Order(", "QueueOrder", "world.IssueOrder", "wantedLinkBuilding", "crawlCommitIndex =" })
				Assert.That(contest, Does.Not.Contain(order), "the row publishes and never orders: " + order);
		}

		[Test]
		public void TheLineIsReadThroughTheLearnedKnobSeamWithTheTierFormulaAsThePrior()
		{
			var contest = Contest();
			Assert.That(contest, Does.Contain("var rank = CrawlContest.TierRank(BotLimitsResolver.Current(player)?.Info.RoleMixUnnamedTotalPct ?? -1, Info.CrawlContestFallbackRank);"));
			Assert.That(contest, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, CrawlContest.LineKnob, CrawlContest.PriorLinePermille(Info.CrawlContestLinePermille, rank),"));
			Assert.That(contest, Does.Contain("CrawlContest.MinLinePermille, CrawlContest.MaxLinePermille);"));
			Assert.That(contest, Does.Contain("const int CrawlContestLineRefreshTicks = 250;"), "refreshed at most every 250 ticks: no per-field lookup");
		}

		[Test]
		public void AContestedFieldIsPublishedThroughTheSeamWithItsObservedCellsAndOnlyWhileFresh()
		{
			var contest = Contest();
			Assert.That(contest, Does.Contain("public partial class ExpansionPlannerBotModule : IBotContestTargetProvider"));
			Assert.That(contest, Does.Contain("crawlContestTargets.Add(new BotContestTarget(fieldIndex, center, CrawlContest.CellsWithin(center, Info.ClaimRadiusCells, crawlPresenceSightings), enemy,"));
			var seam = Section(contest, "IReadOnlyList<BotContestTarget> IBotContestTargetProvider.ContestTargets", "\n\t}\n}");
			Assert.That(seam, Does.Contain("IsTraitDisabled || !CrawlContestOn || crawlContestTargets.Count == 0 || !CrawlContest.Fresh(crawlContestPassTick, world.WorldTick, Info.ReplanTicks)"));
			Assert.That(seam, Does.Contain("? Array.Empty<BotContestTarget>()"), "stale, off or disabled: nothing is published");

			var iface = Source("mods/CA/Traits/BotModules/IBotContestTargetProvider.cs");
			Assert.That(iface, Does.Contain("IReadOnlyList<BotContestTarget> ContestTargets { get; }"));
			foreach (var member in new[] { "FieldIndex", "Center", "EnemyCells", "EnemyStrength", "OwnStrength", "LinePermille", "Tick" })
				Assert.That(iface, Does.Contain(" " + member + " { get; }"), member);

			Assert.That(iface, Does.Not.Contain("Actor"), "a cell list, never an actor reference: the consumer resolves the targets through its own fog-honest means");
		}

		[Test]
		public void TheDecisionRowCarriesTheModeAndLogsAChangeOfItOnce()
		{
			var presence = Presence();
			var record = Section(presence, "void RecordCrawlPresence(", "\n\t\t}\n\t}\n}");
			Assert.That(record, Does.Contain("string mode)"));
			Assert.That(record, Does.Contain(".Str(\"mode\", mode)"));
			Assert.That(record, Does.Contain(".Int(\"own\", CrawlContestOwnForLog)"));
			Assert.That(record, Does.Contain(".Int(\"enemy\", CrawlContestEnemyForLog)"), "the strength the verdict read, next to the own strength and the line");
			Assert.That(record, Does.Contain(".Int(\"line_permille\", CrawlContestLineForLog)"));
			Assert.That(record, Does.Contain("last.Presence == presence && last.Contest == contest : presence == 0"), "a change of the mode alone is a new row");
			Assert.That(presence, Does.Contain("Dictionary<int, (int Presence, bool Contest)> crawlPresenceLogged"));
			Assert.That(record, Does.Not.Contain("CrawlContestOn"), "the log reads the state, it never decides");
			Assert.That(record, Does.Not.Contain(".Dbl("), "whole numbers only");
		}

		// ---- 4. Registration ----

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndHasItsAblationIdSwitchNeedGroupAndEffectClass()
		{
			Assert.That(AblationIds.CrawlContest, Is.EqualTo("crawl_contest"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_contest"), "the dev ablation switch can name the row");
			var planner = Planner();
			Assert.That(planner, Does.Contain("public readonly bool CrawlContest = false;"), "off in code, armed in ai.yaml");
			Assert.That(planner, Does.Contain("public readonly int CrawlContestLinePermille = 0;"), "0 = the tier formula");
			Assert.That(planner, Does.Contain("public readonly int CrawlContestFallbackRank = 5;"));

			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlContest: true\n"), "armed for the generic bots");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_contest: [crawl_presence]"), "needs the presence it decides about (fail closed)");
			Assert.That(switches, Does.Contain("\n  crawl_contest: capability"), "the effect class: it publishes a target and lifts a restraint, nothing is held back");
			Assert.That(switches, Does.Contain("\n  crawl_contest:                     # CRAWL-LEARN-01 F6d"), "the group");
			Assert.That(switches, Does.Contain("      CrawlContest: true"));
			Assert.That(Regex.Matches(switches, @"\n  crawl_contest:").Count, Is.EqualTo(3), "need, effect class, group");
		}

		[Test]
		public void TheLineKnobIsRegisteredWithItsBoundsAndPriorAndItsRankIsUsedOnce()
		{
			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    crawl.contest_line_permille:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("\n        rank: 89\n"));
			Assert.That(row, Does.Contain("knob: CrawlContestLinePermille"));
			Assert.That(row, Does.Contain("bounds: min=1000,max=3000,safety_floor=1000,unit=permille"));
			Assert.That(row, Does.Contain("\n        prior: 1220\n"), "the tier formula at hard (r 5)");
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(row, Does.Contain("scope_keys: faction,matchup,doctrine"));
			Assert.That(Regex.Matches(registry, @"\n        rank: 89\n").Count, Is.EqualTo(1), "rank 89 is used once");
			Assert.That(CrawlContest.EngageLinePermille(5), Is.EqualTo(1220), "the registry prior is the formula at hard");
		}
	}
}
