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
using OpenRA.GameRules;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Warheads
{
	[Desc("SpreadDamage with shield-clean Catalyst Blast handling: an active Shielded energy",
		"shield absorbs the hit up to its remaining strength (including falloff, versus, unified",
		"balance and actor/player damage modifiers). If the effective hit exceeds the shield,",
		"the shield is drained to zero and the exact remaining damage is applied to the hull",
		"as a single shield-overflow hit, so ArmorPlating and other downstream layers still",
		"apply. Inactive shields, Iron Curtain, Force Shield, invulnerability and unshielded",
		"damage keep the standard modifier-respecting SpreadDamage behaviour.")]
	public class CatalystBlastWarhead : SpreadDamageWarhead
	{
		protected override void InflictDamage(Actor victim, Actor firedBy, HitShape shape, WarheadArgs args)
		{
			var shield = victim.TraitOrDefault<Shielded>();
			if (shield == null || shield.IsTraitDisabled || shield.IsTraitPaused || shield.Strength <= 0
				|| (!shield.Info.IgnoreShieldDamageTypes.IsEmpty && DamageTypes.Overlaps(shield.Info.IgnoreShieldDamageTypes)))
			{
				base.InflictDamage(victim, firedBy, shape, args);
				return;
			}

			var damage = Util.ApplyPercentageModifiers(Damage, args.DamageModifiers.Append(DamageVersus(victim, shape, args)));
			if (UnifiedBalance.IsOn(victim))
				damage = UnifiedBalance.Final(victim, firedBy, args, damage, this);

			if (damage <= 0)
				return;

			// Replicate Health.InflictDamage's IDamageModifier pass without Shielded's 1%
			// passthrough (Shielded itself restores the real amount from that 1%).
			var sample = new Damage(damage, DamageTypes, GetProjectileType(args));
			decimal factor = 1m;
			foreach (var modifier in victim.TraitsImplementing<IDamageModifier>())
			{
				if (modifier is Shielded)
					continue;

				var value = modifier.GetDamageModifier(firedBy, sample);
				if (value != 100)
					factor *= value / 100m;
			}

			var playerActor = victim.Owner?.PlayerActor;
			if (playerActor != null)
			{
				foreach (var modifier in playerActor.TraitsImplementing<IDamageModifier>())
				{
					var value = modifier.GetDamageModifier(firedBy, sample);
					if (value != 100)
						factor *= value / 100m;
				}
			}

			var effective = (int)(damage * factor);
			if (effective <= 0)
				return;

			if (effective <= shield.Strength)
			{
				// The whole blast fits inside the active shield; the normal Shielded path
				// absorbs it with no hull overflow.
				base.InflictDamage(victim, firedBy, shape, args);
				return;
			}

			// The blast exceeds the shield. Snapshot the shield strength, then let the
			// normal capped shield-absorbing hit run so Shielded.Damaged sets its
			// DamageRegenDelay, fires shield-hit visuals and restores the 1% passthrough
			// with zero hull loss. Flooring the raw hit guarantees Shielded.Damaged's
			// excessDamage stays <= 0 (no bubble overflow). Clear any sub-100 rounding
			// remainder, then inflict the exact remaining effective damage on the hull as
			// a single shield-overflow hit. Effective already includes falloff, versus,
			// UnifiedBalance and every non-Shielded damage modifier, so the overflow
			// bypasses IDamageModifier (no double modifiers) and carries the
			// ShieldOverflow record so ArmorPlating absorbs it point for point before
			// Health. Iron Curtain/Force Shield/invulnerability zeroed effective above
			// and returned before touching the shield.
			var shieldStrength = shield.Strength;
			var cappedDamage = factor > 0m
				? (int)Math.Min(int.MaxValue, Math.Floor(shieldStrength / factor))
				: 0;
			if (cappedDamage > 0)
				victim.InflictDamage(firedBy, new Damage(cappedDamage, DamageTypes, GetProjectileType(args)));

			if (!victim.Disposed && shield.Strength > 0)
				shield.Regenerate(victim, -shield.Strength);

			var overflow = effective - shieldStrength;
			if (!victim.Disposed && !victim.IsDead && overflow > 0 && !shield.Info.BlockExcessDamage)
			{
				var health = victim.TraitOrDefault<IHealth>();
				if (health != null)
				{
					var overflowRecord = new DamageRecord(null, true);
					health.InflictDamage(victim, firedBy,
						new Damage(overflow, DamageTypes, GetProjectileType(args), overflowRecord), true);
				}
			}
		}
	}
}
