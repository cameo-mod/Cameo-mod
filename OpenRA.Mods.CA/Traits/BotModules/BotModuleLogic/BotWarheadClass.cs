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
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>The family of one warhead TYPE (CENSUS-DUMMY-FILTER-01, design 03 section 2).</summary>
	public enum BotWarheadFamily
	{
		Damage,
		Effect,
		Visual,
		Dummy
	}

	/// <summary>
	/// CENSUS-DUMMY-FILTER-01 (design 03, rules K1-K3). Classifies every warhead TYPE into one family and
	/// decides whether a weapon counts toward the combat median (BotTargetModel.MedianWeaponRange):
	/// a weapon counts iff at least one of its warheads can affect an enemy.
	/// - Damage family: counts iff Damage &gt; 0 (an absent Damage is 0, so a heal, Damage &lt; 0, never counts).
	///   HealthPercentageDamage keeps its percentage in Damage (HealthPercentageDamageWarhead.cs:24).
	/// - Effect family: counts iff ValidRelationships includes Enemy. The engine default is Ally | Neutral | Enemy
	///   (engine Warhead.cs:36), so an absent ValidRelationships counts.
	/// - Visual and Dummy never count.
	/// Sub-weapons (Fire*, Detach*, Attach*) are NOT recursed into: a weapon counts on its own warheads only.
	/// An UNKNOWN type never counts, and a new type must be added to this table on purpose.
	/// The Python mirror is WARHEAD_FAMILY and warhead_counts in tools/balance/weapon_efficiency.py;
	/// WeaponWarheadClassTest pins both to the same table.
	/// Only the combat median reads this. BotWeaponModel still builds a model for every weapon.
	/// </summary>
	public static class BotWarheadClass
	{
		static readonly Dictionary<string, BotWarheadFamily> Table = new Dictionary<string, BotWarheadFamily>(StringComparer.Ordinal)
		{
			// Damage: counts iff Damage > 0.
			{ "AreaDamage", BotWarheadFamily.Damage },
			{ "AreaDamagePercentage", BotWarheadFamily.Damage },
			{ "SpreadDamage", BotWarheadFamily.Damage },
			{ "TargetDamage", BotWarheadFamily.Damage },
			{ "OpenToppedDamage", BotWarheadFamily.Damage },
			{ "DamagesConcrete", BotWarheadFamily.Damage },
			{ "AffectsIntegrity", BotWarheadFamily.Damage },
			{ "HealthPercentageDamage", BotWarheadFamily.Damage },
			{ "WarpDamage", BotWarheadFamily.Damage },
			{ "GeneralsAreaDamage", BotWarheadFamily.Damage },

			// Effect: counts iff ValidRelationships includes Enemy. Shrapnel, fragment, delayed and spawn effects count.
			// CreateTintedCells derives from DamageWarhead, but its DoImpact only raises cell levels and never applies Damage.
			{ "GrantExternalCondition", BotWarheadFamily.Effect },
			{ "ApplyPhysicalState", BotWarheadFamily.Effect },
			{ "SpawnActor", BotWarheadFamily.Effect },
			{ "SpawnActorInArea", BotWarheadFamily.Effect },
			{ "SpawnActorOrWeapon", BotWarheadFamily.Effect },
			{ "DetachDelayedWeapon", BotWarheadFamily.Effect },
			{ "AttachDelayedWeapon", BotWarheadFamily.Effect },
			{ "FireShrapnel", BotWarheadFamily.Effect },
			{ "FireFragment", BotWarheadFamily.Effect },
			{ "FireCluster", BotWarheadFamily.Effect },
			{ "FireRadius", BotWarheadFamily.Effect },
			{ "FireReverseRadius", BotWarheadFamily.Effect },
			{ "BackFireShrapnel", BotWarheadFamily.Effect },
			{ "RevealShroud", BotWarheadFamily.Effect },
			{ "DestroyResource", BotWarheadFamily.Effect },
			{ "CreateResource", BotWarheadFamily.Effect },
			{ "StealResource", BotWarheadFamily.Effect },
			{ "ChangeOwner", BotWarheadFamily.Effect },
			{ "ChangeOwnerToNeutral", BotWarheadFamily.Effect },
			{ "MindControl", BotWarheadFamily.Effect },
			{ "TriggerLayerWeapon", BotWarheadFamily.Effect },
			{ "CreateTintedCells", BotWarheadFamily.Effect },
			// GeneralsBunkerBust: its Damage is the class default, so the Damage rule would read 0.
			{ "GeneralsBunkerBust", BotWarheadFamily.Effect },
			{ "GeneralsChangeOwnerToNeutral", BotWarheadFamily.Effect },
			{ "GeneralsHistoricBonus", BotWarheadFamily.Effect },
			{ "PaintFaerieFire", BotWarheadFamily.Effect },

			// Visual: never counts.
			{ "CreateEffect", BotWarheadFamily.Visual },
			{ "LeaveSmudge", BotWarheadFamily.Visual },
			{ "SpawnSmokeParticle", BotWarheadFamily.Visual },
			{ "ShakeScreen", BotWarheadFamily.Visual },
			{ "GlowImpact", BotWarheadFamily.Visual },
			{ "HeatDistortion", BotWarheadFamily.Visual },
			{ "FlashTargetsInRadius", BotWarheadFamily.Visual },
			{ "FlashEffect", BotWarheadFamily.Visual },
			{ "ChronoFlashEffect", BotWarheadFamily.Visual },
			{ "NuclearFlashEffect", BotWarheadFamily.Visual },
			{ "Shockwave", BotWarheadFamily.Visual },
			{ "GeneralsGlowImpact", BotWarheadFamily.Visual },

			// Dummy: never counts.
			{ "Dummy", BotWarheadFamily.Dummy },
		};

		/// <summary>The warhead TYPE to family table. The parity test reads the same pairs from the Python mirror.</summary>
		public static IReadOnlyDictionary<string, BotWarheadFamily> Families => Table;

		/// <summary>Family of a warhead TYPE. False for an unknown or null type.</summary>
		public static bool TryFamily(string warheadType, out BotWarheadFamily family)
		{
			family = default;
			return warheadType != null && Table.TryGetValue(warheadType, out family);
		}

		/// <summary>CENSUS-DUMMY-FILTER-01 rule K1: true iff at least one warhead of this resolved weapon can affect an enemy.</summary>
		public static bool WeaponCounts(MiniYamlMirrorNode weapon)
		{
			foreach (var child in weapon.Children)
			{
				if (child.Key != "Warhead" && !child.Key.StartsWith("Warhead@", StringComparison.Ordinal))
					continue;
				if (!TryFamily(child.Value, out var family))
					continue;
				if (family == BotWarheadFamily.Damage && DamagesEnemy(child))
					return true;
				if (family == BotWarheadFamily.Effect && TargetsEnemy(child))
					return true;
			}

			return false;
		}

		static bool DamagesEnemy(MiniYamlMirrorNode warhead)
		{
			var raw = warhead.Get("Damage");
			if (raw == null)
				return false;
			var damage = BotFormula.PyFloat(raw);
			return damage.HasValue && damage.Value > 0;
		}

		static bool TargetsEnemy(MiniYamlMirrorNode warhead)
		{
			var raw = warhead.Get("ValidRelationships");
			if (raw == null)
				return true;
			foreach (var token in raw.Split(','))
				if (token.Trim() == "Enemy")
					return true;
			return false;
		}
	}
}
