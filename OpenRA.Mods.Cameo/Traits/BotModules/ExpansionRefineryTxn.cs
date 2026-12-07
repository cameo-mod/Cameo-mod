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
		internal const string BlockerFartherLost = "farther_order_lost";

		internal enum FartherOutcome { None, Pending, Landed, Lost }

		internal sealed class Record
		{
			public uint YardId;
			public uint McvId;
			public CPos YardCell;
			public CPos Site;
			public int Field = -1;
			public bool FieldResolved;
			public bool TeamClaim;
			public int DeployTick;
			public int PlacedTick = -1;
			public bool Farther;
			public bool MissReported;
			public string Blocker = BlockerNotAsked;
			public int BlockerTick = -1;
			public int FartherScanTick = int.MinValue;
			public CPos? FartherSite;
			public int FartherUntil;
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

		internal void ResolveField(uint yardId, int field)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.FieldResolved)
				return;

			r.FieldResolved = true;
			r.Field = field;
			if (field < 0)
				NoteBlocker(yardId, BlockerUnbound, r.DeployTick);
		}

		/// <summary>The last gate that held this yard's refinery. A placed record keeps its last blocker.</summary>
		internal void NoteBlocker(uint yardId, string blocker, int tick)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.PlacedTick >= 0 || blocker == null)
				return;

			r.Blocker = blocker;
			r.BlockerTick = tick;
		}

		/// <summary>The placement order of this yard's refinery was issued. True on the first report only.</summary>
		internal bool NotePlaced(uint yardId, int tick, bool farther)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.PlacedTick >= 0)
				return false;

			r.PlacedTick = tick;
			r.Farther = farther;
			return true;
		}

		/// <summary>
		/// A farther site was ORDERED (R_EXP_REF_TXN_01 delta N3): an order can still be rejected, so the handoff is not ended here. The record counts as placed
		/// and the yard asks for nothing more while the order is pending; <see cref="SettleFarther"/> decides when the refinery stands or the window ends.
		/// </summary>
		internal bool NoteFartherOrdered(uint yardId, CPos site, int tick, int untilTick)
		{
			if (!NotePlaced(yardId, tick, true))
				return false;

			var r = byYard[yardId];
			r.FartherSite = site;
			r.FartherUntil = untilTick;
			return true;
		}

		internal bool FartherPending(uint yardId) => byYard.TryGetValue(yardId, out var r) && r.FartherSite.HasValue;

		/// <summary>
		/// Landed = an own refinery stands at the ordered site: the placement stands. Lost = the window ended with none: the record is open again (not placed, blocker
		/// farther_order_lost), so the yard's want and the deadline row come back. Pending = still inside the window.
		/// </summary>
		internal FartherOutcome SettleFarther(uint yardId, int now, bool refineryStandsAtSite)
		{
			if (!byYard.TryGetValue(yardId, out var r) || !r.FartherSite.HasValue)
				return FartherOutcome.None;

			if (refineryStandsAtSite)
			{
				r.FartherSite = null;
				return FartherOutcome.Landed;
			}

			if (now < r.FartherUntil)
				return FartherOutcome.Pending;

			r.FartherSite = null;
			r.PlacedTick = -1;
			r.Farther = false;
			r.FartherScanTick = int.MinValue;
			r.Blocker = BlockerFartherLost;
			r.BlockerTick = now;
			return FartherOutcome.Lost;
		}

		/// <summary>The deadline is inclusive: a placement at exactly deploy + deadline is in time; a miss is reported once, after it.</summary>
		internal static bool Missed(int now, int deployTick, int placedTick, int deadlineTicks) =>
			deadlineTicks > 0 && (placedTick >= 0 ? (long)placedTick - deployTick > deadlineTicks : (long)now - deployTick > deadlineTicks);

		/// <summary>The records whose deadline passed with no placement and that were not reported yet; each is returned once.</summary>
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

		/// <summary>The farther same-field scan is paced: one scan per <paramref name="interval"/> ticks per yard.</summary>
		internal bool FartherScanDue(uint yardId, int now, int interval)
		{
			if (!byYard.TryGetValue(yardId, out var r) || r.PlacedTick >= 0)
				return false;

			if (r.FartherScanTick != int.MinValue && now >= r.FartherScanTick && (long)now - r.FartherScanTick < Math.Max(1, interval))
				return false;

			r.FartherScanTick = now;
			return true;
		}

		/// <summary>
		/// A record is dropped when its yard is gone, or when its refinery is placed (no farther order pending) and <paramref name="keepTicks"/> have passed since the
		/// deploy. An UNPLACED record of a live yard is never dropped (R_EXP_REF_TXN_01 delta F2): it is what keeps the farther search and the want alive.
		/// </summary>
		internal void Prune(IReadOnlyCollection<uint> liveYardIds, int now, int keepTicks)
		{
			foreach (var id in byYard.Keys.ToArray())
			{
				var r = byYard[id];
				var gone = liveYardIds != null && !liveYardIds.Contains(id);
				var done = r.PlacedTick >= 0 && !r.FartherSite.HasValue;
				if (gone || (done && (long)now - r.DeployTick > Math.Max(0, keepTicks)))
					byYard.Remove(id);
			}
		}
	}
}
