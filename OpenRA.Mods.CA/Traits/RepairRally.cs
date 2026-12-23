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
using OpenRA.Graphics;
using OpenRA.Mods.CA.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.CA.Traits
{
	[Desc("The rally point of this factory can be an own or allied repair depot.",
		"New ground units gather next to it, and the ones that need service queue for it.")]
	public class RepairRallyInfo : TraitInfo, Requires<RallyPointInfo>
	{
		[CursorReference]
		[Desc("Cursor to display when a repair depot can be set as the rally point.")]
		public readonly string Cursor = "goldwrench";

		public override object Create(ActorInitializer init) { return new RepairRally(init.Self, this); }
	}

	// REPAIR-QUEUE-HUMAN-01 (P2). The depot is the end of the rally path: the path itself stays the engine's list of cells, and the
	// depot is kept here as an actor, never guessed from a cell. A plain rally point, Stop and a new owner clear it.
	public class RepairRally : IIssueOrder, IResolveOrder, INotifyProduction, INotifyOwnerChanged, IRenderAnnotationsWhenSelected, ISync
	{
		readonly RepairRallyInfo info;
		readonly RallyPoint rallyPoint;
		readonly RepairPadService service;

		// Invalid = none. A target loses its validity for good when the actor dies, is sold or changes its owner.
		[VerifySync]
		Target depot = Target.Invalid;

		public RepairRally(Actor self, RepairRallyInfo info)
		{
			this.info = info;
			rallyPoint = self.Trait<RallyPoint>();
			service = self.World.WorldActor.TraitOrDefault<RepairPadService>();
		}

		// An own or allied service depot for vehicles.
		bool IsRallyDepot(Actor self, in Target target) =>
			service != null && target.Type == TargetType.Actor && service.IsDepot(target.Actor) && target.Actor.Owner.IsAlliedWith(self.Owner);

		IEnumerable<IOrderTargeter> IIssueOrder.Orders
		{
			get { yield return new RepairRallyOrderTargeter(this); }
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			if (order.OrderID != RepairRallyRule.OrderName)
				return null;

			Game.Sound.PlayNotification(self.World.Map.Rules, self.Owner, "Speech", rallyPoint.Info.Notification, self.Owner.Faction.InternalName);
			TextNotificationsManager.AddTransientLine(self.Owner, rallyPoint.Info.TextNotification);
			return new Order(order.OrderID, self, target, queued);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (RepairRallyRule.Clears(order.OrderString))
				depot = Target.Invalid;

			if (order.OrderString != RepairRallyRule.OrderName || !IsRallyDepot(self, order.Target))
				return;

			// Shift keeps the points set before; the depot comes after them.
			if (!order.Queued)
				rallyPoint.Path.Clear();

			depot = order.Target;
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			depot = Target.Invalid;
		}

		// The unit has its exit and the points of the path in front of it already (LeaveProductionActivity).
		void INotifyProduction.UnitProduced(Actor self, Actor other, CPos exit)
		{
			// A generation above 0: a linked factory has already put the unit somewhere else, with its own rally point.
			if (!IsRallyDepot(self, depot) || other.IsDead || other.Generation != 0 || other.TraitOrDefault<Mobile>() == null)
				return;

			other.QueueActivity(new GatherAtRepairDepot(other, depot, service));
		}

		IEnumerable<IRenderable> IRenderAnnotationsWhenSelected.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (Game.Settings.Game.TargetLines == TargetLinesType.Disabled || !Ui.WidgetsVisible)
				yield break;

			if (!self.Owner.IsAlliedWith(self.World.LocalPlayer) || !IsRallyDepot(self, depot))
				yield break;

			var from = rallyPoint.Path.Count > 0 ? self.World.Map.CenterOfCell(rallyPoint.Path[^1]) : self.CenterPosition;
			yield return new TargetLineRenderable(new[] { from, depot.CenterPosition }, self.OwnerColor(), rallyPoint.Info.LineWidth, 2);
		}

		bool IRenderAnnotationsWhenSelected.SpatiallyPartitionable => false;

		sealed class RepairRallyOrderTargeter : IOrderTargeter
		{
			readonly RepairRally rally;

			public RepairRallyOrderTargeter(RepairRally rally)
			{
				this.rally = rally;
			}

			public string OrderID => RepairRallyRule.OrderName;
			public int OrderPriority => 5;
			public bool IsQueued { get; private set; }

			public bool CanTarget(Actor self, in Target target, ref TargetModifiers modifiers, ref string cursor)
			{
				if (!rally.IsRallyDepot(self, target))
					return false;

				IsQueued = modifiers.HasModifier(TargetModifiers.ForceQueue);
				cursor = rally.info.Cursor;
				return true;
			}

			// With left-click orders a plain click on the depot still selects it; with Alt or Ctrl it becomes the rally point.
			public bool TargetOverridesSelection(Actor self, in Target target, List<Actor> actorsAt, CPos xy, TargetModifiers modifiers) =>
				modifiers.HasModifier(TargetModifiers.ForceMove) || modifiers.HasModifier(TargetModifiers.ForceAttack);
		}
	}
}
