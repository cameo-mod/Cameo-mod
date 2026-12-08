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
	}

	/// <summary>
	/// PERF-PLAYTEST-01 slice 1 fix (ChatGPT S5 section 5, Fable N1): one power's metered scan as a resumable run that never spends more work than it is given.
	/// Slice 1 tested the budget only between candidates, so one candidate in a dense base could run its whole score (considerations x actors) past the quota.
	/// Here every unit is taken only while some is left: one per legality check (collect, candidate, final), one per area query, one per actor or frozen actor scored.
	/// When the budget runs out the run stops where it is (snapshot cursor, candidate cursor, consideration, actors or frozen actors, item cursor) and goes on from
	/// there in the next tick. The rule is the engine's (SupportPowerSliceScan): walk the candidates in order, a score replaces the best only when strictly higher
	/// and at least the minimum. A run that ended in the tick it began needs no final check; a longer one ends with one, which is metered and resumable as well.
	/// No engine type and no clock: the work is counted, so the result is the same on every machine.
	/// </summary>
	public sealed class SupportPowerQuotaRun<T, TPos, TItem>
	{
		enum Phase { Collect, Score, Final, Done }

		readonly IReadOnlyList<T> snapshot;
		readonly List<T> candidates = [];
		readonly List<TItem> items = [];
		Phase phase;
		int snapshotCursor;
		int candidateCursor;

		// The score in progress: its place, the candidate, where it stopped, and its sum so far.
		bool scoring;
		bool offMap;
		TPos pos;
		T scored;
		int consideration;
		bool frozen;
		bool queried;
		int queryTick;
		int itemCursor;
		int answer;

		public SupportPowerQuotaRun(IReadOnlyList<T> snapshot, int startTick)
		{
			this.snapshot = snapshot;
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

						// Asked in the tick the final score ends: the target must still be legal, the power affordable, the place worth it.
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
		}

		// SupportPowerDecisionAS.GetAttractiveness(WPos, Player) as resumable steps: per consideration its actors, then its frozen actors, in the engine's order.
		// True when the score is complete; false when the budget ran out first (work is then 0 and the place is kept).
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
					if (work <= 0)
						return false;

					work--;
					items.Clear();
					world.Query(pos, consideration, frozen, items);
					queried = true;
					queryTick = now;
					itemCursor = 0;
				}

				while (itemCursor < items.Count)
				{
					if (work <= 0)
						return false;

					work--;
					answer += world.Score(items[itemCursor++], consideration, frozen, queryTick != now);
				}

				queried = false;
				items.Clear();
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
