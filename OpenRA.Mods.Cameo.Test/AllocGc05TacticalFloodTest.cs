#region Copyright & License Information
/*
 * Copyright (c) The Cameo Developers (see AUTHORS)
 * This file is part of Cameo, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ALLOC-GC-01 batch 5 (pending/ALLOC_GC_01_DESIGN_FABLE_01.md row 14, tactical map scratch). Behaviour-neutral: every equality test keeps the code the
	// batch replaced as the reference (fresh sets per call, a UnionWith of the territory) and compares cells, order and answers on seeded grids; the
	// allocation tests warm up, then count bytes over many calls. The module wiring (it needs a World) is pinned in the source below.
	[TestFixture]
	public sealed class AllocGc05TacticalFloodTest
	{
		readonly struct Grid : ITacticalTerrain
		{
			readonly bool[] open;
			readonly int width;
			readonly int height;

			public Grid(bool[] open, int width, int height)
			{
				this.open = open;
				this.width = width;
				this.height = height;
			}

			public bool InMap(CPos cell) => cell.X >= 0 && cell.Y >= 0 && cell.X < width && cell.Y < height;

			public bool Passable(CPos cell) => InMap(cell) && open[cell.Y * width + cell.X];
		}

		sealed class Lcg
		{
			uint state;

			public Lcg(uint seed) { state = seed * 2654435761u + 12345u; }

			public int Next(int bound)
			{
				state = state * 1664525u + 1013904223u;
				return (int)((state >> 8) % (uint)bound);
			}
		}

		static Grid MakeGrid(int size, int blockedPercent, uint seed)
		{
			var rng = new Lcg(seed);
			var open = new bool[size * size];
			for (var i = 0; i < open.Length; i++)
				open[i] = rng.Next(100) >= blockedPercent;

			// Two walls with a gap each, so the claim has real chokepoints to flow around.
			for (var x = 0; x < size; x++)
			{
				if (x != size / 3)
					open[(size / 2) * size + x] = false;
				if (x != (2 * size) / 3)
					open[(size / 4) * size + x] = false;
			}

			return new Grid(open, size, size);
		}

		static CPos RandomCell(Lcg rng, int size) => new(rng.Next(size), rng.Next(size));

		// ---- References: the bodies this batch replaced, verbatim apart from the terrain being a Grid. ----

		static (List<CPos> Territory, List<CPos> Horizon, List<CPos> Theirs) ReferenceClaim(
			Grid terrain, HashSet<CPos> ownCells, HashSet<CPos> enemyCells, HashSet<CPos> gate, int unopposedLimit, int cap)
		{
			var territory = new HashSet<CPos>();
			var horizon = new HashSet<CPos>();
			var mine = new HashSet<CPos>();
			var theirs = new HashSet<CPos>();
			var claimed = new HashSet<CPos>();
			var queue = new Queue<(CPos Cell, bool Mine, int Dist)>();

			foreach (var cell in ownCells)
				if (terrain.InMap(cell) && claimed.Add(cell))
				{
					mine.Add(cell);
					queue.Enqueue((cell, true, 0));
				}

			foreach (var cell in enemyCells)
				if (terrain.InMap(cell) && claimed.Add(cell))
				{
					theirs.Add(cell);
					queue.Enqueue((cell, false, 0));
				}

			horizon.Clear();

			while (queue.Count > 0)
			{
				var (cell, isMine, dist) = queue.Dequeue();
				if (dist >= unopposedLimit || claimed.Count >= cap)
				{
					if (isMine)
						horizon.Add(cell);

					continue;
				}

				foreach (var dir in CVec.Directions)
				{
					var next = cell + dir;
					if (!terrain.InMap(next) || !terrain.Passable(next) || gate.Contains(next) || !claimed.Add(next))
						continue;

					if (isMine)
						mine.Add(next);
					else
						theirs.Add(next);

					queue.Enqueue((next, isMine, dist + 1));
				}
			}

			territory.UnionWith(mine);
			return (territory.ToList(), horizon.ToList(), theirs.ToList());
		}

		static bool ReferenceAccessBeyond(Grid terrain, CPos reference, CPos chokepoint, HashSet<CPos> enemyBuildings, int beyondLimit, int cellCap)
		{
			var hasEnemyBuildings = enemyBuildings.Count > 0;
			var forward = chokepoint - reference;
			if (forward.LengthSquared == 0)
				return true;

			var perp = Math.Abs(forward.X) < Math.Abs(forward.Y) ? new CVec(1, 0) : new CVec(0, 1);
			const int MaxPinch = 16;
			var barrier = new HashSet<CPos> { chokepoint };
			foreach (var sign in new[] { 1, -1 })
			{
				for (var k = 1; k <= MaxPinch; k++)
				{
					var c = chokepoint + perp * (sign * k);
					if (!terrain.InMap(c) || !terrain.Passable(c))
						break;

					barrier.Add(c);
				}
			}

			var seeds = new List<CPos>();
			if (forward.X != 0)
				seeds.Add(chokepoint + new CVec(Math.Sign(forward.X), 0));
			if (forward.Y != 0)
				seeds.Add(chokepoint + new CVec(0, Math.Sign(forward.Y)));
			if (forward.X != 0 && forward.Y != 0)
				seeds.Add(chokepoint + new CVec(Math.Sign(forward.X), Math.Sign(forward.Y)));

			var queue = new Queue<CPos>();
			var visited = new HashSet<CPos>(barrier);
			foreach (var seed in seeds)
			{
				if (!terrain.InMap(seed) || !terrain.Passable(seed) || !visited.Add(seed))
					continue;

				queue.Enqueue(seed);
			}

			var farCount = 0;
			while (queue.Count > 0)
			{
				var cell = queue.Dequeue();
				if (hasEnemyBuildings && enemyBuildings.Contains(cell))
					return true;

				farCount++;
				if (!hasEnemyBuildings && farCount >= beyondLimit)
					return true;

				if (farCount >= cellCap)
					return false;

				foreach (var dir in CVec.Directions)
				{
					var next = cell + dir;
					if (!terrain.InMap(next) || !terrain.Passable(next) || !visited.Add(next))
						continue;

					queue.Enqueue(next);
				}
			}

			return false;
		}

		static int ReferenceGroundBeyond(Grid terrain, List<CPos> run, List<CPos> outside, HashSet<CPos> territory, int cap)
		{
			var visited = new HashSet<CPos>(run);
			visited.UnionWith(territory);

			var queue = new Queue<CPos>();
			foreach (var cell in outside)
				if (visited.Add(cell))
					queue.Enqueue(cell);

			var count = 0;
			while (queue.Count > 0 && count < cap)
			{
				var cell = queue.Dequeue();
				count++;

				foreach (var dir in CVec.Directions)
				{
					var next = cell + dir;
					if (!terrain.InMap(next) || !terrain.Passable(next) || !visited.Add(next))
						continue;

					queue.Enqueue(next);
				}
			}

			return count;
		}

		// ---- Equality ----

		[Test]
		public void Claim_MatchesTheOldWalk_CellsAndOrder()
		{
			var scratch = new TacticalFloodScratch();
			var territory = new HashSet<CPos>();
			var horizon = new HashSet<CPos>();

			for (uint seed = 1; seed <= 24; seed++)
			{
				var size = 60 + (int)seed * 4;
				var grid = MakeGrid(size, 8 + (int)(seed % 4) * 6, seed);
				var rng = new Lcg(seed + 500);

				var own = new HashSet<CPos>();
				for (var i = 0; i < 1 + rng.Next(4); i++)
					own.Add(RandomCell(rng, size));

				// A cell outside the map is dropped by both.
				if (seed % 5 == 0)
					own.Add(new CPos(-3, 4));

				var enemy = new HashSet<CPos>();
				if (seed % 3 != 0)
					for (var i = 0; i < 1 + rng.Next(3); i++)
						enemy.Add(RandomCell(rng, size));

				var gate = new HashSet<CPos>();
				for (var i = 0; i < 30; i++)
					gate.Add(RandomCell(rng, size));

				var unopposed = enemy.Count == 0 ? 40 : int.MaxValue;
				var cap = seed % 2 == 0 ? 40000 : 700;

				var expected = ReferenceClaim(grid, own, enemy, gate, unopposed, cap);

				territory.Clear();
				TacticalFlood.Claim(scratch, grid, own, enemy, gate, unopposed, cap, territory, horizon);

				Assert.That(territory.ToList(), Is.EqualTo(expected.Territory), $"territory cells and order, seed {seed}");
				Assert.That(horizon.ToList(), Is.EqualTo(expected.Horizon), $"horizon, seed {seed}");
				Assert.That(scratch.Theirs.ToList(), Is.EqualTo(expected.Theirs), $"enemy claim, seed {seed}");
			}
		}

		[Test]
		public void Claim_StopsAtTheCellBudget_AndMarksTheHorizon()
		{
			// Guards the equality test above against passing on empty results: the small cap must actually bite.
			var grid = MakeGrid(120, 0, 1);
			var scratch = new TacticalFloodScratch();
			var territory = new HashSet<CPos>();
			var horizon = new HashSet<CPos>();

			TacticalFlood.Claim(scratch, grid, new HashSet<CPos> { new(10, 10) }, new HashSet<CPos>(), new HashSet<CPos>(), 40, 300, territory, horizon);

			// The budget is checked when a cell is taken off the queue, so the last cell may add its neighbours past it (at most 8).
			Assert.That(scratch.Claimed.Count, Is.GreaterThanOrEqualTo(300).And.LessThanOrEqualTo(308));
			Assert.That(territory.Count, Is.EqualTo(scratch.Claimed.Count));
			Assert.That(horizon.Count, Is.GreaterThan(0));
		}

		[Test]
		public void AccessBeyond_MatchesTheOldFlood()
		{
			var scratch = new TacticalFloodScratch();
			var trueCount = 0;
			var falseCount = 0;

			for (uint seed = 1; seed <= 12; seed++)
			{
				var size = 70 + (int)seed * 3;
				var grid = MakeGrid(size, 10 + (int)(seed % 3) * 8, seed + 90);
				var rng = new Lcg(seed + 800);

				for (var i = 0; i < 60; i++)
				{
					var reference = RandomCell(rng, size);
					var cp = RandomCell(rng, size);
					var enemy = new HashSet<CPos>();
					if (i % 2 == 0)
						for (var e = 0; e < 1 + rng.Next(3); e++)
							enemy.Add(RandomCell(rng, size));

					var beyond = i % 3 == 0 ? 10 : 96;
					var capCells = i % 4 == 0 ? 50 : 1500;
					capCells = Math.Max(beyond, capCells);

					var expected = ReferenceAccessBeyond(grid, reference, cp, enemy, beyond, capCells);
					var actual = TacticalFlood.AccessBeyond(scratch, grid, reference, cp, enemy, beyond, capCells);

					Assert.That(actual, Is.EqualTo(expected), $"seed {seed} probe {i}");
					if (expected)
						trueCount++;
					else
						falseCount++;
				}
			}

			Assert.That(trueCount, Is.GreaterThan(5), "the probes must reach both answers");
			Assert.That(falseCount, Is.GreaterThan(5), "the probes must reach both answers");
		}

		[Test]
		public void GroundBeyond_MatchesTheOldFloodWithTheTerritoryCopy()
		{
			var scratch = new TacticalFloodScratch();
			var territory = new HashSet<CPos>();
			var horizon = new HashSet<CPos>();
			var different = new HashSet<int>();

			for (uint seed = 1; seed <= 10; seed++)
			{
				var size = 90 + (int)seed * 4;
				var grid = MakeGrid(size, 12, seed + 300);
				var rng = new Lcg(seed + 40);

				territory.Clear();
				TacticalFlood.Claim(
					scratch, grid, new HashSet<CPos> { RandomCell(rng, size), RandomCell(rng, size) }, new HashSet<CPos>(), new HashSet<CPos>(),
					22, 40000, territory, horizon);

				for (var i = 0; i < 25; i++)
				{
					// A run of door cells and the ground just outside it: some cells in the territory, some not, one duplicated.
					var run = new List<CPos>();
					var outside = new List<CPos>();
					var start = RandomCell(rng, size);
					for (var r = 0; r < 1 + rng.Next(5); r++)
					{
						var c = new CPos(start.X + r, start.Y);
						run.Add(c);
						foreach (var dir in CVec.Directions)
						{
							var next = c + dir;
							if (!territory.Contains(next) && grid.InMap(next) && grid.Passable(next))
								outside.Add(next);
						}
					}

					if (outside.Count > 0)
						outside.Add(outside[0]);

					outside.Add(territory.FirstOrDefault());

					var cap = i % 3 == 0 ? 40 : 1200;
					var expected = ReferenceGroundBeyond(grid, run, outside, territory, cap);
					var actual = TacticalFlood.GroundBeyond(scratch, grid, run, outside, territory, cap);
					Assert.That(actual, Is.EqualTo(expected), $"seed {seed} door {i}");
					different.Add(expected);
				}
			}

			Assert.That(different.Count, Is.GreaterThan(2), "the doors must measure different amounts");
		}

		// ---- Allocation ----

		static long Measure(Action call, int rounds)
		{
			var before = GC.GetAllocatedBytesForCurrentThread();
			for (var i = 0; i < rounds; i++)
				call();

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}

		[Test]
		public void Claim_AllocatesNothingOnceWarm_WhereTheOldWalkAllocatedMegabytes()
		{
			var grid = MakeGrid(190, 0, 3);
			var scratch = new TacticalFloodScratch();
			var territory = new HashSet<CPos>();
			var horizon = new HashSet<CPos>();
			var own = new HashSet<CPos> { new(95, 95) };
			var enemy = new HashSet<CPos> { new(5, 5) };
			var gate = new HashSet<CPos>();

			void Run()
			{
				territory.Clear();
				TacticalFlood.Claim(scratch, grid, own, enemy, gate, int.MaxValue, 40000, territory, horizon);
			}

			Run();
			Run();
			Assert.That(territory.Count + scratch.Theirs.Count, Is.GreaterThan(30000), "the walk must reach the 40,000 cap region");

			var bytes = Measure(Run, 10);
			Assert.That(bytes, Is.LessThanOrEqualTo(10 * 64), "warm Claim allocated");

			var old = Measure(() => ReferenceClaim(grid, own, enemy, gate, int.MaxValue, 40000), 2);
			Assert.That(old, Is.GreaterThan(2L * 1024 * 1024), "the replaced walk allocated large sets on every call");
		}

		[Test]
		public void AccessBeyond_AndGroundBeyond_AllocateNothingOnceWarm()
		{
			var grid = MakeGrid(150, 5, 4);
			var scratch = new TacticalFloodScratch();
			var enemy = new HashSet<CPos>();
			var reference = new CPos(20, 20);
			var cp = new CPos(100, 100);
			var territory = new HashSet<CPos>();
			var horizon = new HashSet<CPos>();
			TacticalFlood.Claim(scratch, grid, new HashSet<CPos> { new(10, 10) }, new HashSet<CPos>(), new HashSet<CPos>(), 30, 40000, territory, horizon);
			var run = new List<CPos> { new(40, 40), new(41, 40) };
			var outside = new List<CPos> { new(42, 41), new(43, 41), new(44, 41) };

			void Access() => TacticalFlood.AccessBeyond(scratch, grid, reference, cp, enemy, 96, 1500);
			void Ground() => TacticalFlood.GroundBeyond(scratch, grid, run, outside, territory, 1200);

			for (var i = 0; i < 3; i++)
			{
				Access();
				Ground();
			}

			Assert.That(Measure(Access, 50), Is.LessThanOrEqualTo(50 * 32), "warm AccessBeyond allocated");
			Assert.That(Measure(Ground, 50), Is.LessThanOrEqualTo(50 * 32), "warm GroundBeyond allocated");
		}

		// ---- The pool ----

		// Distinct cells for any i below 4096 * 4096: x and y each stay inside CPos's 12 bits.
		static CPos DistinctCell(int i) => new CPos(i % 4096, i / 4096);

		[Test]
		public void Scratch_PoolIsBoundedAndNeverSharedBetweenLiveFloods()
		{
			var small = new TacticalFloodScratch();
			Assert.That(small.ShouldRetain(), Is.True);

			// CPos packs x and y into 12 bits each (engine CPos.cs), so cells must stay inside 0..4095 to be distinct.
			small.Claimed.UnionWith(Enumerable.Range(0, TacticalFloodScratch.RetainCells).Select(DistinctCell));
			Assert.That(small.Claimed.Count, Is.EqualTo(TacticalFloodScratch.RetainCells), "the generated cells are distinct");
			Assert.That(small.ShouldRetain(), Is.True, "exactly at the bound is kept");

			small.Claimed.Add(new CPos(-1, -1));
			Assert.That(small.ShouldRetain(), Is.False, "past the bound it is dropped, so no oversize buffer stays");

			var visited = new TacticalFloodScratch();
			visited.Visited.UnionWith(Enumerable.Range(0, TacticalFloodScratch.RetainCells + 1).Select(DistinctCell));
			Assert.That(visited.Visited.Count, Is.EqualTo(TacticalFloodScratch.RetainCells + 1), "the generated cells are distinct");
			Assert.That(visited.ShouldRetain(), Is.False);

			// A flood reached from inside another one gets its own instance.
			var outer = TacticalFloodScratch.Rent();
			var inner = TacticalFloodScratch.Rent();
			Assert.That(inner, Is.Not.SameAs(outer));
			inner.Return();
			outer.Return();
		}

		[Test]
		public void TheDefaultTerritoryCapStaysUnderTheRetainBound()
		{
			var src = Source("mods/Cameo/Traits/BotModules/TacticalMapBotModule.cs");
			Assert.That(src, Does.Contain("public readonly int TerritoryCellCap = 40000;"));
			Assert.That(40000, Is.LessThan(TacticalFloodScratch.RetainCells));
		}

		// ---- Module wiring (needs a World, so it is pinned in the source) ----

		static string Source(string relative) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", relative)).Replace("\r\n", "\n");

		static string Body(string src, string signature)
		{
			var start = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), signature);
			var end = src.IndexOf("\n\t\t}\n", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), signature);
			return src.Substring(start, end - start);
		}

		[Test]
		public void TacticalMap_FloodsGoThroughTheScratch()
		{
			var m = Source("mods/Cameo/Traits/BotModules/TacticalMapBotModule.cs");

			var rebuild = Body(m, "void RebuildTerritory(HashSet<CPos> enemyCells)");
			Assert.That(rebuild, Does.Contain("var scratch = TacticalFloodScratch.Rent();"));
			Assert.That(rebuild, Does.Contain("rebuildScratch = scratch;"));
			Assert.That(rebuild, Does.Contain("TacticalFlood.Claim(scratch, TerrainView(), ownCells, enemyCells, gate, unopposedLimit, cap, territory, horizon);"));
			Assert.That(rebuild, Does.Contain("BuildDoors(scratch.Theirs, chokepointCorridors);"));
			Assert.That(rebuild, Does.Contain("finally\n\t\t\t{\n\t\t\t\trebuildScratch = null;\n\t\t\t\tscratch.Return();"));
			Assert.That(rebuild, Does.Not.Contain("var claimed"), "no per-rebuild claim sets");
			Assert.That(rebuild, Does.Not.Contain("var theirs"));
			Assert.That(rebuild, Does.Not.Contain("var mine"));
			Assert.That(rebuild, Does.Not.Contain("new Queue<"), "no per-rebuild walk queue");
			Assert.That(rebuild, Does.Not.Contain("UnionWith(mine)"));

			var access = Body(m, "bool HasRealAccessBeyond(CPos reference, ZoneChokepoint cp, HashSet<CPos> enemyBuildings)");
			Assert.That(access, Does.Contain("TacticalFlood.AccessBeyond(scratch, TerrainView(), reference, cp.Cell, enemyBuildings, beyondLimit, cellCap)"));
			Assert.That(access, Does.Not.Contain("new HashSet"));
			Assert.That(access, Does.Not.Contain("new Queue"));

			var ground = Body(m, "int GroundBeyondDoor(List<CPos> run, List<CPos> outside)");
			Assert.That(ground, Does.Contain("var scratch = rebuildScratch;"));
			Assert.That(ground, Does.Contain("TacticalFlood.GroundBeyond(scratch, TerrainView(), run, outside, territory, Math.Max(1, Info.DoorBeyondCellCap))"));
			Assert.That(ground, Does.Not.Contain("UnionWith(territory)"), "no copy of the whole territory per door");

			Assert.That(m, Does.Contain("bool IsPassable(CPos cell) => TerrainView().Passable(cell);"));
			Assert.That(m, Does.Contain("TacticalTerrainView TerrainView() => new(world.Map, passability, locomotor);"));
		}

		[Test]
		public void TerrainView_KeepsTheOldPassableOrder()
		{
			var f = Source("mods/Cameo/Traits/BotModules/TacticalFlood.cs");
			var body = Body(f, "public bool Passable(CPos cell)");
			Assert.That(body.IndexOf("!map.Contains(cell)", StringComparison.Ordinal), Is.LessThan(body.IndexOf("passability != null", StringComparison.Ordinal)));
			Assert.That(body.IndexOf("passability != null", StringComparison.Ordinal), Is.LessThan(body.IndexOf("locomotor != null && locomotor.MovementCostForCell(cell) != short.MaxValue", StringComparison.Ordinal)));
		}
	}
}
