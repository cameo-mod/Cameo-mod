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
	// The engine has no repair queue (Resupply.cs:83-85, 150-152, 177-178, 279-300), so the bot owns it.
	// Rules (Orchestrator ruling, nearest-arrival order):
	// - one unit at a time holds the pad (Active); every other unit waits on a wait slot;
	// - when the pad frees, the waiter with the earliest estimated arrival is promoted (re-evaluated at each promotion);
	// - a waiter past the learned max wait is promoted first (oldest first): anti-starvation;
	// - until the holder reaches the pad, a waiter takes over when its ETA is lower by a learned margin (Rebalance);
	//   a holder on the pad, or promoted as overdue, is never swapped out;
	// - the pad clock starts at promotion and restarts on pad arrival and on every health rise (NoteProgress);
	//   a holder whose clock runs past the learned pad limit is jammed and rejoins; it cannot re-enqueue at this depot
	//   until the learned cooldown ends;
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

		// A unit may enqueue when it is not already queued and its re-queue cooldown (after a jam) has ended.
		public bool CanEnqueue(uint unitId, int tick)
		{
			if (index.ContainsKey(unitId))
				return false;

			return !cooldownUntil.TryGetValue(unitId, out var until) || tick >= until;
		}

		// Adds a unit at the back. Footprint ledgers give it the lowest free wait slot.
		public bool Enqueue(uint unitId, int tick, int damageRank)
		{
			if (!CanEnqueue(unitId, tick))
				return false;

			var entry = new RepairQueueEntry { UnitId = unitId, EnqueuedTick = tick, DamageRank = damageRank };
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
				cooldownUntil.Remove(key);
		}

		int FreeSlot()
		{
			var used = new HashSet<int>();
			foreach (var e in entries)
				if (e.Slot >= 0)
					used.Add(e.Slot);

			var slot = 0;
			while (used.Contains(slot))
				slot++;

			return slot;
		}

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
				else if (e == active && tick - PadClock(e) > padLimitTicks)
				{
					cooldownUntil[e.UnitId] = tick + cooldownTicks;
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
				if (best == null || Better(e, best, tick, maxWaitTicks, etaOf))
					best = e;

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
				if (e != active && (candidate == null || Better(e, candidate, tick, maxWaitTicks, etaOf)))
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
			e.Slot = -1; // the pad is not a wait slot; the slot is free again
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
			active = null;
			return ids;
		}

		void Drop(int i, List<uint> into)
		{
			var e = entries[i];
			entries.RemoveAt(i);
			index.Remove(e.UnitId);
			if (e == active)
				active = null;

			into.Add(e.UnitId);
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
