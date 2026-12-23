#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>G-REF-2: the owner's answer for one field. Pending = no finished scan yet; None = every candidate tested, none legal; Placeable = at least one legal flush cell.</summary>
	public enum RefineryFlushVerdict { Pending, None, Placeable }

	/// <summary>G-REF-2: what the in-reach park does with the owner's verdict.</summary>
	public enum RefineryFlushPark { Continue, ParkPlaceable, ParkTouching }

	/// <summary>G-REF-2: one statically legal flush cell of a field: its top-left, its gap to the field (0 or 1) and whether only the fallback spacing allows it.</summary>
	public readonly struct RefineryFlushCell
	{
		public readonly CPos TopLeft;
		public readonly int Gap;
		public readonly bool FallbackOnly;

		public RefineryFlushCell(CPos topLeft, int gap, bool fallbackOnly)
		{
			TopLeft = topLeft;
			Gap = gap;
			FallbackOnly = fallbackOnly;
		}
	}

	/// <summary>
	/// G-REF-2 (M1-b of CONSOLIDATION_MASTER_PLAN_01; G_REF_2_DESIGN_02 e57af5aa, Fable PASS 0a4182fa): the ONE owner of "can a refinery sit flush to this field".
	/// The claim filter, the in-reach park and the law placer read it, so the three can no longer disagree (CRAWL_REGRESS_01_RCA_02 FX1).
	///
	/// Per field it keeps the STATIC result of every candidate top-left: the placement chain with moving actors ignored (BaseBuilderQueueEvalCA.RefineryFlushStaticTest),
	/// so a harvester on the flush ring never flips the verdict. The placer re-tests the one cell it uses with the full chain at that tick (the NOW test).
	/// Results are recomputed only when the static world changes (a building, wall, husk or tree added or removed near the cell, a refinery anywhere, the field's cells or
	/// the near frontier), never on a timer. Readers see the last finished verdict while a rescan runs.
	///
	/// Fog (Fable C4): the static test reads ActorMap and BuildingInfluence, including enemy structures under fog. The placer's CanPlaceBuilding already reads the same
	/// cells, so nothing new is learned here; a later fog audit should treat both alike.
	///
	/// World-free: the caller supplies the domain inputs and the per-cell test, so stepping, budget, invalidation and the readers are unit-tested.
	///
	/// One refinery type at a time (Fable N4): two queues asking for different types in turn reset the cache on each switch, and both then read Pending (the old scan).
	/// </summary>
	public sealed class RefineryFlushSites
	{
		/// <summary>Candidates kept per field, nearest the frontier first (design 02 K2).</summary>
		public const int MaxCandidates = 192;

		/// <summary>Static tests per replan, shared by every field (the FartherCellsPerCall precedent).</summary>
		public const int ChecksPerReplan = 48;

		/// <summary>
		/// Prepare rebuilds per replan (G-REF-2 defect (2), the owner's fixed perf budget): a field whose cells or near frontier changed keeps its last verdict until a later
		/// replan has budget for its zones and candidates. Readers never see a half-built field: Prepare and Step run together, or not at all.
		/// </summary>
		public const int PreparesPerReplan = 1;

		/// <summary>Changed cells kept between replans; more = every field rescans (a mass change is rare and the rescan is budgeted anyway).</summary>
		public const int MaxChangedCells = 256;

		public const byte Untested = 0;
		public const byte Illegal = 1;
		public const byte LegalGap0 = 2;
		public const byte LegalGap1 = 3;
		public const byte FallbackGap0 = 4;
		public const byte FallbackGap1 = 5;

		/// <summary>The stored result of a test: gap 0 or 1 is legal (with its spacing tier), anything else is illegal.</summary>
		public static byte Encode(int gap, bool fallbackOnly) =>
			gap == 0 || gap == 1 ? (byte)(LegalGap0 + gap + (fallbackOnly ? 2 : 0)) : Illegal;

		public static bool IsLegal(byte result) => result >= LegalGap0 && result <= FallbackGap1;

		public static int GapOf(byte result) => (result - LegalGap0) & 1;

		public static bool FallbackOf(byte result) => result >= FallbackGap0;

		sealed class Entry
		{
			public long CellsKey = long.MinValue;
			public long FrontierKey = long.MinValue;
			public HashSet<CPos> Zone0;
			public HashSet<CPos> Zone1;
			public readonly List<CPos> Candidates = new();
			public readonly Dictionary<CPos, byte> Results = new();
			public int Untested;
			public bool Capped;
			public bool HasFinished;
			public RefineryFlushVerdict Finished;
			public bool FinishedCapped;
			public int FinishedCandidates;
			public int ReplansWithoutVerdict;
			public int Rescans;
			public int LastSeenReplan;
		}

		readonly Dictionary<long, Entry> entries = new();
		readonly List<CVec> footprint = new();
		CVec footprintMin;
		CVec footprintMax;
		int footprintExtent;
		int replan;

		/// <summary>REFINERY-FIRST-01 (row ref_flush_empty_01), set by the planner at each pass: a finished None of a field with no candidate at all is no proof and reads Pending.</summary>
		public bool EmptyIsPending;

		/// <summary>True = this finished verdict comes from an empty candidate list: nothing was tested, so nothing was proven. `candidates` = the list size when the scan finished.</summary>
		public static bool EmptyNone(bool on, RefineryFlushVerdict finished, int candidates) => on && finished == RefineryFlushVerdict.None && candidates == 0;

		/// <summary>The refinery type the cache was built for. A different type drops every entry (the footprint and the docks differ).</summary>
		public string RefineryType { get; private set; }

		public int EntryCount => entries.Count;

		public int FootprintExtent => footprintExtent;

		/// <summary>The type and its footprint offsets from the top-left. Returns true when the cache was reset.</summary>
		public bool UseType(string type, IEnumerable<CVec> footprintOffsets)
		{
			if (type == RefineryType)
				return false;

			entries.Clear();
			RefineryType = type;
			footprint.Clear();
			footprint.AddRange(footprintOffsets);
			var minX = 0;
			var minY = 0;
			var maxX = 0;
			var maxY = 0;
			foreach (var o in footprint)
			{
				minX = Math.Min(minX, o.X);
				minY = Math.Min(minY, o.Y);
				maxX = Math.Max(maxX, o.X);
				maxY = Math.Max(maxY, o.Y);
			}

			footprintMin = new CVec(minX, minY);
			footprintMax = new CVec(maxX, maxY);
			footprintExtent = Math.Max(Math.Max(-minX, -minY), Math.Max(maxX, maxY));
			return true;
		}

		/// <summary>Called once at the start of every replan: entries no reader asked for in 8 replans are dropped (fields come and go).</summary>
		public void BeginReplan()
		{
			replan++;
			List<long> stale = null;
			foreach (var kv in entries)
				if (replan - kv.Value.LastSeenReplan > 8)
					(stale ??= new List<long>()).Add(kv.Key);

			if (stale != null)
				foreach (var k in stale)
					entries.Remove(k);
		}

		/// <summary>
		/// Keep the entry of field `key` current: a change of its cells (`cellsKey`) rebuilds the zones and drops every result (the gaps move); a change of the near frontier
		/// (`frontierKey`) rebuilds the candidate list, and the results of candidates that stay survive. Returns true when the candidates were rebuilt.
		/// </summary>
		public bool Prepare(long key, IReadOnlyCollection<CPos> fieldCells, long cellsKey, IReadOnlyList<CPos> nearTiles, long frontierKey, int adjacent)
		{
			if (!entries.TryGetValue(key, out var e))
				entries[key] = e = new Entry();

			e.LastSeenReplan = replan;
			if (e.CellsKey == cellsKey && e.FrontierKey == frontierKey)
				return false;

			if (e.CellsKey != cellsKey)
			{
				e.Zone0 = Dilate(fieldCells);
				e.Zone1 = Dilate(e.Zone0);
				e.Zone1.ExceptWith(e.Zone0);
				e.Results.Clear();
				e.CellsKey = cellsKey;
			}

			e.FrontierKey = frontierKey;
			var domain = Domain(e.Zone0, e.Zone1, footprint, footprintMin, footprintMax, nearTiles, adjacent, MaxCandidates, out e.Capped);
			e.Candidates.Clear();
			e.Candidates.AddRange(domain);

			// Results of cells that left the domain are dropped; the rest survive (incremental rescan).
			var keep = new HashSet<CPos>(e.Candidates);
			List<CPos> drop = null;
			foreach (var c in e.Results.Keys)
				if (!keep.Contains(c))
					(drop ??= new List<CPos>()).Add(c);

			if (drop != null)
				foreach (var c in drop)
					e.Results.Remove(c);

			e.Untested = 0;
			foreach (var c in e.Candidates)
				if (!e.Results.ContainsKey(c))
					e.Untested++;

			if (e.Untested > 0)
				e.Rescans++;

			return true;
		}

		/// <summary>A deferred field (its rebuild waits for budget) is still in use: it keeps its entry and its last verdict past the 8-replan drop.</summary>
		public void Touch(long key)
		{
			if (entries.TryGetValue(key, out var e))
				e.LastSeenReplan = replan;
		}

		/// <summary>True when Prepare would rebuild field `key`: no entry yet, or a changed cells or near-frontier key.</summary>
		public bool WouldRebuild(long key, long cellsKey, long frontierKey) =>
			!entries.TryGetValue(key, out var e) || e.CellsKey != cellsKey || e.FrontierKey != frontierKey;

		/// <summary>The zones of a prepared field, for the per-cell test (gap 0 = on or beside a field cell, gap 1 = the next ring).</summary>
		public bool Zones(long key, out IReadOnlyCollection<CPos> zone0, out IReadOnlyCollection<CPos> zone1)
		{
			if (entries.TryGetValue(key, out var e) && e.Zone0 != null)
			{
				zone0 = e.Zone0;
				zone1 = e.Zone1;
				return true;
			}

			zone0 = null;
			zone1 = null;
			return false;
		}

		/// <summary>
		/// Test up to `budget` untested candidates of field `key`, nearest the frontier first; returns the tests used. When nothing is left untested the verdict is
		/// finished: Placeable with any legal result, else None (capped when the domain was cut at <see cref="MaxCandidates"/>).
		/// </summary>
		public int Step(long key, Func<CPos, byte> test, int budget)
		{
			if (!entries.TryGetValue(key, out var e))
				return 0;

			var used = 0;
			if (e.Untested > 0)
			{
				foreach (var c in e.Candidates)
				{
					if (used >= budget)
						break;

					if (e.Results.ContainsKey(c))
						continue;

					e.Results[c] = test(c);
					e.Untested--;
					used++;
				}
			}

			if (e.Untested == 0)
			{
				var placeable = false;
				foreach (var c in e.Candidates)
					if (e.Results.TryGetValue(c, out var r) && IsLegal(r))
					{
						placeable = true;
						break;
					}

				e.HasFinished = true;
				e.Finished = placeable ? RefineryFlushVerdict.Placeable : RefineryFlushVerdict.None;
				e.FinishedCapped = e.Capped;
				e.FinishedCandidates = e.Candidates.Count;
				e.ReplansWithoutVerdict = 0;
			}
			else if (!e.HasFinished)
				e.ReplansWithoutVerdict++;

			return used;
		}

		/// <summary>True while field `key` has untested candidates.</summary>
		public bool NeedsTests(long key) => entries.TryGetValue(key, out var e) && e.Untested > 0;

		/// <summary>
		/// A static change at `changed` cells: every candidate whose footprint plus `readRadius` reaches one of them is re-tested. More than
		/// <see cref="MaxChangedCells"/> cells = <see cref="InvalidateAll"/>.
		/// </summary>
		public void Invalidate(IReadOnlyList<CPos> changed, int readRadius)
		{
			if (changed.Count == 0)
				return;

			if (changed.Count > MaxChangedCells)
			{
				InvalidateAll();
				return;
			}

			var reach = readRadius + footprintExtent;
			foreach (var e in entries.Values)
			{
				var any = false;
				foreach (var c in e.Candidates)
				{
					if (!e.Results.ContainsKey(c))
						continue;

					foreach (var x in changed)
					{
						if (Math.Max(Math.Abs(x.X - c.X), Math.Abs(x.Y - c.Y)) > reach)
							continue;

						e.Results.Remove(c);
						e.Untested++;
						any = true;
						break;
					}
				}

				if (any)
					e.Rescans++;
			}
		}

		/// <summary>Every field rescans (a refinery appeared or vanished: the spacing tier and the zone cap may have moved anywhere).</summary>
		public void InvalidateAll()
		{
			foreach (var e in entries.Values)
			{
				if (e.Results.Count == 0)
					continue;

				e.Results.Clear();
				e.Untested = e.Candidates.Count;
				e.Rescans++;
			}
		}

		/// <summary>The placer's NOW test failed on a statically legal cell: re-test it statically next replan (a real change flips it; traffic does not).</summary>
		public void InvalidateCell(long key, CPos cell)
		{
			if (entries.TryGetValue(key, out var e) && e.Results.Remove(cell))
				e.Untested++;
		}

		/// <summary>The last finished verdict of field `key` (Pending before the first finished scan).</summary>
		public RefineryFlushVerdict Verdict(long key, out bool capped)
		{
			if (entries.TryGetValue(key, out var e) && e.HasFinished && !EmptyNone(EmptyIsPending, e.Finished, e.FinishedCandidates))
			{
				capped = e.Finished == RefineryFlushVerdict.None && e.FinishedCapped;
				return e.Finished;
			}

			capped = false;
			return RefineryFlushVerdict.Pending;
		}

		/// <summary>The statically legal cells of field `key` known now (added to `into`).</summary>
		public void LegalCells(long key, List<RefineryFlushCell> into)
		{
			if (!entries.TryGetValue(key, out var e))
				return;

			foreach (var c in e.Candidates)
				if (e.Results.TryGetValue(c, out var r) && IsLegal(r))
					into.Add(new RefineryFlushCell(c, GapOf(r), FallbackOf(r)));
		}

		/// <summary>DEV / N2: candidates, tested, replans without a verdict, rescans.</summary>
		public (int Candidates, int Tested, int ReplansWithoutVerdict, int Rescans) Stats(long key) =>
			entries.TryGetValue(key, out var e) ? (e.Candidates.Count, e.Candidates.Count - e.Untested, e.ReplansWithoutVerdict, e.Rescans) : (0, 0, 0, 0);

		/// <summary>
		/// The Chebyshev distance from each cell to the nearest tile, exact up to `reach` (the adjacency). A cell beyond `reach` from every tile is outside the grid or reads
		/// Unreached; Domain keeps only distances within `reach`, so BoxNearest equals BoxDistance for every candidate Domain keeps.
		/// </summary>
		sealed class NearDistance
		{
			const int Unreached = int.MaxValue;
			readonly int minX;
			readonly int minY;
			readonly int width;
			readonly int height;
			readonly int[] dist;

			// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
			[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
			public NearDistance(IReadOnlyList<CPos> tiles, int reach)
			{
				if (tiles.Count == 0 || reach < 0)
				{
					dist = Array.Empty<int>();
					return;
				}

				var lx = int.MaxValue;
				var ly = int.MaxValue;
				var hx = int.MinValue;
				var hy = int.MinValue;
				foreach (var t in tiles)
				{
					lx = Math.Min(lx, t.X);
					ly = Math.Min(ly, t.Y);
					hx = Math.Max(hx, t.X);
					hy = Math.Max(hy, t.Y);
				}

				minX = lx - reach;
				minY = ly - reach;
				width = hx - lx + 1 + 2 * reach;
				height = hy - ly + 1 + 2 * reach;
				dist = new int[width * height];
				for (var i = 0; i < dist.Length; i++)
					dist[i] = Unreached;

				var queue = new Queue<int>();
				foreach (var t in tiles)
				{
					var i = (t.Y - minY) * width + (t.X - minX);
					if (dist[i] != 0)
					{
						dist[i] = 0;
						queue.Enqueue(i);
					}
				}

				while (queue.Count > 0)
				{
					var i = queue.Dequeue();
					var d = dist[i];
					if (d >= reach)
						continue;

					var x = i % width;
					var y = i / width;
					for (var dy = -1; dy <= 1; dy++)
						for (var dx = -1; dx <= 1; dx++)
						{
							var nx = x + dx;
							var ny = y + dy;
							if (nx < 0 || ny < 0 || nx >= width || ny >= height)
								continue;

							var j = ny * width + nx;
							if (dist[j] != Unreached)
								continue;

							dist[j] = d + 1;
							queue.Enqueue(j);
						}
				}
			}

			/// <summary>The smallest distance of any cell of the box [min, max] (inclusive): the same value as BoxDistance within the reach.</summary>
			public int BoxNearest(CPos min, CPos max)
			{
				var best = Unreached;
				for (var y = min.Y; y <= max.Y; y++)
					for (var x = min.X; x <= max.X; x++)
					{
						var gx = x - minX;
						var gy = y - minY;
						if (gx < 0 || gy < 0 || gx >= width || gy >= height)
							continue;

						var d = dist[gy * width + gx];
						if (d < best)
							best = d;
					}

				return best;
			}
		}

		// ---- pure helpers (tested) ----

		/// <summary>The key of a field in one id space (0 = the planner's field list, 1 = the claim ids when they are zones).</summary>
		public static long Key(int space, int id) => ((long)space << 32) | (uint)id;

		/// <summary>An order-independent key of a cell set.</summary>
		public static long CellsKeyOf(IEnumerable<CPos> cells)
		{
			long sum = 0;
			long xor = 0;
			var count = 0;
			foreach (var c in cells)
			{
				var h = (long)c.X * 73856093L ^ (long)c.Y * 19349663L;
				sum += h;
				xor ^= h * 83492791L;
				count++;
			}

			return sum * 31 + xor + count;
		}

		/// <summary>The cells of `cells` dilated by one Chebyshev ring.</summary>
		public static HashSet<CPos> Dilate(IEnumerable<CPos> cells)
		{
			var result = new HashSet<CPos>();
			foreach (var c in cells)
				for (var dy = -1; dy <= 1; dy++)
					for (var dx = -1; dx <= 1; dx++)
						result.Add(new CPos(c.X + dx, c.Y + dy));

			return result;
		}

		/// <summary>The buildable-area tiles that can matter for a field: inside the field's box grown by `margin` (added to `into`).</summary>
		public static void NearTiles(IReadOnlyCollection<CPos> fieldCells, IReadOnlyList<CPos> buildableTiles, int margin, List<CPos> into)
		{
			if (fieldCells.Count == 0)
				return;

			int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
			foreach (var c in fieldCells)
			{
				minX = Math.Min(minX, c.X);
				minY = Math.Min(minY, c.Y);
				maxX = Math.Max(maxX, c.X);
				maxY = Math.Max(maxY, c.Y);
			}

			foreach (var t in buildableTiles)
				if (t.X >= minX - margin && t.X <= maxX + margin && t.Y >= minY - margin && t.Y <= maxY + margin)
					into.Add(t);
		}

		/// <summary>
		/// The candidate domain of a field: every top-left whose footprint touches the gap-0 or gap-1 zone AND whose footprint box is within `adjacent` (Chebyshev) of a
		/// near buildable-area tile (a superset of IsCloseEnoughToBase, which is the real test). Ordered nearest the frontier, then X, then Y; cut at `cap`.
		/// </summary>
		public static List<CPos> Domain(IReadOnlyCollection<CPos> zone0, IReadOnlyCollection<CPos> zone1, IReadOnlyList<CVec> footprint, CVec footprintMin, CVec footprintMax,
			IReadOnlyList<CPos> nearTiles, int adjacent, int cap, out bool capped)
		{
			capped = false;
			var result = new List<CPos>();
			if (nearTiles.Count == 0 || footprint.Count == 0)
				return result;

			// G-REF-2 defect (2): the box distances come from one grid of the nearest-tile distances (NearDistance), not a scan of every near tile per candidate.
			// Same values as BoxDistance wherever the distance is within Adjacent, the only ones Domain keeps.
			var near = new NearDistance(nearTiles, adjacent);
			var seen = new HashSet<CPos>();
			var scored = new List<(CPos Cell, int Dist)>();
			void Consider(CPos z)
			{
				foreach (var off in footprint)
				{
					var tl = z - off;
					if (!seen.Add(tl))
						continue;

					var d = near.BoxNearest(tl + footprintMin, tl + footprintMax);
					if (d <= adjacent)
						scored.Add((tl, d));
				}
			}

			foreach (var z in zone0)
				Consider(z);
			foreach (var z in zone1)
				Consider(z);

			scored.Sort((a, b) => a.Dist != b.Dist ? a.Dist.CompareTo(b.Dist) : a.Cell.X != b.Cell.X ? a.Cell.X.CompareTo(b.Cell.X) : a.Cell.Y.CompareTo(b.Cell.Y));
			var n = Math.Min(cap, scored.Count);
			capped = scored.Count > cap;
			for (var i = 0; i < n; i++)
				result.Add(scored[i].Cell);

			return result;
		}

		/// <summary>The Chebyshev distance from the box [min, max] to the nearest tile.</summary>
		public static int BoxDistance(CPos min, CPos max, IReadOnlyList<CPos> tiles)
		{
			var best = int.MaxValue;
			foreach (var t in tiles)
			{
				var dx = Math.Max(0, Math.Max(min.X - t.X, t.X - max.X));
				var dy = Math.Max(0, Math.Max(min.Y - t.Y, t.Y - max.Y));
				best = Math.Min(best, Math.Max(dx, dy));
			}

			return best;
		}

		/// <summary>
		/// The placer's order over the legal cells, inside the claim's annulus (squared distance to the anchor at most claimRadius²): full spacing before the fallback
		/// spacing, gap 0 before gap 1 (the REF-DEMAND-01 order of the old scan), then nearest the anchor, then X, then Y.
		/// </summary>
		public static List<RefineryFlushCell> PickOrder(IReadOnlyList<RefineryFlushCell> cells, CPos anchor, int claimRadius)
		{
			var r2 = (long)claimRadius * claimRadius;
			var list = new List<RefineryFlushCell>();
			foreach (var c in cells)
				if ((c.TopLeft - anchor).LengthSquared <= r2)
					list.Add(c);

			list.Sort((a, b) =>
			{
				if (a.FallbackOnly != b.FallbackOnly)
					return a.FallbackOnly ? 1 : -1;
				if (a.Gap != b.Gap)
					return a.Gap.CompareTo(b.Gap);
				var da = (a.TopLeft - anchor).LengthSquared;
				var db = (b.TopLeft - anchor).LengthSquared;
				if (da != db)
					return da.CompareTo(db);
				return a.TopLeft.X != b.TopLeft.X ? a.TopLeft.X.CompareTo(b.TopLeft.X) : a.TopLeft.Y.CompareTo(b.TopLeft.Y);
			});

			return list;
		}

		/// <summary>
		/// The in-reach park (design 01 section 3.2, design 02 K2, Fable C1), for a target whose edge is already within the claim reach: Placeable parks (the claim places the
		/// refinery, no link needed); a proven None parks only when the frontier touches the edge (distSq at most 2: a link cannot make a flush cell, D2); a None that comes
		/// only from the candidate cap, any other None and a Pending field continue to the route and the link want.
		/// </summary>
		public static RefineryFlushPark ParkDecision(RefineryFlushVerdict verdict, bool capped, int frontierSq) =>
			verdict == RefineryFlushVerdict.Placeable ? RefineryFlushPark.ParkPlaceable
			: verdict == RefineryFlushVerdict.None && !capped && frontierSq <= 2 ? RefineryFlushPark.ParkTouching
			: RefineryFlushPark.Continue;

		/// <summary>The claim filter: an anchor whose field has a finished None (capped or not) is not in reach, except a yard handoff field (EXP-REF-TXN keeps its farther tier).</summary>
		public static bool ClaimExcluded(RefineryFlushVerdict verdict, bool handoffField) =>
			verdict == RefineryFlushVerdict.None && !handoffField;

		/// <summary>
		/// The placement-only link carry (FX3): the last admitted link keeps the law placement while the replan admits none, the target is the one it was admitted for, the target
		/// is not parked, the goal is not released and the item is still in an own queue.
		/// </summary>
		public static bool CarryHolds(string lastAdmitted, int admittedTarget, int currentTarget, bool parked, bool goalReleased, bool inFlight) =>
			lastAdmitted != null && admittedTarget >= 0 && admittedTarget == currentTarget && !parked && !goalReleased && inFlight;

		/// <summary>The moving-actor rule of the static test (Fable C2): an occupant blocks unless it can move and is no building. Owner does not matter (enemy and allied units are ignored too).</summary>
		public static bool OccupantBlocksStatic(bool canMove, bool isBuilding) => !canMove || isBuilding;
	}
}
