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

namespace OpenRA.Mods.CA
{
	/// <summary>How much of the player's production-queue picture has been read. Unknown is never zero (S17-R7).</summary>
	public enum ProductionCensusState
	{
		/// <summary>Every own queue row was read in the current queue-set generation and none is older than the age bound.</summary>
		Complete,

		/// <summary>Some rows are being (re)built or are older than the bound. The rows already read are valid positives.</summary>
		Incomplete,

		/// <summary>No census trait, or the trait has not run yet. Nothing is known.</summary>
		Unavailable,
	}

	/// <summary>The kind of an own production queue. No kind is special-cased by item name.</summary>
	public enum ProductionQueueKind
	{
		/// <summary>The queue trait sits on the player actor (building, defence and upgrade queues).</summary>
		PlayerShared,

		/// <summary>The queue trait sits on a producer actor (hybrid and independent unit queues).</summary>
		BuildingHosted,

		/// <summary>Parallel slots (larva): the busy test is the number of free slots, not "anything queued".</summary>
		Larva,

		/// <summary>Finished items leave the queue into a delivery reservation (starport batches).</summary>
		Delivery,
	}

	/// <summary>What a consumer must do with one census read. Only NoneBuildable licenses a "nothing is buildable" conclusion.</summary>
	public enum CensusOutcome
	{
		Picked,
		NoneBuildable,
		Resume,
		Defer,
	}

	/// <summary>The census identity of one queue: the producer actor and the nth own queue trait found on it.</summary>
	public readonly struct ProductionQueueId : IEquatable<ProductionQueueId>, IComparable<ProductionQueueId>
	{
		public readonly uint ActorId;
		public readonly int TraitIndex;

		public ProductionQueueId(uint actorId, int traitIndex)
		{
			ActorId = actorId;
			TraitIndex = traitIndex;
		}

		public bool Equals(ProductionQueueId other) => ActorId == other.ActorId && TraitIndex == other.TraitIndex;
		public override bool Equals(object obj) => obj is ProductionQueueId o && Equals(o);
		public override int GetHashCode() => unchecked((int)ActorId * 397) ^ TraitIndex;
		public int CompareTo(ProductionQueueId other)
		{
			var c = ActorId.CompareTo(other.ActorId);
			return c != 0 ? c : TraitIndex.CompareTo(other.TraitIndex);
		}

		public override string ToString() => ActorId + "#" + TraitIndex;
	}

	/// <summary>One buildable item of one queue.</summary>
	public readonly struct CensusCandidate
	{
		public readonly ActorInfo Item;
		public readonly ProductionQueueId Queue;
		public readonly ProductionQueueKind Kind;

		public CensusCandidate(ActorInfo item, ProductionQueueId queue, ProductionQueueKind kind)
		{
			Item = item;
			Queue = queue;
			Kind = kind;
		}
	}

	/// <summary>The result of a census pick: the cheapest candidate (if any) and what the consumer may conclude.</summary>
	public readonly struct CensusPickResult
	{
		public readonly CensusOutcome Outcome;
		public readonly ProductionCensusState State;
		public readonly ActorInfo Item;
		public readonly ProductionQueueId Queue;

		public CensusPickResult(CensusOutcome outcome, ProductionCensusState state, ActorInfo item, ProductionQueueId queue)
		{
			Outcome = outcome;
			State = state;
			Item = item;
			Queue = queue;
		}

		/// <summary>True only when the census is Complete: the one state in which an empty pick is a fact.</summary>
		public bool IsFact => State == ProductionCensusState.Complete;
	}

	/// <summary>Read side of the census. Own queues only; a consumer never enumerates ProductionQueue itself.</summary>
	public interface IBotProductionCensus
	{
		ProductionCensusState State { get; }

		/// <summary>The queue-set generation; it changes when the multiset of own queues changes. Read by the DEV census row (raid_pick) and by P0-b.</summary>
		int Generation { get; }

		/// <summary>Ticks since the oldest row read (0 with no rows). Read by the DEV census row (raid_pick).</summary>
		int OldestRowAge { get; }

		/// <summary>DEV counters: ticks spent in each state, the longest Incomplete run and the largest gap between bot visits (P2: so the first DEV game shows whether a staggered bot reaches Complete).</summary>
		ProductionCensusCounters Counters { get; }

		/// <summary>
		/// Appends every (item, queue) pair of every enabled row read so far whose item passes <paramref name="filter"/> to the caller-owned list.
		/// Rows not yet re-read keep their last positives. Returns the census state (the table of the design: only Complete + empty is "none buildable").
		/// </summary>
		ProductionCensusState TryCandidates(Func<ActorInfo, bool> filter, List<CensusCandidate> into);

		/// <summary>This item queued or delivered across the own queues, live, plus orders emitted by the request path and not yet visible in a queue.</summary>
		int InFlight(string name);

		/// <summary>The request path records an emitted production order here, so the in-flight count has no blind window before the engine accepts it.</summary>
		void NoteEmitted(Actor producer, string item);
	}

	/// <summary>Ticks per state, the longest Incomplete run (ticks from leaving Complete to returning to it) and the largest gap between visits.</summary>
	public readonly struct ProductionCensusCounters
	{
		public readonly int CompleteTicks;
		public readonly int IncompleteTicks;
		public readonly int UnavailableTicks;
		public readonly int LongestIncompleteRun;
		public readonly int MaxVisitGap;

		public ProductionCensusCounters(int complete, int incomplete, int unavailable, int longestRun, int maxGap)
		{
			CompleteTicks = complete;
			IncompleteTicks = incomplete;
			UnavailableTicks = unavailable;
			LongestIncompleteRun = longestRun;
			MaxVisitGap = maxGap;
		}
	}

	/// <summary>The pure pick over census candidates (no engine state, no clock). Deterministic: cost, then ordinal name.</summary>
	public static class ProductionCensusPick
	{
		/// <summary>
		/// The cheapest candidate (ties broken by ordinal name, so the pick never depends on queue order). <paramref name="cost"/> is the consumer's
		/// own cost reading and is called only for the candidates that passed its filter.
		/// </summary>
		public static CensusPickResult Cheapest(ProductionCensusState state, List<CensusCandidate> candidates, Func<ActorInfo, int> cost)
		{
			if (state == ProductionCensusState.Unavailable)
				return new CensusPickResult(CensusOutcome.Defer, state, null, default);

			CensusCandidate? best = null;
			var bestCost = int.MaxValue;
			for (var i = 0; i < candidates.Count; i++)
			{
				var c = candidates[i];
				var cc = cost(c.Item);
				if (best == null || cc < bestCost
					|| (cc == bestCost && string.CompareOrdinal(c.Item.Name, best.Value.Item.Name) < 0)
					|| (cc == bestCost && c.Item.Name == best.Value.Item.Name && c.Queue.CompareTo(best.Value.Queue) < 0))
				{
					best = c;
					bestCost = cc;
				}
			}

			if (best != null)
				return new CensusPickResult(CensusOutcome.Picked, state, best.Value.Item, best.Value.Queue);

			return new CensusPickResult(state == ProductionCensusState.Complete ? CensusOutcome.NoneBuildable : CensusOutcome.Resume, state, null, default);
		}

		/// <summary>Reads the census (null = no trait = Unavailable, fail closed: no legacy fallback) and picks the cheapest passing candidate.</summary>
		public static CensusPickResult Cheapest(IBotProductionCensus census, Func<ActorInfo, bool> filter, Func<ActorInfo, int> cost, List<CensusCandidate> scratch)
		{
			scratch.Clear();
			if (census == null)
				return new CensusPickResult(CensusOutcome.Defer, ProductionCensusState.Unavailable, null, default);

			var state = census.TryCandidates(filter, scratch);
			return Cheapest(state, scratch, cost);
		}

		/// <summary>
		/// Whether a pick cache may be stamped (Fable P1): a non-null pick in ANY state (a positive from partial data is valid and the request path still admits it),
		/// a null only on a Complete census (a null from partial data is unknown and is recomputed on the next call).
		/// </summary>
		public static bool ShouldCache(in CensusPickResult result) => result.Item != null || result.IsFact;

		/// <summary>A refusal or "buildable 0" figure may only be written as a number with a Complete census; otherwise it is unknown (-1).</summary>
		public static int ReportedCount(ProductionCensusState state, int count) =>
			count == 0 && state != ProductionCensusState.Complete ? -1 : count;
	}

	/// <summary>
	/// The pure core of the production census: rows, generations, the bounded resumable cursor and the state. It knows nothing of ProductionQueue;
	/// the trait reads the engine and feeds it. Own queues only. Deterministic (world state only, no RNG).
	/// </summary>
	public sealed class ProductionCensusCore
	{
		public sealed class Row
		{
			public ProductionQueueId Id;
			// Kind, QueueType, Busy and FreeSlots are stored for the P0-b admission (the request path's slot rule) and the DEV rows; P0-a consumers read Enabled and the candidates only.
			public ProductionQueueKind Kind;
			public string QueueType = string.Empty;
			public bool Enabled;
			public bool Busy;
			public int FreeSlots;

			/// <summary>The last fully read candidate set, sorted by ordinal name. Kept as positives while the row is re-read.</summary>
			public ActorInfo[] Candidates = Array.Empty<ActorInfo>();
			public int CandidateCount;
			public bool HasPublished;
			public int EvalGeneration = -1;
			public int EvalTick = -1;

			/// <summary>A read in progress: items staged so far (the published set stays valid until it completes).</summary>
			public readonly List<ActorInfo> Staging = new();
			public bool Staged;
		}

		public const int FirstGeneration = 1;

		readonly List<Row> rows = new();
		readonly Dictionary<ProductionQueueId, Row> byId = new();
		readonly List<Row> scratchRows = new();
		readonly List<PendingEmit> pending = new();

		int generation;
		int cursor;

		struct PendingEmit
		{
			public uint Producer;
			public string Item;
			public int Tick;
			public int CountBefore;
		}

		int completeTicks, incompleteTicks, unavailableTicks, longestRun, maxGap;
		int runStart = -1;

		public int Generation => generation;
		public IReadOnlyList<Row> Rows => rows;

		public ProductionCensusCounters Counters => new(completeTicks, incompleteTicks, unavailableTicks, longestRun, maxGap);

		/// <summary>Counts one visit: <paramref name="elapsed"/> ticks since the previous visit are charged to the state seen now.</summary>
		public void NoteVisit(ProductionCensusState state, int tick, int elapsed)
		{
			elapsed = Math.Max(1, elapsed);
			maxGap = Math.Max(maxGap, elapsed);
			switch (state)
			{
				case ProductionCensusState.Complete: completeTicks += elapsed; break;
				case ProductionCensusState.Incomplete: incompleteTicks += elapsed; break;
				default: unavailableTicks += elapsed; break;
			}

			if (state == ProductionCensusState.Complete)
			{
				if (runStart >= 0)
					longestRun = Math.Max(longestRun, tick - runStart);

				runStart = -1;
			}
			else if (runStart < 0)
				runStart = tick;
		}
		public bool Started => generation >= FirstGeneration;

		/// <summary>Begins a tick with the sorted current queue ids. A changed multiset starts a new generation: vanished rows go at once, new rows are unread.</summary>
		public bool BeginTick(IReadOnlyList<ProductionQueueId> sortedIds)
		{
			var changed = !Started || sortedIds.Count != rows.Count;
			if (!changed)
				for (var i = 0; i < sortedIds.Count; i++)
					if (!rows[i].Id.Equals(sortedIds[i]))
					{
						changed = true;
						break;
					}

			if (!changed)
				return false;

			generation = Started ? generation + 1 : FirstGeneration;
			scratchRows.Clear();
			for (var i = 0; i < sortedIds.Count; i++)
			{
				if (!byId.TryGetValue(sortedIds[i], out var row))
					row = new Row { Id = sortedIds[i] };

				scratchRows.Add(row);
			}

			rows.Clear();
			byId.Clear();
			foreach (var r in scratchRows)
			{
				rows.Add(r);
				byId[r.Id] = r;
			}

			cursor = 0;
			return true;
		}

		/// <summary>
		/// The rows to read this tick, at most <paramref name="budget"/>, round robin: a row not read in this generation, one with a read in progress,
		/// or one older than <paramref name="refreshAge"/>. Indexes into <see cref="Rows"/> (the same order as the ids given to BeginTick).
		/// </summary>
		public void NextRows(int tick, int budget, int refreshAge, List<int> into)
		{
			into.Clear();
			var n = rows.Count;
			if (n == 0 || budget <= 0)
				return;

			var last = cursor;
			for (var step = 0; step < n && into.Count < budget; step++)
			{
				var i = (cursor + step) % n;
				var r = rows[i];
				if (r.Staged || r.EvalGeneration != generation || tick - r.EvalTick >= refreshAge)
				{
					into.Add(i);
					last = i + 1;
				}
			}

			cursor = n == 0 ? 0 : last % n;
		}

		/// <summary>
		/// Takes one chunk of a row's buildable items. <paramref name="more"/> = the chunk was cut at the per-tick bound and the read continues next tick:
		/// the row stays Incomplete and its previous set stays the positives. The last chunk publishes the whole set atomically (sorted, de-duplicated).
		/// </summary>
		public void AcceptChunk(int index, bool firstChunk, IReadOnlyList<ActorInfo> chunk, bool more, ProductionQueueKind kind, string queueType, bool enabled, bool busy, int freeSlots, int tick)
		{
			var r = rows[index];
			r.Kind = kind;
			r.QueueType = queueType ?? string.Empty;
			r.Enabled = enabled;
			r.Busy = busy;
			r.FreeSlots = freeSlots;

			if (firstChunk || !r.Staged)
				r.Staging.Clear();

			for (var i = 0; i < chunk.Count; i++)
				r.Staging.Add(chunk[i]);

			if (more)
			{
				r.Staged = true;
				return;
			}

			r.Staged = false;
			r.Staging.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
			var n = 0;
			if (r.Candidates.Length < r.Staging.Count)
				r.Candidates = new ActorInfo[Math.Max(r.Staging.Count, r.Candidates.Length * 2)];

			for (var i = 0; i < r.Staging.Count; i++)
			{
				if (n > 0 && r.Candidates[n - 1].Name == r.Staging[i].Name)
					continue;

				r.Candidates[n++] = r.Staging[i];
			}

			Array.Clear(r.Candidates, n, r.Candidates.Length - n);
			r.CandidateCount = n;
			r.HasPublished = true;
			r.EvalGeneration = generation;
			r.EvalTick = tick;
			r.Staging.Clear();
		}

		public ProductionCensusState State(int tick, int maxAge)
		{
			if (!Started)
				return ProductionCensusState.Unavailable;

			foreach (var r in rows)
				if (r.Staged || r.EvalGeneration != generation || tick - r.EvalTick > maxAge)
					return ProductionCensusState.Incomplete;

			return ProductionCensusState.Complete;
		}

		public int OldestRowAge(int tick)
		{
			var oldest = 0;
			foreach (var r in rows)
				oldest = Math.Max(oldest, r.EvalTick < 0 ? tick : tick - r.EvalTick);

			return oldest;
		}

		/// <summary>Appends the published candidates of every enabled row that pass the filter; rows still being re-read keep their last positives.</summary>
		public void Candidates(Func<ActorInfo, bool> filter, List<CensusCandidate> into)
		{
			foreach (var r in rows)
			{
				if (!r.Enabled || !r.HasPublished)
					continue;

				for (var i = 0; i < r.CandidateCount; i++)
					if (filter == null || filter(r.Candidates[i]))
						into.Add(new CensusCandidate(r.Candidates[i], r.Id, r.Kind));
			}
		}

		// Emitted-and-not-yet-visible orders (the request path). Count-based and short: the instance receipt is a later slice (P0-b).
		// ACCEPTED DEVIATION (Fable P3): if an older copy of the same item leaves the producer's queue in the tick the emitted order becomes visible, the live count does not
		// rise past CountBefore, the pending entry stays until the window ends and that order is counted twice for up to PendingEmitWindowTicks (25). Direction: one request
		// too few, briefly. The instance receipt of P0-b removes it.
		/// <summary>Records an emitted order. <paramref name="liveCount"/> = the producer's queued + reserved of that item now.</summary>
		public void NoteEmitted(uint producer, string item, int tick, int liveCount)
		{
			var unreflected = 0;
			foreach (var p in pending)
				if (p.Producer == producer && p.Item == item)
					unreflected++;

			pending.Add(new PendingEmit { Producer = producer, Item = item, Tick = tick, CountBefore = liveCount + unreflected });
		}

		/// <summary>
		/// Pending emitted orders of this item: not older than the window and not yet reflected (the producer's live count has not risen past the count before).
		/// Expired or reflected entries are dropped. Pure: <paramref name="live"/> reads the producer's queued + reserved count.
		/// </summary>
		public int PendingCount(string item, int tick, int windowTicks, Func<uint, string, int> live)
		{
			var n = 0;
			for (var i = pending.Count - 1; i >= 0; i--)
			{
				var p = pending[i];
				if (tick - p.Tick >= windowTicks || (p.Item == item && live(p.Producer, p.Item) > p.CountBefore))
				{
					pending.RemoveAt(i);
					continue;
				}

				if (p.Item == item)
					n++;
			}

			return n;
		}

		public int PendingTotal => pending.Count;
	}
}
