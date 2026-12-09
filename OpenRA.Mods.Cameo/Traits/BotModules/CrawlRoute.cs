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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public enum CrawlRouteVerdict
	{
		/// <summary>The budget ran out before the search ended; call Step again (the state is kept).</summary>
		Searching,

		/// <summary>A path of buildable cells from the frontier to the goal region exists.</summary>
		Found,

		/// <summary>Every buildable cell reachable from the frontier was explored and none is in the goal region: the goal cannot be crawled to from here.</summary>
		Unreachable,
	}

	public enum CrawlRouteAimKind
	{
		/// <summary>No path cell can be reached from the own buildings any more (the frontier left the route): search again.</summary>
		Stale,

		/// <summary>The route is built up to the goal region: the field is in reach, no waypoint is needed.</summary>
		GoalReached,

		/// <summary>The next waypoint of the route.</summary>
		Aim,
	}

	/// <summary>
	/// CRAWL-LEARN-01 L2 FIELD ROUTE (PLAN_03, triage #4, USER ruling 12-09: "they need to crawl around the cliff"). A crawl is a chain of links, each placed on a buildable cell within a link step of the previous one, so the route to a field
	/// is a PATH OF BUILDABLE CELLS, never a straight aim: a cliff, a river or any other terrain the link cannot stand on that is wider than one link step blocks the straight line and the route goes around it. This is a bounded,
	/// resumable A* over a coarse lattice of cells (every <c>stride</c> cells) whose nodes are the cells the link can be placed on (<c>buildable</c>), where an edge joins two nodes at most <c>step</c> cells apart (<c>reach</c> cells for
	/// the first edge, from an own building). Each Step call expands at most a budget of nodes; the state stays between calls, so a long search never spikes a tick. Pure and world-free (the terrain test is a delegate), for the tests.
	/// </summary>
	public sealed class CrawlRouteSearch
	{
		/// <summary>The cost of one more link on top of the distance, in cells: of two equally long routes the one with fewer links wins.</summary>
		public const double LinkPenaltyCells = 1.0;

		sealed class Node
		{
			public double G;
			public long Parent = -1;
			public bool Closed;
		}

		readonly int stride;
		readonly CPos goal;
		readonly int goalRadius;
		readonly long goalRadiusSq;
		readonly Func<CPos, bool> buildable;
		readonly Func<CPos, bool> inGoal;
		readonly (int Dx, int Dy, double Cost)[] stepOffsets;
		readonly (int Dx, int Dy, double Cost)[] reachOffsets;
		readonly Dictionary<long, Node> nodes = new();
		readonly Dictionary<long, bool> buildableCache = new();
		readonly HashSet<long> sources = new();
		readonly PriorityQueue<long, double> open = new();
		List<CPos> path;
		CrawlRouteVerdict verdict = CrawlRouteVerdict.Searching;

		/// <param name="stride">Lattice spacing in cells (at least 1).</param>
		/// <param name="stepCells">The longest edge between two nodes, in cells: the link step.</param>
		/// <param name="reachCells">The longest first edge from an own building, in cells.</param>
		/// <param name="goal">The goal field's centre.</param>
		/// <param name="goalRadiusCells">A node within this many cells of the goal is in the goal region (the reach plus the extent of the field).</param>
		/// <param name="startCells">The own building cells the route starts from (each snapped to the lattice, duplicates ignored); never tested for buildability.</param>
		/// <param name="buildable">Whether the link can be placed on this cell by the terrain alone (map, ramp, terrain type), never by what stands there now.</param>
		public CrawlRouteSearch(int stride, int stepCells, int reachCells, CPos goal, int goalRadiusCells, IEnumerable<CPos> startCells, Func<CPos, bool> buildable, Func<CPos, bool> inGoal = null)
		{
			this.stride = Math.Max(1, stride);
			this.goal = goal;
			goalRadius = Math.Max(0, goalRadiusCells);
			goalRadiusSq = (long)goalRadius * goalRadius;
			this.buildable = buildable;
			this.inGoal = inGoal;
			stepOffsets = Offsets(this.stride, Math.Max(1, stepCells));

			// A source is snapped down to the lattice, so the own building it stands for may be up to SnapSlackCells away from it: the first edge is shortened by that much, and a first path cell is always within the
			// reach of the real own cell (CrawlRoute.Aim attaches on the real cells; a path that is not attached to them would end in an endless restart).
			reachOffsets = Offsets(this.stride, Math.Max(Math.Max(1, stepCells), reachCells - SnapSlackCells(this.stride)));

			foreach (var cell in startCells)
			{
				var key = KeyOfCell(cell);
				if (!sources.Add(key))
					continue;

				nodes[key] = new Node { G = 0 };
				open.Enqueue(key, Heuristic(CellOf(key)));
			}

			if (open.Count == 0)
				verdict = CrawlRouteVerdict.Unreachable;
		}

		/// <summary>The path of cells from the first node after the frontier to the goal region, empty when an own building is already in the goal region. Valid after Step returned Found.</summary>
		public IReadOnlyList<CPos> Path => path ?? (IReadOnlyList<CPos>)Array.Empty<CPos>();

		/// <summary>Nodes expanded over all Step calls.</summary>
		public int Expansions { get; private set; }

		/// <summary>Terrain tests made over all Step calls (each cell is tested once).</summary>
		public int TerrainTests { get; private set; }

		/// <summary>Terrain tests made by the last Step call: the work that dominates a call, since a test reads a whole building footprint of the map.</summary>
		public int LastCallTests { get; private set; }

		/// <summary>Nodes expanded by the last Step call.</summary>
		public int LastCallExpansions { get; private set; }

		public CrawlRouteVerdict Verdict => verdict;

		/// <summary>The most a cell can be from the lattice node it is snapped to (the diagonal of a stride cell, rounded up). Pure, for the tests.</summary>
		public static int SnapSlackCells(int stride) => (int)Math.Ceiling((Math.Max(1, stride) - 1) * Math.Sqrt(2));

		/// <summary>The offsets of every lattice neighbour at most <paramref name="limitCells"/> cells away (Euclid), with the edge cost in cells plus the link penalty. Pure, for the tests.</summary>
		public static (int Dx, int Dy, double Cost)[] Offsets(int stride, int limitCells)
		{
			var list = new List<(int, int, double)>();
			var radius = Math.Max(1, limitCells / Math.Max(1, stride));
			var limitSq = (long)limitCells * limitCells;
			for (var dy = -radius; dy <= radius; dy++)
				for (var dx = -radius; dx <= radius; dx++)
				{
					if (dx == 0 && dy == 0)
						continue;

					var cellSq = ((long)dx * dx + (long)dy * dy) * stride * stride;
					if (cellSq > limitSq)
						continue;

					list.Add((dx, dy, Math.Sqrt(cellSq) + LinkPenaltyCells));
				}

			return list.ToArray();
		}

		/// <summary>
		/// Expands at most <paramref name="maxExpansions"/> nodes and stops once <paramref name="maxTerrainTests"/> cells have been tested for the terrain (the check is made between two expansions, so a call may overrun it by the
		/// neighbours of one node), at least one node per call. Searching = call again; Found and Unreachable are final. The budget bounds the cost of a call, never the path: slicing a search any way gives the same path.
		/// </summary>
		public CrawlRouteVerdict Step(int maxExpansions, int maxTerrainTests = int.MaxValue)
		{
			var expansionsBefore = Expansions;
			var testsBefore = TerrainTests;
			var result = Advance(maxExpansions, maxTerrainTests, testsBefore);
			LastCallExpansions = Expansions - expansionsBefore;
			LastCallTests = TerrainTests - testsBefore;
			return result;
		}

		CrawlRouteVerdict Advance(int maxExpansions, int maxTerrainTests, int testsBefore)
		{
			if (verdict != CrawlRouteVerdict.Searching)
				return verdict;

			var done = 0;
			while (open.Count > 0 && done < Math.Max(1, maxExpansions) && (done == 0 || TerrainTests - testsBefore < maxTerrainTests))
			{
				open.TryDequeue(out var key, out _);
				var node = nodes[key];
				if (node.Closed)
					continue;

				node.Closed = true;
				done++;
				Expansions++;

				var cell = CellOf(key);
				if (InGoal(cell))
				{
					path = Build(key);
					verdict = CrawlRouteVerdict.Found;
					return verdict;
				}

				var offsets = sources.Contains(key) ? reachOffsets : stepOffsets;
				var lx = (int)(key >> 32);
				var ly = (int)(key & 0xFFFFFFFFL);
				foreach (var (dx, dy, cost) in offsets)
				{
					var nk = Key(lx + dx, ly + dy);
					if (nodes.TryGetValue(nk, out var other) && other.Closed)
						continue;

					var g = node.G + cost;
					if (other != null && g >= other.G)
						continue;

					var nc = CellOf(nk);
					if (!IsBuildable(nk, nc))
						continue;

					if (other == null)
						nodes[nk] = other = new Node();

					other.G = g;
					other.Parent = key;
					open.Enqueue(nk, g + Heuristic(nc));
				}
			}

			if (open.Count == 0)
				verdict = CrawlRouteVerdict.Unreachable;

			return verdict;
		}

		bool InGoal(CPos cell) => DistSq(cell, goal) <= goalRadiusSq && (inGoal == null || inGoal(cell));

		double Heuristic(CPos cell) => Math.Max(0, Math.Sqrt(DistSq(cell, goal)) - goalRadius);

		bool IsBuildable(long key, CPos cell)
		{
			if (buildableCache.TryGetValue(key, out var known))
				return known;

			TerrainTests++;
			return buildableCache[key] = buildable(cell);
		}

		List<CPos> Build(long end)
		{
			var cells = new List<CPos>();
			for (var k = end; k != -1; k = nodes[k].Parent)
			{
				if (sources.Contains(k))
					break;

				cells.Add(CellOf(k));
			}

			cells.Reverse();
			return cells;
		}

		static long DistSq(CPos a, CPos b)
		{
			long dx = a.X - b.X;
			long dy = a.Y - b.Y;
			return dx * dx + dy * dy;
		}

		static long Key(int lx, int ly) => ((long)lx << 32) | (uint)ly;

		long KeyOfCell(CPos cell) => Key(FloorDiv(cell.X, stride), FloorDiv(cell.Y, stride));

		CPos CellOf(long key) => new((int)(key >> 32) * stride, (int)(key & 0xFFFFFFFFL) * stride);

		static int FloorDiv(int value, int by) => value >= 0 ? value / by : -((-value + by - 1) / by);
	}

	public static class CrawlRoute
	{
		/// <summary>The nodes the coarse search expands per call (about a dozen neighbours each): with the cached terrain test a call costs about a millisecond.</summary>
		public const int ExpansionsPerCall = 2000;

		/// <summary>The nodes the fine search expands per call (about fifty neighbours each, so fewer nodes keep a call at the same cost).</summary>
		public const int FineExpansionsPerCall = 500;

		/// <summary>
		/// The terrain tests one call may make before it stops (checked between nodes). A test reads every tile of a building footprint of the map, about a microsecond, so this bounds the cost of a call to under a
		/// millisecond of terrain work however many new cells a node opens; the node budgets above bound the neighbour work.
		/// </summary>
		public const int TerrainTestsPerCall = 600;

		/// <summary>The lattice spacing in cells of the first search.</summary>
		public const int Stride = 2;

		/// <summary>
		/// The lattice spacing of the second search, run only when the coarse one finds no path: a wall one cell thicker than the link step can be hopped from an odd cell to an odd cell and not from an even one, so the coarse
		/// lattice can miss a path a link could take. Every cell is a node here.
		/// </summary>
		public const int FineStride = 1;

		/// <summary>The expansions of one call for a lattice spacing.</summary>
		public static int Budget(int stride) => stride <= FineStride ? FineExpansionsPerCall : ExpansionsPerCall;

		/// <summary>How near an own cell must be to a path cell for the path cell to count as built: a link step, never more than the reach.</summary>
		public static int CoverCells(int stride, int linkStepCells, int reachCells) => Math.Min(Math.Max(1, reachCells), Math.Max(stride + 1, linkStepCells));

		/// <summary>Most own cells a search starts from (the ones nearest the goal): the search stays bounded however large the base.</summary>
		public const int MaxStartCells = 64;

		/// <summary>
		/// The next waypoint of the route for the cells the bot owns now. A path cell is ATTACHED when an own cell is within <paramref name="reachCells"/> of it (a link can be placed there); the waypoint is the farthest
		/// attached cell while nothing is built within <paramref name="coverCells"/> of it, else the cell after it. No attached cell = Stale. All attached and the last one built = GoalReached.
		/// </summary>
		public static CrawlRouteAimKind Aim(IReadOnlyList<CPos> path, IReadOnlyList<CPos> ownCells, int reachCells, int coverCells, out CPos aim)
		{
			aim = default;
			if (path == null || path.Count == 0)
				return CrawlRouteAimKind.GoalReached;

			var reachSq = (long)reachCells * reachCells;
			var coverSq = (long)coverCells * coverCells;
			var attached = -1;
			var attachedNearestSq = long.MaxValue;
			for (var i = 0; i < path.Count; i++)
			{
				var nearest = long.MaxValue;
				foreach (var own in ownCells)
				{
					long dx = own.X - path[i].X;
					long dy = own.Y - path[i].Y;
					var d = dx * dx + dy * dy;
					if (d < nearest)
						nearest = d;
				}

				if (nearest <= reachSq)
				{
					attached = i;
					attachedNearestSq = nearest;
				}
			}

			if (attached < 0)
				return CrawlRouteAimKind.Stale;

			var built = attachedNearestSq <= coverSq;
			if (!built)
			{
				aim = path[attached];
				return CrawlRouteAimKind.Aim;
			}

			if (attached + 1 >= path.Count)
				return CrawlRouteAimKind.GoalReached;

			aim = path[attached + 1];
			return CrawlRouteAimKind.Aim;
		}
	}
}
