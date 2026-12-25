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
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	public enum DoorCycleState { Closed, Opening, Open, Closing }

	[Desc("Production behind a door, in the retail Generals order (retail ProductionUpdate DoorOpeningTime, DoorWaitOpenTime, DoorCloseTime):",
		"a finished unit waits while the door opens, is created when the door is open, the door stays open WaitOpenTicks and then closes, and the next",
		"unit starts out only after the door has closed. The queue keeps a finished item and retries every tick while Produce refuses (ProductionQueue.BuildUnit).")]
	public class ProductionDoorCycleInfo : ProductionInfo
	{
		[Desc("Ticks the door takes to open before the unit is created (retail DoorOpeningTime at 30 ticks a second).")]
		public readonly int OpenTicks = 98;

		[Desc("Ticks the door stays open after the unit is created (retail DoorWaitOpenTime).")]
		public readonly int WaitOpenTicks = 90;

		[Desc("Ticks the door takes to close (retail DoorCloseTime). No unit leaves while it closes.")]
		public readonly int CloseTicks = 120;

		public override object Create(ActorInitializer init) { return new ProductionDoorCycle(init, this); }
	}

	public class ProductionDoorCycle : Production, ITick
	{
		readonly ProductionDoorCycleInfo info;
		bool created;
		int idle;

		public DoorCycleState State { get; private set; }
		public int Ticks { get; private set; }

		public ProductionDoorCycle(ActorInitializer init, ProductionDoorCycleInfo info)
			: base(init, info)
		{
			this.info = info;
		}

		/// <summary>How far open the door is, 0 shut to 1024 open.</summary>
		public int Openness => State switch
		{
			DoorCycleState.Opening => info.OpenTicks <= 0 ? 1024 : 1024 * Ticks / info.OpenTicks,
			DoorCycleState.Open => 1024,
			DoorCycleState.Closing => info.CloseTicks <= 0 ? 0 : 1024 - 1024 * Ticks / info.CloseTicks,
			_ => 0
		};

		public override bool Produce(Actor self, ActorInfo producee, string productionType, TypeDictionary inits, int refundableValue)
		{
			if (IsTraitDisabled || IsTraitPaused)
				return false;

			idle = 0;
			switch (State)
			{
				case DoorCycleState.Closed:
					State = DoorCycleState.Opening;
					Ticks = 0;
					created = false;
					return false;

				case DoorCycleState.Open:
					if (created)
						return false;

					if (base.Produce(self, producee, productionType, inits, refundableValue))
					{
						created = true;
						Ticks = 0;
						return true;
					}

					return false;

				default:
					return false;
			}
		}

		void ITick.Tick(Actor self)
		{
			Ticks++;
			switch (State)
			{
				case DoorCycleState.Opening:
					if (Ticks >= info.OpenTicks)
					{
						State = DoorCycleState.Open;
						Ticks = 0;
					}

					break;

				case DoorCycleState.Open:
					// Close after the wait once a unit came out; also close if the order behind the open door went away (cancelled, sold out).
					if ((created && Ticks >= info.WaitOpenTicks) || (!created && ++idle > info.WaitOpenTicks + info.OpenTicks))
					{
						State = DoorCycleState.Closing;
						Ticks = 0;
					}

					break;

				case DoorCycleState.Closing:
					if (Ticks >= info.CloseTicks)
					{
						State = DoorCycleState.Closed;
						Ticks = 0;
					}

					break;
			}
		}
	}

	[Desc("Draws a building's door from its ProductionDoorCycle: the sequence's first frame is shut, its last frame open; the frame follows how far open the",
		"door is. Use in place of WithProductionDoorOverlay on a factory with ProductionDoorCycle.")]
	public class WithProductionDoorCycleOverlayInfo : ConditionalTraitInfo, Requires<RenderSpritesInfo>, Requires<BodyOrientationInfo>, Requires<BuildingInfo>
	{
		[SequenceReference]
		[Desc("Sequence of the door overlay.")]
		public readonly string Sequence = "build-door";

		[Desc("Added to the door's Z order (the default draws it at the top edge of the building, as WithProductionDoorOverlay does).")]
		public readonly int ZOffset = 0;

		public override object Create(ActorInitializer init) { return new WithProductionDoorCycleOverlay(init.Self, this); }
	}

	public class WithProductionDoorCycleOverlay : ConditionalTrait<WithProductionDoorCycleOverlayInfo>, INotifyDamageStateChanged
	{
		readonly Animation door;
		readonly ProductionDoorCycle[] cycles;

		public WithProductionDoorCycleOverlay(Actor self, WithProductionDoorCycleOverlayInfo info)
			: base(info)
		{
			cycles = self.TraitsImplementing<ProductionDoorCycle>().ToArray();
			var renderSprites = self.Trait<RenderSprites>();
			door = new Animation(self.World, renderSprites.GetImage(self));
			door.PlayFetchIndex(RenderSprites.NormalizeSequence(door, self.GetDamageState(), info.Sequence), Frame);
			var offset = self.Info.TraitInfo<BuildingInfo>().CenterOffset(self.World).Y + 512 + info.ZOffset;
			renderSprites.Add(new AnimationWithOffset(door, null, () => IsTraitDisabled, offset));
		}

		int Frame()
		{
			var length = door.CurrentSequence?.Length ?? 1;
			var open = 0;
			foreach (var c in cycles)
				if (!c.IsTraitDisabled && c.Openness > open)
					open = c.Openness;

			return System.Math.Min(length - 1, (length - 1) * open / 1024);
		}

		void INotifyDamageStateChanged.DamageStateChanged(Actor self, AttackInfo e)
		{
			if (door.CurrentSequence != null)
				door.ReplaceAnim(RenderSprites.NormalizeSequence(door, e.DamageState, door.CurrentSequence.Name));
		}
	}
}
