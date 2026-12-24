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
using OpenRA.Activities;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Activities
{
	// REPAIR-QUEUE-HUMAN-01: the time from a unit's turn in its own order queue until it stands on the repair pad.
	// Repairable queues it directly in front of the unit's native Resupply, so later Shift orders stay behind both.
	// RepairPadService says who may enter. The holder drives onto the pad; everybody else drives to a waiting cell and stays there.
	public class WaitForRepairPad : Activity
	{
		enum Leg { None, Cell, Pad }

		public Actor Host => host;

		readonly Actor host;
		readonly RepairPadService service;
		readonly IMove move;
		readonly AutoTarget autoTarget;
		readonly Color lineColor;
		readonly MoveCooldownHelper moveCooldownHelper;

		Player hostOwner;
		Leg leg;
		CPos legCell;
		bool tried;
		bool skipped;

		public WaitForRepairPad(Actor self, Actor host, RepairPadService service)
		{
			ActivityType = ActivityType.Move;
			ChildHasPriority = false;
			this.host = host;
			this.service = service;
			move = self.Trait<IMove>();
			autoTarget = self.TraitOrDefault<AutoTarget>();
			lineColor = self.Info.TraitInfo<IMoveInfo>().GetTargetLineColor();
			moveCooldownHelper = new MoveCooldownHelper(self.World, move as Mobile) { RetryIfDestinationBlocked = true };
		}

		protected override void OnFirstRun(Actor self)
		{
			// The unit joins the queue when it reaches this order, not when the player gives it.
			hostOwner = host.Owner;
			if (service.UsesQueue(host) && service.CanServe(self, host))
				service.Join(self, host, this);
		}

		public override bool Tick(Actor self)
		{
			var arrived = TickChild(self);
			if (IsCanceling)
				return arrived;

			// The depot was lost or changed hands, or the unit needs nothing any more: go on with the next order, without the pad.
			if (!skipped && (host.Owner != hostOwner || !service.CanServe(self, host)))
			{
				skipped = true;
				StopLeg(self);
				if (NextActivity is Resupply resupply)
					resupply.Cancel(self, true);
			}

			if (skipped)
				return ChildActivity == null;

			// A depot without a queue: straight on to the native Resupply.
			if (!service.UsesQueue(host))
				return true;

			switch (service.Place(self, this, out var cell))
			{
				case RepairPadPlace.Pad:
					return TickPad(self, arrived);

				case RepairPadPlace.Cell:
					TickCell(self, cell, arrived);
					return false;

				default:
					if (leg != Leg.None)
						StopLeg(self);
					else if (arrived)
						ShootFromHere(self);

					return false;
			}
		}

		bool TickPad(Actor self, bool arrived)
		{
			if (leg != Leg.Pad)
			{
				if (!arrived)
				{
					StopLeg(self);
					return false;
				}

				leg = Leg.Pad;
			}

			if (!arrived)
				return false;

			if (RepairPadService.OnPad(self, host))
			{
				// From here on the native Resupply has the unit.
				service.HandOver(self, this);
				return true;
			}

			if (moveCooldownHelper.Tick(false) != null)
				return false;

			moveCooldownHelper.NotifyMoveQueued();
			QueueChild(move.MoveOntoTarget(self, Target.FromActor(host), WVec.Zero, null, lineColor));
			return false;
		}

		void TickCell(Actor self, CPos cell, bool arrived)
		{
			if (leg != Leg.Cell || legCell != cell)
			{
				if (!arrived)
				{
					StopLeg(self);
					return;
				}

				leg = Leg.Cell;
				legCell = cell;
				tried = false;
			}

			if (!arrived)
				return;

			if (self.Location == cell)
			{
				ShootFromHere(self);
				return;
			}

			if (moveCooldownHelper.Tick(false) != null)
				return;

			// The move ended short of the cell, so something is in the way: the service looks for the next one.
			if (tried)
			{
				service.CellFailed(self, this);
				return;
			}

			tried = true;
			moveCooldownHelper.NotifyMoveQueued();
			QueueChild(move.MoveTo(cell, 0, host, false, lineColor));
		}

		void StopLeg(Actor self)
		{
			leg = Leg.None;
			if (ChildActivity is not { IsCanceling: false } child)
				return;

			StopMoves(self);
			child.Cancel(self);
		}

		// As in Resupply: a stopped move must not go on over the transit-only cells of the depot.
		void StopMoves(Actor self)
		{
			if (ChildActivity == null)
				return;

			foreach (var m in ChildActivity.ActivitiesImplementing<Move>())
				m.Cancel(self, false, true);
		}

		// Waiting never makes a unit less able to defend itself than standing idle. AutoTarget scans only for idle units, and a waiter
		// is not idle, so it scans here. Turrets with opportunity fire do this by themselves.
		void ShootFromHere(Actor self)
		{
			if (autoTarget == null || autoTarget.IsTraitDisabled || !autoTarget.Info.ScanOnIdle || autoTarget.Stance < UnitStance.Defend)
				return;

			if (!autoTarget.ActiveAttackBases.Any(NeedsHelp))
				return;

			var target = autoTarget.ScanForTarget(self, false, autoTarget.Info.AllowTurning);
			if (target.Type != TargetType.Invalid)
				Shoot(self, target);
		}

		// The unit was hit (RepairPadReturnFire). On ReturnFire this is its only fire; on a higher stance the scan above has it, unless
		// the unit does not scan. A unit on its way does not stop for it.
		public void ReturnFire(Actor self, Actor attacker)
		{
			var standing = leg == Leg.None || (leg == Leg.Cell && self.Location == legCell);
			if (autoTarget == null || autoTarget.IsTraitDisabled
				|| !RepairReturnFire.Answers(autoTarget.Stance, autoTarget.Info.ScanOnIdle, standing, skipped || IsCanceling || ChildActivity != null))
				return;

			// Something else has already chosen the target.
			foreach (var other in self.TraitsImplementing<IOverrideAutoTarget>())
				if (other.TryGetAutoTargetOverride(self, out _))
					return;

			Shoot(self, Target.FromActor(attacker));
		}

		// The source AttackMove, because such an attack never sends the unit to rearm by itself, past the queue.
		void Shoot(Actor self, in Target target)
		{
			foreach (var weapon in autoTarget.ActiveAttackBases)
			{
				if ((autoTarget.Stance >= UnitStance.Defend && !NeedsHelp(weapon)) || !weapon.IsReachableTarget(target, false))
					continue;

				QueueChild(weapon.GetAttackActivity(self, AttackSource.AttackMove, target, false, false));
				return;
			}
		}

		static bool NeedsHelp(AttackBase weapon) => weapon is not AttackFollow { Info.OpportunityFire: true };

		public override void Cancel(Actor self, bool keepQueue = false)
		{
			StopMoves(self);
			base.Cancel(self, keepQueue);
		}

		protected override void OnLastRun(Actor self) => service.Leave(self, this);

		protected override void OnActorDispose(Actor self) => service.Leave(self, this);

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			yield return new TargetLineNode(Target.FromActor(host), lineColor);
		}
	}
}
