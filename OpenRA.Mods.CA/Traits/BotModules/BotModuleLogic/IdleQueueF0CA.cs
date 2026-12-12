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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// IDLE-QUEUE F0-reduced (IDLE_QUEUE_01_DESIGN_01 section F0 + DESIGN_02, Orchestrator ruling 12-12): the pure parts of the DEV measurement. No world access.
	/// The callers (UnitBuilderBotModuleCA.IdleQueueF0.cs) exist only in a CAMEO_DEV_LOGGING build; a release build compiles this class but never calls it.
	/// </summary>
	public static class IdleQueueF0CA
	{
		// (i) the split of the pick's old "no_candidate" reason
		public const string NoneAffordable = "none_affordable";
		public const string AllRefused = "all_refused";
		public const string PoolEmptyAllExcluded = "pool_empty:all_excluded";
		public const string PoolEmptyNoneListedBuildable = "pool_empty:none_listed_buildable";
		public const string PoolEmptyCappedOut = "pool_empty:cappedout";

		/// <summary>(i) Sol F3: the whole-queue cap skip of a queue whose buildable list is empty (no candidate existed; no cap held anything).</summary>
		public const string PoolEmptyNoBuildable = "pool_empty:no_buildable";

		/// <summary>Gate 3 ruling (UNIT-PICK 248faeeb4 renamed the release reason of this site to none_affordable): the DEV split is written under that name, never as the old
		/// no_candidate token. none_affordable stays itself; every other split reason gets the prefix "none_affordable.".</summary>
		public static string UnderNoneAffordable(string split) => split == NoneAffordable ? NoneAffordable : NoneAffordable + "." + split;

		/// <summary>The suffix the roll's exclusion list (rollExcluded, "name:reason") carries for a type the item-aware cap holds.</summary>
		public const string CappedOutSuffix = ":cappedout";

		// (ii) and (iii) the row kinds and the gate field's empty value
		public const string BusyRowKind = "unit_queue_busy";
		public const string McvRowKind = "mcv_paygo";
		public const string NoGate = "none";

		// (iii) Sol F1: the outcome field of an mcv_paygo row
		public const string McvMatched = "matched";
		public const string McvAmbiguous = "ambiguous";
		public const string McvUnmatched = "unmatched";
		public const string McvLeftQueue = "left_queue";
		public const string McvLeftQueueAfterAmbiguous = "left_queue_after_ambiguous";

		/// <summary>What one unit queue was doing at a sample. Disabled (Sol F2): the shared queue array keeps disabled queues, FindQueues drops them.</summary>
		public enum QueueState { Busy, EmptyBuildable, EmptyNothingBuildable, Disabled }

		/// <summary>(iii) How a production notification of an MCV relates to the open starts.</summary>
		public enum McvMatch { Matched, Ambiguous, Unmatched }

		/// <summary>
		/// (i) Exactly one reason for a roll that ended a fill with no candidate. Order: the cash filter emptied the pool (none_affordable); else at least one candidate
		/// of this fill was refused before the pool ran dry (all_refused: refused by a gate after the draw, or removed by the batch gates); else nothing was offered:
		/// no listed type is buildable in the queue (pool_empty:none_listed_buildable), every excluded type is held by the item-aware cap (pool_empty:cappedout),
		/// or the types were excluded for any other rule (pool_empty:all_excluded).
		/// </summary>
		public static string NoCandidateReason(bool noneAffordable, int refused, int excluded, int excludedCappedOut)
		{
			if (noneAffordable)
				return NoneAffordable;

			if (refused > 0)
				return AllRefused;

			if (excluded <= 0)
				return PoolEmptyNoneListedBuildable;

			if (excludedCappedOut >= excluded)
				return PoolEmptyCappedOut;

			return PoolEmptyAllExcluded;
		}

		/// <summary>
		/// (i) Sol F3: the release whole-queue cap skip (`!queue.BuildableItems().Any(a => !CappedOut(a))`) in counts: it fires when no buildable item is uncapped,
		/// which is also true of an EMPTY buildable list. Mirrors the predicate only; the skip itself is unchanged.
		/// </summary>
		public static bool CapSkipFires(int buildable, int buildableCappedOut) => buildableCappedOut >= buildable;

		/// <summary>
		/// (i) Sol F3: the DEV reason of a whole-queue cap skip, told apart by the set it saw: an empty buildable list is pool_empty:no_buildable (no candidate existed),
		/// a non-empty list held whole by the cap is pool_empty:cappedout. A mixed list (some item uncapped) does not skip: null, the roll names its own reason.
		/// </summary>
		public static string CapSkipReason(int buildable, int buildableCappedOut)
		{
			if (buildable <= 0)
				return PoolEmptyNoBuildable;

			return buildableCappedOut >= buildable ? PoolEmptyCappedOut : null;
		}

		/// <summary>(ii) A queue holding an item is busy; an empty queue is split by whether it has at least one buildable item.</summary>
		public static QueueState Classify(bool hasItem, bool hasBuildable)
		{
			if (hasItem)
				return QueueState.Busy;

			return hasBuildable ? QueueState.EmptyBuildable : QueueState.EmptyNothingBuildable;
		}

		/// <summary>(ii) Sol F2: a disabled queue is Disabled whatever it holds (it produces nothing and offers nothing); an enabled one is classified as above.</summary>
		public static QueueState Classify(bool enabled, bool hasItem, bool hasBuildable) =>
			enabled ? Classify(hasItem, hasBuildable) : QueueState.Disabled;

		/// <summary>True when the sequence has an element. A collection answers by its count (no enumerator is made); anything else is asked for one element only.</summary>
		public static bool HasAny<T>(IEnumerable<T> items)
		{
			if (items == null)
				return false;

			if (items is ICollection<T> collection)
				return collection.Count > 0;

			using var e = items.GetEnumerator();
			return e.MoveNext();
		}

		/// <summary>
		/// (ii) Sol F2: the stable occurrence index of <paramref name="self"/> among the same-type queues of its actor, from the actor's trait order (0 = the first queue
		/// of that type). The same order the service's sibling key uses (UnitBuilderBotModuleCA.cs, "Sol F3: same-actor/same-type siblings"). -1 when not found.
		/// </summary>
		public static int Occurrence<T>(IEnumerable<T> traitsInOrder, T self, Func<T, string> typeOf) where T : class
		{
			var type = typeOf(self);
			var n = 0;
			foreach (var t in traitsInOrder)
			{
				if (ReferenceEquals(t, self))
					return n;

				if (string.Equals(typeOf(t), type, StringComparison.Ordinal))
					n++;
			}

			return -1;
		}

		/// <summary>
		/// (ii) The busy tally of one queue instance. The ticks since the queue's last sample go to the state it shows now, except that an interval touching a
		/// Disabled sample (before or after) is charged to Disabled (Sol F2: a re-enabled queue is not charged its disabled time as idle). The first sample of a queue
		/// only starts its clock. Observed = the charged ticks of the window (less than the window for a queue that appeared or died inside it); Samples = the samples taken.
		/// </summary>
		public class QueueTally
		{
			public readonly uint FactoryId;
			public readonly string QueueType;
			public readonly int Occurrence;

			public int LastTick = -1;
			public QueueState LastState;
			public int Busy;
			public int EmptyBuildable;
			public int EmptyNothingBuildable;
			public int Disabled;
			public int Observed;
			public int Samples;

			public QueueTally(uint factoryId, string queueType, int occurrence)
			{
				FactoryId = factoryId;
				QueueType = queueType;
				Occurrence = occurrence;
			}

			public void Sample(int now, QueueState state)
			{
				var last = LastTick;
				if (last >= 0 && now <= last)
					return;

				var charged = state == QueueState.Disabled || (last >= 0 && LastState == QueueState.Disabled) ? QueueState.Disabled : state;
				LastTick = now;
				LastState = state;
				Samples++;
				if (last < 0)
					return;

				var elapsed = now - last;
				Observed += elapsed;
				if (charged == QueueState.Busy)
					Busy += elapsed;
				else if (charged == QueueState.EmptyBuildable)
					EmptyBuildable += elapsed;
				else if (charged == QueueState.EmptyNothingBuildable)
					EmptyNothingBuildable += elapsed;
				else
					Disabled += elapsed;
			}

			/// <summary>A new window: the counts restart, the clock and the last state carry over.</summary>
			public void ResetWindow()
			{
				Busy = 0;
				EmptyBuildable = 0;
				EmptyNothingBuildable = 0;
				Disabled = 0;
				Observed = 0;
				Samples = 0;
			}
		}

		/// <summary>(ii) Sol F2: the row order, deterministic for same-actor same-type siblings: factory id, then queue type, then the trait occurrence.</summary>
		public static int CompareTallies(QueueTally a, QueueTally b)
		{
			var c = a.FactoryId.CompareTo(b.FactoryId);
			if (c != 0)
				return c;

			c = string.CompareOrdinal(a.QueueType, b.QueueType);
			return c != 0 ? c : a.Occurrence.CompareTo(b.Occurrence);
		}

		/// <summary>
		/// (iii) One MCV start seen at the tick it was ordered (OrderTick, NOT the tick production began). FactoryId is the queue's actor; PlayerQueue = the queue sits on
		/// the player actor, so the producer a completion names is a building, never the recorded actor.
		/// </summary>
		public class McvStart
		{
			public readonly string Unit;
			public readonly uint FactoryId;
			public readonly bool PlayerQueue;
			public readonly int OrderTick;
			public bool Missing;
			public bool AmbiguousSeen;

			public McvStart(string unit, uint factoryId, bool playerQueue, int orderTick)
			{
				Unit = unit;
				FactoryId = factoryId;
				PlayerQueue = playerQueue;
				OrderTick = orderTick;
			}
		}

		/// <summary>
		/// (iii) Sol F1: the open start a production notification (real producer, real produced type) closes. Matched only when exactly ONE open start has the produced
		/// type and the producer's actor id, and no player-level start of that type is open (its producer could be the same building). Any other candidate count is
		/// Ambiguous (no duration is given); no candidate is Unmatched. <paramref name="index"/> is the matched start, else -1; <paramref name="candidates"/> the count.
		/// </summary>
		public static McvMatch MatchProduced(IReadOnlyList<McvStart> starts, string produced, uint producerId, out int index, out int candidates)
		{
			index = -1;
			candidates = 0;
			var exact = 0;
			var exactIndex = -1;
			for (var i = 0; i < starts.Count; i++)
			{
				var s = starts[i];
				if (!string.Equals(s.Unit, produced, StringComparison.Ordinal))
					continue;

				if (s.PlayerQueue)
					candidates++;
				else if (s.FactoryId == producerId)
				{
					candidates++;
					exact++;
					exactIndex = i;
				}
			}

			if (candidates == 0)
				return McvMatch.Unmatched;

			if (exact == 1 && candidates == 1)
			{
				index = exactIndex;
				return McvMatch.Matched;
			}

			return McvMatch.Ambiguous;
		}

		/// <summary>(iii) Sol F1: every candidate of an ambiguous notification is flagged, so its later queue exit is written as left_queue_after_ambiguous, not as a loss.</summary>
		public static void NoteAmbiguous(IReadOnlyList<McvStart> starts, string produced, uint producerId)
		{
			for (var i = 0; i < starts.Count; i++)
			{
				var s = starts[i];
				if (string.Equals(s.Unit, produced, StringComparison.Ordinal) && (s.PlayerQueue || s.FactoryId == producerId))
					s.AmbiguousSeen = true;
			}
		}

		/// <summary>(iii) The outcome of an open start whose MCV left its queue at two dumps with no matched production notification.</summary>
		public static string LeftQueueOutcome(McvStart start) => start.AmbiguousSeen ? McvLeftQueueAfterAmbiguous : McvLeftQueue;
	}
}
