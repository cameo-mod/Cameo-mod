using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Orders;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	public sealed class TerraformingPowerInfo : SupportPowerInfo
	{
		public override object Create(ActorInitializer init) => new TerraformingPower(init.Self, this);
	}

	public sealed class TerraformingPower : SupportPower
	{
		const string Resource = "Tiberium";
		const byte Density = 8;

		public TerraformingPower(Actor self, TerraformingPowerInfo info)
			: base(self, info) { }

		public override SupportPowerInstance CreateInstance(string key, SupportPowerManager manager)
			=> new TerraformingInstance(key, Info, manager);

		static bool Eligible(Actor player, CPos cell)
		{
			var world = player.World;
			if (!world.Map.Contains(cell) || !player.Owner.Shroud.IsVisible(cell) ||
				player.Trait<PowerManager>().PowerState != PowerState.Normal)
				return false;

			// Never expose a concealed mobile through the cursor, rejected order or patch shape.
			if (world.WorldActor.Trait<BuildingInfluence>().GetBuildingsAt(cell).Any() ||
				world.ActorMap.GetActorsAt(cell).Any(a => a.IsInWorld && !a.IsDead && a.CanBeViewedByPlayer(player.Owner)))
				return false;

			var layer = world.WorldActor.Trait<IResourceLayer>();
			return layer.GetResource(cell).Type == null && layer.CanAddResource(Resource, cell, Density);
		}

		// The manager resets the charge immediately after calling the power.
		// Reject stale or forged orders before entering that path.
		sealed class TerraformingInstance : SupportPowerInstance
		{
			public TerraformingInstance(string key, SupportPowerInfo info, SupportPowerManager manager)
				: base(key, info, manager) { }

			public override void Activate(Order order)
			{
				if (!Ready || Disabled || order.Subject != Manager.Self || order.Target.Type != TargetType.Terrain ||
					!Instances.Any(p => p.Self.IsInWorld && !p.Self.IsDead && p.Self.Owner == Manager.Self.Owner &&
						!p.IsTraitDisabled && !p.IsTraitPaused) ||
					!Eligible(Manager.Self, Manager.Self.World.Map.CellContaining(order.Target.CenterPosition)))
					return;

				base.Activate(order);
			}
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			var world = self.World;
			var center = world.Map.CellContaining(order.Target.CenterPosition);
			var layer = world.WorldActor.Trait<IResourceLayer>();
			foreach (var cell in world.Map.FindTilesInAnnulus(center, 0, 1))
				if (Eligible(manager.Self, cell))
					layer.AddResource(Resource, cell, Density);

			base.Activate(self, order, manager);
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			self.World.OrderGenerator = new TerraformingTarget(order, manager, Info);
		}

		sealed class TerraformingTarget : OrderGenerator
		{
			protected override MouseActionType ActionType => MouseActionType.SupportPower;
			readonly string key;
			readonly SupportPowerManager manager;
			readonly SupportPowerInfo info;

			public TerraformingTarget(string key, SupportPowerManager manager, SupportPowerInfo info)
				: base(manager.Self.World)
			{
				this.key = key;
				this.manager = manager;
				this.info = info;
			}

			protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				if (mi.Button != MouseButton.Left)
				{
					world.CancelInputMode();
					yield break;
				}

				if (!Eligible(manager.Self, cell))
					yield break;

				world.CancelInputMode();
				yield return new Order(key, manager.Self, Target.FromCell(world, cell), false) { SuppressVisualFeedback = true };
			}

			protected override void Tick(World world)
			{
				if (!manager.Powers.TryGetValue(key, out var power) || !power.Ready)
					world.CancelInputMode();
			}

			protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput mi)
				=> Eligible(manager.Self, cell) ? info.Cursor : info.BlockedCursor;

			protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) { yield break; }
			protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) { yield break; }
			protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world) { yield break; }
		}
	}
}
