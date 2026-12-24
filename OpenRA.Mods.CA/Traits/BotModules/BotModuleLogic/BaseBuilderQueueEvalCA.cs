#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// Architecture review hotspot #5: the pure decision half of
	/// <see cref="BaseBuilderQueueManagerCA"/> — the queue/place gates and the placement
	/// predicates, stateless and World-free so tests drive every branch directly.
	/// World reads, order issuance and LocalRandom draws stay in the manager; every rule
	/// here is a verbatim extraction (identical inputs give the identical decision).
	/// </summary>
	public static class BaseBuilderQueueEvalCA
	{
		/// <summary>Before a first own-faction refinery is queued, a new building-queue spend keeps its live price covered.</summary>
		public static bool FirstRefinerySpendAllowed(bool firstRefineryQueued, bool isRefinery,
			int bank, int cost, int refineryCost) =>
			firstRefineryQueued || isRefinery || (long)bank - Math.Max(0, cost) >= Math.Max(0, refineryCost);

		/// <summary>The hard power floor cannot stop the unqueued first refinery below its actual price.</summary>
		public static bool FirstRefineryPowerFloorExempt(bool firstRefineryQueued, bool isRefinery, int bank, int refineryCost) =>
			!firstRefineryQueued && isRefinery && bank < refineryCost;

		/// <summary>Prefer the first refinery when the bank is below its live price or a selected spend would cross it.</summary>
		public static bool PreferFirstRefinery(int bank, int refineryCost, bool selectedIsRefinery, int selectedCost) =>
			bank < refineryCost || (!selectedIsRefinery && (long)bank - Math.Max(0, selectedCost) < refineryCost);
		/// <summary>
		/// TQ2: a queued item waits when the tick already queued one, or when cash is short —
		/// except refineries (economy first) and the planner's own wants (the crawl link and the
		/// due MCV's prerequisite), which ride at their own cost floor under the law (REF-1 B1/B2).
		/// </summary>
		public static bool BlockedByCash(int cash, int minCashRequirement, bool isRefinery,
			bool plannerWant, int productionCost, bool queuedThisTick, bool starved = false) =>
			queuedThisTick || (cash < minCashRequirement && !isRefinery && !((plannerWant || starved) && cash >= productionCost));

		/// <summary>
		/// Cash-starvation escape: a queue whose wanted item has sat under the cash floor since
		/// <paramref name="blockedSince"/> (-1 = not blocked) for at least <paramref name="starveTicks"/>
		/// rides at its own cost, like the planner's wants. Units spending the bank back under the
		/// floor every sweep would otherwise hold the floor out of reach forever. Pure, integer-only.
		/// </summary>
		public static bool CashStarved(int blockedSince, int now, int starveTicks) =>
			starveTicks > 0 && blockedSince >= 0 && now - blockedSince >= starveTicks;

		/// <summary>
		/// True when the cash floor itself is what holds a wanted item back — the exact floor term of
		/// <see cref="BlockedByCash"/> (refineries and the planner's affordable wants ride past it).
		/// The starvation clock runs only while this holds, so a same-tick queue block or a recovered
		/// bank never counts toward starvation. Pure.
		/// </summary>
		public static bool FloorBlocks(int cash, int minCashRequirement, bool isRefinery, bool plannerWant, int productionCost) =>
			cash < minCashRequirement && !isRefinery && !(plannerWant && cash >= productionCost);

		/// <summary>
		/// A sweep counts toward starvation only when the cash floor is the ONLY veto: it blocks, no sibling queue
		/// already took this tick, and no other (pause / mobile-reserve) veto applies. Pure.
		/// </summary>
		public static bool StarvationEligible(bool floorBlocks, bool ownCostAffordable, bool queuedThisTick, bool nonCashVeto) =>
			floorBlocks && ownCostAffordable && !queuedThisTick && !nonCashVeto;

		/// <summary>
		/// TF-2: the unit side's mobile-production reservation — optional spend (optional defences
		/// and crawl links included) may not push cash below the reserved floor; army-first
		/// essentials ride their own exemption. Pure, for the tests.
		/// </summary>
		public static bool MobileSpendBlocks(int cash, int productionCost, int reserveFloor, bool essential) =>
			!essential && reserveFloor > 0 && cash - productionCost < reserveFloor;

		/// <summary>
		/// TQ3: the placement-type ladder — the planner's crawl want and refinery/fragile rules
		/// classify first, then the defense roll (advisor-approved cells are placed by the caller
		/// and never reach this), then the organic crawl roll. The random draws themselves stay
		/// with the caller so draw order — and with it sim determinism — is unchanged.
		/// </summary>
		public static BuildingType ClassifyPlacement(bool lawLink, bool isRefinery, bool isFragile,
			bool hasAttackBase, bool defenseRollPassed, bool organicCrawlPassed)
		{
			if (lawLink)
				return BuildingType.BaseCrawl;

			if (isRefinery)
				return BuildingType.Refinery;

			if (isFragile)
				return BuildingType.Fragile;

			if (hasAttackBase)
				return defenseRollPassed ? BuildingType.Defense : BuildingType.Building;

			return organicCrawlPassed ? BuildingType.BaseCrawl : BuildingType.Building;
		}

		/// <summary>
		/// TQ3: under the law a crawl placement with no aim holds — the produced building stays
		/// queued (and spends no failure budget) instead of landing on an un-aimed fallback cell
		/// (REF-1 B1, crawl-trace §8).
		/// </summary>
		public static bool CrawlHold(BuildingType type, bool lawActive, bool hasCrawlEdge, bool hasExpansionTarget) =>
			type == BuildingType.BaseCrawl && lawActive && !hasCrawlEdge && !hasExpansionTarget;

		/// <summary>
		/// crawl_advance_only: the own buildable-area tile nearest the aim (the crawl frontier; ties keep enumeration order, the planner's FrontierAnchor rule), or null when there is none.
		/// </summary>
		public static CPos? NearestTile(IReadOnlyList<CPos> tiles, CPos aim)
		{
			if (tiles == null || tiles.Count == 0)
				return null;

			var best = tiles[0];
			var bestSq = (best - aim).LengthSquared;
			for (var i = 1; i < tiles.Count; i++)
			{
				var sq = (tiles[i] - aim).LengthSquared;
				if (sq >= bestSq)
					continue;

				best = tiles[i];
				bestSq = sq;
			}

			return best;
		}

		/// <summary>
		/// crawl_advance_only: a placement advances the crawl when its footprint is strictly closer to the aim than the frontier (the own buildable-area tiles) is. No frontier evidence
		/// (no tiles) = no veto. The measure is the planner's own (building tiles to the aim), so the placement and the want agree.
		/// </summary>
		public static bool AdvancesFrontier(IEnumerable<CPos> placedTiles, IReadOnlyList<CPos> frontierTiles, CPos aim)
		{
			if (frontierTiles == null || frontierTiles.Count == 0)
				return true;

			var frontier = int.MaxValue;
			foreach (var t in frontierTiles)
				frontier = Math.Min(frontier, (t - aim).LengthSquared);

			var placed = int.MaxValue;
			foreach (var t in placedTiles)
				placed = Math.Min(placed, (t - aim).LengthSquared);

			return placed < frontier;
		}

		/// <summary>
		/// crawl_advance_search (CR-013): the smallest squared distance from any frontier tile to the aim (<see cref="int.MaxValue"/> = no frontier evidence).
		/// </summary>
		public static int FrontierDistanceSq(IReadOnlyList<CPos> frontierTiles, CPos aim)
		{
			var frontier = int.MaxValue;
			if (frontierTiles == null)
				return frontier;

			foreach (var t in frontierTiles)
				frontier = Math.Min(frontier, (t - aim).LengthSquared);

			return frontier;
		}

		/// <summary><see cref="AdvancesFrontier"/> against a precomputed <see cref="FrontierDistanceSq"/>: a footprint tile strictly closer to the aim than the frontier. No frontier = no veto.</summary>
		public static bool AdvancesFrontierSq(IEnumerable<CPos> placedTiles, int frontierSq, CPos aim)
		{
			if (frontierSq == int.MaxValue)
				return true;

			foreach (var t in placedTiles)
				if ((t - aim).LengthSquared < frontierSq)
					return true;

			return false;
		}

		/// <summary>
		/// crawl_advance_search: the HARD per-visit budget. Every candidate the search examines (legal or not, counted from the first one it looks at) spends one. A search that runs out of it YIELDS, which is
		/// no verdict: the caller keeps the building queued and resumes from <see cref="CrawlSearchStats.NextIndex"/> on the next visit; the target is parked only on true exhaustion. A perf bound, not a behaviour threshold.
		/// Sized for the 5 ms spike limit: a candidate costs at most one placement test (CanPlaceBuilding over the footprint plus the engine adjacency scan of about (2 * adjacent + size)^2 cells, estimated
		/// 10-30 us, to be confirmed by the DEV "search N us" line), so 128 of them stay under 4 ms; a cell that cannot advance costs well under 1 us once the cause is known.
		/// </summary>
		public const int CrawlSearchBudget = 128;

		/// <summary>
		/// crawl_advance_search: how one visit of the candidate search ended. ONLY <see cref="ProvenExhausted"/> lets the caller park the target (CrawlLinkNoAdvance, 3000 ticks); every other outcome but a found
		/// cell keeps the building queued and the crawl state (stream, cursor, blocked list) alive for the next visit.
		/// </summary>
		public enum CrawlOutcome
		{
			/// <summary>A legal cell whose footprint advances the frontier.</summary>
			Found,

			/// <summary>The per-visit budget ran out before the walk finished: the next visit resumes at the cursor.</summary>
			YieldBudget,

			/// <summary>The walk finished, but cells that can advance were refused for a reason that can lift with no change of the key (a unit on the cell, another queue's building, the gap buffer): not a verdict, they are re-tested on a later visit.</summary>
			TemporarilyBlocked,

			/// <summary>Cells behind the cursor were re-queued (an allied provider tile appeared within reach of them) and the visit's allowance did not cover them all: continue next visit.</summary>
			RevalidationRequired,

			/// <summary>Every cell that can advance was examined and every refusal is static (terrain, ramp, no provider in reach): the only verdict that parks.</summary>
			ProvenExhausted,
		}

		/// <summary>crawl_advance_search: what one candidate search saw (and where a yielded one resumes), for the DEV rejection line, the resume cursor and the tests.</summary>
		public sealed class CrawlSearchStats
		{
			/// <summary>In: the index of the first candidate to examine, the resume cursor of an earlier yield over the same stream generation (0 = a fresh search).</summary>
			public int StartIndex;

			/// <summary>Out: after a yield, the index of the first candidate not yet examined (the stream's size once the walk is over; 0 after a reset pass).</summary>
			public int NextIndex;

			/// <summary>Out: how the visit ended. Only <see cref="CrawlOutcome.ProvenExhausted"/> parks.</summary>
			public CrawlOutcome Outcome = CrawlOutcome.ProvenExhausted;

			/// <summary>Out: no verdict this visit (the budget ran out, or cells are temporarily blocked or await revalidation): the caller keeps the building queued and does NOT park.</summary>
			public bool Yielded => Outcome is CrawlOutcome.YieldBudget or CrawlOutcome.TemporarilyBlocked or CrawlOutcome.RevalidationRequired;

			public int Variant;
			public int Scanned;

			/// <summary>Of <see cref="Scanned"/>, the cells re-tested from the revalidation list (blocked or re-queued ones).</summary>
			public int Revalidated;
			public int Legal;
			public int NonAdvancing;
			public int SkippedNonForward;
			public int RejectedPlace;
			public int RejectedFar;
			public int RejectedGap;

			/// <summary>Size of the preferred (near-base) run of the stream; -1 = the stream is one run.</summary>
			public int Partition = -1;

			/// <summary>How far the search walked the stream, the stream's size and whether this visit reused the cached stream.</summary>
			public int Enumerated;
			public int StreamCells;
			public bool CacheHit;
			public CPos? FirstLegal;
			public string Cause = "none";

			/// <summary>
			/// CRAWL-FIX-E X4 (crawl_search_exhausted_why, log only): the <see cref="RejectedPlace"/> refusals split by their first cause (<see cref="PlaceRefusalClass"/>): an actor or building on the
			/// footprint, terrain or resource the building may not stand on, not adjacent to buildable area, none of those. Written only in a DEV build while the crawl decision log is active (review K1);
			/// a release build and a log-off run leave them 0 and execute no extra query. <see cref="FirstRefusedPlace"/> = the first cell (stream order, nearest the aim) the placement test refused, and
			/// <see cref="GapCells"/> = the building gap of the search, both under the same condition.
			/// </summary>
			public int PlaceActor;
			public int PlaceTerrain;
			public int PlaceArea;
			public int PlaceOther;
			public CPos? FirstRefusedPlace;
			public int GapCells;

			/// <summary>CRAWL FULL COMMIT S1-b (C6, log only): the <see cref="RejectedPlace"/> refusals counted by cause, indexed by <see cref="CrawlRefusedCause"/>. Null unless a DEV build runs with the crawl decision log active.</summary>
			public int[] RefusedCauses;

	#if CAMEO_DEV_LOGGING
			/// <summary>DEV only (an official release has no search counters): the stream's generation and the visits it has had, the whole search's cost, and its cost split by part.</summary>
			public int Generation;
			public int Visits;
			public long OrderingUs;
			public long ElapsedUs;
			public long SortUs;
			public long PartitionUs;
			public long GenerationUs;
			public long KeyCompareUs;
			public long LegalityUs;
			public long RevalidationUs;
	#endif
		}

		/// <summary>
		/// crawl_advance_search: what a generation remembers beyond the cursor, owned by <see cref="CrawlStreamCache"/> (cleared with every new generation). Cells are STREAM INDICES (the stream is fixed for a generation).
		/// <see cref="Blocked"/> = cells that can advance and were refused for a reason that can lift with no key change (bounded at <see cref="BlockedCap"/>: more than that cannot be proven, see <see cref="Overflow"/>).
		/// <see cref="Pending"/> = cells to re-test first on the next visit (blocked ones handed over after the walk, and cells behind the cursor an added allied provider tile may have legalised). <see cref="Walked"/>
		/// = the stream's end was reached once.
		/// </summary>
		public sealed class CrawlSearchState
		{
			public const int BlockedCap = 64;

			public readonly SortedSet<int> Blocked = new();
			public readonly SortedSet<int> Pending = new();
			public bool Walked;

			/// <summary>More cells were blocked than <see cref="BlockedCap"/> holds: exhaustion cannot be proven, the pass is reset instead.</summary>
			public bool Overflow;

			public void AddBlocked(int index)
			{
				if (Blocked.Count >= BlockedCap && !Blocked.Contains(index))
				{
					Overflow = true;
					return;
				}

				Blocked.Add(index);
			}

			/// <summary>The revalidation of the blocked cells is a LATER visit than the one that recorded them.</summary>
			public void MoveBlockedToPending()
			{
				foreach (var index in Blocked)
					Pending.Add(index);

				Blocked.Clear();
			}

			public void Clear()
			{
				Blocked.Clear();
				Pending.Clear();
				Walked = false;
				Overflow = false;
			}
		}

		/// <summary>
		/// crawl_advance_search: the cells near a base tile, the PREFERRED run of the candidate stream (BuildingInfo.IsCloseEnoughToBase accepts a footprint tile within <c>adjacent</c> cells, Chebyshev or circular, of a
		/// tile of an own or allied buildable-area actor). A footprint tile lies at most <paramref name="radius"/> minus adjacent (per-axis) from its origin cell, so the origins within <c>adjacent + reach</c> (Chebyshev) of the
		/// base tiles we know are where the engine usually accepts. It is NOT a completeness claim: a non-Building provider, an unseen allied one or BuildAnywhere can make a cell elsewhere legal, which is why the stream walks the
		/// rest of the cells after this set instead of dropping them (<see cref="PartitionNearFirst"/>). <paramref name="into"/> = a buffer to clear and refill instead of a new set.
		/// </summary>
		// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
		public static HashSet<CPos> NearBaseCells(IEnumerable<CPos> baseTiles, int radius, HashSet<CPos> into = null)
		{
			var near = into ?? new HashSet<CPos>();
			near.Clear();
			foreach (var t in baseTiles)
				for (var dx = -radius; dx <= radius; dx++)
					for (var dy = -radius; dy <= radius; dy++)
						near.Add(new CPos(t.X + dx, t.Y + dy));

			return near;
		}

		/// <summary>The per-axis (Chebyshev) reach of a footprint from its origin cell; <paramref name="tilesAtOrigin"/> is the footprint placed at <paramref name="origin"/>.</summary>
		public static int FootprintReach(IEnumerable<CPos> tilesAtOrigin, CPos origin)
		{
			var reach = 0;
			foreach (var t in tilesAtOrigin)
				reach = Math.Max(reach, Math.Max(Math.Abs(t.X - origin.X), Math.Abs(t.Y - origin.Y)));

			return reach;
		}

		/// <summary>
		/// crawl_advance_search: the provider tiles that can matter to one search: within <paramref name="radius"/> (the annulus' outer radius plus the adjacency reach, Chebyshev) of the search centre. A candidate origin
		/// lies within the outer radius of the centre and the engine only counts a provider tile within the adjacency reach of its footprint, so a tile farther out cannot change any candidate's legality; the key, the near-base
		/// expansion and the cursor look at these only (an ally building across the map must not reset a search). Sorted by (X, Y), no duplicates.
		/// </summary>
		public static List<CPos> ProvidersInRange(IEnumerable<CPos> providerTiles, CPos centre, int radius)
		{
			var inRange = new List<CPos>();
			foreach (var t in providerTiles)
				if (Math.Abs(t.X - centre.X) <= radius && Math.Abs(t.Y - centre.Y) <= radius)
					inRange.Add(t);

			inRange.Sort(CompareTiles);
			for (var i = inRange.Count - 1; i > 0; i--)
				if (inRange[i] == inRange[i - 1])
					inRange.RemoveAt(i);

			return inRange;
		}

		static int CompareTiles(CPos a, CPos b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y);

		/// <summary>
		/// crawl_advance_search: the stream as a PRIORITY PARTITION, not an exclusion. The cells in <paramref name="near"/> come first, then every other cell, each run in the order given (a stable partition of an
		/// already sorted list), so the search keeps its fast path and stays complete: exhaustion means both runs were walked. <paramref name="partition"/> is the size of the first run; a null set = one run (0).
		/// <paramref name="into"/> = a buffer (not <paramref name="sortedCells"/>) to clear and refill instead of a new list.
		/// </summary>
		// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
		public static List<CPos> PartitionNearFirst(IReadOnlyList<CPos> sortedCells, HashSet<CPos> near, out int partition, List<CPos> into = null)
		{
			var result = into ?? new List<CPos>(sortedCells.Count);
			result.Clear();
			if (near == null)
			{
				partition = 0;
				result.AddRange(sortedCells);
				return result;
			}

			foreach (var c in sortedCells)
				if (near.Contains(c))
					result.Add(c);

			partition = result.Count;
			foreach (var c in sortedCells)
				if (!near.Contains(c))
					result.Add(c);

			return result;
		}

		/// <summary>
		/// crawl_advance_search: the generation key, three parts compared in full (no hash). <see cref="Fixed"/> = what the ordered stream and the cells' legality depend on that the search itself does not
		/// re-check and that has no "only grew" reading: the aim, the search centre, the radii, the flags (bit 0: the base distance matters, bit 1: ordered by distance, bit 2: farthest first) and the frontier
		/// distance to the aim (the only way the search reads the frontier tiles). <see cref="VariantPart"/> = the resolved placement variant and its sorted footprint (<see cref="Variant"/> is the first number):
		/// a generation PINS it, see <see cref="CrawlStreamCache.TryPinVariant"/>. <see cref="Providers"/> = the provider tiles in range (<see cref="ProvidersInRange"/>), sorted: NOT part of the generation identity,
		/// they are events (<see cref="CrawlStreamCache.Resolve"/>): an added tile re-queues the cells it may have legalised; a removed one changes nothing (it can only make a cell less legal, and a retained cell is
		/// re-tested by the engine's own test, which leaves the list on its own). The flags also carry BuildAnywhere (bit 3): it bypasses the adjacency rule, so a toggle starts a new generation.
		/// </summary>
		public sealed class CrawlSearchKey
		{
			public readonly int[] Fixed;
			public readonly int[] VariantPart;
			public readonly CPos[] Providers;

			public CrawlSearchKey(int[] fixedPart, int[] variantPart, CPos[] providers)
			{
				Fixed = fixedPart;
				VariantPart = variantPart;
				Providers = providers;
			}

			public int Variant => VariantPart[0];
		}

		/// <summary>
		/// crawl_advance_search (Opus F1, Terra FIX_STATIC): can the refusal of a cell that can advance lift with NO change of the generation key? <paramref name="refusedBy"/> = which admission test said no
		/// (1 = the engine placement test, 2 = adjacency, 3 = the own-building gap buffer, 0 = anything else). The gap buffer lifts when an own building goes. A placement refusal lifts only when the occupant can
		/// leave: the terrain accepts the footprint, no BUILDING stands on it (a tree, rock, civilian, tech, allied or enemy building does not leave in the time the search watches; an own building is the exception, the
		/// bot sells or loses it) and the cell would otherwise be legal, the adjacency rule and the distance requirement pass (evaluated by the engine's own test, so an untracked provider or BuildAnywhere count).
		/// A cell that fails any of them is static for this search. The tests are lazy and in that cost order.
		/// </summary>
		public static bool RefusalCanLift(int refusedBy, Func<bool> terrainAccepts, Func<bool> buildingStands, Func<bool> otherTestsPass) =>
			refusedBy == 3 || (refusedBy == 1 && terrainAccepts() && !buildingStands() && otherTestsPass());

		/// <summary>
		/// crawl_advance_search (Terra FIX_STATIC, Opus F5): whether an actor's buildable-area grant is a tracked provider of the search, mirroring BuildingInfo.AnyGivesBuildableArea: an own actor of any kind, an allied
		/// one only with allybuild on AND in view (the fog rule: an unseen ally building is never read here; the engine legality test the search runs on every candidate still sees it), never an enemy or neutral one.
		/// </summary>
		public static bool CountsAsProvider(bool own, bool ally, bool allyBuild, bool allyInView) => own || (ally && allyBuild && allyInView);

		public static CrawlSearchKey SearchKey(int variant, IEnumerable<CPos> footprintAtOrigin, IEnumerable<CPos> providersInRange, int frontierSq,
			CPos aim, CPos anchor, int minRange, int maxRange, int flags)
		{
			var key = new[] { minRange, maxRange, flags, aim.X, aim.Y, anchor.X, anchor.Y, frontierSq };
			var footprint = footprintAtOrigin.ToList();
			footprint.Sort(CompareTiles);
			var variantPart = new List<int> { variant, footprint.Count };
			foreach (var t in footprint)
			{
				variantPart.Add(t.X);
				variantPart.Add(t.Y);
			}

			var providers = providersInRange.ToList();
			providers.Sort(CompareTiles);
			return new CrawlSearchKey(key, variantPart.ToArray(), providers.ToArray());
		}

		/// <summary>
		/// crawl_advance_search: the sorted, partitioned stream cached per generation, the resume cursor and the <see cref="CrawlSearchState"/> of a yielded search. Ordering is paid once per generation; a visit of the
		/// same generation reuses the list and resumes at the cursor, so its work is bounded by the budget. A generation lives while the item, <see cref="CrawlSearchKey.Fixed"/> and
		/// <see cref="CrawlSearchKey.VariantPart"/> are unchanged; a change starts a new generation at 0 (the cursor is never carried across it and never skips).
		/// The provider tiles in range never end a generation, they are EVENTS: an added tile re-queues the cells behind the cursor within <c>adjacent + footprint reach</c> of it (it may have made them legal), a removed
		/// tile changes nothing (CR-013 successor 4: the tracked tiles are only what the bot may read, the engine's adjacency rule can also be served by a provider that list omits, or bypassed by BuildAnywhere, so a
		/// cell is never dropped for "no tracked provider serves it": it is retained and re-tested by the engine's own test, which is provider-complete and lets the cell leave the list when it still fails), a tile out of
		/// range changes nothing. An ally building every few ticks therefore neither resets nor starves the search.
		/// The cells behind the cursor were examined visits ago and units, harvesters or another queue's buildings are not in the key: a refusal that can lift (see the caller's classification) is kept in
		/// <see cref="CrawlSearchState.Blocked"/> and re-tested on later visits instead of being believed. A verdict (a cell, or <see cref="CrawlOutcome.ProvenExhausted"/>) drops the stream.
		/// LIVENESS (Opus F1): nothing a no-verdict outcome keeps may hold for ever. <see cref="Finish"/> stamps the tick the first full walk ended (or the first overflow) and, once no cell was found for the
		/// bound the caller passes (the existing CrawlNoAdvanceParkTicks knob), turns the no-verdict outcome into <see cref="CrawlOutcome.ProvenExhausted"/> (cause <c>*_timeout</c>): the target parks and recovers after the park.
		/// Also owns the buffers a rebuild reuses.
		/// </summary>
		public sealed class CrawlStreamCache
		{
			const long Unset = long.MinValue;

			readonly CrawlSearchState state = new();
			readonly List<CPos> added = new();
			string item;
			CrawlSearchKey key;
			IReadOnlyList<CPos> cells;
			int partition;
			int cursor;

			// the liveness clock of the live generation: when its first full walk ended (or its first overflow), and the last visit (an idle gap longer than the bound restarts the clock: the time the search was not running does not count)
			long blockedSince = Unset;
			long lastVisit = Unset;

			/// <summary>Buffers a rebuild refills instead of allocating (the ordered annulus, the partitioned stream, the near-base set).</summary>
			public readonly List<CPos> OrderedBuffer = new();
			public readonly List<CPos> StreamBuffer = new();
			public readonly HashSet<CPos> NearBuffer = new();

			public bool Has => cells != null;

			/// <summary>The state of the live generation (empty when there is none): hand it to <see cref="AdvanceSearch"/>.</summary>
			public CrawlSearchState State => state;

	#if CAMEO_DEV_LOGGING
			public int Generation { get; private set; }

			/// <summary>Visits the current generation has had (1 = the visit that built the stream): at a verdict this is the visits-to-exhaustion for the DEV line.</summary>
			public int Visits { get; private set; }

			/// <summary>DEV: what the key comparison and the provider events cost on the last call, and what building a new stream cost.</summary>
			public long KeyCompareUs { get; private set; }
			public long GenerationUs { get; private set; }
	#endif

			/// <summary>
			/// The stream for this search and where it starts: true = the cached generation (resume at the stored cursor, provider events applied), false = rebuilt by <paramref name="build"/> (start at 0, state cleared).
			/// <paramref name="providerReach"/> = <c>adjacent + footprint reach</c> of the resolved variant, or a negative number when the provider tiles are irrelevant (no adjacency requirement).
			/// </summary>
			public bool Resolve(string forItem, CrawlSearchKey forKey, int providerReach, Func<(IReadOnlyList<CPos> Cells, int Partition)> build,
				out IReadOnlyList<CPos> streamCells, out int streamPartition, out int startIndex)
			{
	#if CAMEO_DEV_LOGGING
				var compareStart = System.Diagnostics.Stopwatch.GetTimestamp();
	#endif
				if (cells != null && item == forItem && key.Fixed.SequenceEqual(forKey.Fixed) && key.VariantPart.SequenceEqual(forKey.VariantPart))
				{
					ApplyProviderEvents(forKey.Providers, providerReach);
					key = forKey; // the latest provider set: a later change is measured against it
					streamCells = cells;
					streamPartition = partition;
					startIndex = cursor;
	#if CAMEO_DEV_LOGGING
					Visits++;
					KeyCompareUs = (System.Diagnostics.Stopwatch.GetTimestamp() - compareStart) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
					GenerationUs = 0;
	#endif
					return true;
				}

	#if CAMEO_DEV_LOGGING
				KeyCompareUs = (System.Diagnostics.Stopwatch.GetTimestamp() - compareStart) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
				var buildStart = System.Diagnostics.Stopwatch.GetTimestamp();
	#endif
				var built = build();
				item = forItem;
				key = forKey;
				cells = built.Cells;
				partition = built.Partition;
				cursor = 0;
				state.Clear();
				blockedSince = Unset;
				lastVisit = Unset;
	#if CAMEO_DEV_LOGGING
				Generation++;
				Visits = 1;
				GenerationUs = (System.Diagnostics.Stopwatch.GetTimestamp() - buildStart) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
	#endif
				streamCells = cells;
				streamPartition = partition;
				startIndex = 0;
				return false;
			}

			/// <summary>
			/// A generation PINS its placement variant. The caller draws a variant every visit (a random one when the building has variants and no facings; the draw is kept so the RNG stream is unchanged), and a
			/// different draw would change the key and restart the scan at the first candidates for ever. When this search is the live generation of the same item in everything but the variant (and the provider
			/// tiles, which never end a generation), this returns true and <paramref name="variant"/> = the generation's variant: the caller uses it and ignores its draw. Only a new generation takes the fresh draw.
			/// </summary>
			public bool TryPinVariant(string forItem, CrawlSearchKey forKey, out int variant)
			{
				variant = forKey.Variant;
				if (cells == null || item != forItem || !key.Fixed.SequenceEqual(forKey.Fixed))
					return false;

				variant = key.Variant;
				return true;
			}

			/// <summary>The provider tiles that appeared since the last visit of this generation (both lists sorted, no duplicates), applied to the state. A tile that went away is no event, see the class summary.</summary>
			void ApplyProviderEvents(CPos[] now, int reach)
			{
				if (reach < 0 || ReferenceEquals(key.Providers, now))
					return;

				var before = key.Providers;
				added.Clear();
				int i = 0, j = 0;
				while (j < now.Length)
				{
					if (i >= before.Length || CompareTiles(now[j], before[i]) < 0)
						added.Add(now[j++]);
					else if (CompareTiles(before[i], now[j]) < 0)
						i++;
					else
					{
						i++;
						j++;
					}
				}

				if (added.Count > 0)
					Requeue(reach);
			}

			/// <summary>An added provider tile may have legalised a cell the walk already passed: every cell of the examined prefix (all of the stream once walked) within <paramref name="reach"/> (Chebyshev) of it is tested again.</summary>
			void Requeue(int reach)
			{
				var limit = state.Walked ? cells.Count : Math.Min(cursor, cells.Count);
				if (limit == 0)
					return;

				int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
				foreach (var t in added)
				{
					minX = Math.Min(minX, t.X - reach);
					maxX = Math.Max(maxX, t.X + reach);
					minY = Math.Min(minY, t.Y - reach);
					maxY = Math.Max(maxY, t.Y + reach);
				}

				for (var index = 0; index < limit; index++)
				{
					var c = cells[index];
					if (c.X < minX || c.X > maxX || c.Y < minY || c.Y > maxY)
						continue;

					foreach (var t in added)
					{
						if (Math.Abs(c.X - t.X) <= reach && Math.Abs(c.Y - t.Y) <= reach)
						{
							state.Pending.Add(index);
							break;
						}
					}
				}
			}

			/// <summary>
			/// After the search: a cell or the proven exhaustion drops the stream and the state. Every other outcome keeps them and stores where to resume (a yield: the first candidate not examined; a finished walk
			/// that must come back: the stream's size, so the next visit goes straight to the blocked and re-queued cells; an overflow reset: 0).
			/// <paramref name="now"/> and <paramref name="boundTicks"/> = the liveness bound (Opus F1(b)): once the first full walk (or the first overflow) of this generation is <paramref name="boundTicks"/> old and
			/// no cell was found, a no-verdict outcome becomes <see cref="CrawlOutcome.ProvenExhausted"/> with a <c>*_timeout</c> cause and the generation is dropped. The first pass itself is never cut (a slow walk is not a
			/// stall: it ends in a finite number of visits); a bound of 0 = none (the earlier behaviour).
			/// </summary>
			public void Finish(CrawlSearchStats stats, long now = 0, long boundTicks = 0)
			{
				if (stats.Outcome is CrawlOutcome.Found or CrawlOutcome.ProvenExhausted)
				{
					cells = null;
					state.Clear();
					return;
				}

				if (boundTicks > 0)
				{
					// an idle gap longer than the bound (the crawl was not asked for) restarts the clock
					if (blockedSince != Unset && lastVisit != Unset && now - lastVisit > boundTicks)
						blockedSince = Unset;

					lastVisit = now;
					if (blockedSince == Unset && (state.Walked || stats.Cause == "blocked_overflow"))
						blockedSince = now;

					if (blockedSince != Unset && now - blockedSince >= boundTicks)
					{
						stats.Cause = stats.Cause switch
						{
							"blocked_overflow" => "overflow_timeout",
							"blocked_temporarily" => "blocked_timeout",
							"revalidation_pending" => "revalidation_timeout",
							_ => "pass_timeout",
						};
						stats.Outcome = CrawlOutcome.ProvenExhausted;
						cells = null;
						state.Clear();
						return;
					}
				}

				cursor = stats.NextIndex;
			}
		}

		/// <summary>
		/// crawl_advance_search (CR-013): the first legal cell, in the order given, whose footprint advances the frontier. The stream is up to two runs, each sorted ascending by squared distance to the aim
		/// (<paramref name="sorted"/>; <paramref name="partition"/> = the size of the first, preferred run, 0 = one run) and the footprint is that of the RESOLVED placement variant, so the legality, the footprint and
		/// the forward test describe the same building. A sorted run stops once no later cell of it can advance: a footprint tile lies at most <paramref name="reachSq"/> (squared) from its origin cell, so an origin
		/// farther than frontier + reach from the aim cannot bring a tile strictly inside the frontier distance; the preferred run then hands over to the rest run. A cell that cannot advance is tested for legality only
		/// until the first legal cell (the DEV cause), never after: it cannot win. Every candidate tested spends <paramref name="budget"/> (a cell that cannot advance and is not tested spends it too in the walk, never in the
		/// revalidation); running out is a <see cref="CrawlOutcome.YieldBudget"/>, resumed at <see cref="CrawlSearchStats.NextIndex"/> (set <see cref="CrawlSearchStats.StartIndex"/> next time, over the same stream).
		/// <paramref name="dynamicRefusal"/> (asked only after <paramref name="legal"/> said no, for a cell that can advance): the refusal can lift with no change of the key, so the cell is recorded in
		/// <paramref name="state"/> instead of being believed. Order of a visit: (1) once the stream was walked, the blocked cells become pending (a LATER visit than the one that recorded them); (2) the pending cells first,
		/// those that cannot advance leave free, at most half the budget while the stream is not walked; (3) the walk from the cursor; (4) at the end of the walk the outcome is ProvenExhausted only with nothing blocked,
		/// pending or overflowed (more blocked cells than the state holds cannot be proven: the pass restarts). Deterministic: no draw, stream order.
		/// Cause: advance | no_legal_cell | legal_no_advance | exhausted_after_resume | at_aim | blocked_temporarily | blocked_overflow | revalidation_pending | legal_no_advance_budget_yield | no_legal_cell_budget_yield.
		/// </summary>
		public static CPos? AdvanceSearch(IReadOnlyList<CPos> cells, int partition, CPos aim, int frontierSq, bool sorted, int reachSq,
			Func<CPos, bool> legal, Func<CPos, IEnumerable<CPos>> footprint, CrawlSearchStats stats, int budget = CrawlSearchBudget,
			Func<CPos, bool> dynamicRefusal = null, CrawlSearchState state = null, Func<CPos, bool> holdForClearing = null)
		{
			state ??= new CrawlSearchState();
			stats.Cause = "no_legal_cell";
			stats.Outcome = CrawlOutcome.ProvenExhausted;
			if (frontierSq == 0)
			{
				// the frontier already stands on the aim: no footprint tile can be strictly closer, for good
				stats.Cause = "at_aim";
				return null;
			}

			// integer maths (a sim decision): floor roots plus 2 over-include the exact bound, which only costs a few candidates. ISqrt of an int is at most 46340, so the root is at most 92682 and its
			// square (about 8.6e9) needs a long: checked() turns any future change that breaks that bound into an exception instead of a wrapped cutoff.
			var cutoffRoot = sorted && frontierSq != int.MaxValue ? Exts.ISqrt(frontierSq) + Exts.ISqrt(reachSq) + 2 : -1;
			var cutoffSq = cutoffRoot >= 0 ? checked((long)cutoffRoot * cutoffRoot) : long.MaxValue;

			// the legality test and its DEV cost
			bool Test(CPos cell)
			{
	#if CAMEO_DEV_LOGGING
				var start = System.Diagnostics.Stopwatch.GetTimestamp();
				var ok = legal(cell);
				stats.LegalityUs += (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
				return ok;
	#else
				return legal(cell);
	#endif
			}

			if (state.Walked && state.Pending.Count == 0 && state.Blocked.Count > 0)
				state.MoveBlockedToPending();

			if (state.Pending.Count > 0)
			{
	#if CAMEO_DEV_LOGGING
				var revalidationStart = System.Diagnostics.Stopwatch.GetTimestamp();
	#endif
				var allowance = state.Walked ? budget : Math.Max(1, budget / 2);
				while (state.Pending.Count > 0)
				{
					var index = state.Pending.Min;
					var cell = cells[index];
					if (!AdvancesFrontierSq(footprint(cell), frontierSq, aim))
					{
						// it cannot win: leaves for free
						state.Pending.Remove(index);
						continue;
					}

					if (stats.Revalidated >= allowance)
						break;

					state.Pending.Remove(index);
					stats.Revalidated++;
					stats.Scanned++;
					if (Test(cell))
					{
						stats.Legal++;
						stats.FirstLegal ??= cell;
						stats.Cause = "advance";
						stats.Outcome = CrawlOutcome.Found;
						return cell;
					}

					if (dynamicRefusal != null && dynamicRefusal(cell))
					{
						// CLEAR-PLAN 1b part 2a: a unit-only refusal is held (the plan keeps the cell, the search does not move on); a refusal not held takes today's path
						if (holdForClearing != null && holdForClearing(cell))
						{
							state.Pending.Add(index);
							stats.Cause = "held_for_clearing";
							stats.Outcome = CrawlOutcome.TemporarilyBlocked;
							stats.NextIndex = stats.StartIndex;
							return null;
						}

						state.AddBlocked(index);
					}
				}
	#if CAMEO_DEV_LOGGING
				stats.RevalidationUs += (System.Diagnostics.Stopwatch.GetTimestamp() - revalidationStart) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
	#endif
			}

			if (!state.Walked)
			{
				for (var index = stats.StartIndex; index < cells.Count; index++)
				{
					var cell = cells[index];
					stats.Enumerated = index + 1;
					if ((cell - aim).LengthSquared > cutoffSq)
					{
						// past the cutoff nothing later in THIS run can advance; the preferred run hands over to the rest run
						if (index < partition)
						{
							index = partition - 1;
							continue;
						}

						break;
					}

					if (stats.Scanned >= budget)
					{
						stats.Outcome = CrawlOutcome.YieldBudget;
						stats.NextIndex = index;
						stats.Cause = stats.Legal > 0 ? "legal_no_advance_budget_yield" : "no_legal_cell_budget_yield";
						return null;
					}

					stats.Scanned++;
					var advances = AdvancesFrontierSq(footprint(cell), frontierSq, aim);
					if (!advances && (stats.FirstLegal.HasValue || stats.StartIndex > 0))
					{
						stats.SkippedNonForward++;
						continue;
					}

					if (!Test(cell))
					{
						if (advances && dynamicRefusal != null && dynamicRefusal(cell))
						{
							// CLEAR-PLAN 1b part 2a: the same hold on the walk; the cursor stays on this cell
							if (holdForClearing != null && holdForClearing(cell))
							{
								state.Pending.Add(index);
								stats.Cause = "held_for_clearing";
								stats.Outcome = CrawlOutcome.TemporarilyBlocked;
								stats.NextIndex = index;
								return null;
							}

							state.AddBlocked(index);
						}

						continue;
					}

					stats.Legal++;
					stats.FirstLegal ??= cell;
					if (advances)
					{
						stats.Cause = "advance";
						stats.Outcome = CrawlOutcome.Found;
						return cell;
					}

					stats.NonAdvancing++;
				}

				state.Walked = true;
			}

			// the walk is over (this visit or an earlier one): a verdict only with nothing left that could still turn legal
			stats.NextIndex = cells.Count;
			if (state.Overflow)
			{
				// more blocked cells than the state holds: exhaustion cannot be proven, the pass starts again
				state.Clear();
				stats.NextIndex = 0;
				stats.Outcome = CrawlOutcome.TemporarilyBlocked;
				stats.Cause = "blocked_overflow";
				return null;
			}

			if (state.Pending.Count > 0)
			{
				stats.Outcome = CrawlOutcome.RevalidationRequired;
				stats.Cause = "revalidation_pending";
				return null;
			}

			if (state.Blocked.Count > 0)
			{
				stats.Outcome = CrawlOutcome.TemporarilyBlocked;
				stats.Cause = "blocked_temporarily";
				return null;
			}

			stats.Cause = stats.Legal > 0 ? "legal_no_advance" : stats.StartIndex > 0 ? "exhausted_after_resume" : "no_legal_cell";
			return null;
		}

		/// <summary>CB1: the opening's barracks-first policy window for this faction.</summary>
		public static bool OpeningBarracksPolicy(bool limitsPresent, bool prioritize, bool factionListed, bool completed) =>
			limitsPresent && prioritize && factionListed && !completed;

		/// <summary>
		/// The priority overrides' shared shape: the pick goes through when it does not starve
		/// power; otherwise a power plant wins instead. No pick means nothing is decided; null too when the pick starves power and no power plant is buildable now (callers fall through on null).
		/// </summary>
		public static T PickOrPower<T>(T pick, T power, Func<T, bool> sufficientPower)
			where T : class =>
			pick != null && sufficientPower(pick) ? pick : pick != null ? power : null;

		/// <summary>
		/// CB10: a building's share of all standing buildings stays under its fraction
		/// (per-100 in yaml, scaled by the knobs' milli — 1000 neutral).
		/// </summary>
		public static bool FractionAdmits(int count, int fractionPer100, int fractionMilli, int buildingCount) =>
			count * 100L * 1000 <= (long)fractionPer100 * fractionMilli * buildingCount;

		/// <summary>CB10: an opening delay has not elapsed yet.</summary>
		public static bool StillDelayed(int delayTicks, int worldTick) => delayTicks > worldTick;

		/// <summary>CB10: the building has a configured interval and it is still cooling down.</summary>
		public static bool IntervalBlocks(bool intervalDefined, bool coolingDown) => intervalDefined && coolingDown;

		/// <summary>Standing + in-flight count has reached a per-building or production-type cap.</summary>
		public static bool LimitReached(int count, int limit) => count >= limit;

		// S2 (FINDINGS_2026-10-12 §4): the air-target probe, matching BotFogMemory's.
		static readonly BitSet<TargetableType> AirTargetTypes = new("Air");

		/// <summary>
		/// S2: a dedicated anti-air structure — every enabled armament can hit air and
		/// none can hit anything else. A dual-role air/ground turret keeps its ground
		/// defence role and stays ungated (the FutureTech multiturret is the ground
		/// defence too); an unarmed building is no defence at all.
		/// </summary>
		public static bool IsDedicatedAntiAir(ActorInfo info)
		{
			var airArmament = false;
			foreach (var armament in info.TraitInfos<ArmamentInfo>())
			{
				var weapon = armament.WeaponInfo;
				if (weapon == null || !weapon.IsValidTarget(AirTargetTypes) ||
					weapon.ValidTargets.Any(t => t.ToString() != "Air"))
					return false;

				airArmament = true;
			}

			return airArmament;
		}

		/// <summary>S2: a dedicated-AA pick waits for observed enemy air capability;
		/// every other pick is unchanged.</summary>
		public static bool AirDefenceAdmits(bool dedicatedAntiAir, bool airThreatObserved) =>
			!dedicatedAntiAir || airThreatObserved;

		/// <summary>GetProducibleBuilding's admit test: no limit configured, or standing plus producing under it.</summary>
		public static bool LimitAdmits(bool hasLimit, int limit, int standing, int producing) =>
			!hasLimit || standing + producing < limit;

		/// <summary>
		/// PUSH-1 (bank overflow): the conditioned overflow rung is armed only while a
		/// BotOverflowPolicy is enabled and the bank exceeds its line — an absent or disabled
		/// policy leaves the legacy ladder bit-identical and consumes no RNG.
		/// </summary>
		public static bool OverflowArmed(bool policyEnabled, int cash, int overflowCash) =>
			policyEnabled && overflowCash > 0 && cash > overflowCash;

		/// <summary>
		/// PROD-IDLE G1: the overflow line. The tier's BotLimits.OverflowCash (12000 - 800 r) wins when the
		/// profile writes it (non-negative); otherwise the carrier's own value. The policy trait stays the
		/// on/off scope, so a bot without the carrier (classic) never arms the rung whatever its profile says.
		/// The fallback is deliberately fail-OPEN, unlike ArmyShareTargetPermille and ProductionCashReserve (unset =
		/// held): the overflow rung only converts surplus bank into production, so an unset line keeps the legacy
		/// carrier value (the pre-G1 behaviour) instead of stalling spend. All 11 tiers write the line.
		/// </summary>
		public static int OverflowLine(int tierLine, int carrierLine) => tierLine >= 0 ? tierLine : carrierLine;

		/// <summary>
		/// PUSH-1: an overflow candidate survives the production-type cap only while the fraction
		/// path's count — standing buildings of the name or its PlaceBuildingVariants, plus the
		/// name's in-flight production — is under the per-type limit. typeLimit &lt;= 0 = uncapped.
		/// </summary>
		public static bool OverflowTypeAdmits(int standingOrVariants, int producing, int typeLimit) =>
			typeLimit <= 0 || !LimitReached(standingOrVariants + producing, typeLimit);

		/// <summary>
		/// PUSH-1: the overflow pick draws only over a non-empty candidate set — a decline consumes
		/// zero draws, so an armed rung that cannot convert never shifts the bot's RNG stream.
		/// </summary>
		public static T DrawOverflowPick<T>(IReadOnlyList<T> candidates, MersenneTwister rng)
			where T : class =>
			candidates.Count == 0 ? null : candidates.RandomOrDefault(rng);

		/// <summary>CB10: a naval structure needs water inside the base perimeter and a nearby buildable edge —
		/// the area scan stays lazy: it is consulted only when the other clauses demand it.</summary>
		public static bool NavalBlocked(bool isNaval, bool notEnoughWater, Func<bool> areaAvailable) =>
			isNaval && (notEnoughWater || !areaAvailable());

		/// <summary>CB10: the pick would drop us below the power floor — build the plant instead.</summary>
		public static bool LowPowerBlocked(bool hasPowerManager, int excessPower, int minimumExcess, bool pickSufficient) =>
			hasPowerManager && (excessPower < minimumExcess || !pickSufficient);

		/// <summary>TQ5: the expansion nudge's economy balance — production plus tech, minus the tolerated slack.</summary>
		public static bool ExpansionBalance(int numProd, int numTech, int tolerance, int cashTolerance, int numRef) =>
			numProd + numTech - tolerance - cashTolerance >= numRef;

		/// <summary>CB6: a higher fraction wins; equal fractions take the ordinally smaller name — deterministic.</summary>
		public static bool BetterOpeningCandidate(int fraction, int bestFraction, string name, string bestName) =>
			fraction > bestFraction || (fraction == bestFraction && string.CompareOrdinal(name, bestName) < 0);

		/// <summary>CBL-Refinery: the scan centre — home while placing is failing, else the requesting yard's, else the resource conyard's.</summary>
		public static CPos ResourcePickCenter(int failCount, CPos baseCenter, CPos? requestedConyard, CPos? resourceConyard) =>
			failCount > 0 ? baseCenter : requestedConyard ?? resourceConyard ?? baseCenter;

		/// <summary>CBL-Refinery: the claim field overrides the crawl aim when the planner publishes one (EX-2c).</summary>
		public static CPos ClaimFieldOrTarget(CPos? claimTarget, CPos expansionTarget) => claimTarget ?? expansionTarget;

		/// <summary>
		/// FP2: the variant index whose facing best matches the centre→target direction — a 1024-circle
		/// arc-sine of |dx|/len, quadrant-folded; nearest configured facing wins, earliest index on ties.
		/// A zero-length direction keeps index 0 (anchor placements have no facing to match).
		/// </summary>
		public static int PickFacingVariant(WVec vector, ImmutableArray<WAngle> facings)
		{
			if (facings.IsDefaultOrEmpty)
				return 0;

			if (vector.Length == 0)
				vector = new WVec(0, 1, 0);

			var desireFacing = new WAngle(WAngle.ArcSin((int)((long)Math.Abs(vector.X) * 1024 / vector.Length)).Angle);
			if (vector.X > 0 && vector.Y >= 0)
				desireFacing = new WAngle(512) - desireFacing;
			else if (vector.X < 0 && vector.Y >= 0)
				desireFacing = new WAngle(512) + desireFacing;
			else if (vector.X < 0 && vector.Y < 0)
				desireFacing = -desireFacing;

			var best = 0;
			for (int i = 0, e = 1024; i < facings.Length; i++)
			{
				var minDelta = Math.Min((desireFacing - facings[i]).Angle, (facings[i] - desireFacing).Angle);
				if (e > minDelta)
				{
					e = minDelta;
					best = i;
				}
			}

			return best;
		}

		/// <summary>
		/// FP2/FB: a placement draws a random variant index exactly when the actor has variants
		/// but no configured facings — the aimed path uses PickFacingVariant instead; the front/back
		/// advisor uses the same gate (a front-side facing is the advisor's to encode later).
		/// </summary>
		public static bool PicksRandomVariant(bool hasVariants, bool hasFacings) => hasVariants && !hasFacings;

		/// <summary>
		/// FP6/FP7: a candidate cell survives placeable, base-distance, requirement-distance and
		/// own-building spacing checks — the identical gate both candidate loops apply, in the
		/// same short-circuit order (each check is consulted only when the previous passed).
		/// </summary>
		/// <summary>
		/// CRAWL-FIX-E X4 (review K2): the first cause of a placement-test refusal, first hit wins: 1 = an actor or building on a footprint tile, 2 = a footprint tile whose terrain (or resource) the
		/// building may not stand on, 3 = not adjacent to buildable area, 0 = none of those. Pure, for the tests.
		/// </summary>
		public static int PlaceRefusalClass(bool occupied, bool terrainRefuses, bool notAdjacent) =>
			occupied ? 1 : terrainRefuses ? 2 : notAdjacent ? 3 : 0;

		/// <summary>CRAWL-FIX-E X4: count one classified placement refusal into its split counter and remember the first refused cell. Touches no other counter of the search. Pure, for the tests.</summary>
		public static void CountPlaceRefusal(CrawlSearchStats stats, CPos cell, int refusalClass)
		{
			if (stats == null)
				return;

			switch (refusalClass)
			{
				case 1:
					stats.PlaceActor++;
					break;
				case 2:
					stats.PlaceTerrain++;
					break;
				case 3:
					stats.PlaceArea++;
					break;
				default:
					stats.PlaceOther++;
					break;
			}

			stats.FirstRefusedPlace ??= cell;
		}

		/// <summary>CRAWL-FIX-E X4: the crawl-link rule of the planner (ExpansionPlannerBotModule.IsCrawlLink): a buildable building that extends the buildable area and is not a refinery. Used by the log-only alt_link test.</summary>
		// FRAGILE-TEMPLATE-01 (S23 item 6): a fragile template (tech centre, superweapon) is never a crawl link.
		public static bool IsCrawlLinkType(ActorInfo a, bool managedBunker = false, bool matchArea = false) =>
			a.HasTraitInfo<BuildableInfo>() && a.HasTraitInfo<BuildingInfo>()
			&& CreepLinkCA.Extends(a, matchArea) && !a.HasTraitInfo<RefineryInfo>()
			&& !BotFragileRule.IsFragile(a) && !managedBunker;

		public static bool PlacementCellAdmitted(Func<bool> canPlace, Func<bool> closeEnough,
			Func<bool> withinRequirement, Func<bool> outsideBuffer) =>
			canPlace() && closeEnough() && withinRequirement() && outsideBuffer();

		// BuildingUtils.CanPlaceBuilding without the per-cell Tiles iterator and All closure.
		internal static bool AdvisorCanPlace(CPos cell, CVec[] footprint, bool allowInvalid, Func<CPos, CPos, bool> buildable)
		{
			if (!allowInvalid)
				foreach (var offset in footprint)
					if (!buildable(cell + offset, cell))
						return false;

			return true;
		}

		internal static bool AdvisorBuffered(CPos cell, CVec[] footprint, bool allowInvalid, HashSet<CPos> buffer)
		{
			if (buffer != null && !allowInvalid)
				foreach (var offset in footprint)
					if (buffer.Contains(cell + offset))
						return true;

			return false;
		}

		/// <summary>The native BuildingInfo adjacency geometry, using a per-search provider lookup and relative footprint tiles.</summary>
		public static bool AdvisorProviderWithin(CPos topLeft, CPos start, CPos end, CVec[] footprint,
			int adjacent, bool isCircular, Func<CPos, bool> providerAt)
		{
			var adjacentSq = adjacent * adjacent;
			for (var y = start.Y; y < end.Y; y++)
				for (var x = start.X; x < end.X; x++)
				{
					if (!providerAt(new CPos(x, y)))
						continue;

					foreach (var offset in footprint)
					{
						var tile = topLeft + offset;
						var dx = x - tile.X;
						var dy = y - tile.Y;
						if (isCircular ? dx * dx + dy * dy <= adjacentSq : Math.Abs(dx) <= adjacent && Math.Abs(dy) <= adjacent)
							return true;
					}
				}

			return false;
		}

		/// <summary>FP6: a ranking advisor's answer stands only while it names one of the offered cells.</summary>
		public static CPos AdvisorPick(CPos? chosen, IReadOnlyList<CPos> candidates) =>
			chosen.HasValue && candidates.Contains(chosen.Value) ? chosen.Value : candidates[0];

		/// <summary>
		/// REF-1 (§12.24 v2): how flush a footprint sits to the claim field — 0 when a footprint cell
		/// lands on or beside a resource cell, 1 on the next ring out, -1 beyond that (illegal).
		/// </summary>
		public static int FootprintGap(IReadOnlyCollection<CPos> footprint, IReadOnlyCollection<CPos> zone0, IReadOnlyCollection<CPos> zone1) =>
			footprint.Any(zone0.Contains) ? 0 : footprint.Any(zone1.Contains) ? 1 : -1;

		/// <summary>
		/// REF-1 (§12.24 v2): the dock keeps an exit — at least one on-map 8-neighbour outside the
		/// footprint so a harvester can actually leave. A walled-in dock makes the refinery useless.
		/// </summary>
		public static bool DockHasExit(CPos dock, IReadOnlySet<CPos> footprint, Func<CPos, bool> onMap)
		{
			for (var dy = -1; dy <= 1; dy++)
				for (var dx = -1; dx <= 1; dx++)
				{
					// FIX-RA-REFINERY: the exit must be another cell — a dock on a passable bib cell
					// is no longer in the blocking set and would otherwise count as its own exit.
					if (dx == 0 && dy == 0)
						continue;

					var n = new CPos(dock.X + dx, dock.Y + dy);
					if (!footprint.Contains(n) && onMap(n))
						return true;
				}

			return false;
		}

		/// <summary>
		/// FIX-RA-REFINERY: the footprint cells that wall a dock in — the impassable cells only.
		/// BuildingInfo.Tiles also yields passable '=' bibs and transit-only '+' lanes; treating
		/// those as walls put the RA proc's dock — which lands on a bib cell — inside a neighbour
		/// ring of "occupied" cells, so the exit check failed at every legal site. The harvester
		/// leaving a dock is in transit, so '=' and '+' cells are both traversable here; only
		/// 'x'/'X' cells block egress.
		/// </summary>
		public static IEnumerable<CPos> DockBlockingFootprint(IReadOnlyDictionary<CVec, FootprintCellType> footprint, CPos topLeft) =>
			footprint
				.Where(kv => kv.Value == FootprintCellType.Occupied || kv.Value == FootprintCellType.OccupiedUntargetable)
				.Select(kv => topLeft + kv.Key);

		/// <summary>
		/// REF-2 P1a (promoted from <c>BaseBuilderQueueManagerCA</c> so the widened fallback reuses the
		/// identical rule): the harvester dock cell must not sit on valuable resources, and needs at
		/// least one on-map neighbour outside the blocking footprint so the dock stays reachable — a
		/// refinery walled off the field is useless. The footprint means the impassable cells:
		/// <see cref="DockBlockingFootprint"/>, not the bib or transit cells.
		/// </summary>
		public enum DockAccess { Clear, OnResource, NoExit }

		/// <summary>
		/// REF-2 P1a: one dock offset's access at <paramref name="topLeft"/> — on-resource first so a
		/// dock blocked both ways still reports the resource signature for the rejection tally.
		/// </summary>
		public static DockAccess CheckDockAccess(World world, IResourceLayer resourceLayer, ActorInfo actorInfo,
			BuildingInfo bi, CPos topLeft, WVec dockOffset, IReadOnlySet<string> valuable)
		{
			var dock = world.Map.CellContaining(world.Map.CenterOfCell(topLeft) + bi.CenterOffset(world) + dockOffset);
			if (valuable != null && resourceLayer != null && valuable.Contains(resourceLayer.GetResource(dock).Type))
				return DockAccess.OnResource;

			var footprint = new HashSet<CPos>(DockBlockingFootprint(bi.Footprint, topLeft));
			return DockHasExit(dock, footprint, world.Map.Contains) ? DockAccess.Clear : DockAccess.NoExit;
		}

		/// <summary>
		/// REF-2 P1a AMEND-B: the ∃-dock rule — LawRefineryPlacement accepts a cell when AT LEAST
		/// ONE dock offset is Clear; a cell fails only when every dock is blocked. The lazy input
		/// stops evaluating dock checks at the first clear. (The first revision required ALL
		/// docks clear, which silently narrowed the declared domain on multi-DockHost items.)
		/// </summary>
		public static bool AnyDockClear(IEnumerable<DockAccess> checks)
		{
			foreach (var c in checks)
				if (c == DockAccess.Clear)
					return true;

			return false;
		}

		/// <summary>
		/// REFSCAN sec 3.1: <c>Legal(c)</c>, the law placement predicate promoted here so the site search, its
		/// revalidation, the handoff and the widened scan share one implementation — CanPlaceBuilding, then
		/// IsCloseEnoughToBase when the base distance matters, then the ∃-dock rule (one Clear dock suffices).
		/// </summary>
		public static bool RefinerySiteLegal(World world, Player player, IResourceLayer resourceLayer, ActorInfo actorInfo,
			BuildingInfo bi, Actor producer, bool distanceToBaseIsImportant, IReadOnlyList<WVec> dockOffsets,
			IReadOnlySet<string> valuable, CPos topLeft)
		{
			return CheckRefinerySite(world, player, resourceLayer, actorInfo, bi, producer, distanceToBaseIsImportant,
				dockOffsets, valuable, topLeft) == SiteVerdict.Legal;
		}

		internal enum SiteVerdict { Legal, Footprint, Range, Dock, Reserved }

		internal static SiteVerdict CheckRefinerySite(World world, Player player, IResourceLayer resourceLayer, ActorInfo actorInfo,
			BuildingInfo bi, Actor producer, bool distanceToBaseIsImportant, IReadOnlyList<WVec> dockOffsets,
			IReadOnlySet<string> valuable, CPos topLeft)
		{
			if (!world.CanPlaceBuilding(topLeft, actorInfo, bi, null))
				return SiteVerdict.Footprint;

			if (distanceToBaseIsImportant && !bi.IsCloseEnoughToBase(world, player, actorInfo, producer, topLeft))
				return SiteVerdict.Range;

			foreach (var off in dockOffsets)
				if (CheckDockAccess(world, resourceLayer, actorInfo, bi, topLeft, off, valuable) == DockAccess.Clear)
					return SiteVerdict.Legal;

			return SiteVerdict.Dock;
		}

		/// <summary>
		/// G-REF-2 (design 02 K1): engine <c>BuildingUtils.IsCellBuildable</c> minus the MOVING occupants, so a harvester or any unit (own, allied or enemy) on the flush ring
		/// never flips a field's static verdict. Trees, walls, husks, buildings and deployed structures without a move trait still block
		/// (<see cref="RefineryFlushSites.OccupantBlocksStatic"/>). A Replaceable-capable type is not mirrored: it returns false and the caller's NOW test decides.
		/// Mirror of the engine body, kept honest by a source pin against BuildingUtils.cs; the engine overload with an ignore predicate (G-G) is the clean form.
		/// </summary>
		public static bool StaticCellBuildable(World world, BuildingInfluence influence, CPos cell, CPos topLeft, ActorInfo ai, BuildingInfo bi)
		{
			if (!world.Map.Contains(cell))
				return false;

			if (!bi.AllowInvalidPlacement)
			{
				if (ai != null && ai.HasTraitInfo<ReplacementInfo>())
					return false;

				foreach (var a in world.ActorMap.GetActorsAt(cell))
					if (RefineryFlushSites.OccupantBlocksStatic(a.Info.HasTraitInfo<IMoveInfo>(), a.Info.HasTraitInfo<BuildingInfo>()))
						return false;

				if (influence.AnyBuildingAt(cell))
					return false;
			}
			else if (influence.AnyBuildingAt(cell))
				return false;

			// Buildings can never be placed on ramps
			if (world.Map.Ramp[cell] != 0)
				return false;

			if (bi.SecondaryTerrainTypes.Count == 0)
				return bi.TerrainTypes.Contains(world.Map.GetTerrainInfo(cell).Type);

			return bi.TerrainTypes.Contains(world.Map.GetTerrainInfo(cell).Type) ^ bi.SecondaryTerrainTypes.Contains(world.Map.GetTerrainInfo(topLeft).Type);
		}

		/// <summary>G-REF-2: <c>CanPlaceBuilding</c> with <see cref="StaticCellBuildable"/> per footprint tile.</summary>
		public static bool StaticCanPlaceBuilding(World world, BuildingInfluence influence, CPos topLeft, ActorInfo ai, BuildingInfo bi)
		{
			if (bi.AllowInvalidPlacement)
				return true;

			foreach (var t in bi.Tiles(topLeft))
				if (!world.Map.Contains(t) || !StaticCellBuildable(world, influence, t, topLeft, ai, bi))
					return false;

			return true;
		}

		/// <summary>
		/// G-REF-2: the STATIC flush test of one candidate, the law placement chain of LawRefineryPlacement with moving actors ignored: static buildability, IsCloseEnoughToBase
		/// (producer null: conservative, it can only miss a cell beside an OnlyAllowPlacementFromSelf provider; none in mods/cameo, pinned), the friendly spacing tier,
		/// the ∃-dock rule, then the gap to the field. Returns <see cref="RefineryFlushSites.Encode"/> of the gap and the spacing tier, or Illegal.
		/// </summary>
		public static byte RefineryFlushStaticTest(World world, BuildingInfluence influence, Player player, IResourceLayer resourceLayer, ActorInfo actorInfo, BuildingInfo bi,
			IReadOnlyList<WVec> dockOffsets, IReadOnlySet<string> valuable, Func<CPos, int> spacingTier,
			IReadOnlyCollection<CPos> zone0, IReadOnlyCollection<CPos> zone1, CPos topLeft)
		{
			if (!StaticCanPlaceBuilding(world, influence, topLeft, actorInfo, bi))
				return RefineryFlushSites.Illegal;

			if (!bi.IsCloseEnoughToBase(world, player, actorInfo, null, topLeft))
				return RefineryFlushSites.Illegal;

			var tier = spacingTier?.Invoke(topLeft) ?? RefineryDemand.SpacingAllowed;
			if (tier == RefineryDemand.SpacingRefused)
				return RefineryFlushSites.Illegal;

			var dockOk = false;
			foreach (var off in dockOffsets)
				if (CheckDockAccess(world, resourceLayer, actorInfo, bi, topLeft, off, valuable) == DockAccess.Clear)
				{
					dockOk = true;
					break;
				}

			if (!dockOk)
				return RefineryFlushSites.Illegal;

			return RefineryFlushSites.Encode(FootprintGap(bi.Tiles(topLeft).ToList(), zone0, zone1), tier == RefineryDemand.SpacingFallbackOnly);
		}

		/// <summary>
		/// REF-2 P1a: the hold reason a widened verdict maps to — Deferred stays a scanning hold,
		/// an empty domain with no preferred claim offered is the claim absence, everything else is
		/// the drained-scan "no site under this pass" (mixed-time evidence, never an emptiness proof).
		/// </summary>
		public static BotQueueTransitionReason RefineryFallbackHoldReason(RefineryFallbackOutcome outcome, bool claimOffered) =>
			outcome switch
			{
				RefineryFallbackOutcome.Deferred => BotQueueTransitionReason.RefineryScanDeferred,
				RefineryFallbackOutcome.Exhausted => BotQueueTransitionReason.RefineryDomainExhausted,
				RefineryFallbackOutcome.NoUniverse when !claimOffered => BotQueueTransitionReason.NoRefineryClaim,
				_ => BotQueueTransitionReason.NoRefinerySite,
			};

		/// <summary>
		/// Deterministic dictionary pick (F-CBL1/F4): lowest tie-break key wins.
		/// `Dictionary.Keys.First()` order is unspecified and could diverge across runtimes; an
		/// explicit order keeps every peer's pick identical. Null/empty yields the default.
		/// </summary>
		public static TKey FirstByOrder<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> items, Func<TKey, long> order) =>
			items == null || items.Count == 0 ? default : items.Keys.OrderBy(order).First();

		/// <summary>
		/// The pending MCV refinery request the queue serves first — lowest ActorID wins (the Frans
		/// twin already picks by ActorID).
		/// </summary>
		public static Actor FirstRequestedRefinery<TValue>(IReadOnlyDictionary<Actor, TValue> requests) =>
			FirstByOrder(requests, a => a.ActorID);

		/// <summary>
		/// FIX-RA-REFINERY / REF-2 P1a: under the refinery law a produced refinery that found no
		/// legal site holds — the completed item stays queued and is retried, never cancelled for
		/// being unplaceable (P1a retention: cancellation was the defect — it ate anchors and
		/// refunds through the re-queue loop). It must not spend the shared failCount budget: a
		/// siteless field would otherwise saturate the latch and stop every other structure
		/// placing. Non-refinery and law-less placements keep the ordinary failure path — the
		/// G2 no-law retention (maintainer ruling 2026-10-16) is decided at the call site via the
		/// raw <c>type == BuildingType.Refinery</c> check; this helper stays the law-scoped query.
		/// </summary>
		public static bool RefineryDefers(bool lawActive, BuildingType type) =>
			lawActive && type == BuildingType.Refinery;

		/// <summary>
		/// REF-2 P1a (maintainer no-cancel class, 2026-10-16): the completed high-value items a
		/// placement failure may never mass- or saturation-cancel without a proven total-domain
		/// exhaustion — today the refinery class (the G3 ruling on radar/tech/war-factory scope
		/// is pending Sol). Membership alone does NOT gate anything: under
		/// <see cref="PlacementProtectionApplies"/> the protection regime exists only while the
		/// refinery law is active — every other item (law off, or a non-member) takes the
		/// unconditional master cancel path.
		/// </summary>
		public static bool RetainedHighValueItem(IReadOnlyCollection<string> refineryTypes, string item) =>
			refineryTypes.Contains(item);

		/// <summary>
		/// Sonnet adjudication of 666ddd0bd (default-off defect): the certificate requirement is
		/// bounded by the refinery law — protection applies ONLY when the law is active AND the
		/// item is a protected-class member. With the law off (or for a non-refinery item) the
		/// relocation mass-cancel, limit-reached and saturation paths must behave exactly like
		/// master, where those cancels are unconditional. World-free: the caller supplies the
		/// law-active state (<c>RefineryLawProvider() != null</c>) and class membership
		/// (<see cref="RetainedHighValueItem"/>).
		/// </summary>
		public static bool PlacementProtectionApplies(bool lawActive, bool protectedClassMember) =>
			lawActive && protectedClassMember;

		/// <summary>
		/// Master-identical terminal binding for a cancel: CancelProduction removes the
		/// LAST same-name item in queue order, so the recorded target is that instance
		/// (fallback: the head item when no same-name entry resolves). Under a live
		/// certificate the resolved last IS the intended item by construction (unique
		/// enabled same-name + resolved == intended), so the same binding is exact on
		/// both the unconditional and cert paths — twins or not, telemetry matches
		/// master byte-for-byte.
		/// </summary>
		public static T CancelBindTarget<T>(IEnumerable<T> queued, Func<T, string> itemNameOf,
			string itemName, T fallback) =>
			queued.LastOrDefault(i => itemNameOf(i) == itemName) ?? fallback;

		/// <summary>
		/// HIGH-VALUE cancel protection (E91BA74C; shared seam per
		/// API_PROPOSAL_2026-10-16_placement_cancel_protection E1283A6D — the Frans guard lane
		/// 01a14475 binds this exact signature): adjudicates whether an automatic placement
		/// cancellation may proceed. The caller supplies EVIDENCE only — this helper owns the
		/// verdict.
		///
		/// Decision table (Sol adjudication of 9d997eb58, F0): role membership is a hint,
		/// not positive cheap+fast evidence — this iteration carries NO Allow verdict.
		/// Ordinary failure triggers never authorize discarding protected value; a future
		/// Allow requires a reviewed concrete policy plus positively resolved cost AND
		/// production-duration evidence with explicit protected-role precedence (category
		/// OR evidence alone is insufficient). <paramref name="cheapFastRoleMember"/>,
		/// <paramref name="resolvedCost"/>, <paramref name="resolvedBuildTicks"/> and the
		/// floor parameters are accepted for seam compatibility and intentionally unused.
		/// - proven protected-role member → RequireCertificate (cancel only under a live
		///   domain-exhaustion certificate);
		/// - anything else → Unresolvable (unknown/unclassified/cheap-fast-hinted items all
		///   hold; absence of proof never reads as cheap).
		/// Unresolvable and RequireCertificate both require a certificate to proceed at CA
		/// call sites; the distinction is diagnostic.
		/// </summary>
		public static PlacementCancelVerdict EvaluatePlacementCancelProtection(
			ActorInfo info, bool protectedRoleMember, bool cheapFastRoleMember,
			int? resolvedCost, int? resolvedBuildTicks, int? protectedFloorCost, int? protectedFloorTicks)
		{
			if (protectedRoleMember)
				return PlacementCancelVerdict.RequireCertificate;

			return PlacementCancelVerdict.Unresolvable;
		}

		/// <summary>
		/// Sol adjudication of 9d997eb58, F2: a demand binds by NAME only — that does not
		/// prove the intended <c>ProductionItem</c> instance. Engine law for
		/// Order.CancelProduction runs on EVERY enabled ProductionQueue trait of the
		/// producer and removes the LAST same-name entry on each
		/// (ProductionQueue.CancelProductionInner), so with more than one same-name entry
		/// the order settles a sibling or removes several items at once; an exhaustion
		/// certificate cannot establish request identity either. The only provable intent
		/// is exactly one same-name entry across the producer's queues, located on an
		/// enabled queue — anything else fails closed. World-free: the caller counts.
		/// EE3B6358: accepted this iteration as cert-mandatory NAME-CLASS disposal while
		/// Allow is unreachable — issuance requires a live certificate regardless of the
		/// verdict (which stays diagnostic-only); if Allow ever returns, the certificate
		/// requirement stands until an instance-proving mechanism is ratified.
		/// </summary>
		public static DemandCancelDisposition DemandCancelVerdict(
			int sameNameOnProducer, int sameNameOnEnabledQueues,
			PlacementCancelVerdict verdict, bool certificateCurrent)
		{
			if (sameNameOnProducer == 0)
				return DemandCancelDisposition.Absent;

			if (sameNameOnProducer != 1 || sameNameOnEnabledQueues != 1)
				return DemandCancelDisposition.AmbiguousHold;

			if (!certificateCurrent)
				return DemandCancelDisposition.ProtectionHold;

			return DemandCancelDisposition.Issued;
		}

		/// <summary>
		/// A966ED70 (E3): an actor-level CancelProduction order dispatches to EVERY enabled
		/// ProductionQueue trait on the producer and removes the last same-name entry on
		/// each — so the order provably settles the caller-intended instance only when the
		/// producer's intended queue is enabled, its enabled queues hold exactly one same-name entry AND the live
		/// last-same-name resolution on the issuing queue is that instance
		/// (<paramref name="engineResolvesToIntended"/>). A head-A/tail-B same-name pair or
		/// a sibling entry on another enabled queue fails closed — the order would settle a
		/// different instance than intended. World-free: the caller counts and resolves.
		/// </summary>
		public static bool CancelOrderTargetsIntended(int sameNameOnEnabledQueues, bool engineResolvesToIntended, bool intendedQueueEnabled) =>
			intendedQueueEnabled && sameNameOnEnabledQueues == 1 && engineResolvesToIntended;

		/// <summary>
		/// FIX-RA-REFINERY: the saturated-placement recovery arm owns a tick whenever the
		/// expansion-nudge arm cannot act — no expansion modules, no recorded failing centre,
		/// or a relocation hold in progress. Gated on module count alone those cases latched
		/// the builder forever.
		/// </summary>
		public static bool LatchRecoveryApplies(int expansionModuleCount, bool hasFailingCenter, bool relocationHold) =>
			expansionModuleCount == 0 || !hasFailingCenter || relocationHold;

		/// <summary>
		/// FIX-RA-REFINERY: ticks the recovery probe timer — due exactly when it reaches zero,
		/// then re-arms to a full delay so each probe waits the same interval and a fresh
		/// episode (reset at saturation) always gets its own window.
		/// </summary>
		public static bool LatchProbeDue(ref int failRetryTicks, int resumeDelay)
		{
			if (--failRetryTicks > 0)
				return false;

			failRetryTicks = resumeDelay;
			return true;
		}

		public static bool QueueSweepDue(BotCooldown cooldown, int tick) => cooldown.Ready(tick);

		public static void StartQueueSweepCooldown(ref BotCooldown cooldown, int tick, int delay) => cooldown.Start(tick, delay);

		public static int QueueSweepPauseFromTick(int transitionTick, int lastVisitTick) => Math.Max(transitionTick, lastVisitTick + 1);

		public static void ResumeQueueSweepCooldown(ref BotCooldown cooldown, bool started, int tick, int disabledFromTick)
		{
			if (started && disabledFromTick >= 0)
				cooldown.Freeze(Math.Max(0, tick - disabledFromTick));
		}

		public static void MakeQueueSweepDue(ref BotCooldown cooldown, int tick)
		{
			if (cooldown.Due > tick)
				cooldown.Due = tick;
		}

		/// <summary>
		/// FIX-RA-REFINERY: a latch probe releases only on real world change against the
		/// saturation-time baseline — fewer buildings (room freed) or more base providers
		/// (new build area). Equal or worse counts hold the latch for another delay.
		/// </summary>
		public static bool LatchProbeReleases(int currentBuildings, int latchedBuildings, int currentProviders, int latchedProviders) =>
			currentBuildings < latchedBuildings || currentProviders > latchedProviders;

		/// <summary>
		/// ECON-A (SPEC_2026-10-05 Part A §3): a demand item queues when it can still reach Ready by
		/// the MCV's ETA — start when `etaTick - buildTime &lt;= now`; an already-late item starts now.
		/// </summary>
		public static bool ExpansionDue(int etaTick, int buildTimeTicks, int now) => etaTick - buildTimeTicks <= now;

		/// <summary>
		/// ECON-A (§2): travel time for the expansion ETA — path length in WDist over the MCV's
		/// nominal speed (WDist per tick), integer division. A pathless or stalled estimate is a
		/// far-future tick (never due) so the caller expires the demand instead of pre-building blind.
		/// </summary>
		public static int ExpansionTravelTicks(long distanceWDist, int speedWDistPerTick) =>
			speedWDistPerTick <= 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, distanceWDist / speedWDistPerTick);

		/// <summary>
		/// ECON-A (§4): the defence pre-build is skipped while it would hold a Ready item on the
		/// bot's only building producer — unless the deploy is already close (within holdSlack).
		/// The refinery never takes this gate: it gates the expansion's economy.
		/// </summary>
		public static bool DefenceHoldPermitted(bool soleProducer, int ticksToEta, int holdSlack) =>
			!soleProducer || ticksToEta <= holdSlack;

		/// <summary>
		/// ECON-A (§1): a defence's strength ordering — the same damage model the squad fuzzy uses
		/// (AttackOrFleeFuzzyCA): Damage * Burst / totalReloadDelay * 100 per DamageWarhead, with the
		/// first BurstDelay counted once per extra shot and the total reload window clamped to
		/// [1, 200] so slow one-shot weapons are not undervalued. 0 for a non-AttackBase actor or one
		/// with no damage warheads.
		/// </summary>
		public static int DefenceStrength(ActorInfo info)
		{
			if (!info.HasTraitInfo<AttackBaseInfo>())
				return 0;

			var sum = 0;
			foreach (var arm in info.TraitInfos<ArmamentInfo>())
			{
				var weapon = arm.WeaponInfo;
				if (weapon == null)
					continue;

				var burst = weapon.Burst;
				var burstDelay = weapon.BurstDelays.IsDefaultOrEmpty ? 0 : weapon.BurstDelays[0];
				var totalReloadDelay = weapon.ReloadDelay + (burstDelay * (burst - 1)).Clamp(1, 200);
				foreach (var warhead in weapon.Warheads.OfType<DamageWarhead>())
					sum += warhead.Damage * burst / Math.Max(1, totalReloadDelay) * 100;
			}

			return sum;
		}

		/// <summary>
		/// ECON-A (§1): the strongest affordable defence — highest strength wins; ties break on the
		/// lowest ActorInfo cost, then the actor name (ordinal). Nothing affordable yields null and
		/// the demand proceeds refinery-only. Inputs arrive precomputed so the rule stays World-free.
		/// </summary>
		public static ActorInfo ChooseExpansionDefence(IReadOnlyList<(ActorInfo Info, int Strength, int Cost)> candidates, int projectedCash)
		{
			ActorInfo best = null;
			var bestStrength = 0;
			var bestCost = 0;
			foreach (var candidate in candidates)
			{
				if (candidate.Cost > projectedCash)
					continue;

				if (best == null || candidate.Strength > bestStrength
					|| (candidate.Strength == bestStrength
						&& (candidate.Cost < bestCost
							|| (candidate.Cost == bestCost && string.CompareOrdinal(candidate.Info.Name, best.Name) < 0))))
				{
					best = candidate.Info;
					bestStrength = candidate.Strength;
					bestCost = candidate.Cost;
				}
			}

			return best;
		}

		// ECON-A-FIX (REVIEW_2026-10-06_econ_a): the review's six findings each get a world-free seam so
		// the regression tests drive the rule, not a harness.

		/// <summary>
		/// ECON-A R1-FIX2: one occupant's verdict on the fog-honest ETA path — Locomotor.IsBlockedBy
		/// under BlockedByActor.Immovable, minus the hidden state: an occupant that is neither ours,
		/// nor legally visible to us (Actor.CanBeViewedByPlayer — a revealed CELL is not a revealed
		/// ACTOR; cloaked, disguised or otherwise hidden actors on lit ground stay unknown), nor
		/// remembered (a frozen footprint handled by <see cref="FrozenOccupantBlocks"/>) is not KNOWN
		/// and never blocks, so adding or removing an unseen enemy actor cannot change the estimate.
		/// Known + immovable and not movable-allied/moving/removable/transit-only/crushable blocks.
		/// </summary>
		public static bool EtaOccupantBlocks(bool known, bool movable, bool allied, bool moving, bool removable, bool transitOnly, bool crushable) =>
			known && !(movable && allied) && !moving && !removable && !transitOnly && !crushable;

		/// <summary>
		/// ECON-A R2: the length of a PathFinder result — the contract returns the path target-to-source
		/// (<see cref="IPathFinder.FindPathToTargetCell"/>), so the path length is the sum of its own
		/// consecutive cell-to-cell segments. There is no source-to-first-cell chord to prepend:
		/// seeding the walk at the source position double-counts the whole route.
		/// </summary>
		public static long ExpansionPathLength(IReadOnlyList<CPos> targetToSource, Func<CPos, WPos> center)
		{
			if (targetToSource == null || targetToSource.Count < 2)
				return 0;

			var previous = center(targetToSource[0]);
			long distance = 0;
			for (var i = 1; i < targetToSource.Count; i++)
			{
				var cell = center(targetToSource[i]);
				distance += (cell - previous).Length;
				previous = cell;
			}

			return distance;
		}

		/// <summary>
		/// ECON-A R4-FIX2: where the traveller's activity chain leaves the journey — the chain's last
		/// positional target decides. A chain with no positional target at all (a WaitFor, a turn in
		/// place, a transform in flight) is Indeterminate: not a redirect, but also not provably still
		/// travelling — <see cref="JourneyRenewsDemand"/> bounds its grace.
		/// </summary>
		public enum ExpansionJourneyState
		{
			/// <summary>The chain's last positional target aims elsewhere — a redirect took the unit.</summary>
			Redirected,

			/// <summary>No positional target on the chain — silence; the existing window decides.</summary>
			Indeterminate,

			/// <summary>The last positional target is still inside the deploy slack — travelling.</summary>
			Committed,
		}

		public static ExpansionJourneyState ExpansionJourney(bool sawAnyTarget, bool lastTargetNearDeploy) =>
			!sawAnyTarget ? ExpansionJourneyState.Indeterminate
				: lastTargetNearDeploy ? ExpansionJourneyState.Committed : ExpansionJourneyState.Redirected;

		/// <summary>
		/// ECON-A R4-FIX2: the idle window renews only for a provably ongoing journey — a Committed
		/// chain on a non-idle traveller, or a unit-less actor (a conyard mid-relocation, whose
		/// continued existence IS the in-flight relocation). Indeterminate chains and idle travellers
		/// do not renew: the demand's ExpiresTick is the bounded silence grace, so an unrelated
		/// targetless activity (WaitFor with a false predicate) can no longer keep a demand alive
		/// forever.
		/// </summary>
		public static bool JourneyRenewsDemand(ExpansionJourneyState state, bool idle, bool hasMobile) =>
			!hasMobile || (state == ExpansionJourneyState.Committed && !idle);

		/// <summary>
		/// ECON-A R1-FIX2: a remembered frozen footprint cell blocks iff it isn't a transit-only cell,
		/// isn't removable by us, and isn't crushable — evaluated on remembered facts only.
		/// </summary>
		public static bool FrozenOccupantBlocks(bool transitOnly, bool removable, bool crushable) =>
			!transitOnly && !removable && !crushable;

		/// <summary>
		/// ECON-A R1-FIX2: remembered crushability — the record's static crush classes overlap the
		/// locomotor's and the remembered owner relationship permits it (enemy owner, or friendly
		/// when the record's static flag allows friendly crushing).
		/// </summary>
		public static bool RememberedCrushable(bool classesOverlap, bool friendliesCrush, bool rememberedAllied) =>
			classesOverlap && (friendliesCrush || !rememberedAllied);

		/// <summary>
		/// ECON-A R5: the demand binding's (producer, item-name) token is unambiguous only while no
		/// same-name item shares the producer — already queued, ordered and still in flight, or bound
		/// to another demand. CancelProduction resolves the LAST same-name item on the queue; a
		/// duplicate would refund or free the wrong item.
		/// </summary>
		public static bool DemandItemUnambiguous(bool sameNameOnProducer, bool boundByOtherDemand) =>
			!sameNameOnProducer && !boundByOtherDemand;

		/// <summary>
		/// ECON-A R3: what the sweep does with a live <c>Actor.ReplacedByActor</c> — the transform edge is a
		/// one-shot transition, consumed by the caller's Deployed flag (the field stays readable on the
		/// disposed MCV forever, so gating is the only thing keeping it from re-firing every sweep).
		/// </summary>
		public enum ExpansionTransformTransition
		{
			/// <summary>No live transform edge (or one already consumed) — keep waiting.</summary>
			Waiting,

			/// <summary>The replacement is an own, live construction yard — the MCV deployed.</summary>
			Deploy,

			/// <summary>The replacement is an own, live non-yard — the journey continues on it.</summary>
			Relocate,

			/// <summary>The replacement is unusable or foreign-owned — the journey died.</summary>
			Fail,
		}

		/// <summary>The transition described above; <paramref name="replacementUsable"/> bundles the
		/// sweep's "alive, in world, ours" check so a disposed or captured yard can never deploy.</summary>
		public static ExpansionTransformTransition ExpansionTransform(
			bool alreadyDeployed, bool hasReplacement, bool replacementUsable, bool replacementYard)
		{
			if (alreadyDeployed || !hasReplacement)
				return ExpansionTransformTransition.Waiting;
			if (!replacementUsable)
				return ExpansionTransformTransition.Fail;
			return replacementYard ? ExpansionTransformTransition.Deploy : ExpansionTransformTransition.Relocate;
		}

		/// <summary>Plug install proof (VP re-review of ae259554d, S2 successor F1): !AcceptsPlug alone is
		/// NOT proof — on pin 0a3f77dbe AcceptsPlug returns false for three different reasons: the slot
		/// doesn't define the type, a dynamic Requirement currently fails, or — requirement-free types
		/// only — the slot's active plug is non-null. For a requirement-free slot the refusal IS the
		/// install (EnablePlug is the sole writer of active): slotDefinesType && !acceptsNow. A
		/// requirement-keyed slot reports availability, never install state (the engine exposes no
		/// public active-state reader), so the refusal only counts when the SAME host accepted the type
		/// when the order was chosen (<paramref name="acceptedAtOrder"/>, captured at order time): the
		/// order was legal and the host then refuses within the bounded proof window, and the install is
		/// the transition that makes the requirement false (S2 ioncannonuplink: !ionc is granted by the
		/// plug itself). A host that was not accepting at order time proves nothing. Whether the plug's
		/// host is still live and owned is decided by <see cref="PlugHostEligible"/>.</summary>
		public static bool PlugInstallProven(bool slotDefinesType, bool requirementKeyed, bool acceptsNow, bool acceptedAtOrder)
			=> slotDefinesType && (requirementKeyed ? acceptedAtOrder && !acceptsNow : !acceptsNow);

		/// <summary>S2 F1: the plug proof is evaluated on the host captured at order time and only while
		/// that host is present, live and owned by the player — a dead, disowned or missing host stays
		/// UNKNOWN (its Pluggable state says nothing about an install on a building we no longer hold).</summary>
		public static bool PlugHostEligible(bool hostFound, bool hostLive, bool hostOwned)
			=> hostFound && hostLive && hostOwned;

		/// <summary>S2 F2: how long a stale watch's item that is really gone (not in the queue) while its
		/// producer still reads live and owned is held before it resolves as an honest UNKNOWN. Sell and
		/// transform clear the queue while the actor is still alive and disable the queue; the actor
		/// is disposed only when the animation ends, which turns the removal into a proven Destruction.
		/// Bounded and deterministic: world ticks, no RNG, no orders. N3 (Opus 0AE14EB2): 600, not 150 — the
		/// longest measured sell or transform animation is 75 ticks, but 53 shipped make sequences whose
		/// frame count comes from the sprite file (Length *) at 100 ms or more per frame could not be
		/// measured statically (td_nod_templeprime: 256 ms, over 150 ticks above 23 frames); 600 tolerates
		/// 93 frames at 256 ms and 60 at 400 ms. An item still held when the game ends emits nothing and
		/// latches nothing; a seat that is eliminated resolves it at once as Elimination.</summary>
		public const int StaleResolveGraceTicks = 600;

		/// <summary>S2 F2: the per-item verdict of one stale-watch sweep (queue left FindQueues).
		/// Resolve = emit the Removed now (a proven cause class exists, or the grace window expired);
		/// Keep = the item is still in the queue, so the queue is merely unobserved — emit nothing
		/// and keep the watch entry; Hold = really gone but inside the grace window.
		/// Elimination, a dead/disposed producer and a captured (not owned) producer resolve at once as
		/// before — those causes are provable at this tick.</summary>
		public static BotStaleItemDecision StaleItemDecision(
			bool stillQueued, bool playerEliminated, bool producerLive, bool producerOwned, int firstGoneTick, int now)
		{
			if (playerEliminated || !producerLive || !producerOwned)
				return BotStaleItemDecision.Resolve;
			if (stillQueued)
				return BotStaleItemDecision.Keep;
			return now - firstGoneTick >= StaleResolveGraceTicks ? BotStaleItemDecision.Resolve : BotStaleItemDecision.Hold;
		}

		/// <summary>S2 F3: AiEconomy config lists BuildingAddons in BOTH BuildingQueues and DefenseQueues,
		/// so two managers sweep one queue and each would observe and emit every item. The observation
		/// state of a category is owned by the first manager created for it: this returns that manager's
		/// slot among <paramref name="earlierSlotCategories"/> (the categories of the slots created so
		/// far, in creation order), or -1 when the new manager is the first of its category and owns it.
		/// Observation only — every manager still ticks and decides exactly as before.</summary>
		public static int ObservationOwnerSlot(IReadOnlyList<string> earlierSlotCategories, string category)
		{
			for (var i = 0; i < earlierSlotCategories.Count; i++)
				if (earlierSlotCategories[i] == category)
					return i;

			return -1;
		}

		/// <summary>PLACEMENT-PROOF-LOCATION-FIX (01a131ba): the occupied-cell proof —
		/// an own, live, name-matching actor occupies the ordered site cell itself. The
		/// ActorMap hit at `site` carries only actors that INFLUENCE that cell; a building
		/// whose footprint marks its top-left '_' never does, so its Location cell is
		/// provably absent. Proven when such an actor is found at the site cell.</summary>
		public static bool OccupiedSiteProven(bool live, bool own, bool nameMatches)
			=> live && own && nameMatches;

		/// <summary>PLACEMENT-PROOF-LOCATION-FIX (01a131ba): the location fallback —
		/// `Tiles(location)` skips '_' cells, so a '_'-top-left footprint (every
		/// ^TDPROC refinery, td_gdi_repairfacility) never occupies its own Location in
		/// BuildingInfluence and the occupied-cell proof can never find it at `site`.
		/// Its own Location IS still `site` (the order's top-left), so an own, live,
		/// name-matching actor whose Location equals the ordered site proves placement:
		/// name+owner+liveness already bind the candidate, and a matching actor standing
		/// at the order's top-left is exactly the evidence the request asked for.</summary>
		public static bool LocationSiteProven(bool live, bool own, bool nameMatches, bool locationEqualsSite)
			=> live && own && nameMatches && locationEqualsSite;

		/// <summary>QUEUE-REMOVAL-DISCRIMINATOR (01a13686): the removal-cause ladder for an
		/// item that left its queue — every rung is event-local state resolved at the emit
		/// tick, never intent or correlation. Elimination trumps all (the seat ended); a
		/// dead or disposed producer is proven destroyed (kill: Health.IsDead is true before
		/// Killed, so only a kill or a disposal gives !producerLive). Sell and transform
		/// (INotifySold.Selling / INotifyTransform.BeforeTransform) ALSO ClearQueue and disable the
		/// queue, but the actor still reads live until its animation ends — S2 successor F2 holds
		/// those removals for a bounded grace window so the disposal can resolve them as Destruction;
		/// a live producer owned by someone else was captured (OnOwnerChanged → ClearQueue
		/// is unconditional). DISCRIMINATOR-REPAIR (01a13908, Sol adjudication
		/// 2026-10-14): the buildable-absence rung emits Unbuildable as a DIAGNOSTIC
		/// predicate only — CancelUnbuildableItems is cached-set gated and prefers
		/// migration, so observed absence is not a receipt that the engine evicted this
		/// item (an uninstrumented removal plus prerequisite loss before the next probe
		/// reads identically). Evidence classifies a bare Unbuildable UNKNOWN like None (only a receipt-backed EvictedUnbuildable, E6, is admitted);
		/// queueSeen still gates the probe because a stale watch on a live, owned queue
		/// is not even diagnostic buildability evidence.</summary>
		public static BotQueueCancellationClass RemovalCauseClass(
			bool playerEliminated, bool producerLive, bool producerOwned, bool queueSeen, bool itemBuildable,
			bool unbuildableEvicted = false, bool producerSetDisabled = false)
		{
			if (playerEliminated)
				return BotQueueCancellationClass.Elimination;
			if (!producerLive)
				return BotQueueCancellationClass.Destruction;
			if (!producerOwned)
				return BotQueueCancellationClass.Captured;
			// S2-RECEIPT-02: the engine's ClearQueue ran because every production trait of this queue type was
			// disabled (the last producer lost). It refunds and clears every item and wipes the eviction receipts,
			// so no receipt exists for the item. This class supersedes EvictedUnbuildable for that removal.
			if (producerSetDisabled)
				return BotQueueCancellationClass.ProducerDisabledCleared;
			// E6 (RC01-OUTER01): the engine's receipt proves CancelUnbuildableItems evicted this exact
			// item. It outranks the diagnostic Unbuildable predicate, and the stale-watch gate does not
			// revoke it. A receiptless queueSeen && !buildable still returns Unbuildable.
			if (unbuildableEvicted)
				return BotQueueCancellationClass.EvictedUnbuildable;
			if (queueSeen && !itemBuildable)
				return BotQueueCancellationClass.Unbuildable;
			return BotQueueCancellationClass.None;
		}

		/// <summary>
		/// REPAIR-B3 (SPEC_2026-10-09 §3): the admission gate — reserve the claim's WHOLE covered
		/// set atomically under the provider's current coverage-model version. False = refuse
		/// admission (the caller clears the pending pick and returns without queueing or binding):
		/// a null claim, a contested member, or a stale-model set must never reach the queue, so
		/// two queues can never split the set and each admit a duplicate.
		/// </summary>
		public static bool RefineryReservationAdmits(
			IBotExpansionTargetProvider law, RefineryAnchorClaim? claim, object owner, int untilTick)
			=> claim != null && law.TryReserveRefineryAnchors(
				claim.Value.Anchor,
				law.RefineryClaimCoveredAnchors(claim.Value.Anchor),
				owner, untilTick, law.RefineryCoverageModelVersion);

		/// <summary>
		/// REPAIR-B3: the bound refinery's anchor reservation renews with the demand — against the
		/// CURRENT covered set and the live coverage-model version, so a stale-model or contested
		/// renewal refuses and the demand falls back to a fresh claim at placement (the law's
		/// one-refinery-per-anchor rule stands either way). Holds on members that drifted out of
		/// coverage lapse at their own expiry. Clears <see cref="ExpansionDemand.ReservedClaim"/>
		/// whenever the renewal cannot stand.
		/// </summary>
		public static void RenewRefineryReservation(
			IBotExpansionTargetProvider law, ExpansionDemand demand, int untilTick)
		{
			if (law == null || demand.RefineryItem == null
				|| !law.TryReserveRefineryAnchors(
					demand.ReservedClaim.Value.Anchor,
					law.RefineryClaimCoveredAnchors(demand.ReservedClaim.Value.Anchor),
					demand, untilTick, law.RefineryCoverageModelVersion))
				demand.ReservedClaim = null;
		}

		/// <summary>
		/// REPAIR-B3: resolve an offered claim after the site search — a legal selected site
		/// commits AT THE SITE (the provider publishes pending coverage for the whole in-radius
		/// set around it and clears the reservations); no legal site frees <paramref name="owner"/>'s
		/// whole reserved set at the failure point (lead ruling 2026-10-10: a contested anchor must
		/// recycle fast — the per-site fail cooldown alone bounds the retry) and parks the anchor
		/// FOR THAT OWNER so its own re-reserve waits the cooldown while another demand can bind it
		/// at once. True = the caller queues the placement order; false = no refinery placed.
		/// </summary>
		public static bool CommitRefineryClaimOrPark(
			IBotExpansionTargetProvider law, RefineryAnchorClaim claim, CPos? placedSite, object owner)
		{
			if (placedSite != null)
			{
				law.RefineryClaimCommitted(claim.Anchor, placedSite.Value);
				return true;
			}

			law.ReleaseRefineryAnchors(owner);
			law.RefineryClaimPlacementFailed(claim.Anchor, owner);
			return false;
		}

		/// <summary>
		/// REPAIR-B3: teardown frees the demand's reservations by OWNER key — shared by the
		/// lapse (ExpireExpansionDemand) and the binding-unwind (VerifyDemandBinding) paths.
		/// Never recompute the admission-time covered set here: it may have drifted (members
		/// taken, covered or re-modelled), and a recomputed set can leak a live hold. Idempotent.
		/// </summary>
		public static int ReleaseRefineryReservations(IBotExpansionTargetProvider law, object owner) =>
			law?.ReleaseRefineryAnchors(owner) ?? 0;
	}

	/// <summary>
	/// Per-producer lifecycle of the cash-starvation clock. A run is (producer, wanted item) and counts only
	/// sweeps that are ELIGIBLE: queue idle, producer available, the cash floor the only veto. Any ineligible
	/// sweep, a different wanted item, an admission, or a producer leaving the live set drops the run, so a
	/// later floor block always restarts from zero and no item inherits another's age. Pure state, integer
	/// ticks, no RNG; runs persist through game-save data (StartTick survives save/load) while all other
	/// manager sweep state stays transient.
	/// </summary>
	public sealed class CashStarvationClock
	{
		readonly Dictionary<uint, (string Item, int Since)> runs = new Dictionary<uint, (string Item, int Since)>();

		/// <summary>Save eligible starvation runs in producer order for deterministic game-save data.</summary>
		public List<MiniYamlNode> SaveState() => runs.OrderBy(kv => kv.Key)
			.Select(kv => new MiniYamlNode("Run", "", new List<MiniYamlNode>
			{
				new("Producer", FieldSaver.FormatValue(kv.Key)),
				new("Item", FieldSaver.FormatValue(kv.Value.Item)),
				new("Since", FieldSaver.FormatValue(kv.Value.Since))
			})).ToList();

		/// <summary>Restore the exact qualifying start tick; a missing run keeps its normal fresh-start behavior.</summary>
		public void RestoreState(IEnumerable<MiniYamlNode> savedRuns)
		{
			runs.Clear();
			foreach (var savedRun in savedRuns ?? Enumerable.Empty<MiniYamlNode>())
			{
				var fields = savedRun.Value.ToDictionary();
				var producer = FieldLoader.GetValue<uint>("Producer", fields["Producer"].Value);
				var item = FieldLoader.GetValue<string>("Item", fields["Item"].Value);
				var since = FieldLoader.GetValue<int>("Since", fields["Since"].Value);
				if (producer == 0 || string.IsNullOrEmpty(item) || since < 0 || !runs.TryAdd(producer, (item, since)))
					throw new InvalidDataException("Invalid or duplicate cash-starvation clock save state.");
			}
		}

		/// <summary>Feed one sweep: an eligible sweep starts (or continues) the run for this item; anything else ends it.</summary>
		public void Observe(uint producer, string item, bool eligible, int now)
		{
			if (!eligible)
			{
				runs.Remove(producer);
				return;
			}

			if (!runs.TryGetValue(producer, out var run) || run.Item != item)
				runs[producer] = (item, now);
		}

		/// <summary>The producer cannot take a new item this sweep (busy, held, relocation-held, latched, nothing wanted) or just admitted one.</summary>
		public void Reset(uint producer) => runs.Remove(producer);

		/// <summary>A global placement latch prevents every producer from progressing.</summary>
		public void ResetAll() => runs.Clear();

		/// <summary>Drop every producer not seen this sweep (disabled or destroyed queues).</summary>
		public void Retain(ISet<uint> live)
		{
			List<uint> gone = null;
			foreach (var producer in runs.Keys)
				if (!live.Contains(producer))
					(gone ??= new List<uint>()).Add(producer);

			if (gone != null)
				foreach (var producer in gone)
					runs.Remove(producer);
		}

		public bool Starved(uint producer, string item, int now, int starveTicks) =>
			runs.TryGetValue(producer, out var run) && run.Item == item && BaseBuilderQueueEvalCA.CashStarved(run.Since, now, starveTicks);

		public int Tracked => runs.Count;
	}

	// REPLAY-HEALTH-LOGGER (ACK-2, task 01a12023): record-only queue transitions for the
	// bounded runtime logger. Observers live on the bot's PlayerActor, are resolved once, and
	// must not issue orders, mutate world state, or consume RNG. Schema-2 contract: Cancelled
	// carries event-local player_active/producer_live/cancellation_class; a field that cannot
	// be resolved at the emit site is null/None — never inferred from a pulse.
	//
	// Resolution semantics (Sol review 22861e442 F1-F5; VP consumer-fit fix 01a121b6):
	// - Queued/Ready emit when the per-tick queue probe OBSERVES the item — the exact tick
	//   the engine applied the production order / completed the item, not the tick the
	//   manager happened to sweep (WaitTicks and the latch early-return would otherwise lag).
	// - PlacementOrdered/CancelOrdered are REQUEST INTENT records, emitted at the decision
	//   tick when an order goes out. They are never terminal.
	// - Placed/Cancelled are PROVEN terminal RESOLUTIONS only. Disappearance of the bound
	//   item is correlation, not proof: ProductionQueue cleanup (tech-cap refund,
	//   infinite-trim, dead-producer disable) removes items too. Placed emits only when the
	//   building actor exists on the ordered cell (or the plug slot accepted then refused the
	//   plug) — builder-unit BuildOnSite can land ticks later or never, so the request stays
	//   armed in a bounded awaiting-proof window and ends Removed + intent reason otherwise.
	//   Cancelled emits only on the Infinite-flag flip CancelProductionInner performs; every
	//   other cancel-related removal is indistinguishable from engine cleanup and resolves
	//   Removed + intent reason (cause UNKNOWN).
	// - An item that leaves with no pending request is an engine or module-side removal:
	//   emitted as Removed, classified only from event-local state (Elimination / Destruction
	//   / None = UNKNOWN). The module's demand cancels register via NoteExternalCancel so the
	//   CancelOrdered intent is on record; the removal still resolves Removed unless proven.
	// - EpisodeId is per queue-item instance: the same type name re-queued is a new episode;
	//   0 = UNKNOWN (baseline items, producer-less latch records).
	// - All probe/tracker state is lazy: with no observer trait registered the emit path is
	//   one null check and nothing is allocated.

	/// <summary>
	/// HIGH-VALUE cancel protection (E91BA74C / API_PROPOSAL_2026-10-16 E1283A6D): the
	/// verdict of <c>BaseBuilderQueueEvalCA.EvaluatePlacementCancelProtection</c>. Allow =
	/// proceed — unreachable this iteration (Sol adjudication of 9d997eb58, F0: role
	/// membership is a hint, not positive cheap+fast evidence; no-Allow/fail-closed until a
	/// ratified policy plus positively resolved cost AND duration evidence exists);
	/// RequireCertificate = a proven protected item, cancel only under a live
	/// domain-exhaustion certificate; Unresolvable = the caller could not prove a class —
	/// fails closed (protected) until a certificate authorizes.
	/// </summary>
	public enum PlacementCancelVerdict { Allow, RequireCertificate, Unresolvable }

	/// <summary>
	/// F2 (Sol adjudication of 9d997eb58): the disposition of a demand-unwind cancel —
	/// distinguishes held from issued/settled. Absent = nothing same-name queued (the
	/// order would no-op). AmbiguousHold = same-name entries beyond the bound one (or the
	/// only one sits on a disabled queue) — name-only intent unprovable, never cancel.
	/// ProtectionHold = unique intent but no Allow verdict and no live certificate.
	/// Issued = the order was queued; the queue entry is being settled by the engine.
	/// </summary>
	public enum DemandCancelDisposition { Absent, AmbiguousHold, ProtectionHold, Issued }

	public enum BotQueueTransitionKind { Queued, Ready, Placed, Cancelled, Held, Resumed, Removed, PlacementOrdered, CancelOrdered }

	public enum BotQueueTransitionReason
	{
		None,
		LimitReached,
		NoRefinerySite,
		SaturationLatch,
		RelocationLatch,
		DemandHold,
		CrawlHold,
		FrontBackHold,
		DemandCancel,

		/// <summary>REF-2 P1a: a held law refinery with no claimable anchor offered AND an empty
		/// widened reach domain — distinct from <see cref="NoRefinerySite"/> (a drained pass).</summary>
		NoRefineryClaim,

		/// <summary>REF-2 P1a: a held law refinery whose widened fallback scan is still
		/// materializing or revalidating under its cell budget — the scanning hold.</summary>
		RefineryScanDeferred,

		/// <summary>REF-2 P1a (maintainer ruling 2026-10-16): the fallback pass enumerated the
		/// total domain at the unrestricted relaxation tier and found no legal cell — the
		/// proven exhaustion that is the ONLY permitted cancel of a completed refinery.</summary>
		RefineryDomainExhausted,

		/// <summary>E91BA74C/D831BBCB: an automatic cancel was refused by
		/// <see cref="PlacementCancelVerdict"/> — the item is protected or unclassifiable
		/// and no live exhaustion certificate authorized the settle. Held, not removed.</summary>
		ProtectionHold,

		/// <summary>DEFENCE-READY-01 slice 1: a READY defence waits for a forecast arrival, on the READY watchdog's clock.</summary>
		DefenceReadyHold,

		/// <summary>REF-LOSS-CANCEL-01: the building in production was cancelled because the last refinery is lost (the refinery goes next).</summary>
		RefineryLost,
		DefSiteExpiredCrawl,
		DefLaneRetryNext,
		DefRequestExpiredNoSite,
		DefRequestReopened,
		FragileNoUnprotectedCell,
		BunkerNoStrategicCell,
	}

	public enum BotQueueCancellationClass
	{
		None,
		Production,
		Destruction,
		Elimination,

		/// <summary>QUEUE-REMOVAL-DISCRIMINATOR (01a13686): the producer actor is alive
		/// but owned by another player at the emit tick — an ownership change cleared
		/// the queue (INotifyOwnerChanged → ClearQueue). A proven capture, not an
		/// unproven drop.</summary>
		Captured,

		/// <summary>QUEUE-REMOVAL-DISCRIMINATOR (01a13686): the item left a live, owned,
		/// still-observed queue while absent from that queue's own BuildableItems set —
		/// the exact set CancelUnbuildableItems diffs to evict. DISCRIMINATOR-REPAIR
		/// (01a13908, Sol adjudication 2026-10-14): diagnostic-only, NEVER
		/// evidence-admitted — the engine's eviction is cached-set gated and prefers
		/// migration, so absence is not a receipt the routine ran. Serialized on the
		/// raw row for diagnosis; the capture latches UNKNOWN like None.</summary>
		Unbuildable,

		/// <summary>RC01-OUTER01 (E5): the item left a live, owned queue and the engine's
		/// CancelUnbuildableItems eviction receipt is bound to that exact ProductionItem and this
		/// episode (E1). The only admitted proof of an unbuildable eviction. Evidence admits it on the
		/// Removed path alone and never as a cancellation class. Appended last: no value is renumbered.</summary>
		EvictedUnbuildable,

		/// <summary>S2-RECEIPT-02: the item left a live, owned queue because the engine's ClearQueue ran with every
		/// production trait of the queue type disabled (the last producer lost, e.g. the last construction yard).
		/// Bound at the first sweep that sees the item gone, like EvictedAtFirstGone. Evidence admits it on the
		/// Removed path as an accounted, proven cause. Appended last: no value is renumbered.</summary>
		ProducerDisabledCleared
	}

	public readonly struct BotQueueTransition
	{
		public readonly int Tick;
		public readonly string ItemId;
		public readonly string Queue;
		public readonly BuildingType Category;
		public readonly uint ProducerActorId;
		public readonly uint EpisodeId;
		public readonly BotQueueTransitionKind Kind;
		public readonly BotQueueTransitionReason Reason;
		public readonly bool PlayerActive;
		public readonly bool? ProducerLive;
		public readonly BotQueueCancellationClass CancellationClass;

		/// <summary>REF-LATENCY-01: the cell a placement order named (PlacementOrdered, and the Placed or Removed that resolves it); null = none.</summary>
		public readonly CPos? Site;

		/// <summary>REF-LATENCY-01: the actor that proved a Placed (the placement receipt); 0 = none (a plug, or not a proven placement).</summary>
		public readonly uint PlacedActorId;
		public readonly CrawlPlacementProof Crawl;

		public BotQueueTransition(int tick, string itemId, string queue, BuildingType category, uint producerActorId,
			uint episodeId, BotQueueTransitionKind kind, BotQueueTransitionReason reason, bool playerActive, bool? producerLive,
			BotQueueCancellationClass cancellationClass, CPos? site = null, uint placedActorId = 0, CrawlPlacementProof crawl = default)
		{
			Tick = tick;
			ItemId = itemId;
			Queue = queue;
			Category = category;
			ProducerActorId = producerActorId;
			EpisodeId = episodeId;
			Kind = kind;
			Reason = reason;
			PlayerActive = playerActive;
			ProducerLive = producerLive;
			CancellationClass = cancellationClass;
			Site = site;
			PlacedActorId = placedActorId;
			Crawl = crawl;
		}
	}

	public interface IBotBuildQueueObserver
	{
		/// <summary>BDL-COMPLETE-01: false = this observer does not turn the transition seam on. Read once, when the observers resolve.</summary>
		bool ObservesQueueTransitions => true;

		void OnQueueTransition(in BotQueueTransition transition);
	}

	/// <summary>
	/// REPLAY-HEALTH-LOGGER: per-item episode and emit dedupe state. Keys are the queue item
	/// objects themselves (reference identity), so a re-queued same-name item is a distinct
	/// episode. Maps are bounded by the number of live queued items and producers — never
	/// cumulative history. All entry points are world-free seams for the regression tests.
	/// </summary>
	public sealed class BotQueueEpisodeTracker
	{
		readonly Dictionary<object, uint> episodes = [];
		readonly HashSet<object> readyAnnounced = [];
#if CAMEO_DEV_LOGGING
		readonly HashSet<object> refinerySweeps = [];

		public bool FirstRefinerySweep(object item) => episodes.ContainsKey(item) && refinerySweeps.Add(item);
#endif
		readonly Dictionary<uint, (object ItemRef, string Item, BotQueueTransitionKind Kind, BotQueueTransitionReason Reason)> last = [];
		uint nextEpisode = 1;

		/// <summary>Assigns a fresh episode id to a newly observed queue item.</summary>
		public uint BeginEpisode(object item) => episodes[item] = nextEpisode++;

		/// <summary>The item's episode id, or 0 = UNKNOWN when it predates observation.</summary>
		public uint EpisodeOf(object item) => item != null && episodes.TryGetValue(item, out var e) ? e : 0;

		/// <summary>Drops the item's episode and Ready flag — it left the queue.</summary>
		public void EndEpisode(object item)
		{
			if (item == null)
				return;

			episodes.Remove(item);
			readyAnnounced.Remove(item);
#if CAMEO_DEV_LOGGING
			refinerySweeps.Remove(item);
#endif
		}

		/// <summary>True the first time a Done head item is announced — once per item instance.</summary>
		public bool AnnounceReady(object item) => readyAnnounced.Add(item);

		/// <summary>Drops a producer's dedupe entry — called when its queue leaves the probe
		/// (dead/disposed), keeping <paramref name="producerId"/> history bounded to live
		/// producers plus any in-flight episode.</summary>
		public void DropProducer(uint producerId) => last.Remove(producerId);

		/// <summary>Suppresses an identical consecutive transition (a Held re-swept every
		/// tick emits once); item reference identity keeps a re-queued same-name item a new
		/// episode. Only identical consecutive tuples dedupe — a real alternation
		/// (Held/CrawlHold <-> Held/DemandHold) is a transition and still emits.</summary>
		public bool EmitGate(uint producerId, object itemRef, string item, BotQueueTransitionKind kind, BotQueueTransitionReason reason)
		{
			if (last.TryGetValue(producerId, out var l) && ReferenceEquals(l.ItemRef, itemRef) && l.Item == item && l.Kind == kind && l.Reason == reason)
				return false;

			last[producerId] = (itemRef, item, kind, reason);
			return true;
		}
	}

	/// <summary>What a pending request resolves to at an observation point — the caller
	/// performs the emit/effect. World-free so the regression tests enumerate the map.</summary>
	public enum BotQueuePendingResolution
	{
		/// <summary>No record yet — the request stays armed.</summary>
		Unresolved,

		/// <summary>Per-item engine evidence exists — emit the requested kind
		/// (Placed on site proof; never for Cancelled on a removal).</summary>
		EmitRequested,

		/// <summary>Emit Removed carrying the request's reason — the intent stays on
		/// record but the cause is UNKNOWN (schema-2 non-pass).</summary>
		EmitRemoved,

		/// <summary>The item left with no proof yet — keep the request armed for the
		/// bounded proof window (a builder unit's BuildOnSite can still land).</summary>
		KeepAwaitingProof
	}

	/// <summary>S2 F2: the verdict for one item of a stale watch (its queue left FindQueues) —
	/// see <see cref="BaseBuilderQueueEvalCA.StaleItemDecision"/>.</summary>
	public enum BotStaleItemDecision
	{
		/// <summary>Emit the removal now: a proven cause class exists, or the grace window expired.</summary>
		Resolve,

		/// <summary>The item is still in the queue: unobserved, not emptied — emit nothing, keep watching.</summary>
		Keep,

		/// <summary>Really gone with a live, owned producer — held for the bounded grace window.</summary>
		Hold
	}

	/// <summary>A terminal request in flight — resolves to a record on the tick the item
	/// actually leaves the queue. Item is null when only the name is known (module-side
	/// demand cancels); such an entry resolves against the next removed same-name item.
	/// Requests and confirmed lifecycle stay separate: a pending older than
	/// <see cref="MaxInFlightTicks"/> whose item is still queued is a rejected or lost order
	/// — it is dropped so the eventual removal classifies fresh instead of wearing a stale
	/// request's label. Queue removal is NEVER terminal proof by itself: a competing
	/// cleanup or cancellation can remove the same item within the window.</summary>
	public sealed class BotQueuePendingTerminal
	{
		/// <summary>QueueOrder latency is ~1-2 ticks on an idle wire, but the observed
		/// PlaceBuilding intent→removal lag reaches ~19 ticks under load
		/// (RCA_2026-10-13_placement_order_never_lands_devin.md: 12–19 ticks across the
		/// ra1/m1/m2 sentinel episodes). A request older than this never resolved; the
		/// bound covers the worst observed order latency plus margin so a delayed-wire
		/// placement can still arm its proof window instead of expiring Removed.</summary>
		public const int MaxInFlightTicks = 24;

#if CAMEO_DEV_LOGGING
		// Per-episode order-time snapshots. Overflow is fail-closed, never a partial proof.
		public const int MaxPlacementBaselines = 8;
		public const int MaxQueuePendingBaselines = 256;
		public const int MaxBaselineActorIds = 32;
		public readonly List<(CPos Site, int Tick, HashSet<uint> Existing)> PlacementBaselines = [];
		public bool PlacementBaselineOverflow;
		public bool PlacementAmbiguous;
		public bool HasUsablePlacementBaseline(int now) => !PlacementBaselineOverflow
			&& PlacementBaselines.Any(b => now - b.Tick <= MaxInFlightTicks);

		public void AddPlacementBaseline(CPos site, int tick, IEnumerable<uint> existing)
		{
			if (PlacementBaselineOverflow || PlacementBaselines.Count >= MaxPlacementBaselines)
			{
				PlacementBaselineOverflow = true;
				PlacementBaselines.Clear();
				return;
			}

			var ids = existing.Distinct().Take(MaxBaselineActorIds + 1).ToArray();
			if (ids.Length > MaxBaselineActorIds)
			{
				PlacementBaselineOverflow = true;
				PlacementBaselines.Clear();
				return;
			}

			PlacementBaselines.Add((site, tick, new HashSet<uint>(ids)));
		}

		public uint UniqueNewPlacement(int now, Func<CPos, IEnumerable<uint>> actorsAt)
		{
			PlacementAmbiguous = false;
			if (!HasUsablePlacementBaseline(now))
				return 0;

			var candidates = new HashSet<uint>();
			foreach (var baseline in PlacementBaselines)
			{
				if (now - baseline.Tick > MaxInFlightTicks)
					continue;

				foreach (var id in actorsAt(baseline.Site))
					if (id != 0 && !baseline.Existing.Contains(id))
					{
						candidates.Add(id);
						if (candidates.Count > 1)
						{
							PlacementAmbiguous = true;
							return 0;
						}
					}
			}

			return candidates.Count == 1 ? candidates.First() : 0;
		}
#endif

		public object Item;
		public string ItemName;
		public BotQueueTransitionKind Kind;
		public BotQueueTransitionReason Reason;
		public BotQueueCancellationClass Class;
		public int IssuedTick;

		/// <summary>The cell the placement order targeted — Placed proof is an actor of the
		/// ordered type occupying it (a builder unit's BuildOnSite lands there late or never).</summary>
		public CPos? Site;

		/// <summary>REF-LATENCY-01: the actor the last successful placement proof found at <see cref="Site"/> (0 = none yet, or a plug).</summary>
		public uint ProvenActorId;
		public CrawlPlacementProof Crawl;

		/// <summary>Non-null for PlacePlug requests: the plug type whose host slot flipping to
		/// occupied (AcceptsPlug false) is the proof — plugs create no actor.</summary>
		public string PlugType;

		/// <summary>S2 F1: the Pluggable host actor the order chose (0 = none captured). The install proof
		/// is evaluated on this host only, and only while it is live and owned.</summary>
		public uint PlugHostId;

		/// <summary>S2 F1: the chosen host's AcceptsPlug(PlugType) at order time (true by construction,
		/// the candidate list filters on it). A requirement-keyed refusal proves the install only when
		/// the host accepted at order time.</summary>
		public bool PlugAcceptedAtOrder;

		/// <summary>Bound at issue for cancel requests on an Infinite item — the flag flip to
		/// false on the still-queued item is CancelProductionInner's unique signature.</summary>
		public bool WasInfinite;

		/// <summary>The bound item left the queue without proof; the request stays armed only
		/// for the bounded proof window (IssuedTick restarts at the removal tick).</summary>
		public bool AwaitingProof;

		/// <summary>RC01-OUTER01 (E1/E7): the engine eviction receipt result, bound and consumed once at
		/// the FIRST removal detection. The engine receipt expires 64 ticks after the eviction, and a
		/// Placed request can await proof longer, so the emit path reads this stored value and never
		/// queries the engine. A name-only request cannot bind a receipt (the engine keys by reference).</summary>
		public bool UnbuildableEvicted;

		/// <summary>S2-RECEIPT-02: the producer set was disabled (the engine ClearQueue ran) at the removal, bound at first
		/// detection with UnbuildableEvicted; the emit path reads it and never asks the queue again.</summary>
		public bool ProducerDisabled;

		/// <summary>S2 F1 world-free seam: the plug install proof for this request, from the facts the
		/// caller reads off the captured host's slot. False for a non-plug request and for an
		/// ineligible (dead, disowned or missing) host.</summary>
		public bool PlugProven(bool hostEligible, bool slotDefinesType, bool requirementKeyed, bool acceptsNow)
			=> PlugType != null && hostEligible
				&& BaseBuilderQueueEvalCA.PlugInstallProven(slotDefinesType, requirementKeyed, acceptsNow, PlugAcceptedAtOrder);

		/// <summary>World-free seam: the request is stale when its item is still queued
		/// <see cref="MaxInFlightTicks"/> after issue.</summary>
		public bool Stale(int now) => now - IssuedTick > MaxInFlightTicks;

		/// <summary>World-free seam: a bound request matches only its item instance — the
		/// engine removes that exact ProductionItem (callers bind the LAST same-name item for
		/// cancels because CancelProduction resolves the last same-name entry). A name-only
		/// request resolves against the next removed same-name item. Entries awaiting proof
		/// are no longer bound to a queued item and can never match a later removal.</summary>
		public bool Matches(object itemRef, string itemName)
			=> !AwaitingProof && (ReferenceEquals(Item, itemRef) || (Item == null && ItemName == itemName));

		/// <summary>The bound item just left the queue. Disappearance alone never proves a
		/// terminal — the engine's own cleanup removes items too — so a cancel request always
		/// resolves Removed + intent reason, and a placement request emits Placed only when the
		/// site already carries the actor (proven beats queue staleness: the building exists).
		/// Otherwise it stays armed for the bounded proof window.</summary>
		public BotQueuePendingResolution ResolveOnRemoval(int now, bool queueSeen, bool placementProven)
		{
			if (Kind == BotQueueTransitionKind.Placed && placementProven)
				return BotQueuePendingResolution.EmitRequested;

			if (!queueSeen || Stale(now))
				return BotQueuePendingResolution.EmitRemoved;

			return Kind == BotQueueTransitionKind.Placed
				? BotQueuePendingResolution.KeepAwaitingProof
				: BotQueuePendingResolution.EmitRemoved;
		}

		/// <summary>Tick-scan decision while armed awaiting actor proof: the actor landing on
		/// the site resolves Placed; expiry or player elimination resolves Removed + reason.</summary>
		public BotQueuePendingResolution ResolveWhileAwaiting(int now, bool placementProven, bool playerEliminated)
		{
			if (placementProven)
				return BotQueuePendingResolution.EmitRequested;

			return Stale(now) || playerEliminated
				? BotQueuePendingResolution.EmitRemoved
				: BotQueuePendingResolution.Unresolved;
		}

		/// <summary>The only provable cancellation: CancelProductionInner flips
		/// item.Infinite to false while the item stays queued — a signature no cleanup path
		/// produces. Bound-item + flag transition together, so a sibling or an unrelated
		/// infinite item flipping cannot satisfy it.</summary>
		public bool CancelProvenByFlagFlip()
			=> Item is ProductionItem pi && CancelProvenByFlagFlip(pi.Infinite);

		/// <summary>World-free seam over the bound item's current Infinite flag.</summary>
		public bool CancelProvenByFlagFlip(bool infiniteNow)
			=> Kind == BotQueueTransitionKind.Cancelled && !AwaitingProof && WasInfinite && Item != null && !infiniteNow;
	}

	/// <summary>Per-queue probe state for one manager category: the last observed item set
	/// plus terminal requests awaiting resolution. Bounded by queue length — no history.
	/// SeenTick marks the last probe sweep the queue appeared in; a stale watch means the
	/// producer's trait disabled (dead) and its contents resolve as removals.</summary>
	public sealed class BotQueueWatch
	{
		public readonly HashSet<object> Items = [];
		public readonly List<BotQueuePendingTerminal> Pending = [];
		public int SeenTick = -1;

		/// <summary>S2 F2: the tick each item was first seen really gone while the watch was stale.
		/// Bounded by the item count; cleared when the queue is observed again.</summary>
		public readonly Dictionary<object, int> GoneSince = [];

		/// <summary>S2-RECEIPT-01: items whose engine eviction receipt was bound and consumed at the FIRST stale
		/// sweep that saw them gone. The receipt lives 64 engine ticks while the grace window holds the item for
		/// <see cref="BaseBuilderQueueEvalCA.StaleResolveGraceTicks"/>, so a receipt read at resolve time has always
		/// expired (RCA E6E2C60F: conyard lost, queued building evicted, Removed class None, DROPPED_TELEMETRY).
		/// The stored positive result feeds the same cause ladder at resolve. Bounded by the item count; cleared
		/// with GoneSince.</summary>
		public readonly HashSet<object> EvictedAtFirstGone = [];

		/// <summary>S2-RECEIPT-02: items whose queue had every production trait disabled when first seen gone (the engine
		/// ClearQueue ran). Bound once at the first sweep, like EvictedAtFirstGone. Bounded by the item count.</summary>
		public readonly HashSet<object> QueueDisabledAtFirstGone = [];

		/// <summary>S2 F2: one stale sweep over the watched items (the queue left FindQueues). Records
		/// first-gone ticks for held items, forgets items that are still queued, and returns the items
		/// to resolve now (null = none). The caller resolves them and removes them from Items.</summary>
		public List<object> StaleSweep(Func<object, bool> stillQueued, bool playerEliminated,
			bool producerLive, bool producerOwned, int now, Func<object, bool> bindEviction = null,
				Func<object, bool> bindQueueDisabled = null)
		{
			List<object> resolve = null;
			foreach (var item in Items)
			{
				var firstSeenGone = !GoneSince.TryGetValue(item, out var firstGone);
				if (firstSeenGone)
					firstGone = now;

				switch (BaseBuilderQueueEvalCA.StaleItemDecision(
					stillQueued(item), playerEliminated, producerLive, producerOwned, firstGone, now))
				{
					case BotStaleItemDecision.Keep:
						GoneSince.Remove(item);
						EvictedAtFirstGone.Remove(item);
						QueueDisabledAtFirstGone.Remove(item);
						break;
					case BotStaleItemDecision.Hold:
						GoneSince[item] = firstGone;
						// S2-RECEIPT-01: bind the engine eviction receipt once, at the first sweep that sees the item
						// gone (the receipt is 64 ticks old at most then); the result is kept for the resolve.
						if (firstSeenGone && bindEviction != null && bindEviction(item))
							EvictedAtFirstGone.Add(item);
						if (firstSeenGone && bindQueueDisabled != null && bindQueueDisabled(item))
							QueueDisabledAtFirstGone.Add(item);
						break;
					default:
						(resolve ??= []).Add(item);
						break;
				}
			}

			return resolve;
		}
	}
}
