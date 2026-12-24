#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	class UnitsForProtectionIdleState : GroundStateBaseCA, IState
	{
		public void Activate(SquadCA owner) { }
		public void Tick(SquadCA owner) { owner.FuzzyStateMachine.ChangeState(owner, new UnitsForProtectionAttackState(), true); }
		public void Deactivate(SquadCA owner) { }
	}

	class UnitsForProtectionAttackState : GroundStateBaseCA, IState
	{
		public const int BackoffTicks = 4;
		int tryAttackTick;

		internal int Backoff = BackoffTicks;
		int tryAttack = 0;

		// AR-S (2026-10-04): the rally-return mode latch. 0 = not returning; 1 = holding
		// (AttackMove to rally); 2 = luring (Move to rally). A fog-edge flicker otherwise
		// alternates AttackMove<->Move to the same cell every squad tick — each issue cancels
		// the in-flight path. The lure mode wins once entered (a losing squad keeps falling
		// back); the latch clears when the leader is back inside the rally radius.
		int rallyMode;

		// AR-S residual 2 (BL_protection_episode_guard): consecutive-eval hysteresis on the
		// lure decision — the surviving h2 flap is the predictor verdict flickering, which
		// alternates the engage path and the lure Move even with the rallyMode latch armed.
		ProtectionEpisode episode;

		// PROTECT-LEASH-01 (row protect_leash): the same confirm-streak hysteresis on "something is beyond the leash", so a target hovering at the boundary neither drops nor re-engages every tick.
		ProtectionEpisode leashEpisode;

		public void Activate(SquadCA owner)
		{
			tryAttackTick = owner.SquadManager.Info.ProtectionScanRadius;
			rallyMode = 0;
			episode = default;
			leashEpisode = default;
		}

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			var leader = owner.Units[0].Actor;

			// rescan target to prevent being ambushed and die without fight
			// return to AttackMove state for formation
			var protectionScanRadius = WDist.FromCells(owner.SquadManager.Info.ProtectionScanRadius);
			var closestEnemy = owner.SquadManager.FindClosestEnemy(leader, protectionScanRadius);

			var holding = owner.SquadManager.TryGetProtectionRally(out var rally);
			var scopedRelease = owner.SquadManager.GuardReleaseScopeApplies(owner);
			var quiet = closestEnemy == null && (!owner.IsTargetValid || !owner.IsTargetVisible);
			if (scopedRelease && owner.SquadManager.ShouldReleaseScopedDefenders(owner, holding, quiet))
			{
				owner.SquadManager.ReleaseDefenders(owner.Bot, owner);
				return;
			}

			// ATTACK-NET-PUBLISH-01 part B2: a core draft gathers at the nearest own defence and goes in together, unless the building would fall first. A unit in a fight is not pulled back.
			if (owner.SquadManager.AttackNetGatherHolds(owner, out var post, out var walkers))
			{
				QueueDeduped(owner, "AttackMove", SquadOrderKey.ForCell("AttackMove", post), Target.FromCell(owner.World, post), walkers.ToArray());
				return;
			}

			if (!holding || (leader.Location - rally).LengthSquared <= owner.SquadManager.Info.LureRallyRadiusCells * owner.SquadManager.Info.LureRallyRadiusCells)
			{
				rallyMode = 0;
				episode = default;
			}

			// PROTECT-LEASH-01 (row protect_leash): an own-base squad never chases beyond its leash; a target that leaves it is dropped, and a squad that is already beyond it walks back.
			if (owner.SquadManager.ProtectLeashApplies(owner) && LeashGuard(owner, leader, ref closestEnemy))
				return;
#if CAMEO_DEV_LOGGING
			owner.SquadManager.JoinRecorder?.LeashFallback(owner);
#endif

			// "Quiet" also covers a target that is still valid but invisible (fled into fog): the squad cannot
			// fight it and would otherwise loop Attack→Flee forever with the release timer reset every pass.
			if (closestEnemy == null && (!owner.IsTargetValid || !owner.IsTargetVisible))
			{
				// DF-2: a predicted attack is on its way — wait at the rally point instead of going home.
				if (holding)
				{
#if CAMEO_DEV_LOGGING
					owner.SquadManager.JoinRecorder?.Path(owner, "rally");
#endif
					if ((leader.Location - rally).LengthSquared > owner.SquadManager.Info.LureRallyRadiusCells * owner.SquadManager.Info.LureRallyRadiusCells)
						QueueRallyOrder(owner, 1, rally);
					return;
				}

				// DF release: a defence that stayed quiet long enough is over — everyone back to their job.
				if (!scopedRelease && owner.SquadManager.ShouldReleaseDefenders(true))
				{
					owner.SquadManager.ReleaseDefenders(owner.Bot, owner);
					return;
				}

				// AR-S armed: hold position instead of fleeing — the Flee->Idle->Attack cycle issued a
				// fresh random-building Move every pass while the release timer counted down.
				// Quiet defenders keep their post until the release fires or the enemy returns.
				if (owner.SquadManager.Info.UseSquadOrderDedup)
					return;

				owner.FuzzyStateMachine.ChangeState(owner, new UnitsForProtectionFleeState(), false);
				return;
			}

			if (!scopedRelease)
				owner.SquadManager.ShouldReleaseDefenders(false);

			// TEAM-DEFEND-02 (row tm_defend_two_tier): the alarm's attacker is unseen, so T2 gave the squad a TERRAIN target (Target.Actor is null). Nothing below may read TargetActor then: the squad walks to the cell with an
			// attack-move, and T2 clears the target (-> the quiet release above) once the leader stands there with no attacker in sight. Before the row existed no code gave this squad a terrain target, so no old path reaches this branch.
			if (closestEnemy == null && owner.TargetActor == null && owner.Target.Type == TargetType.Terrain)
			{
				var cell = owner.World.Map.CellContaining(owner.Target.CenterPosition);
#if CAMEO_DEV_LOGGING
				owner.SquadManager.JoinRecorder?.Path(owner, "terrain");
#endif
				QueueDeduped(owner, "AttackMove", SquadOrderKey.ForCell("AttackMove", cell), Target.FromCell(owner.World, cell), owner.Units.Select(u => u.Actor));
				return;
			}

			// DF-2 lure: out beyond the rally point and losing alone -> fall back under the own defences.
			var wantsLure = holding && closestEnemy != null && owner.SquadManager.Info.UseCombatPredictor
				&& (leader.Location - rally).LengthSquared > owner.SquadManager.Info.LureRallyRadiusCells * owner.SquadManager.Info.LureRallyRadiusCells
				&& owner.SquadManager.PredictsLoss(owner, owner.SquadManager.VisibleEnemiesNear(leader.CenterPosition, protectionScanRadius));

			// BL: hysteresis on the episode, not the eval — a single-tick flicker neither
			// starts nor aborts the fallback; a winnable enemy still engages as soon as the
			// abort streak confirms (and instantly whenever no lure is in flight).
			var luring = wantsLure;
			if (owner.SquadManager.Info.UseProtectionEpisodeGuard)
			{
				episode = episode.Eval(wantsLure,
					owner.SquadManager.Info.ProtectionLureEnterConfirmTicks,
					owner.SquadManager.Info.ProtectionLureAbortConfirmTicks);
				luring = episode.Luring;
			}

			if (luring)
			{
#if CAMEO_DEV_LOGGING
				owner.SquadManager.JoinRecorder?.Path(owner, "lure");
#endif
				QueueRallyOrder(owner, 2, rally);
				return;
			}
			else if (closestEnemy != null && owner.TargetActor != closestEnemy)
			{
				// Refresh tryAttack when target switched
				tryAttack = 0;
				owner.TargetActor = closestEnemy;
			}

			var cannotRetaliate = false;
			var resupplyingUnits = new List<Actor>();
			var followingUnits = new List<Actor>();
			var attackingUnits = new List<Actor>();

			if (!owner.IsTargetVisible)
			{
				if (Backoff < 0)
				{
					owner.FuzzyStateMachine.ChangeState(owner, new UnitsForProtectionFleeState(), false);
					Backoff = BackoffTicks;
					return;
				}

				Backoff--;
			}
			else
			{
				cannotRetaliate = true;

				for (var i = 0; i < owner.Units.Count; i++)
				{
					var u = owner.Units[i];

					// Air units control:
					var ammoPools = u.Actor.TraitsImplementing<AmmoPool>().ToArray();
					if (u.Actor.Info.HasTraitInfo<AircraftInfo>() && ammoPools.Length > 0)
					{
						if (IsAttackingAndTryAttack(u.Actor).TryAttacking)
						{
							cannotRetaliate = false;
							continue;
						}

						if (!ReloadsAutomatically(ammoPools, u.Actor.TraitOrDefault<Rearmable>()))
						{
							if (IsRearming(u.Actor, owner))
								continue;

							if (!HasAmmo(ammoPools))
							{
								resupplyingUnits.Add(u.Actor);
								continue;
							}
						}

						if (CanAttackTarget(u.Actor, owner.TargetActor))
						{
							attackingUnits.Add(u.Actor);
							cannotRetaliate = false;
						}
						else
							followingUnits.Add(u.Actor);
					}

					// Ground/naval units control:
					// Becuase MoveWithinRange can cause huge lag when stuck
					// we only allow free attack behaivour within TryAttackTick
					// then the squad will gather to a certain leader
					else
					{
						var (isFiring, tryAttacking) = IsAttackingAndTryAttack(u.Actor);

						if ((tryAttacking || isFiring) &&
							(u.Actor.CenterPosition - owner.TargetActor.CenterPosition).HorizontalLengthSquared <
							(leader.CenterPosition - owner.TargetActor.CenterPosition).HorizontalLengthSquared)
							leader = u.Actor;

						if (isFiring && tryAttack != 0)
							cannotRetaliate = false;
						else if (CanAttackTarget(u.Actor, owner.TargetActor))
						{
							if (tryAttack > tryAttackTick && tryAttacking)
							{
								followingUnits.Add(u.Actor);
								continue;
							}

							attackingUnits.Add(u.Actor);
							cannotRetaliate = false;
						}
						else
							followingUnits.Add(u.Actor);
					}
				}
			}

			if (cannotRetaliate)
			{
#if CAMEO_DEV_LOGGING
				owner.SquadManager.JoinRecorder?.Path(owner, "cannot_retaliate");
#endif
				owner.FuzzyStateMachine.ChangeState(owner, new UnitsForProtectionFleeState(), false);
				return;
			}

			tryAttack++;

			// TARGET-PRIO S1b (row tp_focus_protection): the ground members that can attack get the focus plan, armed attackers first (the DEFENCE
			// pick's rule), on what is seen in the protection radius; air members keep their own control (slice S4).
			if (owner.TargetActor != null && attackingUnits.Count > 0 && owner.SquadManager.TargetPrioFocusApplies(owner))
			{
				var ground = attackingUnits.Where(a => !a.Info.HasTraitInfo<AircraftInfo>()).ToList();
				if (ground.Count > 0)
				{
#if CAMEO_DEV_LOGGING
					owner.SquadManager.JoinRecorder?.Path(owner, "focus");
#endif
					var planned = TargetPrioIssue(owner, leader.CenterPosition, protectionScanRadius, ground, TargetPrioPurposes.Of(owner.Type), null,
						"AttackMove", Target.FromActor(owner.TargetActor));
					attackingUnits.RemoveAll(planned.Contains);
				}
			}

#if CAMEO_DEV_LOGGING
			owner.SquadManager.JoinRecorder?.Path(owner, "resupply");
#endif
			QueueDeduped(owner, "ReturnToBase", SquadOrderKey.Plain("ReturnToBase"), Target.Invalid, resupplyingUnits, terminal: true);
#if CAMEO_DEV_LOGGING
			owner.SquadManager.JoinRecorder?.Path(owner, "follower");
#endif
			QueueDeduped(owner, "AttackMove", SquadOrderKey.ForCell("AttackMove", leader.Location), Target.FromCell(owner.World, leader.Location), followingUnits);
#if CAMEO_DEV_LOGGING
			owner.SquadManager.JoinRecorder?.Path(owner, "direct");
#endif
			if (!owner.SquadManager.Info.UseSquadOrderDedup || owner.TargetActor != null)
				QueueDeduped(owner, "AttackMove", SquadOrderKey.ForActor("AttackMove", owner.TargetActor), Target.FromActor(owner.TargetActor), attackingUnits);
		}

		// PROTECT-LEASH-01: true when the squad is beyond its leash and a walk-back order was queued (the tick is handled). Otherwise it may drop a target that left the leash (the
		// closest enemy and the squad's own target) and let the normal flow go on, which makes the squad quiet and lets the one release trigger dissolve it.
		bool LeashGuard(SquadCA owner, Actor leader, ref Actor closestEnemy)
		{
			var sm = owner.SquadManager;
			var leash = sm.ProtectLeashCellsNow();
			var target = closestEnemy ?? (owner.IsTargetValid ? owner.TargetActor : null);
			var leaderBeyond = sm.ProtectBeyond(owner, leader.Location, leash);
			var hasTarget = target != null;
			var targetBeyond = hasTarget && sm.ProtectBeyond(owner, target.Location, leash);

			// Fable F1 (71f42373): a leader far from the protected point with a target inside the leash is on its way to the fight, not beyond the leash.
			var beyond = ProtectLeashCA.LeashInput(leaderBeyond, hasTarget, targetBeyond);
			leashEpisode = leashEpisode.Eval(beyond, sm.Info.ProtectionLureEnterConfirmTicks, sm.Info.ProtectionLureAbortConfirmTicks);
#if CAMEO_DEV_LOGGING
			sm.JoinRecorder?.Leash(owner, leashEpisode.Luring ? "luring" : beyond ? "pending" : "inside");
#endif
			if (!leashEpisode.Luring)
				return false;

			if (closestEnemy != null && sm.ProtectBeyond(owner, closestEnemy.Location, leash))
#if CAMEO_DEV_LOGGING
			{
				sm.JoinRecorder?.Leash(owner, "dropped");
#endif
				closestEnemy = null;
#if CAMEO_DEV_LOGGING
			}
#endif

			if (owner.TargetActor != null && sm.ProtectBeyond(owner, owner.TargetActor.Location, leash))
#if CAMEO_DEV_LOGGING
			{
				sm.JoinRecorder?.Leash(owner, "dropped");
#endif
				owner.TargetActor = null;
#if CAMEO_DEV_LOGGING
			}
#endif

			if (!ProtectLeashCA.LeashWalkBack(leaderBeyond, hasTarget, targetBeyond))
				return false;

			var cell = sm.ProtectReturnCell(owner, leader.Location);
#if CAMEO_DEV_LOGGING
			sm.JoinRecorder?.Leash(owner, "walk_back");
#endif
			QueueDeduped(owner, "Move", SquadOrderKey.ForCell("Move", cell), Target.FromCell(owner.World, cell), owner.Units.Select(u => u.Actor));
			sm.ProtectDiag(owner, "return leash=" + leash + " to=" + cell.X + "," + cell.Y);
			return true;
		}

		// AR-S: the latch wins over the freshly computed mode — a lure that goes quiet keeps
		// falling back (Move), never downgrades to fighting on the way; a holding squad that
		// starts losing upgrades to the lure run. Grouped order only carries changed members.
		// EMBER review 2026-10-04: the latch itself is armed-gated — unarmed takes the fresh
		// mode every call, preserving the pre-change order stream.
		void QueueRallyOrder(SquadCA owner, int mode, CPos rally)
		{
			var armed = owner.SquadManager.Info.UseSquadOrderDedup;
			if (armed)
				rallyMode = System.Math.Max(rallyMode, mode);

			var m = armed ? rallyMode : mode;
			var orderName = m == 2 ? "Move" : "AttackMove";
			var set = SquadOrderDedup.EmitSet(owner.OrderMemory, armed, owner.Units.Select(u => u.Actor),
				SquadOrderKey.ForCell(orderName, rally), terminal: false);
			if (set != null)
				SquadOrderDoor.Issue(owner.Bot, new Order(orderName, null, Target.FromCell(owner.World, rally), false,
					groupedActors: set));
		}

		public void Deactivate(SquadCA owner) { }
	}

	class UnitsForProtectionFleeState : GroundStateBaseCA, IState
	{
		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			GoToRandomOwnBuilding(owner);
			owner.FuzzyStateMachine.ChangeState(owner, new UnitsForProtectionIdleState(), true);
		}

		public void Deactivate(SquadCA owner) { }
	}
}
