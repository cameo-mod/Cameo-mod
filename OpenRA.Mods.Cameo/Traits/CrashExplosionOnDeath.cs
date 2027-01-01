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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[Desc("Fires a weapon at the actor's exact death position with a fully initialised",
		"WarheadArgs (including ImpactPosition), fixing the missing impact origin of",
		"engine WeaponInfo.Impact(target, firedBy) used by FallsToEarth.")]
	public class CrashExplosionOnDeathInfo : TraitInfo, IRulesetLoaded
	{
		[WeaponReference]
		[Desc("Weapon detonated at the actor's position when it dies. Leave empty to disable.")]
		public readonly string Explosion = null;

		public WeaponInfo ExplosionWeapon { get; private set; }

		public override object Create(ActorInitializer init) { return new CrashExplosionOnDeath(this); }

		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			if (string.IsNullOrEmpty(Explosion))
				return;

			if (!rules.Weapons.TryGetValue(Explosion.ToLowerInvariant(), out var weapon))
				throw new YamlException($"Weapons Ruleset does not contain an entry '{Explosion}'");

			ExplosionWeapon = weapon;
		}
	}

	public class CrashExplosionOnDeath : INotifyKilled
	{
		readonly CrashExplosionOnDeathInfo info;

		public CrashExplosionOnDeath(CrashExplosionOnDeathInfo info)
		{
			this.info = info;
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			var weapon = info.ExplosionWeapon;
			if (weapon == null || !self.IsInWorld)
				return;

			var pos = self.CenterPosition;
			var target = Target.FromPos(pos);
			var args = new WarheadArgs
			{
				Weapon = weapon,
				SourceActor = self,
				Source = pos,
				ImpactPosition = pos,
				ImpactOrientation = WRot.None,
				WeaponTarget = target
			};

			weapon.Impact(target, args);
		}
	}
}
