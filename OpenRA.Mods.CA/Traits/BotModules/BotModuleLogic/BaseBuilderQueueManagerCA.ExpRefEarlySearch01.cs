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

using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>EXP-REF-EARLY-SEARCH-01: the pure rules of a farther-site pass that starts before the refinery is ready.</summary>
	public static class ExpRefEarlySearchCA
	{
		/// <summary>What a pass was built for. The item and the field's cell list are compared by reference (the planner keeps one list per field). Another item, yard cell, field or radius = another pass.</summary>
		public readonly record struct Domain(object Item, CPos Yard, object Field, int Radius);

		/// <summary>
		/// The state after one test step of cells cursor..end of count. An early step never hands out a site: with a legal cell in its batch the cursor stays in front of that batch and the pass waits (Settled),
		/// so the ready refinery tests the same cells again. Skipped = cells before the cursor were refused while the refinery was still in production. The end of a list with skipped cells is no proof that
		/// there is no site: the pass starts again from the first cell.
		/// </summary>
		public static (int Cursor, bool Skipped, bool Settled) Next(bool early, bool found, int cursor, int end, int count)
		{
			if (found)
				return (cursor, cursor > 0, early);

			return end >= count ? (0, false, early) : (end, end > 0, false);
		}
	}

	// EXP-REF-EARLY-SEARCH-01 (row exp_ref_early_search_01). Seen in game cf165f74: the expansion yard's refinery was ready at tick 13309 and was ordered at 13565. In between the farther-site pass listed,
	// scored and tested its cells, one step per sweep (about 25-35 ticks apart). The refinery had been in production for 540 ticks before that, and nothing was searched in this time.
	// With the row on the same pass runs while the yard's refinery is in production: the same function and the same step sizes. It orders nothing, claims nothing and reports no failure.
	// One early step per sweep at most, after every queue of the sweep was visited and only when no ready refinery took a farther step in it: ready goes first, and the two never add up on one tick
	// (the module ticks one queue manager per visit).
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateExpRefEarlySearch;

		// The head of the queue in visit, and the item the farther step in progress is for.
		ProductionItem fartherHead;
		ProductionItem fartherItem;

		// The tick of the last farther-site step, and the queue whose refinery takes this sweep's early step.
		int fartherStepTick = -1;
		(ProductionQueue Queue, ProductionItem Head)? fartherEarly;

		bool ExpRefEarlySearchOn => baseBuilder.ExpRefEarlySearchArmed && !ablateExpRefEarlySearch.Off(player, AblationIds.ExpRefEarlySearch01);

		// In the queue's visit: names the building the yard waits behind, or notes the refinery in production for the step after the sweep.
		void ExpRefEarlySearch(ProductionQueue queue, ProductionItem head)
		{
			fartherHead = head;
			if (head == null || head.Done || !ExpRefEarlySearchOn || baseBuilder.Info.DefenseQueues.Contains(Category))
				return;

			var law = baseBuilder.RefineryLawProvider();
			if (law == null)
				return;

			var yardId = law.RefineryHandoffYard(queue.Actor.ActorID, out _);
			if (!law.RefineryHandoffField(yardId).HasValue || !law.RefineryHandoffWanted(yardId))
				return;

			if (!IsRefineryItem(head.Item))
			{
				// The yard waits behind another building: name it. A hold for an unsafe site was written on this sweep and stays.
				if (!ExpYardP1HeldNow(yardId))
					law.RefineryHandoffBlocked(yardId, "queue_busy:" + head.Item);
				return;
			}

			// A settled pass of this item has nothing left to do before ready. A refinery an expansion demand paid for at another yard finds its yard only when it is placed.
			var settled = fartherScans.TryGetValue((yardId, head.Item), out var scan) && scan.Settled && ReferenceEquals(scan.Domain.Item, head);
			if (head.Started && !settled && baseBuilder.DemandForQueuedItem(head.Item, queue.Actor) == null)
				fartherEarly ??= (queue, head);
		}

		// After the sweep's queues.
		void ExpRefEarlyStep()
		{
			var next = fartherEarly;
			fartherEarly = null;
			if (next == null || fartherStepTick == world.WorldTick)
				return;

			var (queue, head) = next.Value;
			var law = baseBuilder.RefineryLawProvider();
			var yardId = law.RefineryHandoffYard(queue.Actor.ActorID, out var servedCell);
			if (law.RefineryHandoffField(yardId) is not CPos field)
				return;

			// The planner's own guards (served, pending, order out, back-off), without its pace: the ready refinery's next step is not put off by an early one.
			var cells = law.RefineryHandoffEarlyCells(yardId);
			if (cells == null)
				return;

			fartherHead = head;
			var yardCell = yardId == queue.Actor.ActorID ? CellOf(queue.Actor) ?? field : servedCell;
			HandoffFartherPlacement(head.Item, true, queue.Actor, yardId, yardCell, cells, law.RefineryHandoffFartherRadius, out _, true);
		}
	}
}
