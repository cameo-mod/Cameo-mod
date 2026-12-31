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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("The Bomb Truck's Disguise as Vehicle button (ZeroHour Command_DisguiseAsVehicle): pick a vehicle, and every selected",
		"truck of yours copies it (the original allows several at once); with none of them selected, the button's own truck does.")]
	public sealed class GeneralsDisguisePowerInfo : SupportPowerInfo, Requires<GeneralsDisguiseInfo>
	{
		[Desc("Voice phrase spoken when the button is pressed, before a vehicle is picked.")]
		[VoiceReference]
		public readonly string ModeVoice = null;

		public override object Create(ActorInitializer init) { return new GeneralsDisguisePower(init.Self, this); }
	}

	public sealed class GeneralsDisguisePower : SupportPower
	{
		readonly GeneralsDisguisePowerInfo info;

		public GeneralsDisguisePower(Actor self, GeneralsDisguisePowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			// A voice set without the phrase would stop the game, so ask first.
			if (info.ModeVoice != null)
				foreach (var voiced in self.TraitsImplementing<IVoiced>())
					if (voiced.HasVoice(self, info.ModeVoice) && voiced.PlayVoice(self, info.ModeVoice, self.Owner.Faction.InternalName))
						break;

			self.World.OrderGenerator = new PickVehicle(self, order, manager, info);
		}

		sealed class PickVehicle : OrderGenerator
		{
			readonly Actor truck;
			readonly string order;
			readonly SupportPowerManager manager;
			readonly GeneralsDisguisePowerInfo info;

			protected override MouseActionType ActionType => MouseActionType.SupportPower;

			public PickVehicle(Actor truck, string order, SupportPowerManager manager, GeneralsDisguisePowerInfo info)
				: base(truck.World)
			{
				this.truck = truck;
				this.order = order;
				this.manager = manager;
				this.info = info;
			}

			Actor[] Trucks(World world)
			{
				var selected = world.Selection.Actors.Where(a => a.Owner == truck.Owner && a.IsInWorld && !a.IsDead
					&& a.TraitOrDefault<GeneralsDisguise>() != null).ToArray();
				return selected.Contains(truck) ? selected : new[] { truck };
			}

			Actor UnderCursor(World world, MouseInput mi)
			{
				// The cursor is drawn between ticks, so the truck can be gone before this order generator's tick has cancelled it.
				if (truck.Disposed || !truck.IsInWorld)
					return null;

				var disguise = truck.Trait<GeneralsDisguise>();
				return world.ScreenMap.ActorsAtMouse(mi).Select(a => a.Actor)
					.FirstOrDefault(a => !world.FogObscures(a) && disguise.CanCopy(truck, a));
			}

			protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				if (mi.Button == Game.Settings.Game.ResolveCancelButton(MouseActionType.SupportPower))
				{
					world.CancelInputMode();
					yield break;
				}

				var target = UnderCursor(world, mi);
				if (target == null)
					yield break;

				world.CancelInputMode();
				foreach (var t in Trucks(world))
					yield return new Order(GeneralsDisguise.OrderID, t, Target.FromActor(target), false);
			}

			protected override void Tick(World world)
			{
				if (!truck.IsInWorld || truck.IsDead || !manager.Powers.TryGetValue(order, out var p) || !p.Active)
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
