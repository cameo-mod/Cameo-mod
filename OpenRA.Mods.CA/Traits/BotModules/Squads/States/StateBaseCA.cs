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
using OpenRA.Activities;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	abstract class StateBaseCA
	{
		protected static void GoToRandomOwnBuilding(SquadCA squad, bool fleeing = false)
		{
			var loc = HomeLocation(squad, fleeing);
			// CA F2p2 (2bad89a77): AttackMove instead of Move, so the squad fights on the way home.
			var orderName = squad.SquadManager.Info.UseUpstreamStateTweaks ? "AttackMove" : "Move";
			foreach (var a in squad.Units)
				SquadOrderDoor.Issue(squad.Bot, new Order(orderName, a.Actor, Target.FromCell(squad.World, loc), false));
		}

		// DESIGN 19.12: a ground squad that falls back or goes idle returns to the staging point nearest to it (the front, with the
		// defences) when a staging provider is enabled. Air and naval squads, and every squad without a provider, keep the random
		// own building (the provider branch draws no random number).
		//
		// A10 RETREAT-RALLY: a FLEEING Rush or Guerrilla squad without a staging plan goes to the base cell on the enemy-to-own-base axis
		// (null, i.e. the random building below, while A10 is off or no axis exists). Every other caller keeps the default and is not moved.
		protected static CPos HomeLocation(SquadCA squad, bool fleeing = false)
		{
			if (squad.Type != SquadCAType.Air && squad.Type != SquadCAType.Naval && squad.Units.Count > 0)
			{
				var from = squad.Units[0].Actor.Location;
				var cell = squad.SquadManager.ArmyStaging?.StagingCellNear(from);
				if (cell != null)
					return cell.Value;
			}

			if (fleeing && (squad.Type == SquadCAType.Rush || squad.Type == SquadCAType.Guerrilla))
			{
				var axis = squad.SquadManager.RetreatRallyBaseCell(squad);
				if (axis != null)
					return axis.Value;
			}

			return RandomBuildingLocation(squad);
		}

		protected static CPos RandomBuildingLocation(SquadCA squad)
		{
			var location = squad.SquadManager.GetRandomBaseCenter();
			var buildings = squad.World.ActorsHavingTrait<Building>()
				.Where(a => a.Owner == squad.Bot.Player).ToList();
			if (buildings.Count > 0)
				location = buildings.Random(squad.Random).Location;

			return location;
		}

		/// <summary>
		/// AR-S (2026-10-04): grouped order over only the members whose (order, quantized target)
		/// actually changed — an identical re-issue cancels the member's in-flight activity, the
		/// stop-start stutter the maintainer reported. With UseSquadOrderDedup off the grouped
		/// order is issued unconditionally — even for an empty member list, exactly as the
		/// pre-change code did — so the order stream stays byte-identical (EMBER gating fix).
		/// </summary>
		protected static void QueueDeduped(SquadCA owner, string orderName, SquadOrderKey key, Target target, IEnumerable<Actor> members, bool terminal = false, bool queued = false)
		{
			var set = SquadOrderDedup.EmitSet(owner.OrderMemory, owner.SquadManager.Info.UseSquadOrderDedup, members, key, terminal);
			if (set != null)
				SquadOrderDoor.Issue(owner.Bot, new Order(orderName, null, target, queued, groupedActors: set));
		}

		protected static bool BusyAttack(Actor a)
		{
			if (a.IsIdle)
				return false;

			var activity = a.CurrentActivity;
			var type = activity.GetType();
			if (type == typeof(Attack) || type == typeof(FlyAttack))
				return true;

			var next = activity.NextActivity;
			if (next == null)
				return false;

			var nextType = next.GetType();
			if (nextType == typeof(Attack) || nextType == typeof(FlyAttack))
				return true;

			return false;
		}

		internal static Target PursuitRelease(bool refused, WPos current, Target stateTarget) =>
			refused ? Target.FromPos(current) : stateTarget;

		static readonly TargetPrioAssignReason[] TargetPrioPasses = [TargetPrioAssignReason.Finisher, TargetPrioAssignReason.KillSet, TargetPrioAssignReason.Partial, TargetPrioAssignReason.Secondary];

		/// <summary>
		/// TARGET-PRIO stage 2 S1/S1b: the focus plan of this visit, then its orders, for any squad state. The candidates are the circle scan
		/// around <paramref name="centre"/> through the observed-enemy predicate; the plan keeps only actors the seat sees now and orders them by
		/// <paramref name="purpose"/>. <paramref name="members"/> = the members the state lets the plan order (null = all). An unchanged
		/// assignment of a member that is still attacking sends nothing. Under the action budget finishers go first, then kill sets, then
		/// partial sets (06 section 7); a refused member keeps the state's own order. <paramref name="micro"/> (the attack state's pull-back /
		/// kite half) may take a planned member first. A member the new plan frees gets <paramref name="releaseOrder"/> on
		/// <paramref name="releaseTarget"/>. Every order sent here clears the member's order-dedup memory, so the state's next group order
		/// reaches it. Returns the members this visit handled (planned, kept or released).
		/// </summary>
		protected static HashSet<Actor> TargetPrioIssue(SquadCA owner, WPos centre, WDist radius, IReadOnlyList<Actor> members, TargetPrioPurpose purpose,
			Actor strike, string releaseOrder, Target releaseTarget, Func<Actor, Actor, bool> micro = null)
		{
			var manager = owner.SquadManager;
			var scanned = owner.World.FindActorsInCircle(centre, radius).Where(manager.IsPreferredObservedEnemyUnit).ToList();
			var st = manager.TargetPrioPlan(owner, scanned, members, purpose, strike);
			manager.TpVisitNote(owner, st, members?.Count ?? owner.Units.Count);
			var handled = new HashSet<Actor>();
			foreach (var pass in TargetPrioPasses)
			{
				foreach (var (member, target, reason) in st.Plan)
				{
					if (reason != pass)
						continue;

					if (micro != null && micro(member, target))
					{
						manager.TpCancelMember(owner, member);
						st.Ordered.Remove(member);
						owner.OrderMemory.Remove(member);
						handled.Add(member);
						continue;
					}

					st.Ordered.TryGetValue(member, out var previous);
					if (previous == target && BusyAttack(member))
					{
#if CAMEO_DEV_LOGGING
						st.Cycling?.Record(member, target, previous);
#endif
						handled.Add(member);
						continue;
					}

					if (!manager.TryConsumeMicroActions())
					{
						manager.TpCancelMember(owner, member);
#if CAMEO_DEV_LOGGING
						if (st.Cycling != null && st.Cycling.MaskedTarget(member.ActorID, out _))
							st.Cycling.Deferred++;
#endif
						continue;
					}

					var attack = new Order("Attack", member, Target.FromActor(target), false);
					manager.TpStage(st, member, attack);
#if CAMEO_DEV_LOGGING
					manager.PursuitIssue(st, member, target, reason);
#endif
					SquadOrderDoor.Issue(owner.Bot, attack);
					owner.OrderMemory.Remove(member);
					if (previous != target)
						manager.TpLogAssign(member, target, reason);

					st.Ordered[member] = target;
#if CAMEO_DEV_LOGGING
					st.Cycling?.Record(member, target, previous);
#endif
					manager.TpFirstAssign(st, target);
					handled.Add(member);
				}
			}

			// A member this module put on a target that the new plan leaves free stops shooting it (no overkill) and gets the state's order back.
			foreach (var member in st.Released)
			{
				manager.TpCancelMember(owner, member);
				var destination = st.GuardPursuit
					? PursuitRelease(st.UnsafeRelease?.Contains(member) == true, member.CenterPosition, releaseTarget)
					: releaseTarget;
				if (st.Cycling != null && st.Cycling.Release(member.ActorID, out var withdrawn))
				{
					// Keep the state's AttackMove, but never send it back after the refused actor.
					if (releaseTarget.Actor?.ActorID == withdrawn)
						destination = Target.FromPos(member.CenterPosition);
#if CAMEO_DEV_LOGGING
					st.Cycling.Releases++;
#endif
				}

				SquadOrderDoor.Issue(owner.Bot, new Order(releaseOrder, member, destination, false));
				owner.OrderMemory.Remove(member);
				handled.Add(member);
			}

#if CAMEO_DEV_LOGGING
			manager.CyclingSummary(st.Cycling);
#endif
			return handled;
		}

		protected static (bool IsFiring, bool TryAttacking) IsAttackingAndTryAttack(Actor a)
		{
			return AttackStatus(a, a.CurrentActivity);
		}

		protected static (bool IsFiring, bool TryAttacking) AttackStatus(Actor a, Activity activity)
		{
			if (activity == null)
				return (false, false);

			var isFiring = false;
			var tryAttacking = false;
			var type = activity.ActivityType;

			var arms = a.TraitsImplementing<Armament>();
			var isValid = false;
			foreach (var arm in arms)
			{
				if (arm.IsTraitDisabled)
					continue;

				if ((arm.Info.TargetRelationships & PlayerRelationship.Enemy) != 0)
				{
					isValid = true;
					break;
				}
			}

			if (!isValid)
				return (false, false);

			if (type == ActivityType.Attack)
			{
				tryAttacking = true;

				var childActivity = activity.ChildActivity;
				if (childActivity == null)
					isFiring = true;
				else
				{
					var childType = childActivity.ActivityType;
					if (childType != ActivityType.Move)
						isFiring = true;
				}
			}

			return (isFiring, tryAttacking);
		}

		protected static bool CanAttackTarget(Actor a, Actor target)
		{
			if (a.IsDead || !a.Info.HasTraitInfo<AttackBaseInfo>())
				return false;

			if (SquadManagerBotModuleCA.DisguiseFools(target, a))
				return false;

			var targetTypes = target.GetEnabledTargetTypes();
			if (targetTypes.IsEmpty)
				return false;

			var arms = a.TraitsImplementing<Armament>();
			foreach (var arm in arms)
			{
				if (arm.IsTraitDisabled)
					continue;

				if (arm.Weapon.IsValidTarget(targetTypes))
					return true;
			}

			return false;
		}

		protected virtual bool ShouldFlee(SquadCA squad, Func<IEnumerable<Actor>, bool> flee)
		{
			if (!squad.IsValid)
				return false;

			var randomSquadUnit = squad.Units.Random(squad.Random);
			var units = NearbyCombatantsCA.Scan(squad, randomSquadUnit.Actor.CenterPosition);

			// If there are any own buildings within the DangerRadius, don't flee
			// PERF: Avoid LINQ
			foreach (var u in units)
				if ((u.Owner == squad.Bot.Player && u.Info.HasTraitInfo<BuildingInfo>()))
					return false;

			var enemyAroundUnit = NearbyCombatantsCA.Combatants(squad, units);
			if (enemyAroundUnit.Count == 0)
				return false;

			// INC-N combat veto (§12.31): the veto blocks a retreat the pursuit would outrun — the squad
			// stands and fights instead of being run down with its back turned. No provider = false.
			return flee(enemyAroundUnit) && !squad.SquadManager.VetoFlee(squad, enemyAroundUnit, out _);
		}

		protected virtual bool ShouldFleeSimple(SquadCA squad)
		{
			if (!squad.IsValid)
				return false;

			var squadUnit = squad.Units[0].Actor;
			var units = NearbyCombatantsCA.Scan(squad, squadUnit.CenterPosition);
			var fogHonest = squad.SquadManager.FogNavyDefenceOn;
			var observed = units.Count;
			int combatants;
			if (fogHonest)
				(observed, combatants) = NearbyCombatantsCA.ObservedCounts(
					units, squad,
					static (unit, owner) => unit.Owner == owner.Bot.Player || unit.CanBeViewedByPlayer(owner.Bot.Player),
					static (unit, owner) => owner.SquadManager.IsPreferredEnemyUnit(unit) && unit.Info.HasTraitInfo<AttackBaseInfo>());
			else
				combatants = NearbyCombatantsCA.Combatants(squad, units).Count;

			if (combatants == 0)
			{
				if (fogHonest)
					squad.SquadManager.LogFogNavyPanic(observed, combatants, 0, false);

				return false;
			}

			var damage = 0;
			foreach (var u in squad.Units)
			{
				var health = u.Actor.TraitOrDefault<IHealth>();
				if (health != null)
					damage += (int)health.DamageState;
			}

			var flee = NavyPanicCA.ShouldFlee(combatants, squad.Units.Count, observed, damage);
			if (fogHonest)
				squad.SquadManager.LogFogNavyPanic(observed, combatants, damage, flee);

			return flee;
		}

		// CA F2p2 (b831676de): behind UseUpstreamStateTweaks the whole activity chain is searched for Resupply/ReturnToBase
		// (not just the current and next activity). Deeper detection classes more units as rearming, so it is switched.
		protected static bool IsRearming(Actor a, SquadCA squad)
		{
			if (!squad.SquadManager.Info.UseUpstreamStateTweaks)
				return IsRearming(a);

			return !a.IsIdle && (a.CurrentActivity.ActivitiesImplementing<Resupply>().Any()
				|| a.CurrentActivity.ActivitiesImplementing<ReturnToBase>().Any());
		}

		protected static bool IsRearming(Actor a)
		{
			if (a.IsIdle)
				return false;

			var activity = a.CurrentActivity;
			var activityType = activity.GetType();
			if (activityType == typeof(Resupply) || activityType == typeof(ReturnToBase))
				return true;

			var next = activity.NextActivity;
			if (next == null)
				return false;

			var nextType = next.GetType();

			if (nextType == typeof(Resupply) || nextType == typeof(ReturnToBase))
				return true;

			return false;
		}

		protected static bool FullAmmo(IEnumerable<AmmoPool> ammoPools)
		{
			foreach (var ap in ammoPools)
				if (!ap.HasFullAmmo)
					return false;

			return true;
		}

		protected static bool HasAmmo(IEnumerable<AmmoPool> ammoPools)
		{
			foreach (var ap in ammoPools)
				if (ap.HasAmmo)
					return true;

			return false;
		}

		protected static bool ReloadsAutomatically(IEnumerable<AmmoPool> ammoPools, Rearmable rearmable)
		{
			if (rearmable == null)
				return true;

			foreach (var ap in ammoPools)
				if (rearmable.Info.AmmoPools.Contains(ap.Info.Name))
					return false;

			return true;
		}

		protected static void Retreat(SquadCA squad, bool flee, bool rearm, bool repair)
		{
			if (flee)
				squad.SquadManager.TpRecall(squad);

			// HACK: "alreadyRepair" is to solve AI repair orders performance,
			// which is only allow one goes to repairpad at the same time to avoid queueing too many orders.
			// if repairpad logic is better we can just drop it.
			var alreadyRepair = false;

			var rearmingUnits = new List<Actor>();
			var fleeingUnits = new List<Actor>();

			// REPAIR-USE-01: with the repair queue on, damaged members are offered to it after this loop (a handover edits squad.Units).
			var queueRepair = repair && RepairDispatch.IsRegistered(squad.Bot.Player);
			var repairUnits = new List<Actor>();

			foreach (var u in squad.Units)
			{
				if (IsRearming(u.Actor, squad) || IsAttackingAndTryAttack(u.Actor).IsFiring)
					continue;

				var orderQueued = false;

				// Units need to rearm will be added to rearming group.
				if (rearm)
				{
					var ammoPools = u.Actor.TraitsImplementing<AmmoPool>().ToArray();
					if (!ReloadsAutomatically(ammoPools, u.Actor.TraitOrDefault<Rearmable>()) && !FullAmmo(ammoPools))
					{
						rearmingUnits.Add(u.Actor);
						orderQueued = true;
					}
				}

				if (queueRepair && !orderQueued)
					repairUnits.Add(u.Actor);

				// Try repair units.
				// Don't use grounp order here becuase we have 2 kinds of repaid orders and we need to find repair building for both traits.
				if (repair && !queueRepair && !alreadyRepair)
				{
					Actor repairBuilding = null;
					var orderId = "Repair";
					var health = u.Actor.TraitOrDefault<IHealth>();

					if (health != null && health.DamageState > DamageState.Undamaged)
					{
						var repairable = u.Actor.TraitOrDefault<Repairable>();
						if (repairable != null)
							repairBuilding = repairable.FindRepairBuilding(u.Actor);
						else
						{
							var repairableNear = u.Actor.TraitOrDefault<RepairableNear>();
							if (repairableNear != null)
							{
								orderId = "RepairNear";
								repairBuilding = repairableNear.FindRepairBuilding(u.Actor);
							}
						}

						if (repairBuilding != null)
						{
							if (!squad.SquadManager.Info.UseSquadOrderDedup
								|| squad.OrderChanged(u.Actor, SquadOrderKey.ForActor(orderId, repairBuilding)))
								SquadOrderDoor.Issue(squad.Bot, new Order(orderId, u.Actor, Target.FromActor(repairBuilding), orderQueued));

							orderQueued = true;
							alreadyRepair = true;
						}
					}
				}

				// If there is no order in queue and units should flee, add unit to fleeing group.
				if (flee && !orderQueued)
					fleeingUnits.Add(u.Actor);
			}

			// REPAIR-USE-01: only a unit the queue really took leaves the retreat. Every other one keeps its normal order below.
			foreach (var unit in repairUnits)
				if (RepairDispatch.TryDispatch(squad, unit))
					fleeingUnits.Remove(unit);

			if (rearmingUnits.Count > 0)
				QueueDeduped(squad, "ReturnToBase", SquadOrderKey.Plain("ReturnToBase"), Target.Invalid, rearmingUnits, terminal: true, queued: true);

			if (fleeingUnits.Count > 0)
			{
				// Armed: one home pick per flee episode — a fresh random building per
				// tick cancels the leg every time (the wander the maintainer saw).
				var home = HomeLocation(squad, flee);
				if (squad.SquadManager.Info.UseSquadOrderDedup)
				{
					if (squad.FleeHomeCell == null)
						squad.FleeHomeCell = home;
					else
						home = squad.FleeHomeCell.Value;
				}

				QueueDeduped(squad, "Move", SquadOrderKey.ForCell("Move", home), Target.FromCell(squad.World, home), fleeingUnits);
			}
		}

		protected static UnitWposWrapper GetPathfindLeader(SquadCA squad, HashSet<string> locomotorTypes)
		{
			if (!squad.IsValid)
				return null;

			// var nonAircraft = new UnitWposWrapper(null); // HACK: Becuase Mobile is always affected by terrain, so we always select a nonAircraft as leader
			var squadUnits = new List<Actor>();
			foreach (var u in squad.Units)
			{
				var mt = u.Actor.TraitsImplementing<Mobile>().FirstOrDefault(t => !t.IsTraitDisabled && !t.IsTraitPaused);
				if (mt != null)
				{
					// nonAircraft = u;
					if (locomotorTypes.Contains(mt.Info.Locomotor))
						squadUnits.Add(u.Actor);
				}
			}

			// if (nonAircraft.Actor != null)
			//	return nonAircraft;

			// TODO just identify closest unit within the locomotor search
			if (squadUnits.Count > 0)
			{
				return squad.TargetActor != null
					? new UnitWposWrapper(squadUnits.ClosestToIgnoringPath(squad.TargetActor))
					: new UnitWposWrapper(squadUnits[0]);
			}

			return squad.Units[0];
		}

		protected static bool CheckReachability(Actor sourceActor, Actor targetActor)
		{
			return CheckReachability(sourceActor, targetActor.Location);
		}

		protected static bool CheckReachability(Actor sourceActor, CPos targetCell)
		{
			var mobile = sourceActor.TraitOrDefault<Mobile>();
			if (mobile == null)
				return false;
			else
			{
				var locomotor = mobile.Locomotor;
				return mobile.PathFinder.PathExistsForLocomotor(locomotor, sourceActor.Location, targetCell);
			}
		}

	}

	// A single visit-scoped spatial scan shared by both retreat predicates. The
	// original world enumeration is retained and combatants are selected in that
	// same order; callers keep their distinct origin and building-veto policies.
	internal static class NearbyCombatantsCA
	{
		internal static List<Actor> Scan(SquadCA squad, WPos center)
		{
			var radius = WDist.FromCells(squad.SquadManager.Info.DangerScanRadius);
			return squad.World.FindActorsInCircle(center, radius).ToList();
		}

		internal static List<Actor> Combatants(SquadCA squad, IEnumerable<Actor> nearby)
		{
			return FilterInCandidateOrder(nearby,
				unit => squad.SquadManager.IsPreferredObservedEnemyUnit(unit) && unit.Info.HasTraitInfo<AttackBaseInfo>());
		}

		internal static (int Observed, int Combatants) ObservedCounts<T, TObserver>(
			List<T> candidates, TObserver observer, Func<T, TObserver, bool> isObserved, Func<T, TObserver, bool> isCombatant)
		{
			var observed = 0;
			var combatants = 0;
			foreach (var candidate in candidates)
			{
				if (!isObserved(candidate, observer))
					continue;

				observed++;
				if (isCombatant(candidate, observer))
					combatants++;
			}

			return (observed, combatants);
		}

		internal static List<T> FilterInCandidateOrder<T>(IEnumerable<T> candidates, Func<T, bool> isCombatant)
		{
			var result = new List<T>();
			foreach (var candidate in candidates)
				if (isCombatant(candidate))
					result.Add(candidate);

			return result;
		}
	}
}
