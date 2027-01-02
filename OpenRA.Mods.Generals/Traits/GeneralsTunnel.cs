#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

// The original's Tunnel Network (ZeroHour): units stay inside, the room is shared over all of a player's tunnels
// (GameData.ini 268 MaxTunnelCapacity = 10), they come out at any tunnel, only the owner's own units may enter and no aircraft
// (ActionManager.cpp canEnterObject; TunnelTracker.cpp isValidContainerFor). The last tunnel destroyed or captured is a
// cave-in that kills everyone inside (TunnelTracker.cpp onTunnelDestroyed: "Kill everyone in our contain list. Cave in!");
// selling the last one lets them out (TunnelContain.cpp onSelling: "We are the last tunnel, so kick everyone out").
// Storage and entry are the engine's SharedCargo and SharedPassenger; this file adds what they lack. The original also heals the riders
// (TimeForFullHeal); that is not part of this change. The jump tunnel stays for units of other armies, so the network's passengers
// offer the way inside before the jump, and the tunnel keeps its deploy order for choosing the jump's exit.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using OpenRA.Graphics;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>The tunnel's rules that need no game world, so they can be tested.</summary>
	public static class GeneralsTunnelRules
	{
		/// <summary>Losing (death or capture) the last tunnel caves in.</summary>
		public static bool CaveIn(int otherTunnels)
		{
			return otherTunnels == 0;
		}

		/// <summary>Selling the last tunnel lets everyone out instead.</summary>
		public static bool EjectOnSell(int otherTunnelsNotBeingSold)
		{
			return otherTunnelsNotBeingSold == 0;
		}

		/// <summary>Own units only, and the network must have room: otherwise the cursor shows blocked.</summary>
		public static bool MayEnter(bool ownTunnel, bool cargoTypeFits, int inside, int reserved, int weight, int capacity)
		{
			return ownTunnel && cargoTypeFits && inside + reserved + weight <= capacity;
		}
	}

	public sealed class GeneralsTunnelPassengerInfo : SharedPassengerInfo
	{
		public override object Create(ActorInitializer init) { return new GeneralsTunnelPassenger(this, init.Self); }
	}

	/// <summary>The engine's passenger, except that it offers to enter its owner's tunnels only (the engine offers allies too), ahead of
	/// the jump order (priority 6), which stays for the units that keep it.</summary>
	public sealed class GeneralsTunnelPassenger : SharedPassenger, IIssueOrder, IResolveOrder
	{
		const string EnterOrder = "EnterSharedTransport";
		readonly Actor self;

		public GeneralsTunnelPassenger(GeneralsTunnelPassengerInfo info, Actor self)
			: base(info, self)
		{
			this.self = self;
		}

		IEnumerable<IOrderTargeter> IIssueOrder.Orders
		{
			get
			{
				yield return new EnterAlliedActorTargeter<SharedCargoInfo>(EnterOrder, 7, Info.EnterCursor, Info.EnterBlockedCursor,
					(target, _) => target.Owner == self.Owner && target.Info.TraitInfo<SharedCargoInfo>().Types.Contains(Info.CargoType),
					HasRoom);
			}
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			return order.OrderID == EnterOrder ? new Order(order.OrderID, self, target, queued) : null;
		}

		// The engine's order test takes an ally's carrier too; the original's tunnels take their owner's units only.
		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString == EnterOrder && order.Target.Type == TargetType.Actor && order.Target.Actor.Owner != self.Owner)
				return;

			ResolveOrder(self, order);
		}

		bool HasRoom(Actor target)
		{
			var cargo = target.TraitOrDefault<SharedCargo>();
			return cargo != null && !cargo.IsTraitPaused && GeneralsTunnelRules.MayEnter(target.Owner == self.Owner, true,
				cargo.Manager.TotalWeight, cargo.Manager.ReservedWeight, Info.Weight, cargo.Manager.Info.MaxWeight);
		}
	}

	[Desc("A tunnel of the network: capturing the last one caves in, selling the last one lets the units out.")]
	public sealed class GeneralsTunnelInfo : TraitInfo, Requires<SharedCargoInfo>
	{
		public override object Create(ActorInitializer init) { return new GeneralsTunnel(); }
	}

	public sealed class GeneralsTunnel : INotifyOwnerChanged, INotifySold, ITick, ISync
	{
		// SharedCargo closes a tunnel while a unit steps in, and opens one again only when nobody is stepping into any tunnel of the
		// network: the one where the last of them arrives. Any other would stay closed, with Evacuate and Sell waiting behind it for good.
		public static readonly FieldInfo Door = typeof(SharedCargo).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic);

		static bool SteppingIn(Actor unit, SharedCargo cargo)
		{
			return unit.TraitOrDefault<SharedPassenger>()?.ReservedCargo == cargo;
		}

		void ITick.Tick(Actor self)
		{
			if (self.CurrentActivity is not WaitFor)
				return;

			var cargo = self.Trait<SharedCargo>();
			if (!cargo.Manager.Reserves.Any(unit => SteppingIn(unit, cargo)))
				Door.SetValue(cargo, Enum.ToObject(Door.FieldType, 0));
		}

		[VerifySync]
		bool selling;

		public bool Selling => selling;

		// SharedCargo keeps the manager of the player who built it, so a captured tunnel would fill the old owner's network.
		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Manager")]
		static extern ref SharedCargoManager ManagerField(SharedCargo cargo);

		static int Others(Actor self, Player owner)
		{
			return self.World.ActorsWithTrait<GeneralsTunnel>()
				.Count(t => t.Actor != self && t.Actor.Owner == owner && !t.Actor.IsDead && t.Actor.IsInWorld && !t.Trait.selling);
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			var cargo = self.Trait<SharedCargo>();

			// A unit stepping in has places set aside in the old owner's network: give them back before this tunnel leaves it.
			foreach (var unit in cargo.Manager.Reserves.Where(unit => SteppingIn(unit, cargo)).ToArray())
				unit.Trait<SharedPassenger>().Unreserve(unit);

			if (GeneralsTunnelRules.CaveIn(Others(self, oldOwner)))
				cargo.Manager.Clear();
			else
			{
				// A new tunnel takes over every rider's link, so some may point at this one. Its new owner's network does not hold them: a rider
				// that dies would be unloaded from the wrong network, which throws. They are linked to a tunnel the old owner still has.
				var kept = self.World.ActorsWithTrait<GeneralsTunnel>()
					.First(t => t.Actor != self && t.Actor.Owner == oldOwner && !t.Actor.IsDead && t.Actor.IsInWorld && !t.Trait.selling).Actor;

				foreach (var rider in cargo.Manager.Cargo)
				{
					var passenger = rider.Trait<SharedPassenger>();
					if (passenger.Transport == self)
						passenger.Transport = kept;
				}
			}

			var type = cargo.Info.ShareType;
			ManagerField(cargo) = newOwner.PlayerActor.TraitsImplementing<SharedCargoManager>().First(m => m.Info.Type == type);
		}

		void INotifySold.Selling(Actor self)
		{
			selling = true;
			if (!GeneralsTunnelRules.EjectOnSell(Others(self, self.Owner)))
				return;

			var cargo = self.Trait<SharedCargo>();
			var cells = cargo.CurrentAdjacentCells().ToArray();
			var leaving = new List<Actor>();
			while (!cargo.Manager.IsEmpty())
				leaving.Add(cargo.Unload(self));

			var fallback = self.Location;
			self.World.AddFrameEndTask(w =>
			{
				// each is in the world before the next one looks for a spot
				foreach (var passenger in leaving)
				{
					if (passenger.Disposed)
						continue;

					var position = passenger.Trait<IPositionable>();
					var cell = fallback;
					var spot = SubCell.Any;
					foreach (var c in cells)
					{
						var free = position.GetAvailableSubCell(c);
						if (free != SubCell.Invalid)
						{
							cell = c;
							spot = free;
							break;
						}
					}

					position.SetPosition(passenger, cell, spot);
					passenger.CancelActivity();
					w.Add(passenger);
				}
			});
		}

		void INotifySold.Sold(Actor self) { }
	}

	[Desc("The tunnel's room in the shared network: the engine's SharedCargo without its deploy order, so that deploying a tunnel still",
		"chooses the jump tunnel's primary exit. The Evacuate button empties the network.")]
	public sealed class GeneralsTunnelCargoInfo : SharedCargoInfo
	{
		public override object Create(ActorInitializer init) { return new GeneralsTunnelCargo(init, this); }
	}

	public sealed class GeneralsTunnelCargo : SharedCargo, IIssueOrder, IIssueDeployOrder
	{
		public GeneralsTunnelCargo(ActorInitializer init, GeneralsTunnelCargoInfo info)
			: base(init, info) { }

		IEnumerable<IOrderTargeter> IIssueOrder.Orders { get { yield break; } }

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued) { return null; }

		Order IIssueDeployOrder.IssueDeployOrder(Actor self, bool queued) { return null; }

		bool IIssueDeployOrder.CanIssueDeployOrder(Actor self, bool queued) { return false; }
	}

	[Desc("The original's Evacuate button (Command_TunnelEvacuate): with a tunnel selected it empties the network there,",
		"otherwise pick the tunnel.")]
	public sealed class GeneralsTunnelEvacuatePowerInfo : SupportPowerInfo
	{
		public override object Create(ActorInitializer init) { return new GeneralsTunnelEvacuatePower(init.Self, this); }
	}

	public sealed class GeneralsTunnelEvacuatePower : SupportPower
	{
		public GeneralsTunnelEvacuatePower(Actor self, GeneralsTunnelEvacuatePowerInfo info)
			: base(self, info) { }

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			var world = self.World;
			var selected = world.Selection.Actors.FirstOrDefault(a => a.Owner == self.Owner && a.IsInWorld && !a.IsDead && a.TraitOrDefault<GeneralsTunnel>() != null);
			if (selected != null)
				world.IssueOrder(new Order("UnloadShared", selected, false));
			else
				world.OrderGenerator = new PickTunnel(self, order, manager, (GeneralsTunnelEvacuatePowerInfo)Info);
		}

		sealed class PickTunnel : OrderGenerator
		{
			readonly Player owner;
			readonly string order;
			readonly SupportPowerManager manager;
			readonly GeneralsTunnelEvacuatePowerInfo info;

			protected override MouseActionType ActionType => MouseActionType.SupportPower;

			public PickTunnel(Actor self, string order, SupportPowerManager manager, GeneralsTunnelEvacuatePowerInfo info)
				: base(self.World)
			{
				owner = self.Owner;
				this.order = order;
				this.manager = manager;
				this.info = info;
			}

			Actor UnderCursor(World world, MouseInput mi)
			{
				return world.ScreenMap.ActorsAtMouse(mi).Select(a => a.Actor)
					.FirstOrDefault(a => a.Owner == owner && !a.IsDead && a.TraitOrDefault<GeneralsTunnel>() != null);
			}

			protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				if (mi.Button == Game.Settings.Game.ResolveCancelButton(MouseActionType.SupportPower))
				{
					world.CancelInputMode();
					yield break;
				}

				var tunnel = UnderCursor(world, mi);
				if (tunnel == null)
					yield break;

				world.CancelInputMode();
				yield return new Order("UnloadShared", tunnel, false);
			}

			protected override void Tick(World world)
			{
				if (!manager.Powers.TryGetValue(order, out var p) || !p.Active)
					world.CancelInputMode();
			}

			protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) { yield break; }
			protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) { yield break; }
			protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world) { yield break; }

			protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				return UnderCursor(world, mi) != null ? info.Cursor : info.BlockedCursor;
			}
		}
	}
}
