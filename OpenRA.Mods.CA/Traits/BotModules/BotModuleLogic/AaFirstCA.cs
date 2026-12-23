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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// AA-FIRST-01 (GAME2_AA_MONEY_TRACE_SONNET_01; row aa_first_01): which anti-air types S9 offers ahead of everything else. Pure. The role comes from the weapons,
	/// never from a type list. A dedicated anti-air type (<see cref="BaseBuilderQueueEvalCA.IsDedicatedAntiAir"/>) wins; with none buildable, the defences that can hit
	/// air at all. The offer ends once the owned count (standing plus in flight) of that class reaches the need.
	/// </summary>
	public static class AaFirstCA
	{
		/// <summary>Learned knob: up to how many anti-air defences are offered ahead of the other extras.</summary>
		public const string NeedKnob = "bb.aa_first_need";
		public const int PriorNeed = 2;
		public const int MinNeed = 1;
		public const int MaxNeed = 6;

		static readonly BitSet<TargetableType> AirTargets = new("Air");

		/// <summary>One armed defence type: its name, whether any weapon can hit air, and whether every weapon hits air only.</summary>
		public readonly record struct Defence(string Name, bool HitsAir, bool Dedicated);

		public static bool HitsAir(ActorInfo info) =>
			info.TraitInfos<ArmamentInfo>().Any(a => a.WeaponInfo != null && a.WeaponInfo.IsValidTarget(AirTargets));

		/// <summary>The names to offer first, ordinal order; empty when the owned count of the class reaches the need or nothing buildable hits air.</summary>
		public static string[] First(IReadOnlyList<Defence> buildable, int ownedDedicated, int ownedHitsAir, int need)
		{
			var dedicated = buildable.Any(d => d.Dedicated);
			if ((dedicated ? ownedDedicated : ownedHitsAir) >= need)
				return [];

			return buildable.Where(d => dedicated ? d.Dedicated : d.HitsAir).Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
		}
	}
}
