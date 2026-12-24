#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Planner = OpenRA.Mods.Cameo.Traits.BotModules.BaseFrontBackPlannerBotModule;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class RadarBoundAstra02Test
	{
		sealed class CountingCells : IReadOnlyCollection<CPos>
		{
			readonly CPos[] cells;
			public int Passes;
			public int Count => cells.Length;

			public CountingCells(params CPos[] cells)
			{
				this.cells = cells;
			}

			public IEnumerator<CPos> GetEnumerator()
			{
				Passes++;
				return ((IEnumerable<CPos>)cells).GetEnumerator();
			}

			IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
		}

		static BaseFront East(int rear)
		{
			var front = new BaseFront { Id = 13, DirX = 1, RearProj = rear };
			front.LineCells.Add(default);
			return front;
		}

		static void Check(Planner.RadarSearch search, BaseFront front, CPos[] cells, CPos[] approach,
			HashSet<CPos> covered, int radius, int min, int max)
		{
			var copy = cells.ToArray();
			var expected = Planner.ChooseRadarCell(cells, default, front, approach, covered, radius, min, max);
			var actual = search.Pick(cells, default, front, approach, covered, radius, min, max);
			Assert.That(actual, Is.EqualTo(expected));
			Assert.That(cells, Is.EqualTo(copy));
		}

		[Test]
		public void EqualBoundWinsOnX()
		{
			var cells = new[] { new CPos(1000, 0), new CPos(0, 0) };
			var approach = new CountingCells(new CPos(500, 0), cells[1]);
			var pick = new Planner.RadarSearch().Pick(cells, default, East(1000), approach, new HashSet<CPos>(), 500, 0, 1000);
			Assert.That(pick.Cell, Is.EqualTo(cells[1]));
			Assert.That(approach.Passes, Is.EqualTo(3));
		}

		[Test]
		public void DuplicateLayerTieAndStrictSuffix()
		{
			var first = new CPos(3, 0, 1);
			var cells = new[] { new CPos(0, 0), first, first, new CPos(3, 0) };
			var approach = new CountingCells(first, first);
			var pick = new Planner.RadarSearch().Pick(cells, default, East(3), approach, new HashSet<CPos> { default(CPos) }, 0, 0, 3);
			Assert.That(pick.Cell, Is.EqualTo(first));
			Assert.That(pick.NewCoverageCells, Is.EqualTo(2));
			Assert.That(approach.Passes, Is.EqualTo(2));
		}

		[Test]
		public void EmptySingletonAndFallback()
		{
			var search = new Planner.RadarSearch();
			var front = East(0);
			var approach = new CountingCells(default(CPos));
			var covered = new HashSet<CPos>();
			var cells = new[] { default(CPos) };
			search.Pick(cells, default, front, approach, covered, 0, 1, 2);
			Assert.That(approach.Passes, Is.Zero);
			search.Pick(cells, default, front, approach, covered, 0, 0, 0);
			Assert.That(approach.Passes, Is.EqualTo(1));
			Check(search, front, new CPos[Planner.RadarSearch.Capacity + 1], cells, covered, 0, 0, 0);
			Check(search, East(int.MinValue), new CPos[2], cells, covered, 0, int.MinValue, 0);
			front.LineCells.Clear();
			Check(search, front, cells, cells, covered, 0, 0, 0);
		}

		[Test]
		public void SetSearchAndOverflowAllocateNothingAfterWarmup()
		{
			var search = new Planner.RadarSearch();
			var front = East(10);
			var cells = Enumerable.Range(0, Planner.RadarSearch.Capacity + 1)
				.Select(i => new CPos(i % 11, i / 11)).ToArray();
			var band = cells.Take(Planner.RadarSearch.Capacity).Reverse().ToArray();
			var approach = new HashSet<CPos>(cells.Take(12));
			var covered = new HashSet<CPos>(cells.Take(4));
			Check(search, front, band, approach.ToArray(), covered, 3, 0, 10);
			var expected = Planner.ChooseRadarCell(band, default, front, approach.ToArray(), covered, 3, 0, 10);
			Assert.That(search.Pick(band, default, front, approach, covered, 3, 0, 10), Is.EqualTo(expected));
			search.Pick(cells, default, front, approach, covered, 3, 0, 10);
			var before = System.GC.GetAllocatedBytesForCurrentThread();
			for (var i = 0; i < 16; i++)
			{
				search.Pick(band, default, front, approach, covered, 3, 0, 10);
				search.Pick(cells, default, front, approach, covered, 3, 0, 10);
			}

			var bytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
			Assert.That(bytes, Is.Zero);
		}

		[Test]
		public void ReusedScratchMatchesFullScan()
		{
			var search = new Planner.RadarSearch();
			var front = East(8);
			front.DirX = front.DirY = System.Math.Sqrt(0.5);
			for (var i = 0; i < 32; i++)
			{
				var cells = Enumerable.Range(0, 32).Select(j => new CPos((i + j * 7) % 17, j % 5)).ToArray();
				var approach = cells.Take(i).ToArray();
				var covered = new HashSet<CPos>(approach.Take(i / 2));
				Check(search, front, cells, approach, covered, i % 9, -4, 8);
				covered.UnionWith(approach);
				Check(search, front, cells.Reverse().ToArray(), approach, covered, i % 9, -4, 8);
			}
		}
	}
}
