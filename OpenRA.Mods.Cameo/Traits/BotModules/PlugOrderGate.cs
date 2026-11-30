#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits
{
	// ZERG-SPAM-01: one StartProduction per plug until that order is refused or done, then a backoff.
	//
	// The engine can drop a StartProduction without queueing anything (ProductionQueue.ResolveOrder returns
	// silently when the queue is not Enabled, the item is not in BuildableItems, or a limit is reached), while
	// CanBuild still reports the plug as buildable. A pending-only check then sees an empty queue on the next tick
	// and orders again, so one refused plug produced one order per bot tick. This gate remembers the last order per
	// plug type: it issues again only after the order is observed as refused (never queued) with an exponential
	// backoff, or after an accepted item has left the queue (done or evicted), again at once (success carries no backoff).
	//
	// Pure seam: no World, no Actor, so the state machine is unit-testable.
	internal sealed class PlugOrderGate
	{
		sealed class Slot
		{
			internal int IssuedTick = -1; // -1 = no order outstanding
			internal bool Seen;           // the item was observed in a queue since the order was issued
			internal bool Queued;         // an item is in a queue with no outstanding order (a late accept)
			internal int Refusals;        // consecutive silent refusals
			internal int NextTick;        // earliest tick for the next order
		}

		int backoffTicks;
		int backoffCapTicks;
		int settleTicks;
		readonly Dictionary<string, Slot> slots = new();

		// settleTicks is the window before a silent refusal is judged. The order can reach the queue late under load
		// (BaseBuilderQueueEvalCA.MaxInFlightTicks = 24 is the repo's in-flight window), so the caller supplies it:
		// the learned value on the bot path, the Info prior otherwise. Required, no default (PLUG-LEARN-01 design 03 section 4).
		public PlugOrderGate(int backoffTicks, int backoffCapTicks, int settleTicks)
		{
			this.backoffTicks = Math.Max(1, backoffTicks);
			this.backoffCapTicks = Math.Max(this.backoffTicks, backoffCapTicks);
			// Safety guard: at least one tick.
			this.settleTicks = Math.Max(1, settleTicks);
		}

		// PLUG-LEARN-01 (design 03 section 3): re-resolved timings. Slots, outstanding orders and refusal counts are kept;
		// the new values apply to the next judgement and to the next backoff. Same safety guards as the constructor.
		internal void SetTimings(int backoff, int backoffCap, int settle)
		{
			backoffTicks = Math.Max(1, backoff);
			backoffCapTicks = Math.Max(backoffTicks, backoffCap);
			settleTicks = Math.Max(1, settle);
		}

		// Call once per bot tick per plug with the live pending flag. True = the caller may issue an order now.
		internal bool MayIssue(string plug, int tick, bool pending)
		{
			var slot = SlotFor(plug);

			if (slot.IssuedTick >= 0)
			{
				if (pending)
					slot.Seen = true;

				if (slot.Seen && !pending)
					Finish(slot, tick, refused: false); // accepted, then left the queue: done or evicted
				else if (!slot.Seen && tick >= slot.IssuedTick + settleTicks)
					Finish(slot, tick, refused: true); // never reached a queue within the settle window: refused
				else
					return false; // outstanding
			}

			if (pending)
			{
				// An item in a queue with no outstanding order. If an earlier order was judged refused, this is a
				// late accept: it was not a refusal, so the refusal count starts over.
				slot.Queued = true;
				slot.Refusals = 0;
				return false;
			}

			if (slot.Queued)
			{
				// The late-accepted item has left the queue: done (a success), so it is ordered again at once.
				slot.Queued = false;
				slot.NextTick = tick;
			}

			return tick >= slot.NextTick;
		}

		// Call right after the StartProduction order for this plug is queued.
		internal void Issued(string plug, int tick)
		{
			var slot = SlotFor(plug);
			slot.IssuedTick = tick;
			slot.Seen = false;
		}

		// Ticks to wait after the Nth consecutive refusal: base * 2^(N-1), capped.
		internal int BackoffFor(int refusals)
		{
			var shift = Math.Min(Math.Max(refusals - 1, 0), 20);
			var ticks = (long)backoffTicks << shift;
			return (int)Math.Min(ticks, backoffCapTicks);
		}

		Slot SlotFor(string plug)
		{
			if (!slots.TryGetValue(plug, out var slot))
				slots[plug] = slot = new Slot();
			return slot;
		}

		void Finish(Slot slot, int tick, bool refused)
		{
			slot.IssuedTick = -1;
			slot.Seen = false;
			if (refused)
			{
				slot.Refusals++;
				slot.NextTick = tick + BackoffFor(slot.Refusals);
			}
			else
			{
				slot.Refusals = 0;
				// Done (accepted, then left the queue): ordered again at once. No backoff on success.
				slot.NextTick = tick;
			}
		}
	}
}
