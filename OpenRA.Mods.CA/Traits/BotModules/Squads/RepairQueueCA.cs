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
using System.Linq;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	// REPAIR-USE-01 (patch A, successor _03): the engine-free queue ledger for footprint (Repairable) depots.
	// The engine has no repair queue (Resupply.cs:83-85, 150-152, 177-178, 279-300). RepairPadService owns the pad ledgers, for every
	// player (REPAIR-QUEUE-HUMAN-01); a bot owns only its direct ledgers.
	// Rules (Orchestrator ruling, nearest-arrival order):
	// - one unit at a time holds the pad (Active); every other unit waits on a wait slot;
	// - when the pad frees, the waiter with the earliest estimated arrival is promoted (re-evaluated at each promotion);
	// - a waiter past the learned max wait is promoted first (oldest first): anti-starvation;
	// - until the holder reaches the pad, a waiter takes over when its ETA is lower by a learned margin (Rebalance);
	//   a holder on the pad, or promoted as overdue, is never swapped out;
	// - the pad clock starts at promotion and restarts on pad arrival and on every health rise (NoteProgress);
	//   a holder whose clock runs past the learned pad limit is jammed and rejoins; it cannot re-enqueue at this depot
	//   until the learned cooldown ends;
	// - a holder that lost the pad may also stay queued and is passed over until a set tick (Suspend);
	// - no cap on the number of units; the caller issues orders within its own per-tick budget.
	// _03 (Terra A_02 review, FIX): the jam cooldown survives pruning. A ledger is dropped only when it is empty AND holds
	//   no unexpired cooldown; expired cooldowns are cleared, so nothing grows without limit.
	// RepairableNear depots take direct sends and use the direct ledger (no pad, no slots).
	// This file has no engine types so the ledger can be driven with any number of units in tests.

	public enum RepairUnitState { Active, Repaired, Gone, Cancelled }

	public sealed class RepairQueueEntry
	{
		public uint UnitId;
		public int EnqueuedTick;
		public int DamageRank;
		public int Sequence;           // the order of joining
		public int Slot = -1;          // wait slot index; -1 = no slot (direct ledger, or the unit holds the pad)
		public int ServiceTick = -1;   // tick the pad order was issued by the caller; -1 = not issued yet
		public int PromotedTick = -1;  // tick the unit took the pad; -1 = not on the pad
		public int ProgressTick = -1;  // last tick the pad clock restarted: promotion, pad arrival or a health rise
		public bool OnPad;             // the unit reached the pad (set by the caller through MarkOnPad)
		public bool PromotedOverdue;   // promoted by the anti-starvation rule; never swapped out
	}

	public sealed class RepairDepotLedger
	{
		public sealed class StepResult
		{
			public readonly List<uint> Repaired = new();
			public readonly List<uint> Gone = new();
			public readonly List<uint> Released = new();
			public readonly List<uint> Rejoin = new();
		}

		readonly List<RepairQueueEntry> entries = new();
		readonly Dictionary<uint, RepairQueueEntry> index = new();
		readonly Dictionary<uint, int> cooldownUntil = new();
		readonly SortedSet<int> freeSlots = new(); // slots given back; every slot from nextSlot on is unused
		int nextSlot;
		int nextSequence;
		RepairQueueEntry active;

		public RepairDepotLedger(uint depotId, bool direct)
		{
			DepotId = depotId;
			Direct = direct;
		}

		public uint DepotId { get; }
		public bool Direct { get; }
		public int Count => entries.Count;
		public RepairQueueEntry Active => active;
		public IReadOnlyList<RepairQueueEntry> Entries => entries;
		public bool Contains(uint unitId) => index.ContainsKey(unitId);

		// Units still under a jam cooldown at this depot (may include expired ones until ExpireCooldowns runs).
		public int CooldownCount => cooldownUntil.Count;
		public bool HasCooldowns => cooldownUntil.Count > 0;

		public RepairQueueEntry EntryOf(uint unitId) => index.GetValueOrDefault(unitId);

		// The sum over all cooldowns, kept up to date without walking them (RepairPadChecksum).
		public int CooldownChecksum { get; private set; }

		void SetCooldown(uint unitId, int until)
		{
			ClearCooldown(unitId);
			cooldownUntil[unitId] = until;
			CooldownChecksum = unchecked(CooldownChecksum + RepairPadChecksum.Of([(int)unitId, until]));
		}

		void ClearCooldown(uint unitId)
		{
			if (cooldownUntil.Remove(unitId, out var until))
				CooldownChecksum = unchecked(CooldownChecksum - RepairPadChecksum.Of([(int)unitId, until]));
		}

		// A unit may enqueue when it is not already queued and its re-queue cooldown (after a jam) has ended.
		public bool CanEnqueue(uint unitId, int tick)
		{
			return !index.ContainsKey(unitId) && !IsSuspended(unitId, tick);
		}

		// The unit lost the pad and its waiting time (jam cooldown or stall) has not ended.
		public bool IsSuspended(uint unitId, int tick) => cooldownUntil.TryGetValue(unitId, out var until) && tick < until;

		// REPAIR-QUEUE-HUMAN-01: takes the pad from its holder, or passes over a waiter, until untilTick. The unit stays in the queue
		// and counts as joined at untilTick.
		public void Suspend(uint unitId, int untilTick)
		{
			if (!index.TryGetValue(unitId, out var e))
				return;

			SetCooldown(unitId, untilTick);
			e.EnqueuedTick = untilTick;
			if (e != active)
				return;

			active = null;
			Release(e);
			e.Slot = FreeSlot();
		}

		// Takes one unit out, holder or waiter, without judging anybody else. False = it was not queued.
		public bool Remove(uint unitId)
		{
			if (!index.TryGetValue(unitId, out var e))
				return false;

			Drop(entries.IndexOf(e));
			return true;
		}

		// Adds a unit at the back. Footprint ledgers give it the lowest free wait slot.
		public bool Enqueue(uint unitId, int tick, int damageRank)
		{
			if (!CanEnqueue(unitId, tick))
				return false;

			var entry = new RepairQueueEntry { UnitId = unitId, EnqueuedTick = tick, DamageRank = damageRank, Sequence = nextSequence++ };
			if (!Direct)
				entry.Slot = FreeSlot();

			entries.Add(entry);
			index.Add(unitId, entry);
			return true;
		}

		// Clears cooldowns that have ended, so the table never grows without limit.
		public void ExpireCooldowns(int tick)
		{
			foreach (var key in cooldownUntil.Where(p => p.Value <= tick).Select(p => p.Key).ToList())
				ClearCooldown(key);
		}

		// The lowest free wait slot.
		int FreeSlot()
		{
			if (freeSlots.Count == 0)
				return nextSlot++;

			var slot = freeSlots.Min;
			freeSlots.Remove(slot);
			return slot;
		}

		void ReturnSlot(RepairQueueEntry e)
		{
			if (e.Slot >= 0)
				freeSlots.Add(e.Slot);

			e.Slot = -1;
		}

		// The holder has made no progress for longer than the pad limit.
		public bool IsJammed(int tick, int padLimitTicks) => active != null && tick - PadClock(active) > padLimitTicks;

		// The pad holder reached the pad. Its clock restarts here, so the travel time is not charged against the pad limit.
		public bool MarkOnPad(uint unitId, int tick)
		{
			if (active == null || active.UnitId != unitId)
				return false;

			active.OnPad = true;
			active.ProgressTick = tick;
			return true;
		}

		// The unit's health rose: the repair is making progress, so the pad clock restarts.
		public void NoteProgress(uint unitId, int tick)
		{
			if (index.TryGetValue(unitId, out var e))
				e.ProgressTick = tick;
		}

		// Removes units that are repaired, gone or released (cancelled while holding the pad).
		// An Active unit whose pad clock has run longer than padLimitTicks is jammed: it rejoins and gets the re-queue cooldown.
		public StepResult Step(int tick, int padLimitTicks, int cooldownTicks, Func<RepairQueueEntry, RepairUnitState> stateOf)
		{
			var result = new StepResult();
			for (var i = entries.Count - 1; i >= 0; i--)
			{
				var e = entries[i];
				var state = stateOf(e);
				if (state == RepairUnitState.Repaired)
					Drop(i, result.Repaired);
				else if (state == RepairUnitState.Gone)
					Drop(i, result.Gone);
				else if (state == RepairUnitState.Cancelled)
					Drop(i, result.Released);
				else if (e == active && IsJammed(tick, padLimitTicks))
				{
					SetCooldown(e.UnitId, tick + cooldownTicks);
					Drop(i, result.Rejoin);
				}
			}

			ExpireCooldowns(tick);
			return result;
		}

		// Gives the pad to one waiter when it is free. Overdue waiters go first (oldest first). Otherwise the waiter with the
		// earliest estimated arrival wins; etaOf is evaluated now, so the choice follows the units as they move. Ties: earlier
		// enqueue, then more damage. Direct ledgers never promote. Returns the Active entry (null if nobody waits).
		public RepairQueueEntry Promote(int tick, int maxWaitTicks, Func<RepairQueueEntry, int> etaOf)
		{
			if (Direct || active != null || entries.Count == 0)
				return active;

			RepairQueueEntry best = null;
			foreach (var e in entries)
				if (!IsSuspended(e.UnitId, tick) && (best == null || Better(e, best, tick, maxWaitTicks, etaOf)))
					best = e;

			if (best == null)
				return null;

			Take(best, tick, maxWaitTicks);
			return active;
		}

		// Until the holder reaches the pad, a waiter takes over when its estimated arrival is lower than the holder's by
		// marginTicks (hysteresis, so the order does not flip back and forth). A holder on the pad, or promoted as overdue,
		// is never swapped out. An overdue waiter always takes over from a holder that is not on the pad.
		// Returns true when the pad changed hands; the displaced unit is back in the queue with a new wait slot.
		public bool Rebalance(int tick, int maxWaitTicks, int marginTicks, Func<RepairQueueEntry, int> etaOf)
		{
			if (Direct || active == null || active.OnPad || active.PromotedOverdue)
				return false;

			RepairQueueEntry candidate = null;
			foreach (var e in entries)
				if (e != active && !IsSuspended(e.UnitId, tick) && (candidate == null || Better(e, candidate, tick, maxWaitTicks, etaOf)))
					candidate = e;

			if (candidate == null)
				return false;

			var overdue = tick - candidate.EnqueuedTick > maxWaitTicks;
			if (!overdue && etaOf(candidate) + marginTicks >= etaOf(active))
				return false;

			var displaced = active;
			Take(candidate, tick, maxWaitTicks);
			Release(displaced);
			displaced.Slot = FreeSlot();
			return true;
		}

		// Everybody in the order in which they would get the pad now: the holder, the waiters by the rule above, then the suspended ones.
		// For the display; changes nothing.
		public List<RepairQueueEntry> InOrder(int tick, int maxWaitTicks, Func<RepairQueueEntry, int> etaOf)
		{
			var order = new List<RepairQueueEntry>(entries);
			order.Sort((a, b) => Compare(a, b, tick, maxWaitTicks, etaOf));
			return order;
		}

		// The place of one unit in that order, without sorting. 0: not in the queue.
		public int PlaceOf(uint unitId, int tick, int maxWaitTicks, Func<RepairQueueEntry, int> etaOf)
		{
			if (!index.TryGetValue(unitId, out var entry))
				return 0;

			var place = 1;
			foreach (var other in entries)
				if (other != entry && Compare(other, entry, tick, maxWaitTicks, etaOf) < 0)
					place++;

			return place;
		}

		int Compare(RepairQueueEntry a, RepairQueueEntry b, int tick, int maxWaitTicks, Func<RepairQueueEntry, int> etaOf)
		{
			int Group(RepairQueueEntry e) => e == active ? 0 : IsSuspended(e.UnitId, tick) ? 2 : 1;

			var group = Group(a).CompareTo(Group(b));
			if (group != 0)
				return group;

			if (Better(a, b, tick, maxWaitTicks, etaOf))
				return -1;

			return Better(b, a, tick, maxWaitTicks, etaOf) ? 1 : a.Sequence.CompareTo(b.Sequence);
		}

		static bool Better(RepairQueueEntry a, RepairQueueEntry b, int tick, int maxWaitTicks, Func<RepairQueueEntry, int> etaOf)
		{
			var aOverdue = tick - a.EnqueuedTick > maxWaitTicks;
			var bOverdue = tick - b.EnqueuedTick > maxWaitTicks;
			if (aOverdue != bOverdue)
				return aOverdue;

			if (aOverdue)
				return a.EnqueuedTick < b.EnqueuedTick;

			var etaA = etaOf(a);
			var etaB = etaOf(b);
			if (etaA != etaB)
				return etaA < etaB;

			if (a.EnqueuedTick != b.EnqueuedTick)
				return a.EnqueuedTick < b.EnqueuedTick;

			return a.DamageRank > b.DamageRank;
		}

		static int PadClock(RepairQueueEntry e) => Math.Max(e.PromotedTick, e.ProgressTick);

		void Take(RepairQueueEntry e, int tick, int maxWaitTicks)
		{
			active = e;
			ReturnSlot(e); // the pad is not a wait slot; the slot is free again
			e.PromotedTick = tick;
			e.ProgressTick = tick;
			e.OnPad = false;
			e.PromotedOverdue = tick - e.EnqueuedTick > maxWaitTicks;
		}

		static void Release(RepairQueueEntry e)
		{
			e.PromotedTick = -1;
			e.ProgressTick = -1;
			e.OnPad = false;
			e.PromotedOverdue = false;
		}

		// The depot is gone: every unit comes back so the caller can re-route it.
		public List<uint> Drain()
		{
			var ids = entries.Select(e => e.UnitId).ToList();
			entries.Clear();
			index.Clear();
			cooldownUntil.Clear();
			CooldownChecksum = 0;
			freeSlots.Clear();
			nextSlot = 0;
			active = null;
			return ids;
		}

		void Drop(int i, List<uint> into)
		{
			into.Add(entries[i].UnitId);
			Drop(i);
		}

		void Drop(int i)
		{
			var e = entries[i];
			entries.RemoveAt(i);
			index.Remove(e.UnitId);
			ReturnSlot(e);
			if (e == active)
				active = null;
		}
	}

	// One ledger per (depot, mode). A depot can receive footprint units and RepairableNear units separately.
	public sealed class RepairDepotRegistry
	{
		readonly Dictionary<(uint Depot, bool Direct), RepairDepotLedger> ledgers = new();

		public RepairDepotLedger Ledger(uint depotId, bool direct)
		{
			var key = (depotId, direct);
			if (!ledgers.TryGetValue(key, out var ledger))
			{
				ledger = new RepairDepotLedger(depotId, direct);
				ledgers.Add(key, ledger);
			}

			return ledger;
		}

		public int CountOf(uint depotId, bool direct)
		{
			return ledgers.TryGetValue((depotId, direct), out var ledger) ? ledger.Count : 0;
		}

		public List<RepairDepotLedger> All() => ledgers.Values.ToList();

		// Expires the ended cooldowns, then drops only the ledgers that are empty AND hold no unexpired cooldown.
		// A jammed sole unit keeps its ledger, and with it its cooldown, until the cooldown has ended (Terra A_02 review).
		public void Prune(int tick)
		{
			foreach (var ledger in ledgers.Values)
				ledger.ExpireCooldowns(tick);

			foreach (var key in ledgers.Where(p => p.Value.Count == 0 && !p.Value.HasCooldowns).Select(p => p.Key).ToList())
				ledgers.Remove(key);
		}
	}
}
