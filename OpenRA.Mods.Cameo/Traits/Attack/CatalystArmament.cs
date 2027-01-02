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

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[Desc("Armament that can fire a charged overhead attack at the locked target even when",
		"the target's only HitShape TargetableOffsets lie farther from its CenterPosition",
		"than the weapon range.")]
	public class CatalystArmamentInfo : ArmamentInfo
	{
		public override object Create(ActorInitializer init) { return new CatalystArmament(init.Self, this); }
	}

	public class CatalystArmament : Armament
	{
		public CatalystArmament(Actor self, CatalystArmamentInfo info)
			: base(self, info) { }

		protected override bool CanFire(Actor self, in Target target)
		{
			if (base.CanFire(self, target))
				return true;

			// Eccentric HitShape TargetableOffsets can sit farther from CenterPosition than the
			// weapon range even while the aircraft hovers directly over the target center.
			// Allow the shot only when the charged aircraft is centered over the locked target.
			if (IsReloading || IsTraitPaused)
				return false;

			if (Turret != null && !Turret.HasAchievedDesiredFacing)
				return false;

			if (Weapon.MinRange != WDist.Zero && target.IsInRange(self.CenterPosition, Weapon.MinRange))
				return false;

			if (!Weapon.IsValidAgainst(target, self.World, self))
				return false;

			var charged = self.TraitOrDefault<AttackAircraftCharged>();
			return charged != null && charged.CanFireOverhead(self, target);
		}
	}
}
