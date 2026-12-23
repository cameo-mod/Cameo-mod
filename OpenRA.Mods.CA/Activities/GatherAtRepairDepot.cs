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
using OpenRA.Activities;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Activities
{
	// REPAIR-QUEUE-HUMAN-01 (P2): the last leg of a new unit whose factory has a repair depot as its rally point.
	// The unit drives to a free cell near the depot, out of the way of the pad. If it needs service when it stands there, it takes the
	// normal way of a Repair order (WaitForRepairPad, then Resupply), in front of any orders it was given meanwhile. If not, it stays there.
	public class GatherAtRepairDepot : RepairGatherLeg
	{
		readonly Target depot;
		readonly RepairPadService service;
		readonly IMove move;
		readonly Color lineColor;

		int spotNumber = RepairRallyRule.FirstSpot;

		public GatherAtRepairDepot(Actor self, in Target depot, RepairPadService service)
		{
			this.depot = depot;
			this.service = service;
			move = self.Trait<IMove>();
			lineColor = self.Info.TraitInfo<IMoveInfo>().GetTargetLineColor();
		}

		// The target is invalid for good once the depot is gone or has had another owner, also when it comes back to the first one.
		protected override bool DepotHolds(Actor self) => depot.Type == TargetType.Actor && depot.Actor.Owner.IsAlliedWith(self.Owner);

		protected override bool FindCell(Actor self, out CPos? cell)
		{
			cell = service.FindGatherCell(self, depot.Actor, ref spotNumber, out var searching);
			return !searching;
		}

		protected override bool IsAt(Actor self, CPos cell) => self.Location == cell;

		protected override Activity Approach(Actor self, CPos cell) =>
			new AttackMoveActivity(self, () => move.MoveTo(cell, 0, null, false, lineColor));

		protected override bool NeedsService(Actor self) => service.CanServe(self, depot.Actor);

		protected override (Activity Wait, Activity Repair) Service(Actor self) =>
			(new WaitForRepairPad(self, depot.Actor, service), new Resupply(self, depot.Actor, new WDist((int)RepairPad.Radius)));

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			if (depot.Type == TargetType.Actor)
				yield return new TargetLineNode(depot, lineColor);
		}
	}

	// The order of events of that leg, tested without a world.
	public abstract class RepairGatherLeg : Activity
	{
		CPos? cell;
		int tries;
		bool ended;

		protected RepairGatherLeg()
		{
			ActivityType = ActivityType.Move;

			// The depot is checked while the unit drives or fights on its way, not only between two moves.
			ChildHasPriority = false;
		}

		protected abstract bool DepotHolds(Actor self);

		// False = the search is not complete and goes on next tick. True without a cell = there is none.
		protected abstract bool FindCell(Actor self, out CPos? cell);
		protected abstract bool IsAt(Actor self, CPos cell);
		protected abstract Activity Approach(Actor self, CPos cell);
		protected abstract bool NeedsService(Actor self);
		protected abstract (Activity Wait, Activity Repair) Service(Actor self);

		public sealed override bool Tick(Actor self)
		{
			// The depot is lost: only the approach is cancelled, the orders behind this one stay. This never turns back.
			if (!ended && !IsCanceling && !DepotHolds(self))
			{
				ended = true;
				ChildActivity?.Cancel(self);
			}

			// A cancelled move still finishes its step to a cell where the unit can stay.
			var stopped = TickChild(self);
			if (ended || IsCanceling)
				return stopped;

			if (!stopped)
				return false;

			// Only a unit that stands on its cell may ask for service.
			if (cell is CPos reached && IsAt(self, reached))
			{
				if (NeedsService(self))
				{
					var (wait, repair) = Service(self);
					RepairPadOrder.Repeat(self, this, wait, repair);
				}

				return true;
			}

			// No cell left, or too many were taken by others: this leg ends without service.
			if (!RepairRallyRule.MayTry(tries))
				return true;

			if (!FindCell(self, out cell))
				return false;

			if (cell is not CPos next)
				return true;

			tries++;
			QueueChild(Approach(self, next));
			return false;
		}
	}
}
