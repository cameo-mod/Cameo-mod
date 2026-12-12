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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// IDLE-QUEUE F0-reduced (IDLE_QUEUE_01_DESIGN_01 section F0 + DESIGN_02, Orchestrator ruling 12-12): the pure parts of the DEV measurement. No world access, no state.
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

		/// <summary>The suffix the roll's exclusion list (rollExcluded, "name:reason") carries for a type the item-aware cap holds.</summary>
		public const string CappedOutSuffix = ":cappedout";

		// (ii) and (iii) the row kinds and the gate field's empty value
		public const string BusyRowKind = "unit_queue_busy";
		public const string McvRowKind = "mcv_paygo";
		public const string NoGate = "none";

		/// <summary>What one unit queue was doing at a sample.</summary>
		public enum QueueState { Busy, EmptyBuildable, EmptyNothingBuildable }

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

		/// <summary>(ii) A queue holding an item is busy; an empty queue is split by whether it has at least one buildable item.</summary>
		public static QueueState Classify(bool hasItem, bool hasBuildable)
		{
			if (hasItem)
				return QueueState.Busy;

			return hasBuildable ? QueueState.EmptyBuildable : QueueState.EmptyNothingBuildable;
		}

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
	}
}
