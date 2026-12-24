#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// ATTACK-BAR-LEARNED-01 row. Owner: Workhorse.
	public static partial class AblationIds
	{
		// Ablated = the WAVE-MIN bars of a 1v1 are the difficulty line's bars, and the learned unit floor (wave.min_units_floor) acts there again.
		public const string WaveBarLearned = "wave_bar_learned";
	}
}
