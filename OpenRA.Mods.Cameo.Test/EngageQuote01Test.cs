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
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// S11 ENGAGE-QUOTE commit 1 (pending/S11_ENGAGE_QUOTE_DESIGN_01.md 164e6f17; Fable PASS R_S11_ENGAGE_QUOTE_DESIGN_01_164E6F17_01 C1-C3): ONE pure helper and ONE knob for the
	/// team blob (F1d) and, after Frontrunner's commit 2, the crawl contest (F6d). Commit 1 changes no output of F1d (parity with its pre-S11 formula), so it has no ablation row.
	/// </summary>
	[TestFixture]
	public sealed class EngageQuote01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		/// <summary>The F1d hold exactly as it was before S11 (TeamLeadEngage.Holds at master 745ae9fbf), the oracle for the parity grid.</summary>
		static bool PreS11F1dHolds(long blobValue, long observedEnemyValue, int linePermille) =>
			linePermille > 0 && observedEnemyValue > 0 && Math.Max(0, blobValue) * 1000 < observedEnemyValue * linePermille;

		/// <summary>The F1d tier line exactly as it was before S11 (TeamLeadEngage.TierLinePermille at master 745ae9fbf).</summary>
		static int PreS11F1dTierLine(int roleMixUnnamedTotalPct) =>
			roleMixUnnamedTotalPct < 10 ? 0 : Math.Clamp(1100 + 20 * (Math.Clamp(roleMixUnnamedTotalPct - 10, 0, 10) + 1), 1000, 3000);

		static readonly long[] Own = { long.MinValue / 2, -5, 0, 1, 999, 1000, 12199, 12200, 12201, 30000, 1_000_000_000L, 9_000_000_000_000_000L / 1000 };
		static readonly long[] Enemies = { long.MinValue / 2, -1, 0, 1, 999, 1000, 10000, 1_000_000_000L, 3_000_000_000_000_000L / 1000 };
		static readonly int[] Lines = { int.MinValue, -1, 0, 1, 999, 1000, 1001, 1120, 1220, 1320, 2999, 3000 };

		[Test]
		public void TheVerdictIsTheOldF1dHoldNegatedOnTheWholeGrid()
		{
			foreach (var own in Own)
				foreach (var enemy in Enemies)
					foreach (var line in Lines)
						Assert.That(EngageQuote.Engage(own, enemy, line), Is.EqualTo(!PreS11F1dHolds(own, enemy, line)), $"own {own} enemy {enemy} line {line}");
		}

		[Test]
		public void TheVerdictIsTheF6dOutmatchOnTheGridOfLinesF6dCanProduce()
		{
			// Fable C3: CrawlContest.Outmatches clamps the line to 1000..3000, so a line below 1000 (0 included) means 1000 there, while the helper treats a line of 0 or less as
			// inert (engage). F6d never produces such a line (its fallback rank always gives a tier line), so the parity grid EXCLUDES lines below 1000; the difference is pinned below.
			foreach (var own in Own)
				foreach (var enemy in Enemies)
					foreach (var line in Lines)
						if (line >= EngageQuote.MinLine)
							Assert.That(EngageQuote.Engage(own, enemy, line), Is.EqualTo(CrawlContest.Outmatches(own, enemy, line)), $"own {own} enemy {enemy} line {line}");

			Assert.That(CrawlContest.Outmatches(500, 1000, 0), Is.False, "F6d: line 0 is clamped to 1000");
			Assert.That(EngageQuote.Engage(500, 1000, 0), Is.True, "the helper: line 0 is inert, so commit 2's F6d forward must keep its clamp (or pass a clamped line)");
		}

		[Test]
		public void LongValuesNearTheTopStayExact()
		{
			// own x 1000 and enemy x 3000 in long, near the top of the range the arithmetic allows.
			const long Enemy = 3_000_000_000_000_000L;
			Assert.That(EngageQuote.Engage(9_000_000_000_000_000L, Enemy, 3000), Is.True, "own x 1000 = enemy x 3000 exactly: at the line it engages");
			Assert.That(EngageQuote.Engage(8_999_999_999_999_999L, Enemy, 3000), Is.False, "one below the line holds");
			Assert.That(EngageQuote.Needed(Enemy, 3000), Is.EqualTo(9_000_000_000_000_000L));
		}

		[Test]
		public void TheTierLineMatchesBothOldFormulas()
		{
			Assert.That(EngageQuote.TierLinePermille(10), Is.EqualTo(1120), "r 0");
			Assert.That(EngageQuote.TierLinePermille(15), Is.EqualTo(1220), "Hard (r 5), the registry prior");
			Assert.That(EngageQuote.TierLinePermille(20), Is.EqualTo(1320), "r 10");
			Assert.That(EngageQuote.TierLinePermille(31), Is.EqualTo(1320), "clamped above r 10");
			Assert.That(EngageQuote.TierLinePermille(9), Is.EqualTo(0), "tierless with no fallback: inert (the F1d rule)");
			Assert.That(EngageQuote.TierLinePermille(-1, 5), Is.EqualTo(1220), "tierless with fallback rank 5 (the F6d rule)");
			Assert.That(EngageQuote.TierLinePermille(-1, 99), Is.EqualTo(1320), "the fallback rank is clamped too");

			for (var pct = -5; pct <= 30; pct++)
			{
				Assert.That(EngageQuote.TierLinePermille(pct), Is.EqualTo(PreS11F1dTierLine(pct)), $"F1d pct {pct}");
				for (var fallback = 0; fallback <= 12; fallback++)
					Assert.That(EngageQuote.TierLinePermille(pct, fallback), Is.EqualTo(CrawlContest.EngageLinePermille(CrawlContest.TierRank(pct, fallback))), $"F6d pct {pct} fallback {fallback}");
			}
		}

		[Test]
		public void TheEnemyIsTheLargerReadingNeverTheSum()
		{
			Assert.That(EngageQuote.Enemy(4000, 6000), Is.EqualTo(6000));
			Assert.That(EngageQuote.Enemy(6000, 4000), Is.EqualTo(6000));
			Assert.That(EngageQuote.Enemy(-3, 0), Is.EqualTo(0), "negatives count as 0");
			Assert.That(EngageQuote.Enemy(-3, -9), Is.EqualTo(0));
			Assert.That(EngageQuote.Enemy(0, 7), Is.EqualTo(7));
		}

		[Test]
		public void ReachSumsOnlyTheUnitsTheCallerMarkedReachable()
		{
			var own = new List<(long Value, bool CanReach)> { (1000, true), (2500, false), (700, true), (-50, true) };
			Assert.That(EngageQuote.Reach(own), Is.EqualTo(1700), "the unreachable unit is out; a negative value counts as 0");
			Assert.That(EngageQuote.Reach(new List<(long Value, bool CanReach)>()), Is.EqualTo(0));
			Assert.That(EngageQuote.Reach(null), Is.EqualTo(0));
		}

		[Test]
		public void NeededRoundsUpAndIsZeroWithoutAnObservedEnemyOrALine()
		{
			Assert.That(EngageQuote.Needed(10000, 1220), Is.EqualTo(12200));
			Assert.That(EngageQuote.Needed(1, 1220), Is.EqualTo(2));
			Assert.That(EngageQuote.Needed(0, 1220), Is.EqualTo(0));
			Assert.That(EngageQuote.Needed(10000, 0), Is.EqualTo(0));
		}

		[Test]
		public void F1dReadsOnlyTheSharedHelperAndTheOldCopyIsGone()
		{
			// The removed TeamLeadEngage.cs is not asserted absent here: an incremental test output folder may still hold its old copy. The type is gone from the
			// assembly (this file and ArmyBlob01dTest compile only against EngageQuote) and no caller names it.
			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Not.Contain("TeamLeadEngage."), "no reference to the removed F1d copy");
			Assert.That(Regex.Matches(blob, Regex.Escape("EngageQuote.")).Count, Is.EqualTo(7), "tier line, knob + bounds (3), enemy merge, verdict, needed");

			var quote = Source(Bots + "BotModuleLogic/EngageQuote.cs");
			Assert.That(quote, Does.Not.Contain("World"), "pure: no World");
			Assert.That(quote, Does.Not.Contain("Random"), "pure: no RNG");
			Assert.That(Regex.Matches(quote, @"(?m)^\s*(?:public |private |internal )?static (?!class\b)[^(\n]*[=;]").Count, Is.EqualTo(0), "no static field: only constants and pure methods");
		}

		[Test]
		public void TheOneKnobIsRegisteredAndTheF1dKeyIsSupersededNotReused()
		{
			Assert.That(EngageQuote.LineKnob, Is.EqualTo("army.engage_line_permille"));
			Assert.That(CrawlContest.LineKnob, Is.EqualTo("crawl.contest_line_permille"), "Fable C2: the crawl contest keeps its key until Frontrunner's commit 2");

			var registry = Source("packaging/learnables.yaml");
			var army = Row(registry, EngageQuote.LineKnob);
			Assert.That(army, Does.Contain("\n        rank: 101\n"));
			Assert.That(army, Does.Contain("\n        knob: TeamLeadEngageLine\n"));
			Assert.That(army, Does.Contain("\n        bounds: min=" + EngageQuote.MinLine + ",max=" + EngageQuote.MaxLine + ",safety_floor=1000,unit=permille\n"));
			Assert.That(army, Does.Contain("\n        prior: " + EngageQuote.TierLinePermille(15) + "\n"), "tier line, Hard 1220 (Fable N3)");
			Assert.That(army, Does.Contain("\n        method: learn_all_v1_four_value_geometric_mean\n"));
			Assert.That(army, Does.Contain("\n        seed_from: tl.engage_line_permille\n"), "O1: a one-time seed, no alias");

			var old = Row(registry, "tl.engage_line_permille");
			Assert.That(old, Does.Contain("\n        rank: 99\n"), "the superseded row is kept with its rank");
			Assert.That(old, Does.Contain("\n        state: superseded_by army.engage_line_permille\n"));

			var crawl = Row(registry, CrawlContest.LineKnob);
			Assert.That(crawl, Does.Contain("\n        rank: 89\n"));
			Assert.That(crawl, Does.Contain("\n        state: wired_inert_without_provider\n"), "C2: not superseded before commit 2, it is still read");

			foreach (var rank in new[] { 89, 99, 101 })
				Assert.That(Regex.Matches(registry, $"\n        rank: {rank}\n").Count, Is.EqualTo(1), $"rank {rank} is used once");
		}

		static string Row(string registry, string key)
		{
			var at = registry.IndexOf("\n    " + key + ":\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), key + " has a registry row");
			var row = registry.Substring(at);
			// following.Index is in row.Substring(1) coordinates, so the newline that ends this row's last field sits at row index following.Index + 1; keep it,
			// so a "\n        field: value\n" pin also matches the last field of a row that is not the last in the file.
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			return following.Success ? row.Substring(0, following.Index + 2) : row;
		}
	}
}
