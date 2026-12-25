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

using System;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour SpecialPowerSpyDrone: InitiateAtLocationSound = SpyDroneCreate (SpecialPower.ini 329),
	// SoundEffects.ini 855-865: Sounds vdr2crea vdr2creb, Control random, Volume 75, Type world player (at the target spot, heard by the owner).
	// The engine's SupportPower plays one LaunchSound or IncomingSound, not at the target, and INotifySupportPower.Activated does not carry the target.
	// Support power orders go to the player actor, so SupportPowerOrderMemory (on the Player) keeps the last one, and SoundAtSupportPowerTarget (on the
	// building) reads it at the end of the tick in which its power was activated.
	[Desc("On the Player actor: remembers the last order the player actor resolved (support power orders), its target and tick, for SoundAtSupportPowerTarget.")]
	public class SupportPowerOrderMemoryInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new SupportPowerOrderMemory(); }
	}

	public class SupportPowerOrderMemory : IResolveOrder
	{
		public string LastOrder { get; private set; }
		public Target LastTarget { get; private set; } = Target.Invalid;
		public int LastTick { get; private set; } = -10;

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.Target.Type == TargetType.Invalid)
				return;

			LastOrder = order.OrderString;
			LastTarget = order.Target;
			LastTick = self.World.WorldTick;
		}
	}

	[Desc("Plays one of Sounds at the target of the actor's support power when it is activated, to the owner only. OrderName is the support power's",
		"OrderName (an AllowMultiple key adds _<actor id>). Needs SupportPowerOrderMemory on the Player actor.")]
	public class SoundAtSupportPowerTargetInfo : TraitInfo
	{
		[FieldLoader.Require]
		[Desc("OrderName of the support power whose target the sound plays at.")]
		public readonly string OrderName = null;

		[FieldLoader.Require]
		[Desc("Clips played at the target, one chosen at random.")]
		public readonly string[] Sounds = Array.Empty<string>();

		public override object Create(ActorInitializer init) { return new SoundAtSupportPowerTarget(this); }
	}

	public class SoundAtSupportPowerTarget : INotifySupportPower
	{
		readonly SoundAtSupportPowerTargetInfo info;

		public SoundAtSupportPowerTarget(SoundAtSupportPowerTargetInfo info)
		{
			this.info = info;
		}

		void INotifySupportPower.Charged(Actor self) { }

		void INotifySupportPower.Activated(Actor self, string orderName)
		{
			var tick = self.World.WorldTick;
			var owner = self.Owner;
			self.World.AddFrameEndTask(w =>
			{
				var mem = owner.PlayerActor.TraitOrDefault<SupportPowerOrderMemory>();
				if (mem == null || mem.LastOrder == null || Math.Abs(mem.LastTick - tick) > 1)
					return;

				if (mem.LastOrder != info.OrderName && !mem.LastOrder.StartsWith(info.OrderName + "_", StringComparison.Ordinal))
					return;

				var clip = info.Sounds.RandomOrDefault(Game.CosmeticRandom);
				if (!string.IsNullOrEmpty(clip))
					Game.Sound.PlayToPlayer(SoundType.World, owner, clip, mem.LastTarget.CenterPosition);
			});
		}
	}
}
