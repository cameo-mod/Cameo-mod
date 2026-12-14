#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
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
	// R_OBS_GAP_01 47cb4f3a C1: a cell where a look ended gone or aborted cools (ScoutLookCells), and a cell is borrowed for only when the remembered ground threat the
	// scout pick reads is below the unit's cost and the unit's locomotor reaches it. N3: EndHeld queues no Stop; after done/served/scout_appeared the unit walks on
	// unleased until the squad manager's next FindNewUnits re-adopts it and gives it its own orders (the module never orders a unit it no longer holds).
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
		readonly List<SquadManagerBotModuleCA> lookSquadManagers = new();
		readonly ScoutLookCells lookCells = new();

		// C1: at most this many danger/reach tests per scan (the cheap visibility and cool-off filters are not counted).
		const int LookCellChecks = 8;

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

			var hasCell = NextLookCell(tick, null, null, out _);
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
			lookSquadManagers.Clear();
			if (best == null)
				return;

			// C1: the cell must be safe for this unit and reachable for its locomotor (Eligible requires Mobile).
			var regions = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Regions;
			var influence = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Influence;
			var mobile = best.TraitOrDefault<Mobile>();
			var from = best.Location;
			var unitCost = bestCost;
			if (!NextLookCell(tick,
				c => ScoutLookCells.Dangerous(LookThreatAt(regions, influence, c), unitCost),
				c => mobile != null && mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, from, c),
				out var cell))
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
			if (ScoutLookCells.Remembers(reason))
				lookCells.Note(lookCell, tick, Info.LookCellCooloffTicks);

			RecordLook(reason, actor, lookCell, -1, tick);
		}

		// C1: the remembered ground threat at the cell's region, the read the scout pick uses (published influence layer when it matches, else the scout-loss marks).
		int LookThreatAt(RegionMemory regions, IBotInfluenceMap influence, CPos cell)
		{
			if (regions == null)
				return 0;

			var index = regions.IndexOf(cell);
			if (index < 0)
				return 0;

			return LayersMatch(regions, influence) && index < influence.ThreatGround.Count ? influence.ThreatGround[index] : DangerAt(index);
		}

		bool LookEligible(Actor actor, IBotUnitLeases leases)
		{
			if (actor == null)
				return false;

			// M2-d (switch McvSingleIssuer): defence in depth; ExcludeFromSquadsTypes already keeps MCVs out. Off = no check.
			if (leases?.McvSingleIssuerOn == true && leases.IsMcvType(actor.Info))
				return false;

			var gone = unitCannotBeOrdered(actor);
			var info = actor.Info;
			var excluded = false;
			var navalType = false;
			foreach (var m in lookSquadManagers)
			{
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

		// K2: the same squad-membership set the scout path builds (ScoutBotModule BotTick), built here whenever the candidate search runs, with the enabled squad
		// managers listed once for LookEligible (N2: no trait enumeration per candidate). Reused buffers, no LINQ.
		void FillLookSquadOwned()
		{
			lookSquadOwned.Clear();
			lookSquadManagers.Clear();
			foreach (var m in player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>())
			{
				if (m.IsTraitDisabled)
					continue;

				lookSquadManagers.Add(m);
				foreach (var squad in m.Squads)
					foreach (var unit in squad.Units)
						if (unit.Actor != null)
							lookSquadOwned.Add(unit.Actor);
			}
		}

		// The first cell an enabled provider publishes (provider order = the provider's own priority) that is on the map, not in the bot's view and not cooling (C1),
		// and passes the danger and reach tests when given (null = passes; at most LookCellChecks of those per call).
		bool NextLookCell(int tick, Func<CPos, bool> dangerous, Func<CPos, bool> reachable, out CPos cell)
		{
			cell = default;
			if (interestProviders == null || player.Shroud == null)
				return false;

			var checks = 0;
			foreach (var provider in interestProviders)
			{
				if (!provider.IsTraitEnabled())
					continue;

				if (lookCells.TryPick(provider.ScoutInterestCells, tick, c => !world.Map.Contains(c) || player.Shroud.IsVisible(c), dangerous, reachable,
					ref checks, LookCellChecks, out cell))
					return true;

				if (checks >= LookCellChecks)
					return false;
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
