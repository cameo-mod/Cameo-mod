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
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Stock Generals PoisonedBehavior (GameLogic/Object/Behavior/PoisonedBehavior.cpp). A hit carrying one of",
		"PoisonDamageTypes poisons the actor: the damage that hit actually dealt (after armour, cpp 165) is taken again every Interval ticks until",
		"Duration ticks after the LAST poison hit (cpp 167). A new poison hit replaces the amount and restarts the duration, but does not push back a",
		"running tick (cpp 170-173). The first repeat lands Interval ticks after the hit. Repeats are unresistable (cpp 125): they carry RepeatDamageTypes",
		"only (no poison type, so they do not re-poison) and no Versus applies. Healing ends the poison (cpp 99, onHealing).",
		"Stock values: PoisonDamageInterval 100 ms = 3 ticks, PoisonDuration 3000 ms = 90 ticks.")]
	public class GeneralsPoisonedInfo : TraitInfo, Requires<IHealthInfo>
	{
		[Desc("Damage types that poison (the Generals POISON weapons carry one of them).")]
		public readonly BitSet<DamageType> PoisonDamageTypes = default;

		[Desc("Damage types of each repeat (for the death animation; stock keeps the poisoner's death type, cpp 175).")]
		public readonly BitSet<DamageType> RepeatDamageTypes = default;

		[Desc("Ticks between repeats (stock 100 ms).")]
		public readonly int Interval = 3;

		[Desc("Ticks the poison lasts after the last poison hit (stock 3000 ms).")]
		public readonly int Duration = 90;

		public override object Create(ActorInitializer init) { return new GeneralsPoisoned(this); }
	}

	public class GeneralsPoisoned : ITick, INotifyDamage
	{
		readonly GeneralsPoisonedInfo info;
		int amount, nextTick, stopTick = -1;
		IHealth health;

		public GeneralsPoisoned(GeneralsPoisonedInfo info)
		{
			this.info = info;
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (e.Damage.Value < 0)
			{
				stopTick = -1;   // healed: poison ends (cpp 99)
				return;
			}

			if (!e.Damage.DamageTypes.Overlaps(info.PoisonDamageTypes) || e.Damage.Value == 0)
				return;

			var now = self.World.WorldTick;
			amount = e.Damage.Value;
			nextTick = stopTick > now ? System.Math.Min(nextTick, now + info.Interval) : now + info.Interval;
			stopTick = now + info.Duration;
		}

		void ITick.Tick(Actor self)
		{
			var now = self.World.WorldTick;
			if (stopTick < 0)
				return;

			if (now >= stopTick)
			{
				stopTick = -1;
				return;
			}

			if (now >= nextTick && !self.IsDead)
			{
				nextTick = now + info.Interval;
				// Unresistable (cpp 125): through IHealth with ignoreModifiers, so no IDamageModifier (veterancy, hazmat, ...) scales a repeat.
				// Actor.InflictDamage would pass ignoreModifiers false (Actor.cs 499) and GeneralsHealth would apply them (GeneralsHealth.cs 147-162);
				// GeneralsHealth re-declares IHealth (GeneralsHealth.cs 38), so this call reaches its own InflictDamage.
				health ??= self.TraitOrDefault<IHealth>();
				health?.InflictDamage(self, self.World.WorldActor, new Damage(amount, info.RepeatDamageTypes), true);
			}
		}
	}
}
