#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-LEARN-01 L2 FIELD ROUTE (plan CRAWL_LEARN_01_PLAN_03, triage #4; ablation row crawl_route). USER ruling 12-09: "maybe they tried to crawl over a cliff, which is not possible. They need to crawl around the cliff."
	// The aim of the crawl link is the next waypoint of a PATH OF BUILDABLE CELLS from the own frontier to the goal field, never the straight line. These tests pin the pure search (CrawlRouteSearch: the CLIFF cases,
	// the incremental budget, the first edge and the lattice), the waypoint rule (CrawlRoute.Aim), the wiring of the row in the planner and the registry rows.
	[TestFixture]
	public sealed class CrawlLearn01L2Test
	{
		const int Step = 4;
		const int Reach = 6;
		const int Size = 64;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Route() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRoute.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		// A map of Size x Size cells, buildable everywhere but outside it and inside the wall rectangles (inclusive corners): a cliff, a river, anything the link cannot stand on.
		static Func<CPos, bool> Terrain(params (int X0, int Y0, int X1, int Y1)[] walls) => TerrainOf(Size, walls);

		static Func<CPos, bool> TerrainOf(int size, params (int X0, int Y0, int X1, int Y1)[] walls) =>
			c => c.X >= 0 && c.Y >= 0 && c.X < size && c.Y < size && !walls.Any(w => c.X >= w.X0 && c.X <= w.X1 && c.Y >= w.Y0 && c.Y <= w.Y1);

		// The same map read through a 3x3 building footprint, every tile looked up in a table and tested against a set of accepted terrain types: the shape (not the speed) of the engine's static placement test, for the timing.
		static Func<CPos, bool> FootprintTerrain(Func<CPos, bool> basis)
		{
			var accepted = new HashSet<string> { "Clear", "Rock", "Road" };
			var names = new[] { "Clear", "Rock", "Road", "Clear" };
			return cell =>
			{
				var ok = true;
				for (var dy = 0; dy < 3; dy++)
					for (var dx = 0; dx < 3; dx++)
						ok &= accepted.Contains(names[(cell.X + dx + cell.Y + dy) & 3]);

				return ok && basis(cell);
			};
		}

		static CrawlRouteSearch Search(int stride, CPos start, CPos goal, int goalRadius, Func<CPos, bool> terrain, Func<CPos, bool> inGoal = null) =>
			new(stride, Step, Reach, goal, goalRadius, new[] { start }, terrain, inGoal);

		static CrawlRouteSearch Search(int stride, IEnumerable<CPos> starts, CPos goal, int goalRadius, Func<CPos, bool> terrain, Func<CPos, bool> inGoal = null) =>
			new(stride, Step, Reach, goal, goalRadius, starts, terrain, inGoal);

		static CrawlRouteVerdict Run(CrawlRouteSearch search, int budget, out int calls)
		{
			calls = 0;
			var verdict = CrawlRouteVerdict.Searching;
			while (verdict == CrawlRouteVerdict.Searching && calls < 100000)
			{
				verdict = search.Step(budget);
				calls++;
			}

			return verdict;
		}

		static double Dist(CPos a, CPos b) => Math.Sqrt((long)(a.X - b.X) * (a.X - b.X) + (long)(a.Y - b.Y) * (a.Y - b.Y));

		// ---- 1. THE CLIFF: the route goes around terrain the link cannot stand on ----

		[Test]
		public void ACliffWiderThanTheLinkStepIsGoneAroundThroughTheGap()
		{
			// A band 8 cells thick (x 28..35) from y 0 to y 45, wider than the link step 4 and than the reach 6: no link can hop it. The only way across is the gap at y 46..63.
			var terrain = Terrain((28, 0, 35, 45));
			var start = new CPos(10, 20);
			var goal = new CPos(50, 20);

			// The fixture itself: the straight line from the frontier to the field is cliff.
			for (var x = 28; x <= 35; x++)
				Assert.That(terrain(new CPos(x, 20)), Is.False, "the straight line crosses the cliff");

			var search = Search(CrawlRoute.Stride, start, goal, Reach, terrain);
			Assert.That(Run(search, CrawlRoute.ExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Found));
			var path = search.Path;
			Assert.That(path.Count, Is.GreaterThan(0));

			Assert.That(path.All(terrain), Is.True, "every waypoint is a cell a link can be placed on");
			Assert.That(path.Where(c => c.X >= 28 && c.X <= 35).All(c => c.Y >= 46), Is.True, "the cliff columns are crossed only through the gap");
			Assert.That(path.Any(c => c.Y >= 46), Is.True, "the route goes down to the gap");
			Assert.That(Dist(start, path[0]), Is.LessThanOrEqualTo(Reach), "the first edge is within the reach of an own building");
			for (var i = 1; i < path.Count; i++)
				Assert.That(Dist(path[i - 1], path[i]), Is.LessThanOrEqualTo(Step), "every later edge is within a link step: " + path[i - 1] + " -> " + path[i]);

			Assert.That(Dist(path[path.Count - 1], goal), Is.LessThanOrEqualTo(Reach), "the route ends in reach of the field");
			Assert.That(path.Count, Is.GreaterThan(10), "the detour is long: a straight aim would be a handful of links");

			// The aim is a waypoint on the near side of the cliff, never a cell beyond it or the field itself.
			var kind = CrawlRoute.Aim(path, new[] { start }, Reach, CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach), out var aim);
			Assert.That(kind, Is.EqualTo(CrawlRouteAimKind.Aim));
			Assert.That(aim.X, Is.LessThan(28), "the first waypoint is on this side of the cliff");
			Assert.That(terrain(aim), Is.True);
			Assert.That(aim, Is.Not.EqualTo(goal));
		}

		[Test]
		public void ACliffAcrossTheWholeMapIsUnreachableAndNeverAStraightAim()
		{
			var terrain = Terrain((28, 0, 35, Size - 1));

			var coarse = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			Assert.That(Run(coarse, CrawlRoute.ExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Unreachable));
			Assert.That(coarse.Path, Is.Empty, "no path, so no aim: the planner parks the goal and logs no_buildable_path");

			var fine = Search(CrawlRoute.FineStride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			Assert.That(Run(fine, CrawlRoute.FineExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Unreachable), "the fine lattice agrees: a band wider than the step cannot be hopped");
			Assert.That(fine.Path, Is.Empty);

			// Final verdicts stay final.
			Assert.That(coarse.Step(10), Is.EqualTo(CrawlRouteVerdict.Unreachable));
		}

		[Test]
		public void AThinCliffIsHopped()
		{
			// A band 2 cells thick (x 30..31): the lattice nodes 28 and 32 are 4 cells apart, one link step.
			var terrain = Terrain((30, 0, 31, Size - 1));
			var search = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			Assert.That(Run(search, CrawlRoute.ExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Found));

			var path = search.Path;
			Assert.That(path.All(terrain), Is.True);
			var hops = 0;
			for (var i = 1; i < path.Count; i++)
				if (path[i - 1].X < 30 && path[i].X > 31)
				{
					hops++;
					Assert.That(Dist(path[i - 1], path[i]), Is.LessThanOrEqualTo(Step));
				}

			Assert.That(hops, Is.EqualTo(1), "the band is crossed once, by one edge");
			Assert.That(path.Count, Is.LessThan(14), "no detour: it is crossed where it is, not around");
		}

		[Test]
		public void ACliffOneCellThickerThanTheStepIsFoundByTheFineLatticeWhenTheCoarseOneMissesIt()
		{
			// x 28..30 is three cells: a link on cell 27 and one on cell 31 are 4 apart, a legal hop. The coarse lattice only has even cells (26 and 32 are 6 apart), so it misses it; the fine one finds it.
			var terrain = Terrain((28, 0, 30, Size - 1));

			var coarse = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			Assert.That(Run(coarse, CrawlRoute.ExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Unreachable));

			var fine = Search(CrawlRoute.FineStride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			Assert.That(Run(fine, CrawlRoute.FineExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Found));
			var path = fine.Path;
			Assert.That(path.All(terrain), Is.True);
			for (var i = 1; i < path.Count; i++)
				Assert.That(Dist(path[i - 1], path[i]), Is.LessThanOrEqualTo(Step));

			Assert.That(path.Any(c => c.X == 27), Is.True);
			Assert.That(path.Any(c => c.X == 31), Is.True);
		}

		// ---- 2. The search is bounded and resumable ----

		[Test]
		public void ASmallBudgetSearchesInSlicesAndEndsAtTheSamePathAsOneBigCall()
		{
			var terrain = Terrain((28, 0, 35, 45));
			var small = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			var big = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);

			Assert.That(small.Step(10), Is.EqualTo(CrawlRouteVerdict.Searching), "a slice of 10 nodes does not finish a cliff detour");
			Assert.That(small.Expansions, Is.LessThanOrEqualTo(10), "a call never expands more than its budget");

			var verdict = Run(small, 10, out var calls);
			Assert.That(calls, Is.GreaterThan(5), "the work was spread over several calls");
			Assert.That(verdict, Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(Run(big, 100000, out _), Is.EqualTo(CrawlRouteVerdict.Found));

			Assert.That(small.Path.SequenceEqual(big.Path), Is.True, "the path does not depend on how the budget is sliced");
			Assert.That(small.Expansions, Is.EqualTo(big.Expansions));
		}

		[Test]
		public void TheSearchIsDeterministic()
		{
			var terrain = Terrain((28, 0, 35, 45));
			var a = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			var b = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			Run(a, 300, out _);
			Run(b, 300, out _);
			Assert.That(a.Path.SequenceEqual(b.Path), Is.True);
			Assert.That(a.Expansions, Is.EqualTo(b.Expansions));
		}

		[Test]
		public void TheTerrainIsTestedOncePerCell()
		{
			var seen = new Dictionary<CPos, int>();
			var terrain = Terrain((28, 0, 35, 45));
			var search = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, c =>
			{
				seen[c] = seen.GetValueOrDefault(c) + 1;
				return terrain(c);
			});

			Run(search, 100000, out _);
			Assert.That(seen.Values.Max(), Is.EqualTo(1), "the cached terrain test is the reason a call stays cheap");
			Assert.That(seen.Keys.All(c => c.X % 2 == 0 && c.Y % 2 == 0), Is.True, "only lattice cells are ever tested");
		}

		[Test]
		public void TheBudgetsAreTheLookupBudgetOnBothLatticesAndTheSourcesAreCountedAtTheirOwnCost()
		{
			Assert.That(CrawlRoute.Budget(CrawlRoute.Stride), Is.EqualTo(2000));
			Assert.That(CrawlRoute.Budget(CrawlRoute.FineStride), Is.EqualTo(500));
			Assert.That(CrawlRoute.LookupsPerCall, Is.EqualTo(24000));
			Assert.That(CrawlRoute.TerrainTestsPerCall, Is.EqualTo(600));

			// A lattice of step nodes fits the lookup budget exactly: 2000 x 12 and 500 x 48.
			var coarse = CrawlRouteSearch.Offsets(CrawlRoute.Stride, Step).Length;
			var fine = CrawlRouteSearch.Offsets(CrawlRoute.FineStride, Step).Length;
			Assert.That(coarse * CrawlRoute.Budget(CrawlRoute.Stride), Is.EqualTo(CrawlRoute.LookupsPerCall));
			Assert.That(fine * CrawlRoute.Budget(CrawlRoute.FineStride), Is.EqualTo(CrawlRoute.LookupsPerCall));

			// A source node costs its longer first edge: 112 lookups on the fine lattice, not 48. With 64 sources the node budget alone allowed 64 x 112 + 436 x 48 = 28096 lookups: the lookup budget counts them.
			var source = CrawlRouteSearch.Offsets(CrawlRoute.FineStride, Reach).Length;
			Assert.That(source, Is.EqualTo(112));
			Assert.That(CrawlRoute.MaxStartCells * source + (CrawlRoute.FineExpansionsPerCall - CrawlRoute.MaxStartCells) * fine, Is.EqualTo(28096), "what the node budget alone allowed");
			Assert.That(28096, Is.GreaterThan(CrawlRoute.LookupsPerCall));
		}

		[Test]
		public void ASourceCostsItsReachOffsetsAgainstTheLookupBudget()
		{
			var open = Terrain();
			var source = CrawlRouteSearch.Offsets(CrawlRoute.FineStride, Reach).Length;
			var step = CrawlRouteSearch.Offsets(CrawlRoute.FineStride, Step).Length;

			var forced = Search(CrawlRoute.FineStride, new CPos(10, 20), new CPos(50, 20), Reach, open);
			forced.Step(1000, int.MaxValue, 50);
			Assert.That(forced.LastCallExpansions, Is.EqualTo(1), "a call always expands one node, even when the source costs more than the budget");
			Assert.That(forced.LastCallLookups, Is.EqualTo(source));

			var tight = Search(CrawlRoute.FineStride, new CPos(10, 20), new CPos(50, 20), Reach, open);
			tight.Step(1000, int.MaxValue, source + step - 1);
			Assert.That(tight.LastCallExpansions, Is.EqualTo(1), "one lookup short of a second node: the second node waits for the next call");
			Assert.That(tight.LastCallLookups, Is.EqualTo(source));

			var exact = Search(CrawlRoute.FineStride, new CPos(10, 20), new CPos(50, 20), Reach, open);
			exact.Step(1000, int.MaxValue, source + step);
			Assert.That(exact.LastCallExpansions, Is.EqualTo(2));
			Assert.That(exact.LastCallLookups, Is.EqualTo(source + step));
		}

		[Test]
		public void NoCallExceedsItsLookupOrTerrainTestBudgetWithSixtyFourSourcesOnEitherLattice()
		{
			// The worst case for the work of a call: a 256 x 256 map with a wall across it, so the search explores every cell on this side and ends Unreachable, from 64 sources (the most a search starts from), each
			// expanded with the long first edge. Counted on the delegate and by the search, not by the clock, so the bound holds on any machine.
			var calls = 0;
			var open = TerrainOf(256, (100, 0, 110, 255));
			var starts = Enumerable.Range(0, CrawlRoute.MaxStartCells).Select(i => new CPos(10 + 2 * (i % 8), 100 + 2 * (i / 8))).ToList();
			foreach (var stride in new[] { CrawlRoute.Stride, CrawlRoute.FineStride })
			{
				var tests = 0;
				var search = Search(stride, starts, new CPos(200, 128), Reach, c =>
				{
					tests++;
					return open(c);
				});

				var verdict = CrawlRouteVerdict.Searching;
				var steps = 0;
				while (verdict == CrawlRouteVerdict.Searching && steps < 100000)
				{
					var before = tests;
					verdict = search.Step(CrawlRoute.Budget(stride), CrawlRoute.TerrainTestsPerCall, CrawlRoute.LookupsPerCall);
					steps++;
					Assert.That(tests - before, Is.EqualTo(search.LastCallTests), "the search counts every test it makes");
					Assert.That(search.LastCallTests, Is.LessThanOrEqualTo(CrawlRoute.TerrainTestsPerCall), "stride " + stride);
					Assert.That(search.LastCallLookups, Is.LessThanOrEqualTo(CrawlRoute.LookupsPerCall), "stride " + stride + ": sources included");
					Assert.That(search.LastCallExpansions, Is.LessThanOrEqualTo(CrawlRoute.Budget(stride)));
					calls++;
				}

				Assert.That(verdict, Is.EqualTo(CrawlRouteVerdict.Unreachable), "the wall is wider than the step on both lattices");
				Assert.That(search.TerrainTests, Is.EqualTo(tests), "every cell is tested once");
				Assert.That(steps, Is.GreaterThan(5), "a whole-map search is spread over many calls, never one");
			}

			Assert.That(calls, Is.GreaterThan(20));
		}

		[Test]
		public void ASlicedSearchByTheTestOrLookupBudgetGivesTheSamePathAsAnUnboundedOne()
		{
			var terrain = Terrain((28, 0, 35, 45));
			var whole = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			Assert.That(Run(whole, 100000, out _), Is.EqualTo(CrawlRouteVerdict.Found));

			foreach (var (tests, lookups) in new[] { (7, int.MaxValue), (int.MaxValue, 13) })
			{
				var sliced = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
				var verdict = CrawlRouteVerdict.Searching;
				var calls = 0;
				while (verdict == CrawlRouteVerdict.Searching && calls < 100000)
				{
					verdict = sliced.Step(2000, tests, lookups);
					calls++;
				}

				Assert.That(verdict, Is.EqualTo(CrawlRouteVerdict.Found));
				Assert.That(calls, Is.GreaterThan(10));
				Assert.That(sliced.Path.SequenceEqual(whole.Path), Is.True, "tests " + tests + ", lookups " + lookups);
			}

			// A call always expands at least one node, whatever the budget: the search cannot stall on a zero budget.
			var stuck = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 20), Reach, terrain);
			stuck.Step(0, 0, 0);
			Assert.That(stuck.LastCallExpansions, Is.EqualTo(1));
		}

		[Test]
		public void TheCostOfOneCallOnAWholeMapSearchIsRecordedWithAndWithoutAGoalFieldTest()
		{
			// PERF RULE (user, 2026-11-30): after tick 10 no call of 5 ms or more. This test RECORDS the slowest call of the worst cases through TestContext.Progress and asserts only that the searches end as they must;
			// it asserts no wall-clock figure (a busy machine would make it flaky). The 5 ms gate is read from the DEV log line CRAWL-ROUTE-01 (ms=, max_ms=, over_5ms=), which times the same call around the
			// real terrain test. The figures here are a PROXY: the terrain test is a table lookup through a 3x3 footprint, not the engine's.
			// Case 1: the whole-map search that ends Unreachable (every cell tested, every neighbour looked up), goal field test never run. Case 2: a reachable goal whose field is a 336-cell strip sampled to 48 cells,
			// so the goal-region test runs a real 48-cell loop on every node near the goal.
			var wall = FootprintTerrain(TerrainOf(256, (100, 0, 110, 255)));
			var open = FootprintTerrain(TerrainOf(256));
			var field = new List<CPos>();
			for (var x = 190; x <= 195; x++)
				for (var y = 100; y <= 155; y++)
					field.Add(new CPos(x, y));

			var sample = CrawlRoute.Thin(field, CrawlRoute.MaxGoalCells);
			Assert.That(sample.Count, Is.LessThanOrEqualTo(CrawlRoute.MaxGoalCells));
			var reachSq = Reach * Reach;
			bool InField(CPos cell)
			{
				foreach (var f in sample)
					if ((f.X - cell.X) * (f.X - cell.X) + (f.Y - cell.Y) * (f.Y - cell.Y) <= reachSq)
						return true;

				return false;
			}

			double Slowest(int stride, bool reachable, out int callCount, out double meanMs)
			{
				var search = reachable
					? Search(stride, new CPos(10, 128), new CPos(192, 128), Reach + 28, open, InField)
					: Search(stride, new CPos(10, 128), new CPos(200, 128), Reach, wall);
				var worst = 0.0;
				var total = 0.0;
				callCount = 0;
				var verdict = CrawlRouteVerdict.Searching;
				while (verdict == CrawlRouteVerdict.Searching && callCount < 100000)
				{
					var begin = System.Diagnostics.Stopwatch.GetTimestamp();
					verdict = search.Step(CrawlRoute.Budget(stride), CrawlRoute.TerrainTestsPerCall, CrawlRoute.LookupsPerCall);
					var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - begin) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
					worst = Math.Max(worst, ms);
					total += ms;
					callCount++;
				}

				meanMs = callCount == 0 ? 0 : total / callCount;
				Assert.That(verdict, Is.EqualTo(reachable ? CrawlRouteVerdict.Found : CrawlRouteVerdict.Unreachable));
				if (reachable)
					Assert.That(InField(search.Path[search.Path.Count - 1]), Is.True, "the route ends in reach of a resource cell of the field");

				return worst;
			}

			foreach (var reachable in new[] { false, true })
			{
				Slowest(CrawlRoute.Stride, reachable, out _, out _); // warm-up: JIT and tiering
				Slowest(CrawlRoute.FineStride, reachable, out _, out _);

				foreach (var stride in new[] { CrawlRoute.Stride, CrawlRoute.FineStride })
				{
					var best = double.MaxValue;
					var calls = 0;
					var mean = 0.0;
					for (var repeat = 0; repeat < 3; repeat++)
					{
						var worst = Slowest(stride, reachable, out var count, out var meanMs);
						if (worst < best)
						{
							best = worst;
							calls = count;
							mean = meanMs;
						}
					}

					TestContext.Progress.WriteLine($"CRAWL-ROUTE-01 timing PROXY (256x256, 3x3 footprint test through a table, {(reachable ? "reachable goal, 48-cell goal test" : "whole-map unreachable")}): stride {stride}: {calls} calls, slowest call {best:F3} ms, mean {mean:F3} ms (best of 3)");
				}
			}
		}

		// ---- 3. Edges, sources and the goal region ----

		[Test]
		public void TheLatticeOffsetsAreTheCellsWithinTheStepWithTheLinkPenaltyOnTheCost()
		{
			var fine = CrawlRouteSearch.Offsets(1, 4);
			Assert.That(fine.Length, Is.EqualTo(48), "the integer points of a circle of radius 4, without the centre");
			Assert.That(fine.All(o => Math.Sqrt(o.Dx * o.Dx + o.Dy * o.Dy) <= 4), Is.True);

			var coarse = CrawlRouteSearch.Offsets(2, 4);
			Assert.That(coarse.Any(o => o.Dx == 2 && o.Dy == 0), Is.True, "a hop of 4 cells along an axis");
			Assert.That(coarse.Any(o => o.Dx == 2 && o.Dy == 1), Is.False, "sqrt(20) = 4.47 cells is more than the step");
			foreach (var (dx, dy, cost) in coarse)
				Assert.That(cost, Is.EqualTo(Math.Sqrt((dx * 2) * (dx * 2) + (dy * 2) * (dy * 2)) + CrawlRouteSearch.LinkPenaltyCells).Within(1e-9));
		}

		[Test]
		public void TheFirstEdgeFromAnOwnBuildingUsesTheReachAndLaterEdgesTheStep()
		{
			var open = Terrain();

			// Six cells away: one link from the building (the reach), not two (the step).
			var near = Search(CrawlRoute.FineStride, new CPos(10, 20), new CPos(16, 20), 0, open);
			Assert.That(Run(near, 100000, out _), Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(near.Path.Count, Is.EqualTo(1));
			Assert.That(near.Path[0], Is.EqualTo(new CPos(16, 20)));

			// Fourteen cells: 6 (reach) + 4 + 4.
			var far = Search(CrawlRoute.FineStride, new CPos(10, 20), new CPos(24, 20), 0, open);
			Assert.That(Run(far, 100000, out _), Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(far.Path.Count, Is.EqualTo(3));
			Assert.That(Dist(new CPos(10, 20), far.Path[0]), Is.LessThanOrEqualTo(Reach));
			for (var i = 1; i < far.Path.Count; i++)
				Assert.That(Dist(far.Path[i - 1], far.Path[i]), Is.LessThanOrEqualTo(Step));
		}

		[Test]
		public void ASourceSnappedToTheCoarseLatticeStillLeadsToAFirstWaypointInReachOfTheRealBuilding()
		{
			Assert.That(CrawlRouteSearch.SnapSlackCells(1), Is.EqualTo(0));
			Assert.That(CrawlRouteSearch.SnapSlackCells(2), Is.EqualTo(2));
			Assert.That(CrawlRouteSearch.SnapSlackCells(3), Is.EqualTo(3));

			var open = Terrain();
			foreach (var (ox, oy) in new[] { (10, 20), (11, 20), (10, 21), (11, 21) })
			{
				var own = new CPos(ox, oy);
				var search = Search(CrawlRoute.Stride, own, new CPos(40, 20), Reach, open);
				Assert.That(Run(search, CrawlRoute.ExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Found));
				Assert.That(Dist(own, search.Path[0]), Is.LessThanOrEqualTo(Reach), "the first waypoint is in reach of the REAL own cell " + own);

				// So the waypoint rule always finds an attached cell: the route never goes stale at the start (an endless restart).
				var kind = CrawlRoute.Aim(search.Path, new[] { own }, Reach, CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach), out _);
				Assert.That(kind, Is.EqualTo(CrawlRouteAimKind.Aim), "own cell " + own);
			}
		}

		[Test]
		public void ABuildingAlreadyInTheGoalRegionNeedsNoPath()
		{
			var search = Search(CrawlRoute.Stride, new CPos(48, 20), new CPos(50, 20), Reach, Terrain());
			Assert.That(search.Step(10), Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(search.Path, Is.Empty);
			Assert.That(CrawlRoute.Aim(search.Path, new[] { new CPos(48, 20) }, Reach, 4, out _), Is.EqualTo(CrawlRouteAimKind.GoalReached));
		}

		[Test]
		public void NoOwnBuildingMeansNoPath()
		{
			var search = new CrawlRouteSearch(CrawlRoute.Stride, Step, Reach, new CPos(50, 20), Reach, Array.Empty<CPos>(), Terrain());
			Assert.That(search.Verdict, Is.EqualTo(CrawlRouteVerdict.Unreachable));
		}

		[Test]
		public void TheGoalRegionIsTheFieldsOwnCellsWhenTheyAreGiven()
		{
			// The goal field is a thin strip at x 50..51 (a river bank): only a node within reach of one of its cells counts, not any node near the field's centre.
			var strip = new[] { new CPos(50, 10), new CPos(50, 11), new CPos(51, 10), new CPos(51, 11) };
			var reachSq = Reach * Reach;
			bool InGoal(CPos c) => strip.Any(s => (s.X - c.X) * (s.X - c.X) + (s.Y - c.Y) * (s.Y - c.Y) <= reachSq);

			var search = Search(CrawlRoute.Stride, new CPos(10, 20), new CPos(50, 10), 12, Terrain(), InGoal);
			Assert.That(Run(search, CrawlRoute.ExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(InGoal(search.Path[search.Path.Count - 1]), Is.True);
		}

		// ---- 4. The waypoint rule ----

		[Test]
		public void TheAimIsTheFarthestWaypointInReachWhileNothingIsBuiltNearIt()
		{
			var path = new[] { new CPos(15, 20), new CPos(19, 20), new CPos(23, 20) };
			Assert.That(CrawlRoute.Aim(path, new[] { new CPos(10, 20) }, Reach, 4, out var aim), Is.EqualTo(CrawlRouteAimKind.Aim));
			Assert.That(aim, Is.EqualTo(new CPos(15, 20)), "only the first waypoint is in reach (5 cells), the second is 9 away");
		}

		[Test]
		public void TheAimMovesOnOnceTheWaypointIsBuiltNear()
		{
			var path = new[] { new CPos(14, 20), new CPos(18, 20), new CPos(22, 20) };

			// A link within the cover of the first waypoint: the next one is the aim.
			Assert.That(CrawlRoute.Aim(path, new[] { new CPos(10, 20) }, Reach, 4, out var aim), Is.EqualTo(CrawlRouteAimKind.Aim));
			Assert.That(aim, Is.EqualTo(new CPos(18, 20)));

			Assert.That(CrawlRoute.Aim(path, new[] { new CPos(10, 20), new CPos(14, 20) }, Reach, 4, out aim), Is.EqualTo(CrawlRouteAimKind.Aim));
			Assert.That(aim, Is.EqualTo(new CPos(22, 20)), "the farthest attached waypoint is built, so the one after it");
		}

		[Test]
		public void TheRouteIsReachedWhenTheLastWaypointIsBuilt()
		{
			var path = new[] { new CPos(14, 20), new CPos(18, 20), new CPos(22, 20) };
			Assert.That(CrawlRoute.Aim(path, new[] { new CPos(22, 20) }, Reach, 4, out _), Is.EqualTo(CrawlRouteAimKind.GoalReached));
			Assert.That(CrawlRoute.Aim(Array.Empty<CPos>(), new[] { new CPos(22, 20) }, Reach, 4, out _), Is.EqualTo(CrawlRouteAimKind.GoalReached));
		}

		[Test]
		public void AFrontierThatLeftTheRouteIsStale()
		{
			var path = new[] { new CPos(14, 20), new CPos(18, 20), new CPos(22, 20) };
			Assert.That(CrawlRoute.Aim(path, new[] { new CPos(50, 50) }, Reach, 4, out _), Is.EqualTo(CrawlRouteAimKind.Stale));
		}

		[Test]
		public void TheCoverIsALinkStepNeverMoreThanTheReach()
		{
			Assert.That(CrawlRoute.CoverCells(2, 4, 6), Is.EqualTo(4));
			Assert.That(CrawlRoute.CoverCells(1, 1, 6), Is.EqualTo(2));
			Assert.That(CrawlRoute.CoverCells(2, 9, 6), Is.EqualTo(6));
		}

		[Test]
		public void AClimbingRouteAlongTheCliffMakesProgressLinkByLink()
		{
			// Walk the whole cliff route with a model of the placement search: each link is the buildable cell within the reach of an own cell that is nearest the aim, and it must be strictly nearer the aim than every own cell
			// (the base builder's forward rule: no forward cell parks the field). The route must end in GoalReached, every aim must be a path cell, and the chain must never go stale or stall.
			var terrain = Terrain((28, 0, 35, 45));
			var start = new CPos(10, 20);
			var goal = new CPos(50, 20);
			var search = Search(CrawlRoute.Stride, start, goal, Reach, terrain);
			Assert.That(Run(search, CrawlRoute.ExpansionsPerCall, out _), Is.EqualTo(CrawlRouteVerdict.Found));
			var path = search.Path;

			var own = new List<CPos> { start };
			var cover = CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach);
			var reached = false;
			for (var link = 0; link < 100 && !reached; link++)
			{
				var kind = CrawlRoute.Aim(path, own, Reach, cover, out var aim);
				Assert.That(kind, Is.Not.EqualTo(CrawlRouteAimKind.Stale), "the route never goes stale while links are placed along it");
				if (kind == CrawlRouteAimKind.GoalReached)
				{
					reached = true;
					break;
				}

				Assert.That(path.Contains(aim), Is.True, "the aim is a waypoint of the route");
				own.Add(Place(terrain, own, aim));
			}

			Assert.That(reached, Is.True, "the chain reaches the field by going around the cliff");
			Assert.That(own.Count, Is.LessThan(60), "and in a plausible number of links");
			Assert.That(own.Where(c => c.X >= 28 && c.X <= 35).All(c => c.Y >= 46), Is.True, "no link was ever placed on the cliff");
			Assert.That(own.Any(c => c.Y >= 46), Is.True, "the chain went down to the gap");
		}

		// The placement search as the crawl sees it: a buildable cell within the reach of an own cell, as near the aim as possible, and strictly nearer than every own cell is.
		static CPos Place(Func<CPos, bool> terrain, List<CPos> own, CPos aim)
		{
			CPos? best = null;
			var bestD = double.MaxValue;
			var nearestOwn = own.Min(o => Dist(o, aim));
			foreach (var o in own)
				for (var dy = -Reach; dy <= Reach; dy++)
					for (var dx = -Reach; dx <= Reach; dx++)
					{
						if (dx * dx + dy * dy > Reach * Reach)
							continue;

						var c = new CPos(o.X + dx, o.Y + dy);
						if (!terrain(c) || own.Contains(c))
							continue;

						var d = Dist(c, aim);
						if (d < bestD)
						{
							bestD = d;
							best = c;
						}
					}

			Assert.That(best.HasValue && bestD < nearestOwn, Is.True, "a forward cell exists for the aim " + aim);
			return best.Value;
		}

		// ---- 5. Wiring in the planner ----

		[Test]
		public void TheRowIsOffInCodeAndNeedsTheCommittedGoal()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().CrawlRoute, Is.False, "off in code, armed in ai.yaml");
			Assert.That(AblationIds.CrawlRoute, Is.EqualTo("crawl_route"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_route"), "the dev ablation switch can name the row");
			Assert.That(Route(), Does.Contain("bool CrawlRouteOn => Info.CrawlRoute && CrawlGoalCommitOn && !ablateCrawlRoute.Off(player, AblationIds.CrawlRoute);"));
		}

		[Test]
		public void TheRouteStepSitsAfterTheStraightEdgeAndBeforeEveryGateAndClaim()
		{
			var planner = Planner();
			var update = Section(planner, "void UpdateCrawlWant(", "void UpdateExpansionRefineryDefence(");
			var edge = update.IndexOf("crawlTargetEdge = LinkTargetEdge(fields, Target.Value, buildingTiles);", StringComparison.Ordinal);
			var route = update.IndexOf("if (ApplyCrawlRoute(buildingTiles, link.Info))\n\t\t\t{\n\t\t\t\tfrontSafety.ResetCorridor();\n\t\t\t\treturn;\n\t\t\t}", StringComparison.Ordinal);
			var power = update.IndexOf("var mandatoryPower = ", StringComparison.Ordinal);
			var allowance = update.IndexOf("crawlAllowance.ForTarget(", StringComparison.Ordinal);
			Assert.That(edge, Is.GreaterThanOrEqualTo(0));
			Assert.That(route, Is.GreaterThan(edge), "the straight edge is the fallback the route replaces");
			Assert.That(power, Is.GreaterThan(route));
			Assert.That(allowance, Is.GreaterThan(route), "nothing is charged to the allowance and no link is claimed while the route is searching or has no path");
			Assert.That(update.Split("ApplyCrawlRoute(", StringSplitOptions.None).Length - 1, Is.EqualTo(1));
		}

		[Test]
		public void ARowThatIsOffOrAFieldInReachOfTheBuiltRouteKeepsTheStraightEdge()
		{
			var route = Route();
			var apply = Section(route, "bool ApplyCrawlRoute(", "// A parked goal starts a fresh search");
			Assert.That(apply, Does.Contain("if (!CrawlRouteOn || Target is not FieldScore goal)\n\t\t\t\treturn false;"), "row off: nothing changes");
			Assert.That(apply, Does.Contain("if (result == CrawlRouteResult.Aim)\n\t\t\t{\n\t\t\t\tcrawlTargetEdge = aim;\n\t\t\t\treturn false;\n\t\t\t}"), "a waypoint replaces the aim and the plan goes on");
			Assert.That(apply, Does.Contain("if (result == CrawlRouteResult.Straight)\n\t\t\t\treturn false;"), "in reach of the built route: the straight edge stands");
		}

		[Test]
		public void NoPathParksTheGoalAndLogsItNeverAStraightAim()
		{
			var apply = Section(Route(), "bool ApplyCrawlRoute(", "// A parked goal starts a fresh search");
			Assert.That(apply, Does.Contain("crawlParkedUntil[goal.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;"), "parked for the same ticks as a field with no forward cell");
			Assert.That(apply, Does.Contain("ForgetCrawlRoute();"), "the search is dropped: the frontier will have moved when the park ends");
			Assert.That(apply, Does.Contain("var reason = \"route_searching\";"));
			Assert.That(apply, Does.Contain("if (result == CrawlRouteResult.NoPath)\n\t\t\t{\n\t\t\t\treason = \"no_buildable_path\";"));
			Assert.That(apply, Does.Contain("if (result == CrawlRouteResult.NoFrontier)\n\t\t\t\treason = \"route_no_frontier\";"));
			Assert.That(apply, Does.Contain("crawlTargetEdge = null;\n\t\t\treturn true;"), "no aim and no link: the plan ends");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(apply, @"RecordCrawlRefusal\(").Count, Is.EqualTo(1));

			// The park is the one the rest of the crawl reads: a parked goal is not admitted, so the commit releases it as unreachable at the next pick (and logs the release).
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlGoal.cs"), Does.Contain("(crawlParkedUntil.TryGetValue(index, out var crawlUntil) && world.WorldTick < crawlUntil)"));
		}

		[Test]
		public void TheCoarseSearchIsFollowedByOneFineSearchBeforeTheGoalIsCalledUnreachable()
		{
			var aim = Section(Route(), "CrawlRouteResult CrawlRouteAim(", "/// <summary>\n\t\t/// The crawl_route step");
			Assert.That(aim, Does.Contain("crawlRouteStride = CrawlRoute.Stride;\n\t\t\t\tStartCrawlRoute(goal, buildingTiles, bi);"), "a new goal starts coarse");
			Assert.That(aim, Does.Contain("var verdict = StepCrawlRoute(goal.Index);"), "every call is one bounded slice");
			var slice = Section(Route(), "CrawlRouteVerdict StepCrawlRoute(int goalIndex)", "double crawlRouteMaxCallMs;");
			Assert.That(slice, Does.Contain("crawlRouteSearch.Step(CrawlRoute.Budget(crawlRouteStride), CrawlRoute.TerrainTestsPerCall, CrawlRoute.LookupsPerCall)"), "bounded by the node, terrain-test and lookup budgets");
			Assert.That(slice, Does.Contain("if (world.WorldTick > 10)\n\t\t\t\tcrawlRouteMaxCallMs = Math.Max(crawlRouteMaxCallMs, ms);"), "the DEV maximum counts ticks after 10 only (PERF RULE)");
			Assert.That(slice, Does.Contain("lookups={crawlRouteSearch.LastCallLookups}"));
			Assert.That(slice, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tvar begin = System.Diagnostics.Stopwatch.GetTimestamp();\n#endif"), "the timer exists in the DEV build only");
			Assert.That(slice, Does.Contain("Log.Write(\"debug\", $\"CRAWL-ROUTE-01 player="), "one debug line per call, with the milliseconds");
			Assert.That(slice, Does.Contain("over_5ms={(ms >= 5.0 && world.WorldTick > 10)}"), "ticks 0-10 are excluded from the gate");
			Assert.That(aim, Does.Contain("if (crawlRouteStride > CrawlRoute.FineStride)\n\t\t\t\t{\n\t\t\t\t\tcrawlRouteStride = CrawlRoute.FineStride;\n\t\t\t\t\tStartCrawlRoute(goal, buildingTiles, bi);"));
			Assert.That(aim, Does.Contain("RecordCrawlRoute(\"no_path\", goal.Index, null);\n\t\t\t\treturn CrawlRouteResult.NoPath;"), "no path only after the fine search");
			Assert.That(aim, Does.Contain("CrawlRoute.CoverCells(crawlRouteStride, Info.LinkStepCells, Info.ReachCells)"));
			Assert.That(Route(), Does.Contain("crawlRouteStride = CrawlRoute.Stride;\n\t\t\tcrawlRouteBuilding = null;"), "a forgotten route starts coarse again");
		}

		[Test]
		public void TheStartOfASearchAndTheWaypointRuleAreTimedInTheDevBuildOnly()
		{
			// Orchestrator note on L2 ee7c670b4: the goal-region sample (the start) and the waypoint rule are not search slices; their cost is read from the DEV log too, with the same rule for ticks 0-10.
			var route = Route();
			var helper = Section(route, "void LogCrawlRouteWork(", "#endif");
			Assert.That(helper, Does.Contain("if (world.WorldTick > 10)\n\t\t\t\tcrawlRouteMaxCallMs = Math.Max(crawlRouteMaxCallMs, ms);"), "the DEV maximum counts ticks after 10 only (PERF RULE)");
			Assert.That(helper, Does.Contain("work={work}"));
			Assert.That(helper, Does.Contain("over_5ms={(ms >= 5.0 && world.WorldTick > 10)}"));

			Assert.That(route, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tvar startBegin = System.Diagnostics.Stopwatch.GetTimestamp();\n#endif"), "the start timer exists in the DEV build only");
			Assert.That(route, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tLogCrawlRouteWork(\"start\", goal.Index, startBegin);\n#endif"));
			Assert.That(route, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tvar aimBegin = System.Diagnostics.Stopwatch.GetTimestamp();\n#endif"), "the waypoint timer exists in the DEV build only");
			Assert.That(route, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tLogCrawlRouteWork(\"aim\", goal.Index, aimBegin, crawlRouteAimScan.LastCallLookups);\n#endif"));
		}

		[Test]
		public void TheTerrainTestIsTheEnginesStaticPlacementRuleOfTheBaseBuilder()
		{
			var builder = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var theirs = Section(builder, "bool StaticallyPlaceable(CPos cell, BuildingInfo bi)", "return true;");
			var ours = Section(Route(), "bool CrawlRouteCellBuildable(CPos cell, BuildingInfo bi)", "return true;");

			foreach (var line in new[]
			{
				"foreach (var t in bi.Tiles(cell))",
				"if (!world.Map.Contains(t) || world.Map.Ramp[t] != 0)",
				"var accepted = bi.TerrainTypes.Contains(world.Map.GetTerrainInfo(t).Type);",
				"if (bi.SecondaryTerrainTypes.Count != 0)",
				"accepted ^= bi.SecondaryTerrainTypes.Contains(world.Map.GetTerrainInfo(cell).Type);",
				"if (!accepted)",
			})
			{
				Assert.That(theirs, Does.Contain(line), "base builder: " + line);
				Assert.That(ours, Does.Contain(line), "route: " + line);
			}

			Assert.That(ours, Does.Not.Contain("CanPlaceBuilding"), "what stands on a cell now (trees, units) is not terrain: it moves, a cliff does not");
		}

		[Test]
		public void TheSearchIsOneBoundedSliceANeverAWholeTraversalInOneTick()
		{
			var route = Route();
			Assert.That(System.Text.RegularExpressions.Regex.Matches(route, @"crawlRouteSearch\.Step\(").Count, Is.EqualTo(1), "one search Step call, with the per-lattice budget");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(route, @"crawlRouteAimScan\.Step\(").Count, Is.EqualTo(1), "one waypoint scan Step call, with what is left of the lookup budget");
			Assert.That(route, Does.Not.Contain("Step(int.MaxValue"), "never an unbounded step");

			var pure = Source("mods/Cameo/Traits/BotModules/CrawlRoute.cs");
			Assert.That(pure, Does.Not.Contain("world."), "the search is world-free: the terrain test is a delegate");
			Assert.That(pure, Does.Contain("var offsets = sources.Contains(key) ? reachOffsets : stepOffsets;"));
			Assert.That(pure, Does.Contain("if (nodes.TryGetValue(nk, out var other) && other.Closed)"));
		}

		[Test]
		public void TheDecisionRowIsObservationOnlyAndWrittenOncePerChange()
		{
			var route = Route();
			var record = Section(route, "void RecordCrawlRoute(", "\n\t\t}\n\t}\n}");
			Assert.That(record, Does.Contain("if (!CrawlDecisionLogOn)\n\t\t\t\treturn;"));
			Assert.That(record, Does.Contain("if (key == crawlRouteLogKey)\n\t\t\t\treturn;"));
			Assert.That(record, Does.Contain(".Str(\"decision\", \"crawl_route\")"));
			Assert.That(record, Does.Not.Contain("CrawlRouteOn"), "the log reads the state, it never decides");
		}

		[Test]
		public void ARestartOrARefinementTakesItsFirstSliceAtTheNextPlanSoAPlanRunsOneSliceAtMost()
		{
			var aim = Section(Route(), "CrawlRouteResult CrawlRouteAim(", "/// <summary>\n\t\t/// The crawl_route step");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(aim, @"StepCrawlRoute\(").Count, Is.EqualTo(1), "one search slice per plan");
			Assert.That(aim, Does.Not.Contain("for (var attempt"), "no retry loop: a stale route used to run two slices in one plan");
			Assert.That(aim, Does.Contain("RecordCrawlRoute(\"restart\", goal.Index, null);\n\t\t\tStartCrawlRoute(goal, buildingTiles, bi);\n\t\t\treturn CrawlRouteResult.Searching;"));
			Assert.That(aim, Does.Contain("RecordCrawlRoute(\"refine\", goal.Index, null);\n\t\t\t\t\treturn CrawlRouteResult.Searching;"));
		}

		[Test]
		public void NoFrontierEndsThePlanAndNeverFallsBackToTheStraightAim()
		{
			var route = Route();
			var aim = Section(route, "CrawlRouteResult CrawlRouteAim(", "/// <summary>\n\t\t/// The crawl_route step");
			Assert.That(aim, Does.Contain("if (bi == null || buildingTiles == null || buildingTiles.Count == 0)\n\t\t\t{\n\t\t\t\tRecordCrawlRoute(\"no_frontier\", goal.Index, null);\n\t\t\t\treturn CrawlRouteResult.NoFrontier;\n\t\t\t}"));

			// Only Aim and Straight (the field in reach of the built route) let the plan go on; NoFrontier ends it like Searching does.
			var apply = Section(route, "bool ApplyCrawlRoute(", "// A parked goal starts a fresh search");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(apply, @"return false;").Count, Is.EqualTo(3), "row off, Aim, Straight: nothing else continues the plan");
			Assert.That(apply, Does.Contain("reason = \"route_no_frontier\";"));
		}

		[Test]
		public void TheStartOfASearchIsBoundedAndNeverASortOfTheOwnCells()
		{
			var start = Section(Route(), "void StartCrawlRoute(", "// One bounded slice of the search");
			Assert.That(start, Does.Not.Contain("OrderBy"), "no sort of the own cells or of the fields on a start or a restart");
			Assert.That(start, Does.Contain("CrawlRoute.NearestCells(buildingTiles, goal.Center, CrawlRoute.MaxStartCells)"));
			Assert.That(start, Does.Contain("CrawlRoute.Thin(field.Cells, CrawlRoute.MaxGoalCells)"), "the goal-region test reads at most 48 cells of the field");
			var routeSource = Source("mods/Cameo/Traits/BotModules/CrawlRoute.cs");
			var scanClass = routeSource.Substring(routeSource.IndexOf("public sealed class CrawlRouteAimScan", StringComparison.Ordinal));
			Assert.That(scanClass, Does.Contain("CrawlRoute.NearRoute(this.path, ownCells, radius)"), "the waypoint rule reads the own cells near the route only");
			Assert.That(scanClass, Does.Not.Contain("Thin("), "an own cell is never dropped: it can be the one that attaches a path cell (Code Monkey, L2 ee7c670b4)");
			Assert.That(routeSource, Does.Not.Contain("MaxAimOwnCells"), "no thinning constant for the own cells any more");
			Assert.That(CrawlRoute.MaxStartCells, Is.EqualTo(64));
			Assert.That(CrawlRoute.MaxGoalCells, Is.EqualTo(48));
		}

		[Test]
		public void TheNearestCellsAreTheFirstOnesOfAFullSortWithoutSortingEverything()
		{
			var cells = new List<CPos>();
			for (var x = 0; x < 40; x++)
				for (var y = 0; y < 25; y++)
					cells.Add(new CPos(x, y));

			// A scrambled order: the result must not depend on the order of the input, ties included.
			var scrambled = cells.OrderBy(c => (c.X * 31 + c.Y * 17) % 97).ThenBy(c => c.Y).ToList();
			var to = new CPos(20, 10);
			var expected = cells.OrderBy(c => (c.X - to.X) * (c.X - to.X) + (c.Y - to.Y) * (c.Y - to.Y)).ThenBy(c => c.X).ThenBy(c => c.Y).Take(64).ToList();

			Assert.That(CrawlRoute.NearestCells(scrambled, to, 64).SequenceEqual(expected), Is.True);
			Assert.That(CrawlRoute.NearestCells(cells, to, 64).SequenceEqual(expected), Is.True);
			Assert.That(CrawlRoute.NearestCells(cells.Take(10).ToList(), to, 64), Has.Count.EqualTo(10), "fewer cells than asked: all of them");
			Assert.That(CrawlRoute.NearestCells(Array.Empty<CPos>(), to, 64), Is.Empty);
			Assert.That(CrawlRoute.NearestCells(cells, to, 0), Is.Empty);
		}

		[Test]
		public void ThinKeepsAnEvenSampleOfAtMostTheLimitAndAShortListAsItIs()
		{
			var cells = Enumerable.Range(0, 1000).Select(i => new CPos(i, 0)).ToList();
			var thin = CrawlRoute.Thin(cells, 48);
			Assert.That(thin.Count, Is.LessThanOrEqualTo(48));
			Assert.That(thin.Count, Is.GreaterThan(24), "an even sample, not a stub");
			Assert.That(thin[0], Is.EqualTo(cells[0]));
			Assert.That(thin.Zip(thin.Skip(1), (a, b) => b.X - a.X).Distinct().Count(), Is.EqualTo(1), "evenly spaced");

			var few = cells.Take(10).ToList();
			Assert.That(ReferenceEquals(CrawlRoute.Thin(few, 48), few), Is.True);
		}

		[Test]
		public void TheWaypointRuleIgnoresAFarBaseAndStaysRightWhenAHugeBaseIsRead()
		{
			var path = Enumerable.Range(0, 20).Select(i => new CPos(14 + 4 * i, 20)).ToList();
			var cover = CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach);

			// 40000 cells nowhere near the route, and a solid block along its start: the far cells change nothing.
			var own = new List<CPos>();
			for (var x = 0; x < 200; x++)
				for (var y = 100; y < 300; y++)
					own.Add(new CPos(x, y));

			for (var x = 0; x <= 18; x++)
				for (var y = 14; y <= 26; y++)
					own.Add(new CPos(x, y));

			Assert.That(CrawlRoute.Aim(path, own, Reach, cover, out var aim), Is.EqualTo(CrawlRouteAimKind.Aim));
			Assert.That(aim, Is.EqualTo(new CPos(26, 20)), "waypoint 2 (22,20) is attached and built, so the next one");

			// A base so dense along the whole route that over 512 cells are read: all of them are used and the route is found built to its end.
			var dense = new List<CPos>();
			for (var x = 0; x <= 100; x++)
				for (var y = 14; y <= 26; y++)
					dense.Add(new CPos(x, y));

			Assert.That(dense.Count, Is.GreaterThan(512));
			Assert.That(CrawlRoute.Aim(path, dense, Reach, cover, out _), Is.EqualTo(CrawlRouteAimKind.GoalReached));
		}

		[Test]
		public void AnOwnCellThatAttachesAPathCellIsNeverDroppedWhenTheBaseIsHuge()
		{
			// The L-shaped route: down the x = 10 column from y = 10 to y = 50, then along y = 50 to x = 50, a waypoint every 4 cells.
			var path = new List<CPos>();
			for (var y = 10; y <= 50; y += 4)
				path.Add(new CPos(10, y));

			for (var x = 14; x <= 50; x += 4)
				path.Add(new CPos(x, 50));

			// 702 own cells in a block INSIDE the route's bounding box but out of everyone's reach (20+ cells from the column, 10+ from the row), and ONE cell that attaches the start of the route. It is the second own cell: an even
			// thinning of 703 cells to 512 keeps every second one and would drop it, and the route would be called Stale although the bot has built right next to it.
			var attacher = new CPos(10, 12);
			var own = new List<CPos> { new CPos(30, 14), attacher };
			for (var x = 30; x <= 55; x++)
				for (var y = 14; y <= 40; y++)
					if (x != 30 || y != 14)
						own.Add(new CPos(x, y));

			Assert.That(own.Count, Is.GreaterThan(512));
			Assert.That(own[1], Is.EqualTo(attacher));
			Assert.That(CrawlRoute.Thin(own, 512), Does.Not.Contain(attacher), "the premise: the earlier even thinning of this base would have lost the one attaching cell");

			var cover = CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach);
			Assert.That(CrawlRoute.Aim(path, own, Reach, cover, out var aim), Is.EqualTo(CrawlRouteAimKind.Aim), "not Stale: the attaching cell counts although the base is huge");

			// (10,18) is the farthest path cell within 6 of (10,12) and (10,12) is 6 from it, farther than the cover distance: the waypoint is that cell itself.
			Assert.That(aim, Is.EqualTo(new CPos(10, 18)));

			// Without the attaching cell nothing is attached at all: the route really is Stale then.
			own.RemoveAt(1);
			Assert.That(CrawlRoute.Aim(path, own, Reach, cover, out _), Is.EqualTo(CrawlRouteAimKind.Stale));
		}

		[Test]
		public void TheWaypointScanWalksBackwardsAndStopsAtTheFirstAttachedCell()
		{
			// 300 waypoints and the own cells touch the LAST one only: the scan reads that one path cell (at most CellCost probes), not all 300.
			var path = Enumerable.Range(0, 300).Select(i => new CPos(10 + 4 * i, 20)).ToList();
			var cover = CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach);
			var scan = new CrawlRouteAimScan(path, new[] { path[299] }, Reach, cover);
			Assert.That(scan.Step(int.MaxValue, out var kind, out _), Is.True);
			Assert.That(kind, Is.EqualTo(CrawlRouteAimKind.GoalReached), "the last cell is attached and built: the route is built to its end");
			Assert.That(scan.Lookups, Is.LessThanOrEqualTo(scan.CellCost), "one path cell read, the first from the goal end");

			// The same route attached only at its start is read cell by cell from the end down to it, and gives the same waypoint as the plain rule.
			var atStart = new[] { path[0] };
			Assert.That(CrawlRoute.Aim(path, atStart, Reach, cover, out var aim), Is.EqualTo(ReferenceAim(path, atStart, Reach, cover, out var expected)));
			Assert.That(aim, Is.EqualTo(expected));
		}

		[Test]
		public void ABudgetBelowOnePathCellReadsNothingAndTheScanResumesWhereItStopped()
		{
			var path = Enumerable.Range(0, 40).Select(i => new CPos(10 + 4 * i, 20)).ToList();
			var cover = CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach);
			var own = new[] { path[0] };
			var scan = new CrawlRouteAimScan(path, own, Reach, cover);

			Assert.That(scan.Step(scan.CellCost - 1, out _, out _), Is.False, "no path cell fits the budget: nothing is read, never a forced cell over the budget");
			Assert.That(scan.LastCallLookups, Is.EqualTo(0));
			Assert.That(scan.Done, Is.False);

			// Two path cells per call: the scan keeps its place and ends with the plain rule's answer.
			var calls = 0;
			bool done;
			CrawlRouteAimKind kind;
			CPos aim;
			do
			{
				done = scan.Step(2 * scan.CellCost, out kind, out aim);
				calls++;
				Assert.That(scan.LastCallLookups, Is.LessThanOrEqualTo(2 * scan.CellCost));
				Assert.That(calls, Is.LessThan(100));
			}
			while (!done);

			Assert.That(calls, Is.GreaterThan(5), "40 path cells, two per call");
			Assert.That(kind, Is.EqualTo(ReferenceAim(path, own, Reach, cover, out var expected)));
			Assert.That(aim, Is.EqualTo(expected));

			// A finished scan keeps answering the same without reading again.
			var lookups = scan.Lookups;
			Assert.That(scan.Step(0, out var again, out var againAim), Is.True);
			Assert.That((again, againAim), Is.EqualTo((kind, aim)));
			Assert.That(scan.Lookups, Is.EqualTo(lookups));
		}

		[Test]
		public void ALongRouteOnALargeBaseStaysWithinTheLookupBudgetOfEachCallAndGivesTheReferenceWaypoint()
		{
			// 320 waypoints in a sawtooth (y 10, 20, 30, 40 repeating), and a block of 1023 own cells at their start: only the first ten path cells are attached, so the scan reads some 310 unattached cells before it
			// finds the farthest attached one: about 35000 probes, more than the 24000 of one plan, so it takes a few calls.
			var path = Enumerable.Range(0, 320).Select(i => new CPos(10 + 4 * i, 10 + 10 * (i % 4))).ToList();
			var own = new List<CPos>();
			for (var x = 8; x <= 40; x++)
				for (var y = 10; y <= 40; y++)
					own.Add(new CPos(x, y));

			Assert.That(own.Count, Is.GreaterThan(512), "a large base, all of it inside the route's box");
			var cover = CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach);
			var scan = new CrawlRouteAimScan(path, own, Reach, cover);
			var calls = 0;
			bool done;
			CrawlRouteAimKind kind;
			CPos aim;
			do
			{
				done = scan.Step(CrawlRoute.LookupsPerCall, out kind, out aim);
				calls++;
				Assert.That(scan.LastCallLookups, Is.LessThanOrEqualTo(CrawlRoute.LookupsPerCall), $"call {calls} stays within the per-call lookup budget");
				Assert.That(calls, Is.LessThan(50));
			}
			while (!done);

			Assert.That(calls, Is.GreaterThan(1), "this route does not fit one call: the scan is resumed");
			Assert.That(scan.Lookups, Is.GreaterThan(CrawlRoute.LookupsPerCall));

			var expectedKind = ReferenceAim(path, own, Reach, cover, out var expected);
			Assert.That(kind, Is.EqualTo(expectedKind));
			Assert.That(aim, Is.EqualTo(expected), "the same waypoint index as the plain all-cells rule");
		}

		[Test]
		public void TheWaypointScanGetsWhatIsLeftOfThePlansLookupBudgetAndTheLastAimStandsWhileItRuns()
		{
			var route = Route();
			var aim = Section(route, "CrawlRouteResult CrawlRouteAim(", "/// <summary>\n\t\t/// The crawl_route step");
			Assert.That(aim, Does.Contain("crawlRouteAimScan.Step(Math.Max(0, CrawlRoute.LookupsPerCall - crawlRouteSearch.LastCallLookups), out var kind, out aim)"), "the scan takes what the search slice left of the same 24000 lookups");
			Assert.That(aim, Does.Contain("if (crawlRouteLastAim is CPos previous)\n\t\t\t\t{\n\t\t\t\t\taim = previous;"), "while a scan runs the aim of the last finished scan stands");
			Assert.That(aim, Does.Contain("RecordCrawlRoute(\"aim_scanning\", goal.Index, null);\n\t\t\t\treturn CrawlRouteResult.Searching;"), "no finished scan yet: no link is wanted this plan, never a straight aim");
			Assert.That(aim, Does.Contain("crawlRouteAimScan = null;\n\t\t\tcrawlRouteLastAim = kind == CrawlRouteAimKind.Aim ? (CPos?)aim : null;"), "a finished scan is dropped, the next plan reads the own cells of that plan");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(route, @"crawlRouteAimScan = null;\n\t\t\tcrawlRouteLastAim = null;").Count, Is.EqualTo(2), "a new search and a forgotten route both drop the scan and the kept aim");

			var scanClass = Source("mods/Cameo/Traits/BotModules/CrawlRoute.cs");
			scanClass = scanClass.Substring(scanClass.IndexOf("public sealed class CrawlRouteAimScan", StringComparison.Ordinal));
			Assert.That(scanClass, Does.Contain("cursor = this.path.Count - 1;"), "the scan starts at the goal end");
			Assert.That(scanClass, Does.Contain("cursor--;"), "and walks backwards");
			Assert.That(scanClass, Does.Contain("if ((long)LastCallLookups + cost > maxLookups)\n\t\t\t\t\t\tbreak;"), "the budget is checked BEFORE a path cell is read, with the most it can cost");
		}

		[Test]
		public void TheWaypointRuleIsTheUnthinnedRuleForManyRandomLayoutsIncludingHugeBases()
		{
			var random = new Random(20261209);
			var cover = CrawlRoute.CoverCells(CrawlRoute.Stride, Step, Reach);
			var huge = 0;
			var routed = 0;
			for (var layout = 0; layout < 120; layout++)
			{
				var path = new List<CPos>();
				var cursor = new CPos(random.Next(10, 30), random.Next(10, 30));
				var length = random.Next(3, 24);
				for (var i = 0; i < length; i++)
				{
					path.Add(cursor);
					cursor = new CPos(Math.Max(0, cursor.X + random.Next(-4, 5)), Math.Max(0, cursor.Y + random.Next(-4, 5)));
				}

				// Every third layout is a big base packed around the route, the others anything from nothing to a small base in and around it.
				var bigBase = layout % 3 == 0;
				var span = bigBase ? 30 : 50;
				var count = bigBase ? random.Next(1000, 2500) : random.Next(0, 200);
				var own = new List<CPos>();
				for (var i = 0; i < count; i++)
					own.Add(new CPos(random.Next(0, span), random.Next(0, span)));

				// The cells the waypoint rule reads: those inside the route's box grown by the reach.
				var minX = path.Min(p => p.X) - Reach;
				var maxX = path.Max(p => p.X) + Reach;
				var minY = path.Min(p => p.Y) - Reach;
				var maxY = path.Max(p => p.Y) + Reach;
				if (own.Count(c => c.X >= minX && c.X <= maxX && c.Y >= minY && c.Y <= maxY) > 512)
					huge++;

				var kind = CrawlRoute.Aim(path, own, Reach, cover, out var aim);
				var expectedKind = ReferenceAim(path, own, Reach, cover, out var expectedAim);
				Assert.That(kind, Is.EqualTo(expectedKind), $"layout {layout}: {own.Count} own cells");
				Assert.That(aim, Is.EqualTo(expectedAim), $"layout {layout}: {own.Count} own cells");
				if (kind != CrawlRouteAimKind.Stale)
					routed++;
			}

			Assert.That(huge, Is.GreaterThanOrEqualTo(15), "the layouts really include bases over the old thinning limit after the box filter");
			Assert.That(routed, Is.GreaterThanOrEqualTo(60), "most layouts attach the route, so the waypoint (not only Stale) is compared");
		}

		// The waypoint rule written the plain way: every own cell, no bounding box, no thinning, no set. The rule the code must equal.
		static CrawlRouteAimKind ReferenceAim(IReadOnlyList<CPos> path, IReadOnlyList<CPos> own, int reach, int cover, out CPos aim)
		{
			aim = default;
			if (path.Count == 0)
				return CrawlRouteAimKind.GoalReached;

			var attached = -1;
			var attachedNearest = long.MaxValue;
			for (var i = 0; i < path.Count; i++)
			{
				var nearest = long.MaxValue;
				foreach (var c in own)
				{
					long dx = c.X - path[i].X;
					long dy = c.Y - path[i].Y;
					nearest = Math.Min(nearest, dx * dx + dy * dy);
				}

				if (nearest <= (long)reach * reach)
				{
					attached = i;
					attachedNearest = nearest;
				}
			}

			if (attached < 0)
				return CrawlRouteAimKind.Stale;

			if (attachedNearest > (long)cover * cover)
			{
				aim = path[attached];
				return CrawlRouteAimKind.Aim;
			}

			if (attached + 1 >= path.Count)
				return CrawlRouteAimKind.GoalReached;

			aim = path[attached + 1];
			return CrawlRouteAimKind.Aim;
		}

		// ---- 6. Registration ----

		[Test]
		public void TheRowIsArmedInTheGenericYamlAndHasItsSwitchGroupAndEffectClass()
		{
			var ai = Source("packaging/ai.yaml").Replace("\r\n", "\n");
			Assert.That(ai, Does.Contain("\t\tCrawlRoute: true\n"), "armed for the generic bots");
			Assert.That(ai.IndexOf("\t\tCrawlRoute: true\n", StringComparison.Ordinal), Is.GreaterThan(ai.IndexOf("\t\tCrawlGoalCommit: true\n", StringComparison.Ordinal)), "after the goal commit it needs");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_route:"), "the group");
			Assert.That(switches, Does.Contain("\n  crawl_route: capability"), "the effect class");
			Assert.That(switches, Does.Contain("      CrawlRoute: true"));

			var needs = Section(switches, "\nneeds:\n", "\neffect_classes:");
			Assert.That(needs, Does.Contain("\n  crawl_route: [crawl_goal_commit]"), "the co-arm dependency the applier enforces: CrawlRouteOn needs the committed goal");
		}
	}
}
