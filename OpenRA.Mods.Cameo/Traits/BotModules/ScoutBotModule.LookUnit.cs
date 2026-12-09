#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// OBSERVATION-GAP P0 D2(e) look-unit (ablation row scout_look_unit; DELTA_01 C3, DELTA_02 K2, DELTA_03 0cb456df N1 option (b)): see ScoutLookUnit.
	// Single owner: the claim takes only the lease (the unit stays in the pool list; the squad manager's pool sweep, SquadManagerBotModuleCA.ReconcileSquadLeasesCore,
	// drops the leased entry from the pool and from activeUnits before any draft of its pass, and FindNewUnits re-adopts it once the lease ended). Every release is
	// BotMissionLease.EndHeld: there is no pool write here, so the unit can never be in the pool twice. A disabled module needs no hook: it stops renewing and the lease
	// expires within ScoutLeaseTicks. Fog-honest: the trigger is the providers' published cells and the bot's own Shroud; only the bot's own unit is moved.
	public partial class ScoutBotModule
	{
		AblationLatch ablateLookUnit;
		bool LookUnitOn => Info.LookUnitEnabled && !ablateLookUnit.Off(player, AblationIds.ScoutLookUnit);

		// The one borrowed unit of this bot (never in `scouts`, so MaxScouts stays the scout-type cap).
		Actor lookActor;
		long lookToken;
		CPos lookCell;
		int lookOrderTick;
		readonly HashSet<Actor> lookSquadOwned = new();

		// Every scan, right after the scout heartbeat: renew the look-unit's own lease, or end the look (EndHeld) when it is gone, lost, done, served or stopped.
		void MaintainLookUnit(IBotUnitLeases leases, int tick)
		{
			if (lookActor == null)
				return;

			var gone = unitCannotBeOrdered(lookActor);
			var rowOn = LookUnitOn && leases != null;
			var renewed = !gone && rowOn && leases.TryClaim(lookActor, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks);
			var tokenMoved = renewed && ScoutLookUnit.TokenMoved(lookToken, leases.LeaseOf(lookActor)?.Token ?? 0);
			var live = renewed && !tokenMoved;
			var reason = ScoutLookUnit.EndReason(gone, rowOn, renewed, tokenMoved,
				scoutHeld: scouts.Count > 0,
				cellVisible: live && player.Shroud != null && player.Shroud.IsVisible(lookCell),
				interestPublished: !live || InterestPublishes(lookCell),
				idleAfterLatency: live && tick - lookOrderTick >= ScoutLeaseTicks && lookActor.IsIdle);
			if (reason != null)
				EndLook(leases, reason, tick);
		}

		// After ClaimScouts: a real scout ends the look at once; with no scout and no look, a published unseen interest cell borrows one unit.
		void UpdateLookUnit(IBot bot, IBotUnitLeases leases, int tick)
		{
			if (lookActor != null)
			{
				if (scouts.Count > 0)
					EndLook(leases, "scout_appeared", tick);

				return;
			}

			if (!LookUnitOn)
				return;

			var hasCell = FirstUnseenInterestCell(out var cell);
			if (!ScoutLookUnit.ShouldStart(true, leases != null, scouts.Count, false, hasCell))
				return;

			if (idlePool == null || idlePool.Count == 0)
				return;

			FillLookSquadOwned();
			Actor best = null;
			var bestCost = int.MaxValue;
			var bestId = uint.MaxValue;
			foreach (var unit in idlePool)
			{
				var actor = unit.Actor;
				if (!LookEligible(actor, leases))
					continue;

				var cost = actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				if (ScoutLookUnit.Cheaper(cost, actor.ActorID, bestCost, bestId))
				{
					best = actor;
					bestCost = cost;
					bestId = actor.ActorID;
				}
			}

			lookSquadOwned.Clear();
			if (best == null)
				return;

			// C3 / N1 (b): the lease only. The unit is NOT removed from the pool here; the squad manager's sweep owns that.
			if (!BotUnitLeases.TryClaim(leases, best, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks, out var token))
				return;

			lookActor = best;
			lookToken = token;
			lookCell = cell;
			lookOrderTick = tick;
			bot.QueueOrder(new Order("Move", best, Target.FromCell(world, cell), false));
			RecordLook("claim", best, cell, bestCost, tick);
		}

		// The only release of the look-unit: EndHeld (the module claims it with one purpose and drops its one record in the same step). No pool write.
		void EndLook(IBotUnitLeases leases, string reason, int tick)
		{
			var actor = lookActor;
			BotMissionLease.EndHeld(leases, actor, LeaseOwner);
			lookActor = null;
			lookToken = 0;
			RecordLook(reason, actor, lookCell, -1, tick);
		}

		bool LookEligible(Actor actor, IBotUnitLeases leases)
		{
			if (actor == null)
				return false;

			var gone = unitCannotBeOrdered(actor);
			var info = actor.Info;
			var excluded = false;
			var navalType = false;
			foreach (var m in player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>())
			{
				if (m.IsTraitDisabled)
					continue;

				excluded |= m.Info.ExcludeFromSquadsTypes.Contains(info.Name);
				navalType |= m.Info.NavalUnitsTypes.Contains(info.Name);
			}

			return ScoutLookUnit.Eligible(
				cannotBeOrdered: gone,
				squadOwned: lookSquadOwned.Contains(actor),
				claimedByOther: BotUnitLeases.IsClaimedByOther(leases, actor, LeaseOwner),
				scoutType: Info.ScoutUnitTypes.Contains(info.Name),
				armed: info.HasTraitInfo<AttackBaseInfo>(),
				mobile: info.HasTraitInfo<MobileInfo>(),
				building: info.HasTraitInfo<BuildingInfo>(),
				harvester: info.HasTraitInfo<HarvesterInfo>(),
				aircraft: info.HasTraitInfo<AircraftInfo>(),
				naval: navalType || info.TraitInfoOrDefault<MobileInfo>()?.Locomotor == "naval",
				excludedFromSquads: excluded);
		}

		// K2: the same squad-membership set the scout path builds (ScoutBotModule BotTick), built here whenever the candidate search runs. Reused buffer, no LINQ.
		void FillLookSquadOwned()
		{
			lookSquadOwned.Clear();
			foreach (var m in player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>())
			{
				if (m.IsTraitDisabled)
					continue;

				foreach (var squad in m.Squads)
					foreach (var unit in squad.Units)
						if (unit.Actor != null)
							lookSquadOwned.Add(unit.Actor);
			}
		}

		// The first cell an enabled provider publishes that the bot does not see now (provider order = the provider's own priority).
		bool FirstUnseenInterestCell(out CPos cell)
		{
			cell = default;
			if (interestProviders == null || player.Shroud == null)
				return false;

			foreach (var provider in interestProviders)
			{
				if (!provider.IsTraitEnabled())
					continue;

				var cells = provider.ScoutInterestCells;
				if (cells == null)
					continue;

				foreach (var c in cells)
					if (world.Map.Contains(c) && !player.Shroud.IsVisible(c))
					{
						cell = c;
						return true;
					}
			}

			return false;
		}

		bool InterestPublishes(CPos cell)
		{
			if (interestProviders == null)
				return false;

			foreach (var provider in interestProviders)
			{
				if (!provider.IsTraitEnabled())
					continue;

				var cells = provider.ScoutInterestCells;
				if (cells == null)
					continue;

				foreach (var c in cells)
					if (c == cell)
						return true;
			}

			return false;
		}

		// DEV decision log only: one row per look claim and per release, with the reason.
		void RecordLook(string evt, Actor actor, CPos cell, int cost, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (!ScoutDecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "scout")
				.Int("seat", ScoutSeat)
				.Str("decision", "scout_look")
				.Str("event", evt)
				.Long("actor", actor?.ActorID ?? 0)
				.Str("type", actor?.Info.Name)
				.Int("cx", cell.X)
				.Int("cy", cell.Y)
				.Int("cost", cost));
#endif
		}
	}
}
