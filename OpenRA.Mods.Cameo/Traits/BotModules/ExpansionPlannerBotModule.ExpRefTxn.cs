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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// EXP-REF-TXN-01 (rows exp_ref_txn, exp_yard_defence; USER playtest 12-07, 6v6 Imminent Destruction: MCV expansions got no refinery and no defence).
	// What was wrong (verified at ba52efb7):
	// 1. An MCV sent by a TEAM claim never held a local lease, so its new yard was never bound to its field (the handoff census walked the leases only).
	// 2. The adequacy gate ran before any expansion exemption: a bound yard got no refinery pick while the planner's global want was off.
	// 3. A bound yard placed flush to its field (gap 0 or 1) or not at all: a legal site a little farther away was never tried.
	// 4. Nothing measured the time from deploy to refinery placement.
	// 5. Expansion defence needed a finished refinery and a seen threat, so a quiet new yard never asked for one.
	// This file holds the planner side; the queue manager reads it through IBotExpansionTargetProvider.
	public partial class ExpansionPlannerBotModule
	{
		readonly ExpansionRefineryTxn refineryTxn = new();
		readonly List<uint> txnNewYards = new();
		AblationLatch ablateExpRefTxn;
		AblationLatch ablateExpYardDefence;
		bool txnHooked;
		HashSet<CPos> txnDefenceYardCells;

		bool ExpRefTxnOn => Info.ExpRefTxn && Info.FieldCoverage && Info.DriveRefineries && !ablateExpRefTxn.Off(player, AblationIds.ExpRefTxn);

		bool ExpYardDefenceOn => ExpRefTxnOn && Info.ExpYardDefence && ExpansionRefineryDefenceOn
			&& !ablateExpYardDefence.Off(player, AblationIds.ExpYardDefence);

		void HookRefineryTxn(ExpansionPlannerBotModuleInfo info)
		{
			if (!info.ExpRefTxn)
				return;

			txnHooked = true;
			world.ActorAdded += TxnActorAdded;
			HookSiteLadder(info);
		}

		void UnhookRefineryTxn()
		{
			if (txnHooked)
				world.ActorAdded -= TxnActorAdded;

			txnHooked = false;
			UnhookSiteLadder();
		}

		// The engine's transform adds the new yard inside the frame-end task that marked the old MCV for disposal: at this moment the MCV is still in the world,
		// one cell offset away, so the pairing is a fact and not a distance guess. Only an MCV this planner sent somewhere (a lease or a team site) opens a record.
		void TxnActorAdded(Actor a)
		{
			if (a.Owner != player)
				return;

			// EXP-FOLLOWUP-01 (d1) (F4): an MCV added by a ladder yard's own transform is that yard packing up, not a loss (row exp_yard_packed).
			if (refineryTxn.Count > 0 && a.Info.HasTraitInfo<TransformsInfo>() && SiteLadderOn)
				SiteLadderNotePacked(a);

			// The receipt (S5 fix round): an own refinery created exactly at a site this planner's yard ordered. Only this makes a record "placed".
			// MAIN-BUILDING-REFINERY-01: a deployed main building with the Refinery trait is never the delivered refinery, also not on an ordered cell; it opens its yard record below.
			if (refineryTxn.Count > 0 && CountsAsFieldRefinery(a.Info) && ExpRefTxnOn)
			{
				var placed = refineryTxn.NoteReceipt(a.Location, world.WorldTick);
				if (placed != null)
				{
					// A farther site may serve no anchor, so nothing else would end its handoff; a flush site ends it through the served field.
					if (placed.Farther)
						yardRefineryHandoff.Retire(placed.YardId);

					RecordTxn("exp_ref_placed", placed, world.WorldTick);
				}

				return;
			}

			if (constructionYardTypes == null || !constructionYardTypes.Contains(a.Info.Name) || !ExpRefTxnOn)
				return;

			var found = 0;
			uint mcvId = 0;
			var site = default(CPos);
			var team = false;
			foreach (var id in mcvLeases.Ids())
			{
				if (!TxnTransformedInto(id, a) || !mcvLeases.TryGet(id, out var lease))
					continue;

				found++;
				mcvId = id;
				site = lease.Center;
				team = false;
			}

			foreach (var kv in expansionMcvSites)
			{
				if (mcvLeases.Holds(kv.Key) || !TxnTransformedInto(kv.Key, a))
					continue;

				found++;
				mcvId = kv.Key;
				site = kv.Value;
				team = true;
			}

			if (found != 1 || refineryTxn.Get(a.ActorID) != null)
				return;

			refineryTxn.Open(a.ActorID, mcvId, a.Location, site, team, world.WorldTick);
			txnNewYards.Add(a.ActorID);
			RecordTxn("exp_ref_deploy", refineryTxn.Get(a.ActorID), world.WorldTick);
		}

		bool TxnTransformedInto(uint mcvId, Actor yard)
		{
			var mcv = world.GetActorById(mcvId);
			if (mcv == null)
				return false;

			foreach (var t in mcv.Info.TraitInfos<TransformsInfo>())
				if (ExpansionRefineryTxn.TransformMatches(mcv.IsInWorld, mcv.WillDispose, mcv.Owner == player, t.IntoActor, yard.Info.Name,
					mcv.Location, t.Offset, yard.Location))
					return true;

			return false;
		}

		// Runs in the replan, after the lease sweep noted its ended leases and BEFORE the distance matcher: a yard paired here is taken out of the matcher's lists.
		void RefineryTxnCensus(IReadOnlyList<ExpansionYardRefineryHandoff.Yard> yards, IReadOnlyCollection<uint> liveYardIds)
		{
			if (!ExpRefTxnOn)
			{
				txnNewYards.Clear();
				return;
			}

			var now = world.WorldTick;

			// An exact transform pairing takes its yard and MCV out of the distance matcher's lists (once, with or without a field model).
			foreach (var yardId in txnNewYards)
				if (refineryTxn.Get(yardId) is { } fresh)
					yardRefineryHandoff.Consume(yardId, fresh.McvId);

			txnNewYards.Clear();

			// The binding (S5 fix round): a record with no field yet, or whose field another yard holds, tries again every ExpRefTxnBindRetryTicks. Nothing is
			// final before the handoff really holds the field for this yard. Bounded: unbound records of live yards only, one field resolve per try.
			if (fields != null)
			{
				(CPos Center, IReadOnlyCollection<CPos> Cells)[] views = null;
				foreach (var r in refineryTxn.Records.Where(r => !r.Bound && r.PlacedTick < 0).ToArray())
				{
					if (!refineryTxn.BindRetryDue(r.YardId, now, Info.ExpRefTxnBindRetryTicks))
						continue;

					views ??= fields.Select(f => (f.Center, (IReadOnlyCollection<CPos>)f.CellSet)).ToArray();
					var field = ExpansionRefineryTxn.ResolveField(r.Site, views, Info.ClaimRadiusCells);
					refineryTxn.ResolveField(r.YardId, field);
					if (field < 0)
						continue;

					yardRefineryHandoff.Bind(r.YardId, field);
					refineryTxn.NoteBound(r.YardId, yardRefineryHandoff.FieldFor(r.YardId) == field, now);
				}
			}

			// An order with no receipt inside its window is lost: the yard asks again (review delta N3). A landed order was settled by the receipt itself.
			foreach (var r in refineryTxn.Records.Where(r => r.OrderedSite.HasValue).ToArray())
				if (refineryTxn.SettleOrder(r.YardId, now) == ExpansionRefineryTxn.OrderOutcome.Lost)
					RecordTxn("exp_ref_order_lost", r, now);

			foreach (var miss in refineryTxn.TakeMisses(now, Info.ExpRefTxnDeadlineTicks))
				RecordTxn("exp_ref_deadline_miss", miss, now);

			// EXP-FOLLOWUP-01 (d1): a record pruned with no pack-up or loss seen yet is reported lost here (exp_yard_lost).
			var pruned = refineryTxn.Prune(liveYardIds);
			if (pruned != null && SiteLadderOn)
				foreach (var r in pruned)
					SiteLadderPruned(r, now);
		}

		// A yard the distance matcher paired gets the same record (its deploy tick is the tick it was first seen, at most one replan late).
		void RefineryTxnAdoptMatch(ExpansionYardRefineryHandoff.Match match, IReadOnlyList<ExpansionYardRefineryHandoff.Yard> yards, int field)
		{
			if (!ExpRefTxnOn || refineryTxn.Get(match.YardId) != null)
				return;

			var cell = default(CPos);
			foreach (var y in yards)
				if (y.ActorId == match.YardId)
					cell = y.Location;

			refineryTxn.Open(match.YardId, match.McvId, cell, match.FieldCenter, false, world.WorldTick);
			refineryTxn.ResolveField(match.YardId, field);
			if (field >= 0)
				refineryTxn.NoteBound(match.YardId, yardRefineryHandoff.FieldFor(match.YardId) == field, world.WorldTick);
			RecordTxn("exp_ref_deploy", refineryTxn.Get(match.YardId), world.WorldTick);
		}

		// exp_yard_defence: an expansion yard is a defence objective from its deploy. It needs no finished refinery, and it counts as threatened at the floor value
		// (a forward outpost is defended before the first enemy is seen). The objective is PERSISTENT (S5 fix round): it has no window and no failure cap, so it
		// stays for as long as the yard lives and asks again whenever its cover is short (the cover test alone decides whether a defence is owed).
		HashSet<CPos> RefineryTxnDefenceObjectives(List<ExpansionRefineryDefence.Refinery> objectives)
		{
			if (!ExpYardDefenceOn || objectives == null || refineryTxn.Count == 0)
				return null;

			HashSet<CPos> cells = null;
			foreach (var r in refineryTxn.Records)
			{
				if (r.YardCell == default)
					continue;

				objectives.Add(new ExpansionRefineryDefence.Refinery(r.YardId, r.YardCell, r.YardCell, true, true));
				(cells ??= new HashSet<CPos>()).Add(r.YardCell);
			}

			return cells;
		}

		// The yard this producer's refinery is for. A bound yard, or any construction yard, is its own (the Multi queue type: every yard has its queue). Any other
		// producer is a SHARED queue (the player actor under the Single and Hybrid queue types, the lobby default): it serves the bound yards one at a time, and
		// it is asked for that yard, so the yard's field is not "reserved for another yard" against the only queue that can build on it.
		uint IBotExpansionTargetProvider.RefineryHandoffYard(uint producerId, out CPos yardCell)
		{
			yardCell = default;
			if (!ExpRefTxnOn || !LawActive || refineryTxn.Count == 0 || yardRefineryHandoff.FieldFor(producerId).HasValue)
				return producerId;

			var producer = world.GetActorById(producerId);
			if (producer == null || (constructionYardTypes != null && constructionYardTypes.Contains(producer.Info.Name)))
				return producerId;

			var next = refineryTxn.NextForSharedQueue(world.WorldTick,
				r => yardRefineryHandoff.FieldFor(r.YardId) is int field && !ResourceFieldServedOrPending(field), Math.Max(1, Info.AnchorClaimPendingTicks),
				Math.Max(1, Info.ExpRefTxnSharedYieldTicks));
			if (next == null)
				return producerId;

			yardCell = next.YardCell;
			return next.YardId;
		}

		bool IBotExpansionTargetProvider.RefineryHandoffWanted(uint producerId)
		{
			if (!ExpRefTxnOn || !LawActive || yardRefineryHandoff.FieldFor(producerId) is not int field)
				return false;

			return !refineryTxn.OrderPending(producerId) && !ResourceFieldServedOrPending(field);
		}

		void IBotExpansionTargetProvider.RefineryHandoffBlocked(uint producerId, string blocker)
		{
			if (!ExpRefTxnOn)
				return;

			refineryTxn.NoteBlocker(producerId, blocker, world.WorldTick);

			// The shared queue (review 1d474e8f F1): a pick pins the item to this yard; a held want yields the queue to the next yard for a while.
			if (blocker == ExpansionRefineryTxn.BlockerPicked)
				refineryTxn.NotePicked(producerId, world.WorldTick, Math.Max(1, Info.AnchorClaimPendingTicks));
			else if (ExpansionRefineryTxn.HeldBlocker(blocker))
				refineryTxn.SharedYield(producerId, world.WorldTick + Math.Max(1, Info.ExpRefTxnSharedYieldTicks));

			// A whole farther pass with no site: the next pass waits (a never-served yard must not scan every few ticks for the rest of the game).
			if (blocker == ExpansionRefineryTxn.BlockerNoFartherSite)
				refineryTxn.FartherBackOff(producerId, world.WorldTick + Math.Max(1, Info.ExpRefTxnFartherRetryTicks));
		}

		// The cells of this yard's field, when a farther same-field scan is owed now; null = not now (served, pending, the near sites not tried often enough, or paced).
		IReadOnlyCollection<CPos> IBotExpansionTargetProvider.RefineryHandoffFartherCells(uint producerId, bool nearTried)
		{
			if (!ExpRefTxnOn || !LawActive || fields == null || yardRefineryHandoff.FieldFor(producerId) is not int field
				|| field < 0 || field >= fields.Count || refineryTxn.OrderPending(producerId) || ResourceFieldServedOrPending(field))
				return null;

			if (nearTried && yardRefineryHandoff.FailureCount(producerId) < Math.Max(1, Info.ExpRefTxnNearAttempts))
				return null;

			return refineryTxn.FartherScanDue(producerId, world.WorldTick, Info.ExpRefTxnFartherScanTicks) ? fields[field].Cells : null;
		}

		int IBotExpansionTargetProvider.RefineryHandoffFartherRadius => Info.ExpRefTxnFartherRadiusCells;

		// The farther site's dock must reach the yard's own field (S5 fix round): the cheap domain query only, for any harvester locomotor, against a bounded
		// number of field cells. No path search. No path finder, no harvester profile or no bound field = not reachable (the site is skipped, never guessed).
		const int FartherRouteFieldCells = 64;

		bool IBotExpansionTargetProvider.RefineryHandoffSiteReachesField(uint producerId, CPos dock)
		{
			if (!ExpRefTxnOn || fields == null || pathFinder == null || yardRefineryHandoff.FieldFor(producerId) is not int field
				|| field < 0 || field >= fields.Count)
				return false;

			var cells = fields[field].Cells;
			var limit = Math.Min(cells.Count, FartherRouteFieldCells);
			foreach (var spec in HarvesterSpecs())
				for (var i = 0; i < limit; i++)
					if (DomainReaches(spec.Locomotor, dock, cells[i], false))
						return true;

			return false;
		}

		// A flush site was ordered for this yard (the claim ladder committed it). The order is noted; the refinery is "placed" only at its receipt.
		void IBotExpansionTargetProvider.RefineryHandoffOrdered(uint producerId, CPos site) => RefineryTxnOrdered(producerId, site, false);

		// A farther site was ordered: the site-only commit covers whatever anchors its serve radius reaches. The handoff is NOT ended here (an order can be rejected):
		// the yard asks for nothing more while the order is out; the receipt ends the handoff, and a window that ends with no receipt makes the yard ask again.
		void IBotExpansionTargetProvider.RefineryHandoffFartherCommitted(uint producerId, CPos site)
		{
			((IBotExpansionTargetProvider)this).RefinerySiteCommitted(site);
			yardRefineryHandoff.PlacementCommitted(producerId);
			RefineryTxnOrdered(producerId, site, true);
		}

		void RefineryTxnOrdered(uint producerId, CPos site, bool farther)
		{
			if (!ExpRefTxnOn)
				return;

			var now = world.WorldTick;
			if (refineryTxn.NoteOrdered(producerId, site, now, now + Math.Max(1, Info.AnchorClaimPendingTicks), farther))
				RecordTxn("exp_ref_ordered", refineryTxn.Get(producerId), now);
		}

		// Observation only (BOT-DECISION-LOG): one row per deploy, order, lost order, placement (the receipt) and missed deadline.
		void RecordTxn(string decision, ExpansionRefineryTxn.Record r, int tick)
		{
			if (r == null || decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", decision)
				.Long("yard_id", r.YardId)
				.Long("mcv_id", r.McvId)
				.Bool("team_claim", r.TeamClaim)
				.Int("field", r.Field)
				.Int("cx", r.YardCell.X)
				.Int("cy", r.YardCell.Y)
				.Int("deploy_tick", r.DeployTick)
				.Int("deadline_ticks", Info.ExpRefTxnDeadlineTicks)
				.Int("ordered_tick", r.OrderedTick)
				.Int("placed_tick", r.PlacedTick)
				.Int("age", tick - r.DeployTick)
				.Bool("farther", r.Farther)
				.Bool("late", ExpansionRefineryTxn.Missed(tick, r.DeployTick, r.PlacedTick, Info.ExpRefTxnDeadlineTicks))
				.Str("blocker", r.Blocker)
#if CAMEO_DEV_LOGGING
				// TG2 row 5: judged at the deploy only; null on the other rows.
				.Str("claim_half", decision == "exp_ref_deploy" ? DescribeSiteHalf(r.Site, r.YardCell) : null)
#endif
				.Int("blocker_tick", r.BlockerTick));
		}
	}
}
