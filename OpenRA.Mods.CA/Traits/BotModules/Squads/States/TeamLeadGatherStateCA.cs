#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// TEAM-LEAD-01: a squad that took part in the leader's order walks to the order's one rally point and waits there with the rest of the
	/// team's armies. When the order pushes, it attack-moves onto the order's target together with all of them. A contact on the way is fought
	/// like a staging squad's. DEFEND-ALLY may still draft units from a gathering squad (defence comes first). Lives in its own file: the
	/// squad manager enters this state from outside, GroundStatesCA is not touched.
	/// </summary>
	class TeamLeadGatherStateCA : IState
	{
		readonly TeamLeadOrder order;

		// TEAM-PUSH-SYNC-01: which order the squad gathers for.
		internal TeamLeadOrder TeamOrder => order;

		// TEAM-GATHER-01 (tl_gather_hold): a fight before the push is on (the squad stopped to fight what stands inside its fight range), since when, and the
		// tick until which contacts are ignored after a stand-off that was given up.
		bool fighting;
		internal bool CanFireRespond => !fighting;
		int fightSince;
		int calmUntil;

		// CONSOLIDATE-02 Q7 (sq_pincer_push): the order was already a pincer when the squad last walked (it walks again once, when the order becomes one under it).
		bool walkedAsPincer;

		public TeamLeadGatherStateCA(TeamLeadOrder order)
		{
			this.order = order;
		}

		public void Activate(SquadCA owner)
		{
			walkedAsPincer = order.Pincer;

			// TEAM-PINCER-01: on a pincer the squad gathers at its own prong's staging point (the first ask shares it out), by the threat-aware
			// route when a router has one; any other order gathers at the one rally point as before.
			var manager = owner.SquadManager;
			var cell = owner.World.Map.CellContaining(manager.TeamLeadRallyOf(owner, order));
			var route = order.Pincer && owner.Units.Count > 0 ? manager.RouteAroundThreat(owner.Units[0].Actor, cell) : null;
			foreach (var u in owner.Units)
			{
				var queued = false;
				if (route != null)
				{
					foreach (var waypoint in route)
					{
						SquadOrderDoor.Issue(owner.Bot, new Order("Move", u.Actor, Target.FromCell(owner.World, waypoint), queued));
						queued = true;
					}
				}

				SquadOrderDoor.Issue(owner.Bot, new Order("Move", u.Actor, Target.FromCell(owner.World, cell), queued));
			}

			// TEAM-GATHER-01 (tl_gather_hold): the squad counts in the order from the moment it joins, not one squad pass later.
			if (manager.TeamLeadGatherHoldOn)
				manager.TeamLeadReport(owner, order);
		}

		internal bool CanResumeAfterFire => !order.Cancelled;

		internal void ResumeMemberAfterFire(SquadCA owner, Actor unit)
		{
			// The same gather state still owns the squad. Leave an already-pushed
			// order to its start path instead of sending a new rally order.
			if (!order.Pushed)
			{
				var cell = owner.World.Map.CellContaining(owner.SquadManager.TeamLeadRallyOf(owner, order));
				SquadOrderDoor.Issue(owner.Bot, new Order("Move", unit, Target.FromCell(owner.World, cell), false));
			}
		}

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			var manager = owner.SquadManager;
			if (!manager.TeamLeadOn || order.Cancelled)
			{
				manager.TeamLeadAbandon(owner, !manager.TeamLeadOn ? "not_engaged" : "cancelled:" + (order.CancelReason ?? "unknown"));
				return;
			}

			// TEAM-PUSH-SYNC-01 (team_push_sync_01): a pushed order starts on its shared start tick, not on this squad's own pass.
			if (manager.TeamPushSyncKeeps(owner, order))
				return;

			// CONSOLIDATE-02 Q7 (sq_pincer_push): the leader made the order a pincer while this squad gathered at the plain rally. The squad gives the units the arm plan
			// assigns to the other arm to a new squad of its seat, then walks to its own arm (a squad in a stand-off waits until it is over).
			if (manager.ArmyPincerPushOn && order.Pincer && !order.Pushed && !fighting)
			{
				manager.TeamLeadSplitOff(owner, order);
				if (!walkedAsPincer)
					Activate(owner);
			}

			var now = owner.World.WorldTick;
			if (TeamLeadCA.GatherHoldsOnContact(manager.TeamLeadGatherHoldOn, order.Pushed))
			{
				// TEAM-GATHER-01 (tl_gather_hold): before the push the squad never leaves its order for a fight. It stops where an enemy stands inside its fight
				// range (idle units fire at what is in weapon range), fights it out, then walks on to the rally. A stand-off nobody can win is dropped after a while.
				var near = now < calmUntil ? null : manager.FindClosestEnemy(owner.Units[0].Actor, manager.TeamLeadFightRange(owner), owner);
				if (near != null && fighting && now - fightSince > manager.Info.TeamLeadGatherFightMaxTicks)
				{
					calmUntil = now + manager.Info.TeamLeadGatherFightMaxTicks;
					near = null;
				}

				if (near != null)
				{
					if (!fighting)
					{
						fighting = true;
						fightSince = now;
						manager.TeamLeadNoteContact(owner, order);
						foreach (var u in owner.Units)
							SquadOrderDoor.Issue(owner.Bot, new Order("Stop", u.Actor, false));
					}

					manager.TeamLeadReport(owner, order);
					return;
				}

				if (fighting)
				{
					fighting = false;
					Activate(owner);
				}
			}
			else
			{
				// Contact on the way: fight at the point of contact; the squad leaves the order.
				var enemy = manager.FindClosestEnemy(owner.Units[0].Actor, WDist.FromCells(manager.Info.AttackScanRadius), owner);
				if (enemy != null)
				{
					manager.TeamLeadNoteContact(owner, order);
					owner.TargetActor = enemy;
					owner.FuzzyStateMachine.ChangeState(owner, new GroundUnitsAttackState(), false);
					return;
				}
			}

			manager.TeamLeadReport(owner, order);
			if (!order.Pushed)
				return;

			if (!manager.TeamLeadResolveTarget(owner, order))
			{
				manager.TeamLeadAbandon(owner, "resolve_failed");
				return;
			}

			manager.TeamLeadNoteGo(owner, order);
			manager.LaunchSourceRecord(owner, "L12", owner.Type.ToString(), owner.Units.Count);
			owner.FuzzyStateMachine.ChangeState(owner, new GroundUnitsAttackMoveStateCA(), false);
		}

		public void Deactivate(SquadCA owner)
		{
			order.Forget(owner);
		}
	}
}
