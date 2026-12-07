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
		}

		void UnhookRefineryTxn()
		{
			if (txnHooked)
				world.ActorAdded -= TxnActorAdded;

			txnHooked = false;
		}

		// The engine's transform adds the new yard inside the frame-end task that marked the old MCV for disposal: at this moment the MCV is still in the world,
		// one cell offset away, so the pairing is a fact and not a distance guess. Only an MCV this planner sent somewhere (a lease or a team site) opens a record.
		void TxnActorAdded(Actor a)
		{
			if (a.Owner != player || constructionYardTypes == null || !constructionYardTypes.Contains(a.Info.Name) || !ExpRefTxnOn)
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
			if (txnNewYards.Count > 0 && fields != null)
			{
				var views = fields.Select(f => (f.Center, (IReadOnlyCollection<CPos>)f.CellSet)).ToArray();
				foreach (var yardId in txnNewYards)
				{
					var r = refineryTxn.Get(yardId);
					if (r == null || r.FieldResolved)
						continue;

					var field = ExpansionRefineryTxn.ResolveField(r.Site, views, Info.ClaimRadiusCells);
					refineryTxn.ResolveField(yardId, field);
					yardRefineryHandoff.Consume(yardId, r.McvId);
					if (field < 0)
						continue;

					yardRefineryHandoff.Bind(yardId, field);
					if (yardRefineryHandoff.FieldFor(yardId) != field)
						refineryTxn.NoteBlocker(yardId, "field_reserved_for_other_yard", now);
				}

				txnNewYards.Clear();
			}

			// A farther order is settled here (review delta N3): the refinery stands = the handoff ends; the window ended with none = the yard asks again.
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			foreach (var r in refineryTxn.Records.Where(r => r.FartherSite.HasValue).ToArray())
			{
				var site = r.FartherSite.Value;
				var stands = lastRefineryCells != null && lastRefineryCells.Any(c => (c - site).LengthSquared <= serve * serve);
				var outcome = refineryTxn.SettleFarther(r.YardId, now, stands);
				if (outcome == ExpansionRefineryTxn.FartherOutcome.Landed)
					yardRefineryHandoff.Retire(r.YardId);
				else if (outcome == ExpansionRefineryTxn.FartherOutcome.Lost)
					RecordTxn("exp_ref_farther_lost", r, now);
			}

			foreach (var miss in refineryTxn.TakeMisses(now, Info.ExpRefTxnDeadlineTicks))
				RecordTxn("exp_ref_deadline_miss", miss, now);

			refineryTxn.Prune(liveYardIds, now, RefineryTxnKeepTicks);
		}

		// The window a placed record is kept for, and the window a new yard stays a defence objective.
		int RefineryTxnKeepTicks => Math.Max(Info.ExpRefTxnDeadlineTicks, Info.CrawlNoAdvanceParkTicks);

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
			RecordTxn("exp_ref_deploy", refineryTxn.Get(match.YardId), world.WorldTick);
		}

		// exp_yard_defence: a new expansion yard is a defence objective from its deploy, for the same window an expansion refinery is. It needs no finished refinery,
		// and it counts as threatened at the floor value (a forward outpost is defended before the first enemy is seen; the cover test still decides whether one is owed).
		HashSet<CPos> RefineryTxnDefenceObjectives(List<ExpansionRefineryDefence.Refinery> objectives)
		{
			if (!ExpYardDefenceOn || objectives == null || refineryTxn.Count == 0)
				return null;

			HashSet<CPos> cells = null;
			var now = world.WorldTick;
			foreach (var r in refineryTxn.Records)
			{
				// Only inside the window: an unplaced record now lives as long as its yard, and an old yard is not a new outpost.
				if (r.YardCell == default || (long)now - r.DeployTick > RefineryTxnKeepTicks)
					continue;

				objectives.Add(new ExpansionRefineryDefence.Refinery(r.YardId, r.YardCell, r.YardCell, true));
				(cells ??= new HashSet<CPos>()).Add(r.YardCell);
			}

			return cells;
		}

		bool IBotExpansionTargetProvider.RefineryHandoffWanted(uint producerId)
		{
			if (!ExpRefTxnOn || !LawActive || yardRefineryHandoff.FieldFor(producerId) is not int field)
				return false;

			return !refineryTxn.FartherPending(producerId) && !ResourceFieldServedOrPending(field);
		}

		void IBotExpansionTargetProvider.RefineryHandoffBlocked(uint producerId, string blocker)
		{
			if (ExpRefTxnOn)
				refineryTxn.NoteBlocker(producerId, blocker, world.WorldTick);
		}

		// The cells of this yard's field, when a farther same-field scan is owed now; null = not now (served, pending, the near sites not tried often enough, or paced).
		IReadOnlyCollection<CPos> IBotExpansionTargetProvider.RefineryHandoffFartherCells(uint producerId, bool nearTried)
		{
			if (!ExpRefTxnOn || !LawActive || fields == null || yardRefineryHandoff.FieldFor(producerId) is not int field
				|| field < 0 || field >= fields.Count || refineryTxn.FartherPending(producerId) || ResourceFieldServedOrPending(field))
				return null;

			if (nearTried && yardRefineryHandoff.FailureCount(producerId) < Math.Max(1, Info.ExpRefTxnNearAttempts))
				return null;

			return refineryTxn.FartherScanDue(producerId, world.WorldTick, Info.ExpRefTxnFartherScanTicks) ? fields[field].Cells : null;
		}

		int IBotExpansionTargetProvider.RefineryHandoffFartherRadius => Info.ExpRefTxnFartherRadiusCells;

		// A farther site was ordered: the site-only commit covers whatever anchors its serve radius reaches. The handoff is NOT ended here (an order can be rejected):
		// the yard asks for nothing more while the order is pending, and the census settles it (the refinery stands = the handoff ends; the window ends with none =
		// the yard asks again). A yard with no record (it cannot happen through FartherCells, which needs one) keeps its handoff and the normal retry.
		void IBotExpansionTargetProvider.RefineryHandoffFartherCommitted(uint producerId, CPos site)
		{
			((IBotExpansionTargetProvider)this).RefinerySiteCommitted(site);
			yardRefineryHandoff.PlacementCommitted(producerId);
			var now = world.WorldTick;
			if (refineryTxn.NoteFartherOrdered(producerId, site, now, now + Math.Max(1, Info.AnchorClaimPendingTicks)))
				RecordTxn("exp_ref_placed", refineryTxn.Get(producerId), now);
		}

		void RefineryTxnPlaced(uint producerId, bool farther)
		{
			if (refineryTxn.NotePlaced(producerId, world.WorldTick, farther))
				RecordTxn("exp_ref_placed", refineryTxn.Get(producerId), world.WorldTick);
		}

		// Observation only (BOT-DECISION-LOG): one row per deploy, placement and missed deadline.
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
				.Int("placed_tick", r.PlacedTick)
				.Int("age", tick - r.DeployTick)
				.Bool("farther", r.Farther)
				.Bool("late", ExpansionRefineryTxn.Missed(tick, r.DeployTick, r.PlacedTick, Info.ExpRefTxnDeadlineTicks))
				.Str("blocker", r.Blocker)
				.Int("blocker_tick", r.BlockerTick));
		}
	}
}
