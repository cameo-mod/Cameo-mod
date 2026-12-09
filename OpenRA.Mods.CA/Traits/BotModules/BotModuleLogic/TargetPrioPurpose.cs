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

using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TARGET-PRIO stage 2 S1b (USER 2026-12-08: focus fire for every squad): why a squad fights, which decides which of its seen
	/// targets come first. The allocator only removes spread and overkill INSIDE the purpose's order; it never changes the purpose.
	/// </summary>
	public enum TargetPrioPurpose : byte
	{
		/// <summary>An attack squad: the Line order of the combat-first filter (combat units and defences in range, high value, the rest).</summary>
		Main,

		/// <summary>A raid (Guerrilla, Harass, the harvester raid): harvesters and the squad's own priority tags first, then the rest; no combat-first filter.</summary>
		Harass,

		/// <summary>A defence squad (Protection): armed attackers first (the DEFENCE pick's rule), then the rest.</summary>
		Defence,

		/// <summary>A stealth strike: the strike target first, then the rest of what is seen around it.</summary>
		Strike
	}

	/// <summary>Pure group rules of the purposes (no world access).</summary>
	public static class TargetPrioPurposes
	{
		/// <summary>The purpose of a squad type. Air and naval squads get theirs in slice S4.</summary>
		public static TargetPrioPurpose Of(SquadCAType type)
		{
			return type switch
			{
				SquadCAType.Guerrilla or SquadCAType.Harass => TargetPrioPurpose.Harass,
				SquadCAType.Protection => TargetPrioPurpose.Defence,
				SquadCAType.Stealth => TargetPrioPurpose.Strike,
				_ => TargetPrioPurpose.Main
			};
		}

		/// <summary>
		/// Number of groups of a purpose. <paramref name="lineGroups"/> is the Main order's count (the Line order's length + 1 with the
		/// combat-first filter on, 1 with it off). Every other purpose has two: the preferred targets, then the rest.
		/// </summary>
		public static int GroupCount(TargetPrioPurpose purpose, int lineGroups)
		{
			return purpose == TargetPrioPurpose.Main ? lineGroups : 2;
		}

		/// <summary>
		/// The group of one candidate: for Main its Line group (<paramref name="lineGroup"/>), for every other purpose 0 when it is
		/// <paramref name="preferred"/> by that purpose's rule, else 1.
		/// </summary>
		public static int GroupOf(TargetPrioPurpose purpose, int lineGroup, bool preferred)
		{
			return purpose == TargetPrioPurpose.Main ? lineGroup : preferred ? 0 : 1;
		}

		/// <summary>The preferred rule of a purpose from the facts the caller reads off a seen actor (Main has none: it uses the Line group).</summary>
		public static bool Preferred(TargetPrioPurpose purpose, bool harvesterOrPriorityTag, bool armedUnit, bool isStrikeTarget)
		{
			return purpose switch
			{
				TargetPrioPurpose.Harass => harvesterOrPriorityTag,
				TargetPrioPurpose.Defence => armedUnit,
				TargetPrioPurpose.Strike => isStrikeTarget,
				_ => false
			};
		}
	}
}
