#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// A154 (2026-12-10; lead's go). Zero Hour SpecialPowerSpyDrone: InitiateAtLocationSound = SpyDroneCreate (SpecialPower.ini 329),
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
		public readonly string OrderName = null;

		[FieldLoader.Require]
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
