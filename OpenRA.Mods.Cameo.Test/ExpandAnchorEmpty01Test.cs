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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Policy = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.ExpandFixPolicy;

namespace OpenRA.Mods.Cameo.Test
{
	// P0 (Leader, 2026-12-06): InvalidOperationException "Sequence contains no elements" in LongMcvCenterEligible (anchors.Min on an empty list).
	// Cause: ExpandContext() caches Anchors = the ownYardCells LIST OBJECT for one tick; the replan then replaces ownYardCells with a new list
	// and left the cache alone, so a later gate call in the same tick read the old (empty) list while ownYardCells.Count > 0.
	[TestFixture]
	public sealed class ExpandAnchorEmpty01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		[Test]
		public void TheEmptyAnchorPathThatThrewNowReturnsNoDistance()
		{
			// The stale-cache state: the cached anchors are the OLD list (empty) while the planner's own list was replaced by a non-empty one.
			var cachedAnchors = new List<CPos>();
			var ownYardCells = cachedAnchors;
			ownYardCells = new List<CPos> { new CPos(10, 10) };

			Assert.That(ownYardCells.Count, Is.GreaterThan(0));
			Assert.That(cachedAnchors.Count, Is.EqualTo(0));

			// The old line, anchors.Min(...), threw on exactly this input.
			Assert.Throws<InvalidOperationException>(() => cachedAnchors.Min(y => (y - new CPos(40, 40)).Length));

			// The line that replaced it answers "no anchor" instead of throwing.
			Assert.That(Policy.NearestDistance(new CPos(40, 40), cachedAnchors), Is.EqualTo(-1));
			Assert.That(Policy.NearestDistance(new CPos(40, 40), null), Is.EqualTo(-1));
		}

		[Test]
		public void WithAnchorsTheNearestDistanceIsUnchanged()
		{
			var anchors = new List<CPos> { new CPos(0, 0), new CPos(30, 0) };
			Assert.That(Policy.NearestDistance(new CPos(0, 12), anchors), Is.EqualTo(12));
		}

		[Test]
		public void TheGateNoLongerTakesAMinOverTheAnchorsAndGuardsAnEmptyList()
		{
			var src = Planner();
			var start = src.IndexOf("bool LongMcvCenterEligible(CPos center)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var end = src.IndexOf("CPos[] ActiveMcvReservationCenters", start, StringComparison.Ordinal);
			var body = src.Substring(start, end - start);

			Assert.That(body, Does.Not.Contain("anchors.Min("), "an empty anchor list must not reach Enumerable.Min");
			Assert.That(body, Does.Contain("anchors.Count == 0"));
			Assert.That(body, Does.Contain("ExpandFixPolicy.NearestDistance(center, anchors)"));
			Assert.That(body, Does.Contain("if (distance < 0)"));
		}

		[Test]
		public void TheContextCacheIsKeyedOnTheOwnYardsListObjectToo()
		{
			var fix = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs");
			var start = fix.IndexOf("McvExpandContext ExpandContext()", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var body = fix.Substring(start, 900);

			Assert.That(body, Does.Contain("if (!ReferenceEquals(expandContextYards, ownYardCells))"));
			Assert.That(body, Does.Contain("expandContextYards = ownYardCells;"));
		}

		[Test]
		public void ReplacingTheOwnYardsInvalidatesTheCachedContext()
		{
			var src = Planner();
			var at = src.IndexOf("ownYardCells = yardCells;", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0));
			var next = src.Substring(at, 1200); // 1200: CRAWL-REACH-02 N1 put its unfiltered-anchor fallback between the reset and the early return

			Assert.That(next, Does.Contain("expandContextTick = int.MinValue;"),
				"the cached ExpandContext holds the previous yards list as its anchors and must be dropped when the list is replaced");
			Assert.That(next.IndexOf("expandContextTick = int.MinValue;", StringComparison.Ordinal),
				Is.LessThan(next.IndexOf("if (buildingCells.Count == 0)", StringComparison.Ordinal)),
				"it must happen before the early return for a replan without buildings");
		}
	}
}
