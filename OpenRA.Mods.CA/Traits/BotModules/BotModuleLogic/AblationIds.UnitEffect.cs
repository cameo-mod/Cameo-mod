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
	// UNIT-EFFECT-01 row (design p0/unit_effect/UNIT_EFFECT_01_DESIGN.md 4b66333a section 7).
	public static partial class AblationIds
	{
		// ub_unit_effect: the roll fraction of a scored unit type x the learned centre x the in-match effectiveness factor (damage value per exposed cost, decayed). Row off = the yaml fraction, as before.
		public const string UbUnitEffect = "ub_unit_effect";
	}
}
