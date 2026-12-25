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
using System.Linq;
using OpenRA.Activities;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Retail's Infantry General hacker's Disable Vehicle button (SpecialAbilityBlackLotusDisableVehicleHack): walk into range of an enemy or neutral",
		"vehicle, unpack and prepare, then fire the Black Lotus's disable beam at it. He starts again if the vehicle gets out of range first.")]
	public class GeneralsVehicleHackInfo : ConditionalTraitInfo, Requires<MobileInfo>
	{
		[WeaponReference]
		[FieldLoader.Require]
		[Desc("Weapon fired at the vehicle once the unit is ready.")]
		public readonly string Weapon = null;

		[Desc("Retail StartAbilityRange 150.")]
		public readonly WDist Range = new(5120);

		[Desc("Retail UnpackTime 2000 and PreparationTime 2000.")]
		public readonly int PrepareTicks = 100;

		[Desc("Relationships of the vehicles that can be hacked.")]
		public readonly PlayerRelationship TargetRelationships = PlayerRelationship.Enemy | PlayerRelationship.Neutral;

		[VoiceReference]
		[Desc("Voice phrase played when the order is given.")]
		public readonly string Voice = "Attack";

		public override object Create(ActorInitializer init) { return new GeneralsVehicleHack(this); }
	}

	public class GeneralsVehicleHack : ConditionalTrait<GeneralsVehicleHackInfo>, IResolveOrder, IOrderVoice
	{
		public const string HackOrder = "GeneralsVehicleHack";

		public GeneralsVehicleHack(GeneralsVehicleHackInfo info)
			: base(info) { }

		WeaponInfo Weapon(World world) => world.Map.Rules.Weapons[Info.Weapon.ToLowerInvariant()];

		public bool CanHack(Actor self, Actor target)
		{
			if (IsTraitDisabled || target == null || target == self || target.Disposed || target.IsDead || !target.IsInWorld)
				return false;

			return Info.TargetRelationships.HasRelationship(self.Owner.RelationshipWith(target.Owner))
				&& Weapon(self.World).IsValidAgainst(target, self);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != HackOrder || order.Target.Type != TargetType.Actor || !CanHack(self, order.Target.Actor))
				return;

			self.QueueActivity(order.Queued, new Hack(this, order.Target));
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == HackOrder ? Info.Voice : null;
		}

		// the weapon's own projectile, so the beam is drawn and its warheads land as they do for the Black Lotus
		void Fire(Actor self, Actor victim)
		{
			var weapon = Weapon(self.World);
			var facing = (victim.CenterPosition - self.CenterPosition).Yaw;
			var args = new ProjectileArgs
			{
				Weapon = weapon,
				Facing = facing,
				CurrentMuzzleFacing = () => facing,
				DamageModifiers = Array.Empty<int>(),
				InaccuracyModifiers = Array.Empty<int>(),
				RangeModifiers = Array.Empty<int>(),
				Source = self.CenterPosition,
				CurrentSource = () => self.CenterPosition,
				SourceActor = self,
				PassiveTarget = victim.CenterPosition,
				GuidedTarget = Target.FromActor(victim)
			};

			if (weapon.Report != null && weapon.Report.Length > 0)
				Game.Sound.Play(SoundType.World, weapon.Report.Random(self.World.SharedRandom), self.CenterPosition);

			var projectile = weapon.Projectile?.Create(args);
			if (projectile != null)
				self.World.AddFrameEndTask(w => w.Add(projectile));
		}

		sealed class Hack : Activity
		{
			readonly GeneralsVehicleHack hack;
			readonly Target target;
			int progress;

			public Hack(GeneralsVehicleHack hack, in Target target)
			{
				this.hack = hack;
				this.target = target;
			}

			public override bool Tick(Actor self)
			{
				if (IsCanceling || target.Type != TargetType.Actor || !hack.CanHack(self, target.Actor))
					return true;

				if (!target.IsInRange(self.CenterPosition, hack.Info.Range))
				{
					progress = 0;
					QueueChild(self.Trait<Mobile>().MoveWithinRange(target, hack.Info.Range));
					return false;
				}

				if (++progress < hack.Info.PrepareTicks)
					return false;

				hack.Fire(self, target.Actor);
				return true;
			}
		}
	}

	[Desc("The Disable Vehicle button: pick a vehicle and every selected hacker that can goes for it.")]
	public sealed class GeneralsVehicleHackPowerInfo : SupportPowerInfo, Requires<GeneralsVehicleHackInfo>
	{
		public override object Create(ActorInitializer init) { return new GeneralsVehicleHackPower(init.Self, this); }
	}

	public sealed class GeneralsVehicleHackPower : SupportPower
	{
		readonly GeneralsVehicleHackPowerInfo info;

		public GeneralsVehicleHackPower(Actor self, GeneralsVehicleHackPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			self.World.OrderGenerator = new GeneralsPickActor(self, order, manager, info.Cursor, info.BlockedCursor, GeneralsVehicleHack.HackOrder,
				u => u.TraitsImplementing<GeneralsVehicleHack>().Any(t => !t.IsTraitDisabled),
				(u, target) => u.Trait<GeneralsVehicleHack>().CanHack(u, target));
		}
	}
}
