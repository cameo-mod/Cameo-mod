// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// PLANNER-COST-01: the planner's nearest-tile distances take one root per result instead of one per pair. Every number must stay the one of the old loops, written out below.
	[TestFixture]
	public sealed class PlannerCost01Test
	{
		static (int[] Anchors, int[] Fields) Measure(CPos[] anchors, IReadOnlyCollection<CPos>[] fields, int fieldCount, IReadOnlyList<CPos> tiles)
		{
			var memo = typeof(ExpansionPlannerBotModule).GetNestedType("ClaimDistanceMemo", BindingFlags.Public | BindingFlags.NonPublic);
			Assert.That(memo, Is.Not.Null);
			var measure = memo.GetMethod("Measure", BindingFlags.Public | BindingFlags.Static);
			Assert.That(measure, Is.Not.Null);
			return ((int[], int[]))measure.Invoke(null, new object[] { anchors, fields, fieldCount, tiles });
		}

		static int OldNearest(IEnumerable<CPos> from, IReadOnlyList<CPos> tiles)
		{
			var nearest = int.MaxValue;
			foreach (var cell in from)
				foreach (var tile in tiles)
					nearest = Math.Min(nearest, (tile - cell).Length);

			return nearest;
		}

		static CPos[] Cells(Random random, int count, int size)
		{
			var cells = new CPos[count];
			for (var i = 0; i < count; i++)
				cells[i] = new CPos(random.Next(-size, size), random.Next(-size, size));

			return cells;
		}

		[Test]
		public void TheDistancesAreTheOnesOfTheOldLoops()
		{
			var random = new Random(20261223);
			for (var round = 0; round < 60; round++)
			{
				var size = round % 3 == 0 ? 6 : round % 3 == 1 ? 60 : 250;
				var tiles = Cells(random, 1 + random.Next(40), size);
				var anchors = Cells(random, 1 + random.Next(12), size);
				var fields = Enumerable.Range(0, 5).Select(_ => (IReadOnlyCollection<CPos>)Cells(random, 1 + random.Next(30), size)).ToArray();

				// The planner hands over a list, the memo an array.
				var (anchorDistances, fieldDistances) = Measure(anchors, fields, fields.Length, round % 2 == 0 ? tiles : tiles.ToList());
				Assert.That(anchorDistances, Is.EqualTo(anchors.Select(a => OldNearest(new[] { a }, tiles)).ToArray()));
				Assert.That(fieldDistances, Is.EqualTo(fields.Select(f => OldNearest(f, tiles)).ToArray()));
				foreach (var a in anchors)
					Assert.That(ExpansionPlannerBotModule.NearestTileCells(tiles, a), Is.EqualTo(OldNearest(new[] { a }, tiles)));
			}
		}

		[Test]
		public void TheRootOfTheSmallestSquareIsTheSmallestRoot()
		{
			// Rounded down: the squares are 26, 25 and 25.
			var tiles = new[] { new CPos(5, 1), new CPos(5, 0), new CPos(4, 3) };
			Assert.That(ExpansionPlannerBotModule.NearestTileCells(tiles, new CPos(0, 0)), Is.EqualTo(5));
			Assert.That(ExpansionPlannerBotModule.NearestTileCells(new[] { new CPos(5, 1), new CPos(2, 4) }, new CPos(0, 0)), Is.EqualTo(4), "the squares are 26 and 20");

			var last = 0;
			for (var square = 0; square <= 70000; square++)
			{
				var root = Exts.ISqrt(square);
				Assert.That(root, Is.GreaterThanOrEqualTo(last));
				last = root;
			}
		}

		[Test]
		public void NoTilesNoCellsAndFieldsWithoutARecordKeepTheirOldAnswers()
		{
			var anchors = new[] { new CPos(3, 3) };
			var fields = new IReadOnlyCollection<CPos>[] { null, Array.Empty<CPos>(), new[] { new CPos(9, 9) } };

			var none = Measure(anchors, fields, 5, Array.Empty<CPos>());
			Assert.That(none.Anchors, Is.EqualTo(new[] { int.MaxValue }));
			Assert.That(none.Fields, Is.EqualTo(Enumerable.Repeat(int.MaxValue, 5).ToArray()));
			Assert.That(ExpansionPlannerBotModule.NearestTileCells(Array.Empty<CPos>(), anchors[0]), Is.EqualTo(0));

			// Two synthetic fields sit beyond the list.
			var some = Measure(anchors, fields, 5, new[] { new CPos(3, 3) });
			Assert.That(some.Anchors, Is.EqualTo(new[] { 0 }));
			Assert.That(some.Fields, Is.EqualTo(new[] { int.MaxValue, int.MaxValue, 8, int.MaxValue, int.MaxValue }));
		}
	}
}
