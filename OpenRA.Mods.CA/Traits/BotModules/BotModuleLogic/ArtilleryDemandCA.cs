#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// ARTILLERY-DEMAND-01: the rule facts of one weapon.
	public readonly struct ArtilleryWeaponCA
	{
		public readonly int Range;
		public readonly BitSet<TargetableType> Valid;
		public readonly BitSet<TargetableType> Invalid;

		/// <summary>Damage arrives besides the weapon's own warheads: a launched payload, or a warhead that fires another weapon.</summary>
		public readonly bool Indirect;
		public readonly IReadOnlyList<(int Damage, BitSet<TargetableType> Valid, BitSet<TargetableType> Invalid)> Warheads;

		public ArtilleryWeaponCA(int range, BitSet<TargetableType> valid, BitSet<TargetableType> invalid, bool indirect,
			params (int Damage, BitSet<TargetableType> Valid, BitSet<TargetableType> Invalid)[] warheads)
		{
			Range = range;
			Valid = valid;
			Invalid = invalid;
			Indirect = indirect;
			Warheads = warheads;
		}

		/// <summary>The weapon may fire at a target of these types and something lands on them: a warhead with positive damage that
		/// accepts them, or an indirect delivery. A zero-damage marker (a targeting dummy) and healing are no hit.</summary>
		public bool Hits(BitSet<TargetableType> target)
		{
			if (!Valid.Overlaps(target) || Invalid.Overlaps(target))
				return false;

			foreach (var warhead in Warheads)
				if (warhead.Damage > 0 && warhead.Valid.Overlaps(target) && !warhead.Invalid.Overlaps(target))
					return true;

			return Indirect;
		}
	}

	// ARTILLERY-DEMAND-01 (design: Fable, ARTILLERY_DEMAND_01_FABLE_01): the World-free rules.
	public static class ArtilleryDemandCA
	{
		/// <summary>What the army has to hit: a ground structure.</summary>
		public static readonly BitSet<TargetableType>[] StructureTargets = { new("Ground", "Structure", "Building") };

		/// <summary>What a defence has to hit to be a problem for a ground army: its infantry or its vehicles.</summary>
		public static readonly BitSet<TargetableType>[] ArmyTargets = { new("Ground", "Infantry"), new("Ground", "Vehicle") };

		/// <summary>A warhead class that delivers through another weapon (cluster, shrapnel, fragment, delayed charge).</summary>
		public static bool FiresAnotherWeapon(string warheadType) =>
			warheadType.StartsWith("Fire", StringComparison.Ordinal) || warheadType.Contains("Shrapnel", StringComparison.Ordinal)
				|| warheadType.StartsWith("AttachDelayedWeapon", StringComparison.Ordinal)
				|| warheadType.StartsWith("SpawnActorOrWeapon", StringComparison.Ordinal);

		/// <summary>The longest range among the weapons that hit at least one of the targets; 0 without one.</summary>
		public static int GroundRange(IEnumerable<ArtilleryWeaponCA> weapons, BitSet<TargetableType>[] targets)
		{
			var range = 0;
			foreach (var weapon in weapons)
			{
				if (weapon.Range <= range)
					continue;

				foreach (var target in targets)
					if (weapon.Hits(target))
					{
						range = weapon.Range;
						break;
					}
			}

			return range;
		}

		public const string ValueKnob = "artillery.value_per_defence_permille";
		public const string GainKnob = "artillery.demand_gain_pct";
		public const int PriorValuePermille = 1000; // one credit of artillery per credit of defence it has to answer
		public const int MinValuePermille = 250;
		public const int MaxValuePermille = 2000;
		public const int PriorGainPct = 100;
		public const int MaxGainPct = 200;

		/// <summary>The value-weighted mean of the longest ground weapon range of the army; 0 without one.</summary>
		public static int Reach(long rangeTimesValue, long value) => value <= 0 ? 0 : (int)(rangeTimesValue / value);

		/// <summary>The main target's defences in full plus the mean over the other enemy players.</summary>
		public static long Siege(long mainTarget, long others, int otherEnemies) => mainTarget + (otherEnemies > 0 ? others / otherEnemies : 0);

		/// <summary>The artillery value wanted. Safety clamp: never above half of the non-artillery army value, the escort comes first.</summary>
		public static long Target(long siege, int valuePermille, long escortValue) =>
			Math.Max(0, Math.Min(siege * valuePermille / 1000, escortValue / 2));

		/// <summary>Percent multiplier for a siege unit: 100 with no target or a met one, never below 100.</summary>
		public static int Term(long target, long owned, int gainPct, double matchup)
		{
			if (target <= 0 || owned >= target || gainPct <= 0)
				return 100;

			var boost = (double)gainPct * (target - owned) / target * Math.Max(0, matchup);
			return 100 + (int)Math.Clamp(boost, 0, MaxGainPct);
		}
	}
}
