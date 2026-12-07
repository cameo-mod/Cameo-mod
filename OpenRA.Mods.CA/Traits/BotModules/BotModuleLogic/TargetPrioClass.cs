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
	/// <summary>TARGET-PRIO: what an observed enemy is to an attacking squad. Design TARGET_PRIO_01 section 3.1 with 04 E2 and 05 E2.</summary>
	public enum TargetClass
	{
		Combat,
		Defence,
		HighValue,
		Other
	}

	/// <summary>TARGET-PRIO: the own squad's role. Everything that is neither artillery nor a bomber is Line.</summary>
	public enum TargetOwnRole
	{
		Line,
		Artillery,
		Bomber
	}

	/// <summary>
	/// TARGET-PRIO TP-1: pure class table. No Actor, no World, no actor name. The caller passes facts it derived from the
	/// rules (traits, target tags, roles); this class only orders them. The class is per (enemy type, own reach set):
	/// <paramref name="canHitReach"/> comes from <see cref="TargetPrioReach.CanHit"/>.
	/// </summary>
	public static class TargetPrioClass
	{
		/// <summary>
		/// The tags that make a BUILDING high-value (04 E2). Tech buildings (USER 2026-12-07) have no tag in the shared tag
		/// map; they come from <see cref="TargetPrioRules.TechBuildings"/> and the caller ORs them in.
		/// </summary>
		public static readonly IReadOnlySet<string> HighValueTags = new HashSet<string>(StringComparer.Ordinal)
		{
			BotTargetTags.Superweapon,
			BotTargetTags.Conyard,
			BotTargetTags.Production,
			BotTargetTags.Refinery,
			BotTargetTags.Power
		};

		public static bool HasAnyTag(IReadOnlySet<string> typeTags, IReadOnlySet<string> wanted)
		{
			return typeTags != null && wanted != null && typeTags.Overlaps(wanted);
		}

		/// <summary>
		/// One class per enemy. Order of the tests:
		/// 1. a building that can hit the squad is Defence, also when it carries a high-value tag (it shoots back);
		/// 2. a building with a high-value tag is HighValue (05 E2 C1: buildings only, a mobile producer is not);
		/// 3. the defence tag or the defence role is Defence, also when it cannot hit this squad (04 E2);
		/// 4. an armed non-building that can hit the squad and is no harvester or builder is Combat (02 F2);
		/// 5. everything else is Other.
		/// </summary>
		public static TargetClass Classify(bool isBuilding, bool canHitReach, bool isHarvesterOrBuilder, bool hasHighValueTag, bool hasDefenceTagOrRole)
		{
			if (isBuilding && canHitReach)
				return TargetClass.Defence;

			if (isBuilding && hasHighValueTag)
				return TargetClass.HighValue;

			if (hasDefenceTagOrRole)
				return TargetClass.Defence;

			if (!isBuilding && canHitReach && !isHarvesterOrBuilder)
				return TargetClass.Combat;

			return TargetClass.Other;
		}

		/// <summary>Own role from the provider's role names (02 F3). No provider (null) = Line.</summary>
		public static TargetOwnRole OwnRole(IReadOnlySet<string> roles, string artilleryRole = "artillery", string bomberRole = "bomber")
		{
			if (roles == null)
				return TargetOwnRole.Line;

			if (roles.Contains(bomberRole))
				return TargetOwnRole.Bomber;

			return roles.Contains(artilleryRole) ? TargetOwnRole.Artillery : TargetOwnRole.Line;
		}

		/// <summary>
		/// The DEV report of 04 E2 and 05 E2 C2, as data. It never fails anything; it shows where the by-name raid list
		/// (HighValueTargetTypes) and the tag-derived class differ.
		/// </summary>
		public static void Report(
			IEnumerable<string> highValueNames,
			IReadOnlyDictionary<string, HashSet<string>> tagMap,
			Func<string, bool> isBuilding,
			IReadOnlySet<string> highValueTags,
			IReadOnlySet<string> techBuildings,
			List<string> listedWithoutTag,
			List<string> taggedBuildingNotListed,
			List<string> taggedNotBuilding)
		{
			var listed = new HashSet<string>(highValueNames, StringComparer.Ordinal);
			foreach (var name in listed)
				if (!techBuildings.Contains(name) && (!tagMap.TryGetValue(name, out var tags) || !HasAnyTag(tags, highValueTags) || !isBuilding(name)))
					listedWithoutTag.Add(name);

			foreach (var name in techBuildings)
				if (!listed.Contains(name))
					taggedBuildingNotListed.Add(name);

			foreach (var kv in tagMap)
			{
				if (!HasAnyTag(kv.Value, highValueTags))
					continue;

				if (!isBuilding(kv.Key))
					taggedNotBuilding.Add(kv.Key);
				else if (!listed.Contains(kv.Key))
					taggedBuildingNotListed.Add(kv.Key);
			}

			listedWithoutTag.Sort(StringComparer.Ordinal);
			taggedBuildingNotListed.Sort(StringComparer.Ordinal);
			taggedNotBuilding.Sort(StringComparer.Ordinal);
		}
	}
}
