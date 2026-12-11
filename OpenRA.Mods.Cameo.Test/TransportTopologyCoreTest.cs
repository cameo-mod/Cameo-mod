#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-WORLD-MODEL-01 step 3 (S3a): the world-free core of the transport topology. Behaviour tests on the pure class.
	// Fixture maps are text rows: 'g' ground, 'w' water, '#' neither. Row index = Y, column index = X.
	[TestFixture]
	public sealed class TransportTopologyCoreTest
	{
		static (List<CPos> Ground, List<CPos> Naval) Parse(params string[] rows)
		{
			var ground = new List<CPos>();
			var naval = new List<CPos>();
			for (var y = 0; y < rows.Length; y++)
			{
				for (var x = 0; x < rows[y].Length; x++)
				{
					if (rows[y][x] == 'g')
						ground.Add(new CPos(x, y));
					else if (rows[y][x] == 'w')
						naval.Add(new CPos(x, y));
				}
			}

			return (ground, naval);
		}

		static TransportTopologyCore Build(params string[] rows)
		{
			var (ground, naval) = Parse(rows);
			return TransportTopologyCore.Build(ground, naval, null);
		}

		static int Landmass(TransportTopologyCore core, int x, int y) => core.TryGetGroundLandmassId(new CPos(x, y), out var id) ? id : 0;

		static int Region(TransportTopologyCore core, int x, int y) => core.TryGetNavalRegionId(new CPos(x, y), out var id) ? id : 0;

		[Test]
		public void TwoIslandsAndALakeGetTheirOwnIds()
		{
			var core = Build(
				"ggwwgg",
				"ggwwgg",
				"ggwwgw",
				"ggwwgg");

			Assert.That(core.LandmassCount, Is.EqualTo(2));
			Assert.That(core.NavalRegionCount, Is.EqualTo(2), "the strait and the one-cell lake");
			Assert.That(Landmass(core, 0, 0), Is.EqualTo(1), "seeds in (X, Y) order, ids from 1");
			Assert.That(Landmass(core, 1, 3), Is.EqualTo(1));
			Assert.That(Landmass(core, 4, 0), Is.EqualTo(2));
			Assert.That(Landmass(core, 5, 3), Is.EqualTo(2), "around the lake");
			Assert.That(Region(core, 2, 0), Is.EqualTo(1));
			Assert.That(Region(core, 3, 3), Is.EqualTo(1));
			Assert.That(Region(core, 5, 2), Is.EqualTo(2));
			Assert.That(Landmass(core, 2, 0), Is.EqualTo(0), "water has no landmass");
			Assert.That(Region(core, 0, 0), Is.EqualTo(0), "ground has no naval region");
			Assert.That(core.TryGetGroundLandmassId(new CPos(40, 40), out _), Is.False, "off the map");
		}

		[Test]
		public void IslandsThatTouchOnlyAtACornerStayApart()
		{
			var core = Build(
				"gg##",
				"gg##",
				"##gg",
				"##gg");

			Assert.That(core.LandmassCount, Is.EqualTo(2), "the flood uses the four cardinal neighbours only");
			Assert.That(Landmass(core, 1, 1), Is.Not.EqualTo(Landmass(core, 2, 2)));
		}

		[Test]
		public void AHeightStepAboveOneSplitsALandmassOnlyWhenTheMapHasHeight()
		{
			var (ground, naval) = Parse("gggg");
			int Height(CPos c) => c.X < 2 ? 0 : 2;
			int Gentle(CPos c) => c.X;

			Assert.That(TransportTopologyCore.Build(ground, naval, null).LandmassCount, Is.EqualTo(1), "no height function = flat map");
			Assert.That(TransportTopologyCore.Build(ground, naval, Height).LandmassCount, Is.EqualTo(2), "a cliff of 2 between x=1 and x=2");
			Assert.That(TransportTopologyCore.Build(ground, naval, Gentle).LandmassCount, Is.EqualTo(1), "steps of 1 are passable");
		}

		[Test]
		public void EveryShorePairIsKeptAndTheMembershipIsExact()
		{
			var core = Build(
				"ggg",
				"www");

			// Each naval cell pairs with each of its eight neighbours that is ground: (0,1): 2, (1,1): 3, (2,1): 2.
			Assert.That(core.ShoreAccess.Count, Is.EqualTo(7), "nothing is thinned");
			Assert.That(core.IsShorePair(new CPos(0, 0), new CPos(0, 1)), Is.True);
			Assert.That(core.IsShorePair(new CPos(1, 0), new CPos(0, 1)), Is.True, "a diagonal neighbour is a pair");
			Assert.That(core.IsShorePair(new CPos(2, 0), new CPos(0, 1)), Is.False, "two cells apart");
			Assert.That(core.IsShorePair(new CPos(0, 1), new CPos(0, 0)), Is.False, "the order is (ground, naval)");
			Assert.That(core.ShoreAccess.All(a => a.GroundLandmassId == 1 && a.NavalRegionId == 1), Is.True);
		}

		[Test]
		public void TheListsAreInTheDocumentedOrder()
		{
			var core = Build(
				"gwg",
				"gwg",
				"www",
				"gwg");

			var all = core.ShoreAccess;
			var expected = all
				.OrderBy(a => a.GroundLandmassId).ThenBy(a => a.NavalRegionId)
				.ThenBy(a => a.NavalCell.X).ThenBy(a => a.NavalCell.Y)
				.ThenBy(a => a.GroundCell.X).ThenBy(a => a.GroundCell.Y)
				.ToArray();
			Assert.That(all, Is.EqualTo(expected), "landmass, naval region, naval (X, Y), ground (X, Y)");
			Assert.That(all.Distinct().Count(), Is.EqualTo(all.Count), "no duplicate pair");
			Assert.That(core.LandmassCount, Is.EqualTo(4));

			foreach (var id in Enumerable.Range(1, core.LandmassCount))
			{
				var of = core.ShoreAccessOf(id);
				Assert.That(of, Is.EqualTo(all.Where(a => a.GroundLandmassId == id).ToArray()), "one landmass = the same pairs in the same relative order");
				Assert.That(of.Count, Is.GreaterThan(0));
			}

			Assert.That(core.ShoreAccessOf(99), Is.Empty);
		}

		[Test]
		public void HandoffNavalCellsAreAnsweredFromTheSetInXThenYOrder()
		{
			var core = Build(
				"ggg",
				"www",
				"www");

			Assert.That(core.IsHandoffNavalCell(new CPos(1, 1)), Is.True);
			Assert.That(core.IsHandoffNavalCell(new CPos(1, 2)), Is.False, "open water, no ground neighbour");
			Assert.That(core.IsHandoffNavalCell(new CPos(1, 0)), Is.False, "ground");

			var candidates = new[] { new CPos(2, 1), new CPos(1, 2), new CPos(0, 1), new CPos(2, 1), new CPos(1, 1), new CPos(1, 0) };
			Assert.That(core.HandoffNavalCellsAmong(candidates), Is.EqualTo(new[] { new CPos(0, 1), new CPos(1, 1), new CPos(2, 1) }),
				"only handoff cells, each once, (X, Y) order whatever the order of the candidates");
		}

		[Test]
		public void TheSameInputGivesTheSameTopologyWhateverTheInputOrder()
		{
			var rows = new[] { "ggwwgg", "gwwwwg", "ggwwgg", "wwwwww", "ggg#gg" };
			var (ground, naval) = Parse(rows);
			var a = TransportTopologyCore.Build(ground, naval, null);
			var b = TransportTopologyCore.Build(Enumerable.Reverse(ground), Enumerable.Reverse(naval), null);

			Assert.That(b.ShoreAccess, Is.EqualTo(a.ShoreAccess));
			foreach (var cell in ground)
				Assert.That(b.TryGetGroundLandmassId(cell, out var idB) && a.TryGetGroundLandmassId(cell, out var idA) && idA == idB, Is.True);

			foreach (var cell in naval)
				Assert.That(b.TryGetNavalRegionId(cell, out var idB) && a.TryGetNavalRegionId(cell, out var idA) && idA == idB, Is.True);
		}

		[Test]
		public void AnEmptyMapBuildsAnEmptyTopology()
		{
			var core = TransportTopologyCore.Build(Array.Empty<CPos>(), Array.Empty<CPos>(), null);
			Assert.That(core.LandmassCount, Is.EqualTo(0));
			Assert.That(core.NavalRegionCount, Is.EqualTo(0));
			Assert.That(core.ShoreAccess, Is.Empty);
			Assert.That(core.IsShorePair(new CPos(0, 0), new CPos(0, 1)), Is.False);
		}

		// BOT-WORLD-MODEL rule: each step prints its cost. Before this step no topology existed on a tier bot (0 ms, and no ground or sea drop). Print-only: no timing assert.
		[Test]
		public void BenchmarkBuildAndQueryOnALargeMap()
		{
			const int Size = 256;
			var ground = new List<CPos>();
			var naval = new List<CPos>();
			for (var y = 0; y < Size; y++)
				for (var x = 0; x < Size; x++)
					(((x / 32) + (y / 32)) % 2 == 0 ? ground : naval).Add(new CPos(x, y));

			var watch = Stopwatch.StartNew();
			var core = TransportTopologyCore.Build(ground, naval, null);
			var buildMs = watch.Elapsed.TotalMilliseconds;

			watch.Restart();
			var hits = 0;
			for (var i = 0; i < 100000; i++)
			{
				var cell = new CPos(i % Size, (i * 7) % Size);
				if (core.TryGetGroundLandmassId(cell, out _) || core.TryGetNavalRegionId(cell, out _))
					hits++;
			}

			var queryNs = watch.Elapsed.TotalMilliseconds * 1e6 / 100000;
			TestContext.Out.WriteLine($"TRANSPORT-TOPOLOGY benchmark {Size}x{Size}: build {buildMs:F1} ms once at load (before: no topology, 0 ms), landmasses {core.LandmassCount}, " +
				$"naval regions {core.NavalRegionCount}, shore pairs {core.ShoreAccess.Count}, id query {queryNs:F0} ns per call");
			Assert.That(hits, Is.EqualTo(100000));
			Assert.That(core.LandmassCount + core.NavalRegionCount, Is.EqualTo(64), "an 8x8 checkerboard of 32-cell blocks, corner contact only");
		}
	}
}
