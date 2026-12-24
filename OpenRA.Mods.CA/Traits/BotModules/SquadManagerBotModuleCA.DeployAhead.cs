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

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("DEPLOY-AHEAD-01 master flag (switch row deploy_ahead_01). A deployable squad unit sets up when a seen enemy is inside its deployed weapon reach; advance orders",
			"then leave it where it is until the target is gone, an enemy is inside its minimum range or it is ordered back. Off = as before.")]
		public readonly bool DeployAheadEnabled = false;

		[Desc("Learned as sq.deploy_ahead_range_pct (rank 515). Percent of the deployed weapon range at which a unit sets up. Range 70-130.")]
		public readonly int DeployAheadRangePct = 100;

		[Desc("Not a behaviour value: ticks between two passes over the deployable units.")]
		public readonly int DeployAheadInterval = 5;

		[Desc("Work budget, not a behaviour value: the most deployable units one pass looks at.")]
		public readonly int DeployAheadUnitsPerPass = 6;

		[Desc("Ticks a unit is left alone after it was freed, ordered back or ordered to set up.")]
		public readonly int DeployAheadWaitTicks = 75;
	}

	public partial class SquadManagerBotModuleCA : IBotDeployHold
	{
		// Work budget: how often the list of deployable squad members is rebuilt once it has been walked through.
		const int DeployAheadRefillTicks = 25;

		// held unit -> its deployed weapon range
		readonly Dictionary<Actor, int> deployHeld = new();
		readonly Dictionary<Actor, int> deployWaitUntil = new();
		readonly HashSet<Actor> deployKnown = new();
		readonly Queue<(Actor Unit, SquadCA Squad)> deployScan = new();
		readonly BotDecisionReasonTracker deployLog = new("deploy_ahead_01");
		AblationLatch ablateDeployAhead;
		IBotLearnedKnobs deployKnobs;
		bool deployKnobsResolved;
		int deployNextPass;
		int deployNextRefill;

		bool DeployAheadArmed => Info.DeployAheadEnabled && !ablateDeployAhead.Off(Player, AblationIds.DeployAhead01);

		internal bool DeployAheadHolds(Actor unit) => deployHeld.Count != 0 && deployHeld.ContainsKey(unit);

		void DeployAheadPass(IBot bot)
		{
			if (!DeployAheadArmed)
			{
				deployHeld.Clear();
				deployKnown.Clear();
				deployScan.Clear();
				return;
			}

			var tick = World.WorldTick;
			if (tick < deployNextPass)
				return;

			deployNextPass = tick + Info.DeployAheadInterval;
			if (deployScan.Count == 0 && tick >= deployNextRefill)
			{
				deployNextRefill = tick + DeployAheadRefillTicks;
				RefillDeployScan();
			}

			for (var looked = 0; looked < Info.DeployAheadUnitsPerPass && deployScan.Count > 0; looked++)
			{
				var (unit, squad) = deployScan.Dequeue();
				DeployAheadVisit(bot, unit, squad);
			}
		}

		void RefillDeployScan()
		{
			deployKnown.Clear();
			foreach (var squad in Squads)
				foreach (var member in squad.Units)
				{
					var unit = member.Actor;
					if (unit == null || unitCannotBeOrdered(unit) || DeployTraitOf(unit) == null || !deployKnown.Add(unit))
						continue;

					deployScan.Enqueue((unit, squad));
				}

			foreach (var gone in deployHeld.Keys.Where(a => !deployKnown.Contains(a)).ToList())
				deployHeld.Remove(gone);

			foreach (var gone in deployWaitUntil.Keys.Where(a => !deployKnown.Contains(a)).ToList())
				deployWaitUntil.Remove(gone);
		}

		// Trait-based, no unit list: a unit that deploys on order and undeploys to move. One that sets itself up when idle or on a timer
		// (Zerg burrow, Defense Rig) is left alone, as at the order gate (Orchestrator 12-22).
		static GrantConditionOnDeploy DeployTraitOf(Actor unit) =>
			SetsUpWhenIdle(unit) ? null : unit.TraitsImplementing<GrantConditionOnDeploy>().FirstOrDefault(t => !t.IsTraitDisabled && t.Info.UndeployOnMove);

		static bool SetsUpWhenIdle(Actor unit) =>
			unit.Info.TraitInfos<OpenRA.Mods.AS.Traits.IssueOrderToBotInfo>().Any(i => i.OrderName == "GrantConditionOnDeploy"
				&& (i.OrderTrigger & (OpenRA.Mods.AS.Traits.OrderTriggers.Periodically | OpenRA.Mods.AS.Traits.OrderTriggers.BecomingIdle)) != 0);

		void DeployAheadVisit(IBot bot, Actor unit, SquadCA squad)
		{
			if (unit.IsDead || !unit.IsInWorld || unitCannotBeOrdered(unit) || !squad.Units.Any(u => u.Actor == unit))
			{
				deployHeld.Remove(unit);
				return;
			}

			var deploy = DeployTraitOf(unit);
			if (deploy == null || deploy.IsTraitPaused || deploy.DeployState == DeployState.Deploying || deploy.DeployState == DeployState.Undeploying)
				return;

			var symbols = DeployedSymbols(deploy.Info);
			if (!DeployedRange(unit, symbols, out var max, out var min))
				return;

			var deployed = deploy.DeployState == DeployState.Deployed;
			var held = deployHeld.ContainsKey(unit);
			var retreating = DeployRetreating(squad);
			var reach = DeployAheadCA.Reach(max, DeployAheadKnob());

			// A unit that is already set up stays as long as its weapon reaches, so an enemy at the edge does not toggle it.
			var keep = deployed ? Math.Max(reach, max) : reach;
			var inReach = false;
			var tooClose = false;
			if (!retreating)
			{
				foreach (var enemy in World.FindActorsInCircle(unit.CenterPosition, new WDist(keep)))
				{
					// Fog-honest: only an enemy this player sees now.
					if (!IsValidEnemyUnit(enemy) || !IsNotHiddenUnit(enemy) || IsWallPiece(enemy))
						continue;

					// Once in reach, only a hittable enemy under the minimum can still change the step.
					var distance = (enemy.CenterPosition - unit.CenterPosition).HorizontalLength;
					if ((inReach && distance >= min) || !CanHitDeployed(unit, symbols, enemy))
						continue;

					if (distance < min)
					{
						tooClose = true;
						break;
					}

					inReach = true;
					if (min <= 0)
						break;
				}
			}

			var waiting = deployWaitUntil.TryGetValue(unit, out var until) && World.WorldTick < until;
			switch (DeployAheadCA.Decide(held, deployed, retreating, inReach, tooClose, waiting))
			{
				case DeployAheadCA.Step.Deploy:
					if (!deploy.IsValidTerrain(unit.Location))
						return;

					deployHeld[unit] = max;
					deployWaitUntil[unit] = World.WorldTick + Info.DeployAheadWaitTicks;
					SquadOrderDoor.Issue(bot, new Order("GrantConditionOnDeploy", unit, false));
					DeployAheadLog(unit, "deploy", max);
					break;

				case DeployAheadCA.Step.Keep:
					if (!held)
					{
						deployHeld[unit] = max;
						DeployAheadLog(unit, "keep", max);
					}

					break;

				case DeployAheadCA.Step.Undeploy:
					FreeDeployed(unit);
					SquadOrderDoor.Issue(bot, new Order("GrantConditionOnDeploy", unit, false));
					DeployAheadLog(unit, "too_close", max);
					break;

				case DeployAheadCA.Step.Release:
					FreeDeployed(unit);
					DeployAheadLog(unit, retreating ? "retreat" : "gone", max);
					break;
			}
		}

		void FreeDeployed(Actor unit)
		{
			deployHeld.Remove(unit);
			deployWaitUntil[unit] = World.WorldTick + Info.DeployAheadWaitTicks;
		}

		static bool DeployRetreating(SquadCA squad) => squad.FuzzyStateMachine?.CurrentState
			is GroundUnitsFleeStateCA or GroundUnitsSiegeRetreatStateCA or NavyUnitsFleeStateCA or UnitsForProtectionFleeState or StealthFleeStateCA;

		// A deployed-mode weapon: usable when deployed and fired by an attack trait that runs when deployed. Some units name the state on
		// the weapon (Javelin), others only on the attack trait (GI).
		static bool IsDeployedArmament(Actor unit, Armament armament, IReadOnlyDictionary<string, int> symbols)
		{
			if (armament.Info.RequiresCondition?.Evaluate(symbols) == false)
				return false;

			foreach (var attack in unit.TraitsImplementing<AttackBase>())
				if (attack.Info.RequiresCondition?.Evaluate(symbols) != false && attack.Info.Armaments.Contains(armament.Info.Name))
					return true;

			return false;
		}

		static Dictionary<string, int> DeployedSymbols(GrantConditionOnDeployInfo info) =>
			info.DeployedCondition == null ? new Dictionary<string, int>() : new Dictionary<string, int> { { info.DeployedCondition, 1 } };

		static bool DeployedRange(Actor unit, IReadOnlyDictionary<string, int> symbols, out int max, out int min)
		{
			max = 0;
			min = 0;
			foreach (var armament in unit.TraitsImplementing<Armament>())
			{
				if (!IsDeployedArmament(unit, armament, symbols))
					continue;

				var range = armament.MaxRange().Length;
				if (range <= max)
					continue;

				max = range;
				min = armament.Weapon.MinRange.Length;
			}

			return max > 0;
		}

		// A wall piece is no reason to set up: the deployed gun takes Ground, so one segment would hold the unit until it is gone.
		static bool IsWallPiece(Actor enemy) =>
			DeployAheadCA.IsWallPiece(enemy.Info.HasTraitInfo<LineBuildNodeInfo>(), enemy.Info.HasTraitInfo<ArmamentInfo>());

		bool CanHitDeployed(Actor unit, IReadOnlyDictionary<string, int> symbols, Actor enemy)
		{
			var target = Target.FromActor(enemy);
			foreach (var armament in unit.TraitsImplementing<Armament>())
				if (IsDeployedArmament(unit, armament, symbols) && armament.Weapon.IsValidAgainst(target, World, unit))
					return true;

			return false;
		}

		int DeployAheadKnob()
		{
			if (!deployKnobsResolved)
			{
				deployKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				deployKnobsResolved = true;
			}

			return RefineryLearn.Resolve(deployKnobs, "sq.deploy_ahead_range_pct", Info.DeployAheadRangePct, DeployAheadCA.MinRangePct, DeployAheadCA.MaxRangePct);
		}

		void DeployAheadLog(Actor unit, string reason, int range)
		{
			var sink = World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var line = deployLog.Note(World.WorldTick, "squad_manager", DecisionSeat, reason, true);
			if (line == null)
				return;

			line.Str("unit", unit.Info.Name).Int("actor", (int)unit.ActorID).Int("range", range);
			sink.Commit(line);
		}

		// Every order of this bot passes here. A "Move" is a retreat or a regroup: the unit goes, and it is left alone for a while.
		Order IBotDeployHold.WithoutHeld(Order order)
		{
			if (deployKnown.Count == 0 || order == null)
				return order;

			var kind = order.OrderString;
			if (kind != "Move" && kind != "Attack" && !DeployAheadCA.Advances(kind))
				return order;

			if (order.Subject != null && order.GroupedActors == null)
				return DeployBlocks(order.Subject, order) ? null : order;

			var units = order.GroupedActors;
			if (units == null)
				return order;

			var free = new List<Actor>(units.Length);
			foreach (var unit in units)
				if (!DeployBlocks(unit, order))
					free.Add(unit);

			if (free.Count == units.Length)
				return order;

			return free.Count == 0 ? null : new Order(kind, null, order.Target, order.Queued, groupedActors: free.ToArray());
		}

		bool DeployBlocks(Actor unit, Order order)
		{
			if (!deployKnown.Contains(unit))
				return false;

			if (order.OrderString == "Move")
			{
				FreeDeployed(unit);
				return false;
			}

			if (!deployHeld.TryGetValue(unit, out var range))
				return false;

			// An attack order on a target out of the deployed range would pull the unit off its place.
			if (order.OrderString == "Attack")
				return order.Target.Type != TargetType.Invalid && (order.Target.CenterPosition - unit.CenterPosition).HorizontalLength > range;

			return true;
		}
	}
}
