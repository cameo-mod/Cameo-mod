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

		/// <summary>The cost of the found route in cells: the edge lengths plus one cell per link. Infinity until the search has found a path (and for an unreachable goal). Read only; L2b scores the legs of the rolling route with it.</summary>
		public double RouteCost { get; private set; } = double.PositiveInfinity;

		/// <summary>The links the found route needs: one per path cell, none before a path is found and none when an own building is already in the goal region. Read only.</summary>
		public int Links => path?.Count ?? 0;

		/// <summary>Nodes expanded over all Step calls.</summary>
		public int Expansions { get; private set; }

		/// <summary>Terrain tests made over all Step calls (each cell is tested once).</summary>
		public int TerrainTests { get; private set; }

		/// <summary>Terrain tests made by the last Step call: the work that dominates a call, since a test reads a whole building footprint of the map.</summary>
		public int LastCallTests { get; private set; }

		/// <summary>Nodes expanded by the last Step call.</summary>
		public int LastCallExpansions { get; private set; }

		/// <summary>Neighbour lookups made by the last Step call (each expanded node costs the offsets of its kind): the bound on the dictionary work of a call.</summary>
		public int LastCallLookups { get; private set; }

		int callLookups;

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
		/// Expands nodes until one of three budgets would be exceeded, and at least one node per call. <paramref name="maxExpansions"/> bounds the nodes, <paramref name="maxTerrainTests"/> the cells tested for the terrain
		/// (a test reads a whole building footprint) and <paramref name="maxLookups"/> the neighbour lookups (every node costs its offset count: the long first edge of a source costs more than a step). The test and lookup
		/// budgets are checked BEFORE a node is expanded, assuming every neighbour is a new cell, so a call never exceeds them (except by the one forced node of a budget smaller than a node). Searching = call again;
		/// Found and Unreachable are final. The budget bounds the cost of a call, never the path: slicing a search any way gives the same path.
		/// </summary>
		public CrawlRouteVerdict Step(int maxExpansions, int maxTerrainTests = int.MaxValue, int maxLookups = int.MaxValue)
		{
			var expansionsBefore = Expansions;
			var testsBefore = TerrainTests;
			callLookups = 0;
			var result = Advance(maxExpansions, maxTerrainTests, maxLookups, testsBefore);
			LastCallExpansions = Expansions - expansionsBefore;
			LastCallTests = TerrainTests - testsBefore;
			LastCallLookups = callLookups;
			return result;
		}

		CrawlRouteVerdict Advance(int maxExpansions, int maxTerrainTests, int maxLookups, int testsBefore)
		{
			if (verdict != CrawlRouteVerdict.Searching)
				return verdict;

			var done = 0;
			while (open.Count > 0 && done < Math.Max(1, maxExpansions))
			{
				open.TryPeek(out var key, out _);
				var node = nodes[key];
				if (node.Closed)
				{
					open.Dequeue();
					continue;
				}

				var offsets = sources.Contains(key) ? reachOffsets : stepOffsets;
				if (done > 0 && (callLookups + offsets.Length > maxLookups || TerrainTests - testsBefore + offsets.Length > maxTerrainTests))
					break;

				open.Dequeue();
				node.Closed = true;
				done++;
				Expansions++;
				callLookups += offsets.Length;

				var cell = CellOf(key);
				if (InGoal(cell))
				{
					RouteCost = node.G;
					path = Build(key);
					verdict = CrawlRouteVerdict.Found;
					return verdict;
				}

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
		/// <summary>The nodes the coarse search expands per call (a dozen neighbours each): 2000 x 12 = 24000 lookups, the lookup budget below.</summary>
		public const int ExpansionsPerCall = 2000;

		/// <summary>The nodes the fine search expands per call (48 neighbours each): 500 x 48 = 24000 lookups. A source node costs its longer first edge (112 offsets on the fine lattice) against the lookup budget, so 64 sources cannot push a call past it.</summary>
		public const int FineExpansionsPerCall = 500;

		/// <summary>
		/// The neighbour lookups one call may make, counted per expanded node by the offsets of its kind and checked before the node is expanded: a call never exceeds it (the one node a call always expands aside). Every
		/// lookup is a dictionary read, and at most one cell test and one queue insert.
		/// </summary>
		public const int LookupsPerCall = 24000;

		/// <summary>
		/// The terrain tests one call may make, checked before a node is expanded on the assumption that every neighbour is a new cell. A test reads every tile of a building footprint of the map, about a microsecond, so this
		/// bounds the terrain work of a call to under a millisecond however many new cells a node opens.
		/// </summary>
		public const int TerrainTestsPerCall = 600;

		/// <summary>The lattice spacing in cells of the first search.</summary>
		public const int Stride = 2;

		/// <summary>
		/// The lattice spacing of the second search, run only when the coarse one finds no path: a wall one cell thicker than the link step can be hopped from an odd cell to an odd cell and not from an even one, so the coarse
		/// lattice can miss a path a link could take. Every cell is a node here.
		/// </summary>
		public const int FineStride = 1;

		/// <summary>Most own cells a search starts from (the ones nearest the goal): the search stays bounded however large the base.</summary>
		public const int MaxStartCells = 64;

		/// <summary>Most resource cells of the goal field the goal-region test reads per node (an even sample of the field): the test is run only by nodes near the goal, each at most once, and costs at most this many distance checks.</summary>
		public const int MaxGoalCells = 48;

		/// <summary>
		/// The goal region of a field for a search: the radius around its centre (the reach plus the field's own extent) and the per-node test, an even sample of at most <see cref="MaxGoalCells"/> cells of the field each
		/// within the reach of a node, so the region is never over-claimed. A field with no cells has no per-node test (null): the radius alone decides. Pure; the legs of the rolling route (L2b) build their goal region with
		/// it, the committed goal's start (L2) builds the same region inline.
		/// </summary>
		public static Func<CPos, bool> GoalRegion(IReadOnlyList<CPos> fieldCells, CPos center, int reachCells, out int radiusCells)
		{
			var reach = Math.Max(1, reachCells);
			radiusCells = reach;
			if (fieldCells == null || fieldCells.Count == 0)
				return null;

			var extent = 0;
			foreach (var c in fieldCells)
				extent = Math.Max(extent, (c - center).Length);

			radiusCells = reach + extent;
			var sample = Thin(fieldCells, MaxGoalCells);
			var reachSq = (long)reach * reach;
			return cell =>
			{
				foreach (var c in sample)
					if ((long)(c - cell).LengthSquared <= reachSq)
						return true;

				return false;
			};
		}

		/// <summary>The least budget a search slice is started with: one node costs at most its offset count (the 112 reach offsets of a source on the fine lattice), so a slice with this much left never goes over it.</summary>
		public const int MinSliceLookups = 256;

		/// <summary>The least terrain-test budget a search slice is started with: a node tests at most its offset count of new cells (112 for a source on the fine lattice), so a slice with this much left never goes over it.</summary>
		public const int MinSliceTests = 128;

		/// <summary>The expansions of one call for a lattice spacing.</summary>
		public static int Budget(int stride) => stride <= FineStride ? FineExpansionsPerCall : ExpansionsPerCall;

		/// <summary>How near an own cell must be to a path cell for the path cell to count as built: a link step, never more than the reach.</summary>
		public static int CoverCells(int stride, int linkStepCells, int reachCells) => Math.Min(Math.Max(1, reachCells), Math.Max(stride + 1, linkStepCells));

		/// <summary>An even sample of at most <paramref name="max"/> cells (every k-th, in order); the list itself when it is short enough. Deterministic.</summary>
		public static IReadOnlyList<CPos> Thin(IReadOnlyList<CPos> cells, int max)
		{
			if (cells == null || cells.Count <= Math.Max(1, max))
				return cells;

			var every = (cells.Count + Math.Max(1, max) - 1) / Math.Max(1, max);
			var thinned = new List<CPos>(Math.Max(1, max));
			for (var i = 0; i < cells.Count; i += every)
				thinned.Add(cells[i]);

			return thinned;
		}

		/// <summary>The <paramref name="count"/> cells nearest <paramref name="to"/>, nearest first (ties by x then y), in one pass with a bounded heap: no sort of the whole list. Deterministic.</summary>
		public static List<CPos> NearestCells(IReadOnlyList<CPos> cells, CPos to, int count)
		{
			var nearest = new List<CPos>();
			if (cells == null || cells.Count == 0 || count <= 0)
				return nearest;

			// A min-heap on the negated (distance, x, y): the root is the last cell kept in the final order, the one to evict, so the result does not depend on the order of the input.
			var heap = new PriorityQueue<CPos, (long, int, int)>();
			foreach (var cell in cells)
			{
				var key = (-DistanceSq(cell, to), -cell.X, -cell.Y);
				if (heap.Count < count)
				{
					heap.Enqueue(cell, key);
					continue;
				}

				heap.TryPeek(out _, out var last);
				if (key.CompareTo(last) > 0)
				{
					heap.Dequeue();
					heap.Enqueue(cell, key);
				}
			}

			while (heap.Count > 0)
				nearest.Add(heap.Dequeue());

			nearest.Sort((a, b) =>
			{
				var c = DistanceSq(a, to).CompareTo(DistanceSq(b, to));
				if (c != 0)
					return c;

				c = a.X.CompareTo(b.X);
				return c != 0 ? c : a.Y.CompareTo(b.Y);
			});

			return nearest;
		}

		static long DistanceSq(CPos a, CPos b)
		{
			long dx = a.X - b.X;
			long dy = a.Y - b.Y;
			return dx * dx + dy * dy;
		}

		/// <summary>
		/// The next waypoint of the route for the cells the bot owns now, the whole scan in one call and without a budget (see <see cref="CrawlRouteAimScan"/> for the rule and its bounds). For the tests and as the plain
		/// reference of the resumable scan the planner runs.
		/// </summary>
		public static CrawlRouteAimKind Aim(IReadOnlyList<CPos> path, IReadOnlyList<CPos> ownCells, int reachCells, int coverCells, out CPos aim)
		{
			var scan = new CrawlRouteAimScan(path, ownCells, reachCells, coverCells);
			scan.Step(int.MaxValue, out var kind, out aim);
			return kind;
		}

		// The own cells that can be within the radius of a path cell (inside the path's bounding box grown by the radius), as a set of packed (x, y) keys. Never thinned: every one of them can be the cell that attaches a path cell.
		internal static HashSet<long> NearRoute(IReadOnlyList<CPos> path, IReadOnlyList<CPos> ownCells, int radius)
		{
			var near = new HashSet<long>();
			if (ownCells == null || ownCells.Count == 0)
				return near;

			int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
			foreach (var cell in path)
			{
				minX = Math.Min(minX, cell.X);
				minY = Math.Min(minY, cell.Y);
				maxX = Math.Max(maxX, cell.X);
				maxY = Math.Max(maxY, cell.Y);
			}

			foreach (var own in ownCells)
				if (own.X >= minX - radius && own.X <= maxX + radius && own.Y >= minY - radius && own.Y <= maxY + radius)
					near.Add(Key(own.X, own.Y));

			return near;
		}

		// Whether an own cell is within the reach of the path cell (attached), and whether one is within the cover distance (built). Exact: the cells around the path cell are looked up in the set (each lookup is counted in
		// lookups), only the two thresholds are asked, and the scan ends as soon as both are known.
		internal static bool Attaches(HashSet<long> near, CPos cell, int radius, long reachSq, long coverSq, ref int lookups, out bool inCover)
		{
			var inReach = false;
			inCover = false;
			if (near.Count == 0)
				return false;

			for (var dx = -radius; dx <= radius; dx++)
				for (var dy = -radius; dy <= radius; dy++)
				{
					var d = (long)dx * dx + (long)dy * dy;
					if (d > reachSq && d > coverSq)
						continue;

					lookups++;
					if (!near.Contains(Key(cell.X + dx, cell.Y + dy)))
						continue;

					if (d <= reachSq)
						inReach = true;

					if (d <= coverSq)
						inCover = true;

					if (inReach && inCover)
						return true;
				}

			return inReach;
		}

		internal static long Key(int x, int y) => ((long)x << 32) | (uint)y;
	}

	/// <summary>
	/// The waypoint rule of the route, as a resumable scan. A path cell is ATTACHED when an own cell is within the reach of it (a link can be placed there); the waypoint is the farthest attached cell while nothing is built
	/// within the cover distance of it, else the cell after it. No attached cell = Stale. All attached and the last one built = GoalReached. EXACT: no own cell is ever dropped (an earlier version thinned a big base evenly and
	/// could drop the one cell that attaches a path cell). The scan walks the path BACKWARDS from the goal end and stops at the first attached cell, which is the farthest one. Its lookups (one per own-cell set probe) are
	/// counted and each call stops BEFORE a path cell that could take it over its budget (the planner gives it what is left of <see cref="CrawlRoute.LookupsPerCall"/> after the search slice), so a long route on a large base
	/// is read over a few plans and never spikes one (Orchestrator ruling on f03401039): the planner keeps the previous aim in the meantime. A path cell costs at most <see cref="CellCost"/> lookups. The own cells are
	/// read once, when the scan starts (one pass, those inside the route's bounding box grown by the reach, as a set), so a scan that spans plans reads the own cells of its first plan.
	/// </summary>
	public sealed class CrawlRouteAimScan
	{
		readonly IReadOnlyList<CPos> path;
		readonly HashSet<long> near;
		readonly int radius;
		readonly long reachSq;
		readonly long coverSq;
		int cursor;
		CrawlRouteAimKind resultKind = CrawlRouteAimKind.Stale;
		CPos resultAim;

		public CrawlRouteAimScan(IReadOnlyList<CPos> path, IReadOnlyList<CPos> ownCells, int reachCells, int coverCells)
		{
			this.path = path ?? Array.Empty<CPos>();
			radius = Math.Max(Math.Max(0, reachCells), Math.Max(0, coverCells));
			reachSq = (long)reachCells * reachCells;
			coverSq = (long)coverCells * coverCells;
			near = this.path.Count == 0 ? new HashSet<long>() : CrawlRoute.NearRoute(this.path, ownCells, radius);
			cursor = this.path.Count - 1;
		}

		/// <summary>The scan has its result.</summary>
		public bool Done { get; private set; }

		/// <summary>Set probes made over all Step calls.</summary>
		public int Lookups { get; private set; }

		/// <summary>Set probes made by the last Step call: never more than the budget it was given.</summary>
		public int LastCallLookups { get; private set; }

		/// <summary>The most probes one path cell takes: the bound the budget check charges before the cell is read.</summary>
		public int CellCost => (2 * radius + 1) * (2 * radius + 1);

		/// <summary>
		/// Reads path cells from the goal end until the first attached one or until the next cell could take the call over <paramref name="maxLookups"/>. True when the scan is done (kind and aim are its result); false when the
		/// budget ran out first: the state is kept, call again with a new budget. A budget below <see cref="CellCost"/> reads nothing.
		/// </summary>
		public bool Step(int maxLookups, out CrawlRouteAimKind kind, out CPos aim)
		{
			LastCallLookups = 0;
			if (!Done)
			{
				if (path.Count == 0)
					Finish(-1, false);

				var cost = CellCost;
				while (!Done)
				{
					if (cursor < 0)
					{
						Finish(-1, false);
						break;
					}

					if ((long)LastCallLookups + cost > maxLookups)
						break;

					var counted = 0;
					var attached = CrawlRoute.Attaches(near, path[cursor], radius, reachSq, coverSq, ref counted, out var inCover);
					LastCallLookups += counted;
					Lookups += counted;
					if (attached)
						Finish(cursor, inCover);
					else
						cursor--;
				}
			}

			kind = Done ? resultKind : CrawlRouteAimKind.Stale;
			aim = Done ? resultAim : default;
			return Done;
		}

		/// <summary>
		/// CRAWL-LINK-01 F5 (row crawl_link_route_progress): the index on the path of the farthest attached cell when the scan is done (-1 = none attached, or not done). On one path, a higher
		/// index is real route progress, also when a detour takes the aim farther from the goal in a straight line.
		/// </summary>
		public int AttachedIndex { get; private set; } = -1;

		void Finish(int attached, bool built)
		{
			Done = true;
			AttachedIndex = attached;
			if (path.Count == 0)
			{
				resultKind = CrawlRouteAimKind.GoalReached;
				return;
			}

			if (attached < 0)
			{
				resultKind = CrawlRouteAimKind.Stale;
				return;
			}

			if (!built)
			{
				resultKind = CrawlRouteAimKind.Aim;
				resultAim = path[attached];
				return;
			}

			if (attached + 1 >= path.Count)
			{
				resultKind = CrawlRouteAimKind.GoalReached;
				return;
			}

			resultKind = CrawlRouteAimKind.Aim;
			resultAim = path[attached + 1];
		}
	}
}
