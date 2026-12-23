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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// POWER-TARGET-01 (SMART-B4, second half): when the enemy is seen to lean on defences that draw power, a ground attack squad picks his power plants
	/// before anything else. The weight is learned (target.power_weight_permille); 0 = never, which is the behaviour before this row.
	/// </summary>
	public static class PowerTargetCA
	{
		public const string WeightKnob = "target.power_weight_permille";

		// The learned multiplier acts on prior + Shift, so a prior of 0 can be learned upward: multiplier 1000 = 0, multiplier 2000 = 1000.
		public const int Shift = 1000;
		public const int MinWeight = 0;
		public const int MaxWeight = 4000;

		// A perf budget, not a behaviour number: the seen buildings are counted once per this many ticks.
		public const int RefreshTicks = 250;

		/// <summary>True when the seen value of power-drawing defences, times the weight, reaches the seen value of the power plants that feed them.</summary>
		public static bool Prefer(long poweredDefenceValue, long generatorValue, int weightPermille) =>
			weightPermille > 0 && poweredDefenceValue > 0 && generatorValue > 0
			&& poweredDefenceValue * weightPermille >= generatorValue * 1000L;

		/// <summary>The squads that walk into base defences. Air, naval, guard and harvester-raid squads keep their own lists.</summary>
		/// <summary>The power plants among the candidates, or all candidates when there is none. Never modifies the input.</summary>
		public static List<T> PlantsOnly<T>(List<T> candidates, Func<T, bool> isPlant)
		{
			List<T> plants = null;
			foreach (var candidate in candidates)
				if (isPlant(candidate))
					(plants ??= []).Add(candidate);

			return plants ?? candidates;
		}

		public static bool Applies(SquadCAType type) =>
			type is SquadCAType.Rush or SquadCAType.Guerrilla or SquadCAType.Artillery or SquadCAType.Support or SquadCAType.FireSupport;
	}
}
