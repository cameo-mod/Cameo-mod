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

using OpenRA.GameRules;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Warheads
{
	[Desc("Apply damage based on the target's health. With the UnifiedBalanceTables world trait the damage follows the unified balance tables.")]
	public class HealthPercentageDamageWarhead : OpenRA.Mods.Common.Warheads.HealthPercentageDamageWarhead, IUnifiedWarhead
	{
		public int RawDamage(ActorInfo victim) => Util.ApplyPercentageModifiers(victim.TraitInfoOrDefault<HealthInfo>()?.HP ?? 0, [Damage]);
		public int SecondDamage(ActorInfo victim) => 0;

		public override WeaponTargetScore TargetingVersus(Actor victim, HitShape shape) =>
			UnifiedBalance.TargetingScore(victim, this, Versus, out var score) ? score : base.TargetingVersus(victim, shape);

		protected override int DamageVersus(Actor victim, HitShape shape, WarheadArgs args)
		{
			return UnifiedBalance.Versus(victim, Versus, args, out var versus) ? versus : base.DamageVersus(victim, shape, args);
		}

		protected override void InflictDamage(Actor victim, Actor firedBy, HitShape shape, WarheadArgs args)
		{
			if (!UnifiedBalance.IsOn(victim))
			{
				base.InflictDamage(victim, firedBy, shape, args);
				return;
			}

			var healthInfo = victim.Info.TraitInfo<HealthInfo>();
			var damage = Util.ApplyPercentageModifiers(healthInfo.HP, args.DamageModifiers.Append(Damage, DamageVersus(victim, shape, args)));
			damage = UnifiedBalance.Final(victim, firedBy, args, damage, this);
			victim.InflictDamage(firedBy, new Damage(damage, DamageTypes, GetProjectileType(args)));
		}
	}
}
