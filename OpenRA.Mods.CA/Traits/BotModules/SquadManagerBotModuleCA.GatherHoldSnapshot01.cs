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
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
#if CAMEO_DEV_LOGGING
		const int GatherHoldRowCap = 32;
		readonly HashSet<uint> gatherHoldSeen = new();
		TeamLeadOrder gatherHoldOrder;
		int gatherHoldRows;
		TeamLeadOrder gatherJoinOrder;
		int gatherJoinTick;
		int gatherRankRefused;
		int gatherFloorRefused;
		int gatherNearFloorRefused;
		bool gatherJoinSameOrder;
		bool gatherJoinRallyKnown;
		TeamLeadOrder gatherFloorPeakOrder;
		int gatherFloorPeakNear;
		TeamLeadOrder gatherBarOrder;
		int gatherBarTick;
		string gatherBarReason;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void GatherHoldNoteJoin(TeamLeadOrder order, SquadCA squad, List<UnitWposWrapper> candidates, int rankRefused, bool floorBlocked)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn || order.Pushed || order.Cancelled)
				return;

			gatherJoinOrder = order;
			gatherJoinTick = World.WorldTick;
			gatherRankRefused = rankRefused;
			gatherJoinSameOrder = squad.FuzzyStateMachine?.CurrentState is TeamLeadGatherStateCA state && ReferenceEquals(state.TeamOrder, order);
			gatherFloorRefused = floorBlocked ? candidates.Count : 0;
			gatherNearFloorRefused = 0;
			var rallyCell = gatherJoinSameOrder ? GatherHoldRally(squad, order) : null;
			gatherJoinRallyKnown = rallyCell.HasValue;
			if (!floorBlocked || rallyCell is not { } rally)
				return;

			var radiusSquared = (long)WDist.FromCells(Info.TeamLeadArriveCells).LengthSquared;
			foreach (var u in candidates)
				if ((u.Actor.CenterPosition - rally).HorizontalLengthSquared <= radiusSquared)
					gatherNearFloorRefused++;

			if (!ReferenceEquals(gatherFloorPeakOrder, order))
			{
				gatherFloorPeakOrder = order;
				gatherFloorPeakNear = 0;
			}

			gatherFloorPeakNear = System.Math.Max(gatherFloorPeakNear, gatherNearFloorRefused);
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void GatherHoldNoteBar(TeamLeadOrder order, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			gatherBarOrder = order;
			gatherBarTick = World.WorldTick;
			gatherBarReason = reason;
#endif
		}

#if CAMEO_DEV_LOGGING
		// TeamLeadRallyOf assigns a pincer arm on its first read; telemetry reads only an existing assignment.
		static WPos? GatherHoldRally(SquadCA squad, TeamLeadOrder order)
		{
			if (!order.HasProngs)
				return order.Rally;

			var prong = order.ProngOrNone(squad);
			return prong >= 0 ? order.ProngRally(prong) : order.PincerCollapsed ? order.Rally : null;
		}

		int GatherHoldActorValue(Actor actor) =>
			cachedUnitValues.TryGetValue(actor.Info.Name, out var cost) ? cost : actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void GatherHoldSnapshot(IBotDecisionSink sink, int tick, TeamLeadOrder order)
		{
#if CAMEO_DEV_LOGGING
			if (order?.Phase != TeamLeadOrderPhase.Gather)
				return;

			if (!ReferenceEquals(gatherHoldOrder, order))
			{
				gatherHoldOrder = order;
				gatherHoldRows = 0;
			}

			if (gatherHoldRows >= GatherHoldRowCap)
				return;

			gatherHoldRows++;
			gatherHoldSeen.Clear();

			var leases = BotUnitLeases.Of(Player);
			var strictPool = unitsHangingAroundTheBase.Count != 0 && IdlePoolOn(leases);
			var eligible = 0;
			long eligibleValue = 0;
			var unavailable = 0;
			var roleRefused = 0;
			var fireRefused = 0;
			var leaseRefused = 0;
			foreach (var u in unitsHangingAroundTheBase)
			{
				var actor = u.Actor;
				if (!gatherHoldSeen.Add(actor.ActorID))
					continue;

				if (unitCannotBeOrdered(actor))
					unavailable++;
				else if (FireTakeBlocks(actor, ArmyDuty.TeamPush, false))
					fireRefused++;
				else if (!TeamLeadJoinableShape(u))
					roleRefused++;
				else if (!TeamLeadJoinReadRule.PoolOk(strictPool, BotUnitLeases.IsClaimedByOther(leases, actor, LeaseOwner)))
					leaseRefused++;
				else
				{
					eligible++;
					eligibleValue += GatherHoldActorValue(actor);
				}
			}

			var protection = (Units: 0, Value: 0L);
			var escort = (Units: 0, Value: 0L);
			var raid = (Units: 0, Value: 0L);
			var other = (Units: 0, Value: 0L);
			var marching = (Units: 0, Value: 0L);
			var fireHeld = (Units: 0, Value: 0L);
			var radiusSquared = (long)WDist.FromCells(Info.TeamLeadArriveCells).LengthSquared;
			foreach (var squad in Squads)
			{
				var state = squad.FuzzyStateMachine?.CurrentState as TeamLeadGatherStateCA;
				var assigned = state != null && ReferenceEquals(state.TeamOrder, order);
				var rally = assigned ? GatherHoldRally(squad, order) : null;
				var isEscort = ReferenceEquals(squad, releaseScopeGuard) && GuardScopedEscortLive;
				foreach (var u in squad.Units)
				{
					var actor = u.Actor;
					if (actor.IsDead || !actor.IsInWorld || !gatherHoldSeen.Add(actor.ActorID))
						continue;

					var value = GatherHoldActorValue(actor);
					if (assigned)
					{
						if (!state.CanFireRespond || FireTakeBlocks(actor, ArmyDuty.TeamPush, false))
							fireHeld = (fireHeld.Units + 1, fireHeld.Value + value);
						else if (rally is { } location && (actor.CenterPosition - location).HorizontalLengthSquared > radiusSquared)
							marching = (marching.Units + 1, marching.Value + value);
					}
					else if (squad.Type == SquadCAType.Protection)
					{
						if (isEscort)
							escort = (escort.Units + 1, escort.Value + value);
						else
							protection = (protection.Units + 1, protection.Value + value);
					}
					else if (squad.Type is SquadCAType.Guerrilla or SquadCAType.Harass or SquadCAType.Stealth)
						raid = (raid.Units + 1, raid.Value + value);
					else
						other = (other.Units + 1, other.Value + value);
				}
			}

			var (committedUnits, committedValue) = order.CommittedTotals();
			var (arrivedUnits, arrivedValue) = order.ArrivedTotals();
			var joined = ReferenceEquals(gatherJoinOrder, order);
			var barSeen = ReferenceEquals(gatherBarOrder, order);
			sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", DecisionSeat).Str("topic", "gather_hold_snapshot").Int("order_seq", order.Seq)
				.Bool("gather_only", order.GatherOnly).Bool("extending", order.Extending)
				.Int("pool_eligible", eligible).Long("pool_eligible_value", eligibleValue).Int("pool_unavailable", unavailable)
				.Int("pool_role_refused", roleRefused).Int("pool_fire_refused", fireRefused).Int("pool_lease_refused", leaseRefused)
				.Int("last_merge_tick", joined ? gatherJoinTick : -1).Bool("last_merge_same_order", joined && gatherJoinSameOrder)
				.Bool("last_merge_rally_known", joined && gatherJoinRallyKnown)
				.Int("last_merge_rank_refused", joined ? gatherRankRefused : 0).Int("last_merge_floor_refused", joined ? gatherFloorRefused : 0)
				.Int("last_merge_floor_inside_rally", joined ? gatherNearFloorRefused : 0)
				.Int("floor_inside_rally_peak", ReferenceEquals(gatherFloorPeakOrder, order) ? gatherFloorPeakNear : 0)
				.Int("protection_units", protection.Units).Long("protection_value", protection.Value)
				.Int("escort_units", escort.Units).Long("escort_value", escort.Value)
				.Int("raid_squad_units", raid.Units).Long("raid_squad_value", raid.Value)
				.Int("other_squad_units", other.Units).Long("other_squad_value", other.Value)
				.Bool("rally_held", TryGetProtectionRally(out _)).Str("guard_lend_reason", guardLendWhyLast ?? "unknown")
				.Int("guard_lend_tick", guardLendWhyLast == null ? -1 : guardLendWhyRowTick)
				.Int("committed_units", committedUnits).Long("committed_value", committedValue)
				.Int("arrived_units", arrivedUnits).Long("arrived_value", arrivedValue)
				.Int("marching_units", marching.Units).Long("marching_value", marching.Value)
				.Int("fire_held_units", fireHeld.Units).Long("fire_held_value", fireHeld.Value)
				.Str("last_bar_blocker", barSeen ? gatherBarReason : "unknown").Int("last_bar_tick", barSeen ? gatherBarTick : -1));
			gatherFloorPeakNear = 0;
#endif
		}
	}
}
