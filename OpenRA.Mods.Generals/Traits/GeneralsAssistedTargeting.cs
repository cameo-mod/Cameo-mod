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
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	public static class AssistRules
	{
		// retail makeAssistanceRequest: never itself, only its own kind of the same player, close enough to the one asking
		public static bool MayAsk(bool isItself, bool sameOwner, bool sameKind, long horizontalDistance, int range)
		{
			return !isItself && sameOwner && sameKind && horizontalDistance <= range;
		}
	}

	[Desc("Retail AssistedTargetingUpdate (the Patriot batteries). When this actor fires, every free actor of the same kind and owner within RequestRange",
		"fires one clip of its assist armament at the same target, out to that armament's longer range, with a beam from asker to helper and on to the target.")]
	public class GeneralsAssistedTargetingInfo : TraitInfo, Requires<AttackBaseInfo>
	{
		[Desc("Name of the armaments only used to help (no AttackBase lists it, so they never fire on their own).")]
		public readonly string Armament = "assist";

		[Desc("Retail RequestAssistRange 200.")]
		public readonly WDist RequestRange = new(6826);

		[Desc("Ticks a helper tries to get its clip off before it gives up.")]
		public readonly int GiveUpTicks = 100;

		[Desc("Color of the beam drawn from the asking unit to the helper and on to the target.")]
		public readonly Color BeamColor = Color.FromArgb(200, 120, 210, 255);
		[Desc("Ticks the beam stays on screen.")]
		public readonly int BeamTicks = 6;

		public override object Create(ActorInitializer init) { return new GeneralsAssistedTargeting(init.Self, this); }
	}

	public class GeneralsAssistedTargeting : INotifyCreated, INotifyAttack, ITick
	{
		readonly GeneralsAssistedTargetingInfo info;
		AttackBase[] attacks;
		Armament[] armaments;
		Turreted turret;
		IFacing facing;

		Actor victim;
		Armament firing;
		int shots;
		int waited;
		int quiet;

		public GeneralsAssistedTargeting(Actor self, GeneralsAssistedTargetingInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			attacks = self.TraitsImplementing<AttackBase>().ToArray();
			armaments = self.TraitsImplementing<Armament>().Where(a => a.Info.Name == info.Armament).ToArray();
			turret = self.TraitsImplementing<Turreted>().FirstOrDefault();
			facing = self.TraitOrDefault<IFacing>();
		}

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (a.Info.Name == info.Armament)
			{
				if (--shots <= 0)
					victim = null;

				return;
			}

			if (target.Type != TargetType.Actor || quiet > 0)
				return;

			quiet = 10;
			var enemy = target.Actor;
			foreach (var other in self.World.ActorsWithTrait<GeneralsAssistedTargeting>().ToList())
			{
				var helper = other.Actor;
				if (!helper.IsInWorld || helper.IsDead)
					continue;

				var distance = (helper.CenterPosition - self.CenterPosition).HorizontalLength;
				if (AssistRules.MayAsk(helper == self, helper.Owner == self.Owner, helper.Info.Name == self.Info.Name, distance, info.RequestRange.Length))
					other.Trait.Assist(helper, self, enemy);
			}
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void Assist(Actor self, Actor asker, Actor enemy)
		{
			// retail isFreeToAssist: able to attack and ready to fire
			if (victim != null || attacks.All(a => a.IsTraitDisabled || a.IsTraitPaused) || attacks.Any(a => a.IsAiming))
				return;

			var target = Target.FromActor(enemy);
			var arm = armaments.FirstOrDefault(a => !a.IsTraitDisabled && !a.IsTraitPaused && !a.IsReloading && a.Weapon.IsValidAgainst(target, self.World, self)
				&& target.IsInRange(self.CenterPosition, a.MaxRange()));
			if (arm == null)
				return;

			victim = enemy;
			firing = arm;
			shots = arm.Weapon.Burst;
			waited = 0;
			self.World.AddFrameEndTask(w =>
			{
				w.Add(new AssistBeam(asker.CenterPosition, self.CenterPosition, info.BeamColor, info.BeamTicks));
				w.Add(new AssistBeam(self.CenterPosition, enemy.CenterPosition, info.BeamColor, info.BeamTicks));
			});
		}

		void ITick.Tick(Actor self)
		{
			if (quiet > 0)
				quiet--;

			if (victim == null)
				return;

			if (victim.Disposed || victim.IsDead || !victim.IsInWorld || ++waited > info.GiveUpTicks)
			{
				victim = null;
				return;
			}

			var target = Target.FromActor(victim);
			turret?.FaceTarget(self, target);
			firing.CheckFire(self, facing, target);
		}
	}

	public sealed class AssistBeam : IEffect
	{
		readonly WPos from;
		readonly WPos to;
		readonly Color color;
		int ticks;

		public AssistBeam(WPos from, WPos to, Color color, int ticks)
		{
			this.from = from;
			this.to = to;
			this.color = color;
			this.ticks = ticks;
		}

		void IEffect.Tick(World world)
		{
			if (--ticks <= 0)
				world.AddFrameEndTask(w => w.Remove(this));
		}

		IEnumerable<IRenderable> IEffect.Render(WorldRenderer r)
		{
			if (r.World.FogObscures(from) && r.World.FogObscures(to))
				yield break;

			yield return new BeamRenderable(from, 0, to - from, BeamRenderableShape.Flat, new WDist(43), color);
		}
	}
}
