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

using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Retail's Knife Attack button (Colonel Burton SECONDARY, AutoChooseSources NONE): walk up to an enemy or neutral man and stab him. No armament",
		"fires, so a hidden unit stays hidden, as retail's stealth only drops for the primary weapon.")]
	public class GeneralsKnifeAttackInfo : ConditionalTraitInfo, Requires<MobileInfo>
	{
		[WeaponReference]
		[FieldLoader.Require]
		[Desc("Weapon the stab hits the target with.")]
		public readonly string Weapon = null;

		[Desc("Distance from the target the unit stabs from.")]
		public readonly WDist Range = new(1536);

		[Desc("Retail PreAttackDelay 833 ms.")]
		public readonly int StabTicks = 21;

		[Desc("Relationships of the actors that can be stabbed.")]
		public readonly PlayerRelationship TargetRelationships = PlayerRelationship.Enemy | PlayerRelationship.Neutral;

		[Desc("Retail HeroUSAKnifeAttack.")]
		public readonly string[] Sounds = [];

		[VoiceReference]
		[Desc("Voice phrase played when the order is given.")]
		public readonly string Voice = "Attack";

		public override object Create(ActorInitializer init) { return new GeneralsKnifeAttack(this); }
	}

	public class GeneralsKnifeAttack : ConditionalTrait<GeneralsKnifeAttackInfo>, IResolveOrder, IOrderVoice
	{
		public const string KnifeOrder = "GeneralsKnifeAttack";

		public GeneralsKnifeAttack(GeneralsKnifeAttackInfo info)
			: base(info) { }

		public bool CanStab(Actor self, Actor target)
		{
			if (IsTraitDisabled || target == null || target == self || target.Disposed || target.IsDead || !target.IsInWorld)
				return false;

			return Info.TargetRelationships.HasRelationship(self.Owner.RelationshipWith(target.Owner))
				&& self.World.Map.Rules.Weapons[Info.Weapon.ToLowerInvariant()].IsValidAgainst(target, self);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != KnifeOrder || order.Target.Type != TargetType.Actor || !CanStab(self, order.Target.Actor))
				return;

			self.QueueActivity(order.Queued, new KnifeStab(this, order.Target));
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == KnifeOrder ? Info.Voice : null;
		}

		sealed class KnifeStab : Activity
		{
			readonly GeneralsKnifeAttack knife;
			readonly Target target;
			int progress;

			public KnifeStab(GeneralsKnifeAttack knife, in Target target)
			{
				this.knife = knife;
				this.target = target;
			}

			public override bool Tick(Actor self)
			{
				if (IsCanceling || target.Type != TargetType.Actor || !knife.CanStab(self, target.Actor))
					return true;

				if (!target.IsInRange(self.CenterPosition, knife.Info.Range))
				{
					progress = 0;
					QueueChild(self.Trait<Mobile>().MoveWithinRange(target, knife.Info.Range));
					return false;
				}

				if (++progress < knife.Info.StabTicks)
					return false;

				var sound = knife.Info.Sounds.RandomOrDefault(Game.CosmeticRandom);
				if (sound != null)
					Game.Sound.Play(SoundType.World, sound, self.CenterPosition);

				self.World.Map.Rules.Weapons[knife.Info.Weapon.ToLowerInvariant()].Impact(Target.FromActor(target.Actor), self);
				return true;
			}
		}
	}

	[Desc("The Knife Attack button: pick a man for the selected units (or the button's own) to stab.")]
	public sealed class GeneralsKnifeAttackPowerInfo : SupportPowerInfo, Requires<GeneralsKnifeAttackInfo>
	{
		public override object Create(ActorInitializer init) { return new GeneralsKnifeAttackPower(init.Self, this); }
	}

	public sealed class GeneralsKnifeAttackPower : SupportPower
	{
		readonly GeneralsKnifeAttackPowerInfo info;

		public GeneralsKnifeAttackPower(Actor self, GeneralsKnifeAttackPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			self.World.OrderGenerator = new GeneralsPickActor(self, order, manager, info.Cursor, info.BlockedCursor, GeneralsKnifeAttack.KnifeOrder,
				u => u.TraitsImplementing<GeneralsKnifeAttack>().Any(t => !t.IsTraitDisabled),
				(u, target) => u.Trait<GeneralsKnifeAttack>().CanStab(u, target));
		}
	}
}
