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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// EXP-REF-TXN-01 (row exp_ref_txn): one record per expansion yard that an own tracked MCV became. The record is opened by the engine transform itself
	/// (the new yard is added to the world while the old MCV is still in it and marked for disposal), so the MCV-to-yard pairing is exact: no distance
	/// matching and no difference between a local lease and a team claim. It carries the field the MCV was sent to, the deploy tick, the last gate that held
	/// the refinery, and the deadline verdict (USER 12-07: a refinery is PLACED within 750 ticks of the deploy). Own actors only; pure state, no orders.
	/// </summary>
	internal sealed class ExpansionRefineryTxn
	{
		internal const string BlockerNone = "none";
		internal const string BlockerUnbound = "unbound_no_field";
		internal const string BlockerNotAsked = "not_asked";
		internal const string BlockerOrderLost = "order_lost";
		internal const string BlockerFieldReserved = "field_reserved_for_other_yard";
		internal const string BlockerNoFartherSite = "no_site_in_yard_build_area";
		internal const string BlockerPicked = "picked_in_queue";
		internal const string BlockerNoPick = "no_pick";
		internal const string BlockerGatePrefix = "gate_";

		internal enum OrderOutcome { None, Pending, Lost }

		internal sealed class Record
		{
			public uint YardId;
			public uint McvId;
			public CPos YardCell;
			public CPos Site;
			public int Field = -1;
			public bool FieldResolved;
			public bool Bound;
			public int BindRetryTick = int.MinValue;
			public bool TeamClaim;
			public int DeployTick;
			public YardEvacuation Evacuation;

			// S5 fix round: an order is not a refinery. OrderedTick/OrderedSite = a placement order is out; PlacedTick = the tick the refinery ACTOR was created at that site.
			public int OrderedTick = -1;
			public CPos? OrderedSite;
			public int OrderUntil;
			public int PlacedTick = -1;
			public bool Farther;
			public bool MissReported;
			public string Blocker = BlockerNotAsked;
			public int BlockerTick = -1;
			public int FartherScanTick = int.MinValue;
			public int FartherNotBefore = int.MinValue;

			// The shared queue (review 1d474e8f F1): a yard whose want is held by a gate lets the next yard go first until SharedYieldUntil. PickedTick = the
			// first report that the queue picked a refinery for THIS yard, PickSeenTick = the last one. The pick is reported every sweep for as long as the want
			// is open and nothing is queued, and the reports stop when the refinery is really in the queue. So only a pick whose reports have STOPPED is a pin
			// (review 70f14356 F1: a pick that is offered and never queued must not hold the shared queue for its yard).
			public int SharedYieldUntil = int.MinValue;
			public int PickedTick = -1;
			public int PickSeenTick = -1;

			// EXP-FOLLOWUP-01 (d1) (M7 site ladder, row exp_site_ladder). Kept in every build (F9); only the rows are DEV. The rung itself is never stored (F3):
			// SiteRung is the label last LOGGED and SiteCounts the counts last logged, so exp_site_state is written on a change only. DeathTick/LostCause = the
			// yard was killed, sold or captured (row exp_yard_lost); PackedTick = it turned back into an MCV (row exp_yard_packed, F4: not a loss).
			public int DeathTick = -1;
			public string LostCause;
			public int PackedTick = -1;
			public string SiteRung;
			public ExpansionSiteLadder.Counts SiteCounts;
		}

		readonly Dictionary<uint, Record> byYard = new();

		internal int Count => byYard.Count;

		internal IEnumerable<Record> Records => byYard.Values.OrderBy(r => r.YardId);

		internal Record Get(uint yardId) => byYard.TryGetValue(yardId, out var r) ? r : null;

		/// <summary>
		/// The engine's transform creates the new actor at the old actor's cell plus the transform offset, inside the frame-end task that disposed the old actor.
		/// All four facts must hold; anything else is not this MCV's yard.
		/// </summary>
		internal static bool TransformMatches(bool mcvInWorld, bool mcvWillDispose, bool sameOwner, string intoActor, string yardType,
			CPos mcvCell, CVec offset, CPos yardCell) =>
			mcvInWorld && mcvWillDispose && sameOwner && intoActor != null
				&& string.Equals(intoActor, yardType, StringComparison.OrdinalIgnoreCase) && mcvCell + offset == yardCell;

		/// <summary>
		/// The field a site belongs to: the field whose centre is the site, else the only field that contains it, else the only field with a cell nearest to it
		/// inside <paramref name="radius"/> (a team site is a zone anchor and need not be a field centre). A tie or nothing in range = -1 (unbound, never guessed).
		/// </summary>
		internal static int ResolveField(CPos site, IReadOnlyList<(CPos Center, IReadOnlyCollection<CPos> Cells)> fields, int radius)
		{
			if (fields == null)
				return -1;

			for (var i = 0; i < fields.Count; i++)
				if (fields[i].Center == site)
					return i;

			var containing = -1;
			var containingCount = 0;
			for (var i = 0; i < fields.Count; i++)
				if (fields[i].Cells != null && fields[i].Cells.Contains(site))
				{
					containing = i;
					containingCount++;
				}

			if (containingCount == 1)
				return containing;
			if (containingCount > 1)
				return -1;

			var limit = (long)Math.Max(0, radius) * Math.Max(0, radius);
			var best = -1;
			var bestDistance = long.MaxValue;
			var tie = false;
			for (var i = 0; i < fields.Count; i++)
			{
				if (fields[i].Cells == null)
					continue;

				var nearest = long.MaxValue;
				foreach (var c in fields[i].Cells)
					nearest = Math.Min(nearest, (c - site).LengthSquared);

				if (nearest > limit)
					continue;

				if (nearest < bestDistance)
				{
					best = i;
					bestDistance = nearest;
					tie = false;
				}
				else if (nearest == bestDistance)
					tie = true;
			}

			return tie ? -1 : best;
		}

		internal Record Open(uint yardId, uint mcvId, CPos yardCell, CPos site, bool teamClaim, int tick)
		{
			if (byYard.TryGetValue(yardId, out var existing))
				return existing;

			var record = new Record { YardId = yardId, McvId = mcvId, YardCell = yardCell, Site = site, TeamClaim = teamClaim, DeployTick = tick };
			byYard.Add(yardId, record);
			return record;
		}

		/// <summary>The field of an unbound record can be resolved again (S5 fix round): the field model may differ at the next try.</summary>
		internal void ResolveField(uint yardId, int field)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.Bound)
				return;

			r.FieldResolved = field >= 0;
			r.Field = field;
			if (field < 0)
				NoteBlocker(yardId, BlockerUnbound, r.DeployTick);
		}

		/// <summary>The handoff took (or refused) the binding. A refused binding is retried; it is not final.</summary>
		internal void NoteBound(uint yardId, bool bound, int tick)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.Bound)
				return;

			r.Bound = bound;
			if (!bound)
				NoteBlocker(yardId, BlockerFieldReserved, tick);
		}

		/// <summary>An unbound, unplaced record tries its binding again, one try per <paramref name="interval"/> ticks (the first try is at once).</summary>
		internal bool BindRetryDue(uint yardId, int now, int interval)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.Bound || r.PlacedTick >= 0)
				return false;

			if (r.BindRetryTick != int.MinValue && now >= r.BindRetryTick && (long)now - r.BindRetryTick < Math.Max(1, interval))
				return false;

			r.BindRetryTick = now;
			return true;
		}

		/// <summary>The last gate that held this yard's refinery. A placed record keeps its last blocker.</summary>
		internal void NoteBlocker(uint yardId, string blocker, int tick)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.PlacedTick >= 0 || blocker == null)
				return;

			r.Blocker = blocker;
			r.BlockerTick = tick;
		}

		/// <summary>
		/// A placement order for this yard's refinery was issued at <paramref name="site"/> (flush or farther). An order can still be rejected, so nothing is
		/// "placed" here: the record waits for the receipt (<see cref="NoteReceipt"/>) or for the end of the window (<see cref="SettleOrder"/>). True when the
		/// order was taken; false when there is no record, the refinery already stands, or another order is still out.
		/// </summary>
		internal bool NoteOrdered(uint yardId, CPos site, int tick, int untilTick, bool farther)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.PlacedTick >= 0 || r.OrderedSite.HasValue)
				return false;

			r.PickedTick = r.PickSeenTick = -1;
			r.OrderedTick = tick;
			r.OrderedSite = site;
			r.OrderUntil = untilTick;
			r.Farther = farther;
			return true;
		}

		internal bool OrderPending(uint yardId) => byYard.TryGetValue(yardId, out var r) && r.OrderedSite.HasValue;

		/// <summary>
		/// The receipt: an own refinery actor was created with its top-left cell exactly at an ordered site (the engine creates the building at the order's cell).
		/// Only this sets PlacedTick. A refinery anywhere else, however near, is not this yard's refinery and returns null.
		/// </summary>
		internal Record NoteReceipt(CPos cell, int tick)
		{
			foreach (var r in Records)
			{
				if (r.PlacedTick >= 0 || r.OrderedSite != cell)
					continue;

				r.PlacedTick = tick;
				r.OrderedSite = null;
				return r;
			}

			return null;
		}

		/// <summary>
		/// Pending = the order is still inside its window. Lost = the window ended with no receipt: the record is open again (no order, blocker order_lost), so
		/// the yard's want, the farther search and the deadline row come back. A landed order is never settled here: the receipt did that.
		/// </summary>
		internal OrderOutcome SettleOrder(uint yardId, int now)
		{
			if (!byYard.TryGetValue(yardId, out var r) || !r.OrderedSite.HasValue)
				return OrderOutcome.None;

			if (now < r.OrderUntil)
				return OrderOutcome.Pending;

			r.OrderedSite = null;
			r.OrderedTick = -1;
			r.Farther = false;
			r.FartherScanTick = int.MinValue;
			r.Blocker = BlockerOrderLost;
			r.BlockerTick = now;
			return OrderOutcome.Lost;
		}

		/// <summary>The deadline is inclusive: a placement at exactly deploy + deadline is in time; a miss is reported once, after it.</summary>
		internal static bool Missed(int now, int deployTick, int placedTick, int deadlineTicks) =>
			deadlineTicks > 0 && (placedTick >= 0 ? (long)placedTick - deployTick > deadlineTicks : (long)now - deployTick > deadlineTicks);

		/// <summary>
		/// The records whose deadline passed with no refinery actor and that were not reported yet; each is returned once. An order that is out does not stop
		/// the report (S5 fix round): the deadline is about the refinery, not the order.
		/// </summary>
		internal List<Record> TakeMisses(int now, int deadlineTicks)
		{
			var misses = new List<Record>();
			foreach (var r in Records)
			{
				if (r.MissReported || r.PlacedTick >= 0 || !Missed(now, r.DeployTick, r.PlacedTick, deadlineTicks))
					continue;

				r.MissReported = true;
				misses.Add(r);
			}

			return misses;
		}

		/// <summary>EXP-REF-EARLY-SEARCH-01: the guards of <see cref="FartherScanDue"/> without its pace; asking changes nothing.</summary>
		internal bool FartherScanOpen(uint yardId, int now) =>
			byYard.TryGetValue(yardId, out var r) && r.PlacedTick < 0 && !r.OrderedSite.HasValue && (r.FartherNotBefore == int.MinValue || now >= r.FartherNotBefore);

		/// <summary>The farther same-field scan is paced: one scan per <paramref name="interval"/> ticks per yard, none while an order is out or a back-off runs.</summary>
		internal bool FartherScanDue(uint yardId, int now, int interval)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.PlacedTick >= 0 || r.OrderedSite.HasValue)
				return false;

			if (r.FartherNotBefore != int.MinValue && now < r.FartherNotBefore)
				return false;

			if (r.FartherScanTick != int.MinValue && now >= r.FartherScanTick && (long)now - r.FartherScanTick < Math.Max(1, interval))
				return false;

			r.FartherScanTick = now;
			return true;
		}

		/// <summary>
		/// The yard a SHARED building queue serves next (the queue of the player actor under the Single and Hybrid queue types: it is no yard's own queue, so no
		/// yard id ever asks through it). Only records with no refinery, no order out, no farther back-off running, and for which <paramref name="wants"/> holds
		/// (bound, field unserved) count. First the yard whose refinery is in the queue: its pick was reported, the reports have been silent for more than
		/// <paramref name="pickQuietTicks"/> (the item was queued) and for at most <paramref name="pickKeepTicks"/> (the oldest such pick): the item is placed for
		/// the yard it was picked for. A pick that is still being reported was not queued and pins nothing. Else the oldest deploy (then the lower yard id) among
		/// the yards that are not yielding. A yard held by a gate yields (review 1d474e8f F1) and a yard in back-off is skipped, so neither can hold the shared queue
		/// against a younger yard.
		/// </summary>
		internal Record NextForSharedQueue(int now, Func<Record, bool> wants, int pickKeepTicks = int.MaxValue, int pickQuietTicks = 0)
		{
			Record picked = null;
			Record best = null;
			foreach (var r in Records)
			{
				if (r.PlacedTick >= 0 || r.OrderedSite.HasValue || r.YardCell == default
					|| (r.FartherNotBefore != int.MinValue && now < r.FartherNotBefore) || wants == null || !wants(r))
					continue;

				var quiet = (long)now - r.PickSeenTick;
				if (r.PickedTick >= 0 && quiet > pickQuietTicks && quiet <= pickKeepTicks)
				{
					if (picked == null || r.PickedTick < picked.PickedTick)
						picked = r;

					continue;
				}

				if (r.SharedYieldUntil != int.MinValue && now < r.SharedYieldUntil)
					continue;

				if (best == null || r.DeployTick < best.DeployTick)
					best = r;
			}

			return picked ?? best;
		}

		/// <summary>
		/// The queue picked a refinery for this yard (reported every sweep while the want is open). The first report of a run stands as PickedTick; every report
		/// moves PickSeenTick, so a pick that keeps being reported never becomes a pin. A report after a silence longer than <paramref name="pickKeepTicks"/>
		/// starts a new run.
		/// </summary>
		internal void NotePicked(uint yardId, int tick, int pickKeepTicks = int.MaxValue)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.PlacedTick >= 0 || r.OrderedSite.HasValue)
				return;

			if (r.PickedTick < 0 || (long)tick - r.PickSeenTick > pickKeepTicks)
				r.PickedTick = tick;

			r.PickSeenTick = tick;
			r.SharedYieldUntil = int.MinValue;
		}

		/// <summary>A gate held this yard's want: until <paramref name="until"/> the shared queue serves the next yard. A held yard has no pick.</summary>
		internal void SharedYield(uint yardId, int until)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.PlacedTick >= 0)
				return;

			r.SharedYieldUntil = until;
			r.PickedTick = r.PickSeenTick = -1;
		}

		/// <summary>True for the blockers that mean "this yard's want is held now" (every refinery gate, and no producible refinery).</summary>
		internal static bool HeldBlocker(string blocker) =>
			blocker != null && (blocker == BlockerNoPick || blocker.StartsWith(BlockerGatePrefix, StringComparison.Ordinal));

		/// <summary>A whole farther pass found no site: the next pass starts only at <paramref name="notBefore"/> (a never-served yard does not scan every few ticks).</summary>
		internal void FartherBackOff(uint yardId, int notBefore)
		{
			if (byYard.TryGetValue(yardId, out var r) && r.PlacedTick < 0)
			{
				r.FartherNotBefore = notBefore;
				r.PickedTick = r.PickSeenTick = -1;
			}
		}

		/// <summary>
		/// A record lives exactly as long as its yard (bounded by the number of live expansion yards). It is what keeps the farther search and the want alive
		/// while the yard has no refinery (R_EXP_REF_TXN_01 delta F2), and what keeps the yard a defence objective while its cover is short (S5 fix round).
		/// EXP-FOLLOWUP-01 (d1): the records removed are returned (null = none), so the site ladder can report a loss it has not seen yet (exp_yard_lost).
		/// </summary>
		internal List<Record> Prune(IReadOnlyCollection<uint> liveYardIds)
		{
			if (liveYardIds == null)
				return null;

			List<Record> removed = null;
			foreach (var id in byYard.Keys.ToArray())
				if (!liveYardIds.Contains(id) && byYard.Remove(id, out var r))
					(removed ??= new List<Record>()).Add(r);

			return removed;
		}
	}
}
