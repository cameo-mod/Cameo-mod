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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ATTACK-BAR-LEARNED-01 (USER 2026-12-22; row wave_bar_learned): in a 1v1 the difficulty line's WAVE-MIN bars are the start value and one learned factor moves both of them.
	/// The factor is a permille of the tier bars. 750 is the prior: a Hard bot (12 units, 6000 value) starts at 9 units and 4500 value. It never goes below 500 or above 1250.
	/// Pure: no game-world access, no RNG, no static state.
	/// </summary>
	public static class WaveStartBar
	{
		/// <summary>The learned factor (tools/ai/learnables.yaml rank 494).</summary>
		public const string Knob = "wave.start_bar_permille";

		public const int Prior = 750;
		public const int Min = 500;
		public const int Max = 1250;

		/// <summary>The tier bars as written.</summary>
		public const int Plain = 1000;

		/// <summary>The fewest units the scaled unit bar asks for; a tier whose own bar is lower keeps its own bar.</summary>
		public const int MinUnits = 5;

		/// <summary>A 1v1: exactly one enemy player and no ally, counted over all players of the match.</summary>
		public static bool IsDuel(int enemies, int allies) => enemies == 1 && allies == 0;

		/// <summary>The scaled unit bar, rounded up. A tier without a unit bar (0, or not written) stays as it is.</summary>
		public static int Units(int tierUnits, int permille) =>
			tierUnits <= 0 ? tierUnits : Math.Max(Scale(tierUnits, permille), Math.Min(tierUnits, MinUnits));

		/// <summary>The scaled value bar, rounded up. A tier without a value bar (0, or not written) stays as it is.</summary>
		public static int Value(int tierValue, int permille) => tierValue <= 0 ? tierValue : Scale(tierValue, permille);

		/// <summary>True when the wave that left is at most half again as strong as the value bar, so its result says something about the bar.</summary>
		public static bool NearBar(long waveValue, int valueBar) => valueBar > 0 && waveValue > 0 && waveValue * 2 <= valueBar * 3L;

		static int Scale(int tier, int permille) => (int)(((long)tier * Math.Clamp(permille, Min, Max) + 999) / 1000);
	}
}
