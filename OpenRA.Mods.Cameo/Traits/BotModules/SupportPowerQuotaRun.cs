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

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// What the metered support power scan reads from the world (PERF-PLAYTEST-01, row sp_quota). The bot module implements it over the engine;
	/// the unit test implements it over plain values, so the test drives the same run the game does.
	/// </summary>
	public interface ISupportPowerQuotaWorld<T, TPos, TItem>
	{
		int Considerations { get; }
		int Minimum { get; }

		/// <summary>The engine module's candidate rule, asked now.</summary>
		bool Legal(T candidate);

		bool Affordable();
		TPos PositionOf(T candidate);

		/// <summary>The engine's map check at the start of a score: off the map scores 0.</summary>
		bool OnMap(TPos pos);

		/// <summary>Adds to `into` what one consideration scores at `pos`: its actors in the circle (frozen = false) or its frozen actors in the region (frozen = true).</summary>
		void Query(TPos pos, int consideration, bool frozen, List<TItem> into);

		/// <summary>
		/// One item's term of the score. `resumed` = the item was found in an earlier tick: an item that has left the world since then scores 0
		/// (in the tick of its query it is scored exactly as the engine scores it).
		/// </summary>
		int Score(TItem item, int consideration, bool frozen, bool resumed);

		/// <summary>
		/// SP-QUOTA-FIX-01 (ChatGPT S6 P1): the parts one query is split into, each fetched for one unit of work. Their union is the whole query; an item
		/// may come back in more than one part (the run drops repeats). Default 1 = the whole query in one part (<see cref="Query"/>).
		/// </summary>
		int QueryChunks(TPos pos, int consideration, bool frozen) => 1;

		/// <summary>SP-QUOTA-FIX-01: adds to `into` what part `chunk` (0-based, below <see cref="QueryChunks"/>) of the query finds now.</summary>
		void QueryChunk(TPos pos, int consideration, bool frozen, int chunk, List<TItem> into) => Query(pos, consideration, frozen, into);

		/// <summary>
		/// SP-QUOTA-FIX-01: the parts the candidate collection is split into, for a run made without a snapshot. Each part is fetched for one unit, then each
		/// candidate it returns costs one unit (its legality). A candidate may come back in more than one part (the run drops repeats). Default 0.
		/// </summary>
		int CollectChunks => 0;

		/// <summary>SP-QUOTA-FIX-01: adds to `into` the candidates of part `chunk` of the world, as they are now.</summary>
		void CollectChunk(int chunk, List<T> into) { }
	}

	/// <summary>
	/// PERF-PLAYTEST-01 slice 1 fix (ChatGPT S5 section 5, Fable N1): one power's metered scan as a resumable run that never spends more work than it is given.
	/// Slice 1 tested the budget only between candidates, so one candidate in a dense base could run its whole score (considerations x actors) past the quota.
	/// Here every unit is taken only while some is left: one per legality check (collect, candidate, final), one per query part, one per actor or frozen actor
	/// scored, and one for the final verdict. When the budget runs out the run stops where it is (collect part and cursor, candidate cursor, consideration,
	/// actors or frozen actors, query part, item cursor) and goes on from there in the next tick. The rule is the engine's (SupportPowerSliceScan): walk the
	/// candidates in order, a score replaces the best only when strictly higher and at least the minimum. A run that ended in the tick it began needs no final
	/// check; a longer one ends with one, which is metered and resumable as well.
	/// SP-QUOTA-FIX-01 (ChatGPT S6 P1): every step is on the budget, and the work behind one unit is bounded by one partition bin (a part fetch reads one
	/// bin; it is not zero). The candidates come part by part (no whole-world copy in one tick), a dense query is fetched part by part, and the final
	/// verdict takes its own unit (it never runs at zero budget). In part mode the candidate order is the parts' order (bin order in the game), so an
	/// equal-score tie may pick a different target than the engine's trait-order scan; a candidate that moves into an already-read part is missed for
	/// that scan (Fable R_SP_QUOTA_FIX_01 N1-N3).
	/// No engine type and no clock: the work is counted, so the result is the same on every machine.
	/// </summary>
	public sealed class SupportPowerQuotaRun<T, TPos, TItem>
	{
		enum Phase { Collect, Score, Final, FinalVerdict, Done }

		// Snapshot mode (tests, old callers): the candidates are read from this list. Null = part mode: the world hands them out part by part.
		readonly IReadOnlyList<T> snapshot;
		readonly List<T> candidates = [];
		readonly List<TItem> items = [];
		Phase phase;
		int snapshotCursor;
		int candidateCursor;

		// Part mode collection: the part being read, its next candidate, and every candidate seen (one that moved between parts across ticks is taken once).
		readonly List<T> collectBuffer = [];
		readonly HashSet<T> collected = [];
		int collectChunk;
		int collectCursor;

		// The score in progress: its place, the candidate, where it stopped, and its sum so far.
		bool scoring;
		bool offMap;
		TPos pos;
		T scored;
		int consideration;
		bool frozen;
		bool queried;
		int queryTick;
		int queryChunks;
		int queryChunk;
		int itemCursor;
		int answer;

		// The items of this query that were already scored (a part may return an item an earlier part returned).
		readonly HashSet<TItem> seen = [];

		/// <summary>Snapshot mode: the candidates are the snapshot, in its order.</summary>
		public SupportPowerQuotaRun(IReadOnlyList<T> snapshot, int startTick)
		{
			this.snapshot = snapshot;
			StartTick = startTick;
		}

		/// <summary>SP-QUOTA-FIX-01, part mode: the candidates come from the world part by part (CollectChunks / CollectChunk), each part on the budget.</summary>
		public SupportPowerQuotaRun(int startTick)
		{
			StartTick = startTick;
		}

		public int StartTick { get; }
		public bool Done => phase == Phase.Done;
		public bool Found { get; private set; }
		public int CandidateCount => candidates.Count;
		public bool HasBest { get; private set; }
		public T Best { get; private set; }
		public int BestScore { get; private set; }
		public TPos BestPos { get; private set; }

		/// <summary>Spends work from `work` (never below 0) until the run is done or the budget is gone. `now` is the world tick.</summary>
		public void Step(ISupportPowerQuotaWorld<T, TPos, TItem> world, ref int work, int now)
		{
			while (work > 0 && phase != Phase.Done)
			{
				switch (phase)
				{
					case Phase.Collect:
						if (snapshot != null)
						{
							if (snapshotCursor >= snapshot.Count)
							{
								phase = Phase.Score;
								break;
							}

							var a = snapshot[snapshotCursor++];
							work--;
							if (world.Legal(a))
								candidates.Add(a);

							break;
						}

						if (collectCursor < collectBuffer.Count)
						{
							var a = collectBuffer[collectCursor++];
							work--;
							if (collected.Add(a) && world.Legal(a))
								candidates.Add(a);

							break;
						}

						if (collectChunk >= world.CollectChunks)
						{
							collectBuffer.Clear();
							collected.Clear();
							phase = Phase.Score;
							break;
						}

						// One unit per part fetched; its candidates are then checked one unit each.
						work--;
						collectBuffer.Clear();
						collectCursor = 0;
						world.CollectChunk(collectChunk++, collectBuffer);
						break;

					case Phase.Score:
						if (!scoring)
						{
							if (candidateCursor >= candidates.Count)
							{
								EndScan(world, ref work, now);
								break;
							}

							// A candidate that left the legal set since the snapshot is skipped and still costs its check.
							var c = candidates[candidateCursor++];
							work--;
							if (!world.Legal(c))
								break;

							scored = c;
							Begin(world, world.PositionOf(c));
						}

						if (!Advance(world, ref work, now))
							break;

						if (answer > BestScore && answer >= world.Minimum)
						{
							BestScore = answer;
							Best = scored;
							BestPos = pos;
							HasBest = true;
						}

						break;

					case Phase.Final:
						if (!Advance(world, ref work, now))
							break;

						// The verdict has its own unit (S6 P1): when the score used the last unit, it is asked in the next tick.
						phase = Phase.FinalVerdict;
						break;

					case Phase.FinalVerdict:
						// Asked in the tick the verdict runs: the target must still be legal, the power affordable, the place worth it.
						work--;
						Finish(world.Legal(Best) && world.Affordable() && answer >= world.Minimum);
						break;
				}
			}
		}

		void EndScan(ISupportPowerQuotaWorld<T, TPos, TItem> world, ref int work, int now)
		{
			if (!HasBest)
			{
				Finish(false);
				return;
			}

			// One world state from start to end: the engine's loop, no second look.
			if (StartTick == now)
			{
				Finish(true);
				return;
			}

			// The final check begins with the legality of the best (one unit); an illegal best ends the run without scoring its place again.
			work--;
			if (!world.Legal(Best))
			{
				Finish(false);
				return;
			}

			phase = Phase.Final;
			Begin(world, BestPos);
		}

		void Finish(bool found)
		{
			Found = found;
			phase = Phase.Done;
			scoring = false;
			items.Clear();
			seen.Clear();
		}

		void Begin(ISupportPowerQuotaWorld<T, TPos, TItem> world, TPos at)
		{
			scoring = true;
			pos = at;
			offMap = !world.OnMap(at);
			consideration = 0;
			frozen = false;
			queried = false;
			itemCursor = 0;
			answer = 0;
			items.Clear();
			seen.Clear();
		}

		// SupportPowerDecisionAS.GetAttractiveness(WPos, Player) as resumable steps: per consideration its actors, then its frozen actors, in the engine's order.
		// Each query is fetched part by part (one unit per part), each item scored for one unit. True when the score is complete; false when the budget ran
		// out first (work is then 0 and the place is kept).
		bool Advance(ISupportPowerQuotaWorld<T, TPos, TItem> world, ref int work, int now)
		{
			if (offMap)
			{
				answer = 0;
				scoring = false;
				return true;
			}

			while (consideration < world.Considerations)
			{
				if (!queried)
				{
					queryChunks = Math.Max(0, world.QueryChunks(pos, consideration, frozen));
					queryChunk = 0;
					queried = true;
					itemCursor = 0;
					items.Clear();
					seen.Clear();
				}

				while (true)
				{
					while (itemCursor < items.Count)
					{
						if (work <= 0)
							return false;

						work--;
						answer += world.Score(items[itemCursor++], consideration, frozen, queryTick != now);
					}

					if (queryChunk >= queryChunks)
						break;

					if (work <= 0)
						return false;

					work--;
					items.Clear();
					itemCursor = 0;
					world.QueryChunk(pos, consideration, frozen, queryChunk++, items);
					queryTick = now;

					// A query in parts may return an item twice (a frozen building across two parts): it counts once, as in the whole query.
					if (queryChunks > 1)
					{
						var kept = 0;
						for (var j = 0; j < items.Count; j++)
							if (seen.Add(items[j]))
								items[kept++] = items[j];

						items.RemoveRange(kept, items.Count - kept);
					}
				}

				queried = false;
				items.Clear();
				seen.Clear();
				if (frozen)
				{
					frozen = false;
					consideration++;
				}
				else
					frozen = true;
			}

			scoring = false;
			return true;
		}
	}
}
