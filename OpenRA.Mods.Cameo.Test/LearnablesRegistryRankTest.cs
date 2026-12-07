#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARNABLE_RANK_RULING_01 (Orchestrator, 2026-12-07): ranks 1..53 are the contiguous base of tools/ai/learnables.yaml.
	// Rows above it are reserved per branch (54 HARV-CAP, 55/56 UPGRADE-GATE, 57 engineer.route_calls), so a gap above the base is allowed.
	// A registry key or a rank used twice never is. The python registry test holds the same rule; this twin runs with the C# suite
	// because the build host has no python. Test-only: no behaviour changes.
	[TestFixture]
	public sealed class LearnablesRegistryRankTest
	{
		const int BaseRankCount = 53;

		static string Registry() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging", "learnables.yaml")).Replace("\r\n", "\n");

		// One match per registry key: the 4-space key line directly followed by its 8-space rank field.
		static List<Match> Rows(string text) => Regex.Matches(text, @"\n    ([A-Za-z0-9_.]+):\n        rank: (\d+)\n").Cast<Match>().ToList();

		[Test]
		public void NoRegistryKeyOrRankIsUsedTwice()
		{
			var text = Registry();
			var rows = Rows(text);
			var rankLines = Regex.Matches(text, @"\n        rank: \d+\n").Count;
			Assert.That(rows.Count, Is.EqualTo(rankLines), "every rank line belongs to one registry key");
			Assert.That(rows.Count, Is.GreaterThanOrEqualTo(BaseRankCount), "the 53 master rows are all there");

			var dupKeys = rows.GroupBy(m => m.Groups[1].Value).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
			var dupRanks = rows.GroupBy(m => int.Parse(m.Groups[2].Value)).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
			Assert.That(dupKeys, Is.Empty, "a learnable key is registered more than once");
			Assert.That(dupRanks, Is.Empty, "a learnable rank is used more than once");
		}

		[Test]
		public void TheBaseRanksAreContiguousAndGapsOnlyComeAboveThem()
		{
			var ranks = Rows(Registry()).Select(m => int.Parse(m.Groups[2].Value)).OrderBy(r => r).ToList();
			Assert.That(ranks.Take(BaseRankCount).ToList(), Is.EqualTo(Enumerable.Range(1, BaseRankCount).ToList()), "ranks 1..53 are present once each");
		}
	}
}
