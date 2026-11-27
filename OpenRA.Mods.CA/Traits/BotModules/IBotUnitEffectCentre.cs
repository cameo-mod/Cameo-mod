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
	/// <summary>UNIT-EFFECT-01: the learned between-match centre C_t of an own unit type (designer 4-value rule: (G x F_own x E_eff x S_obs)^(1/4)), in per-mille; 1000 = neutral or unknown.
	/// Implemented on the player actor by a mod that owns the learned values (Cameo: UnitEffectKnobCentre, the LEARN-ALL-02 knob unit_effect.&lt;type&gt;). No provider = every centre is 1000.</summary>
	public interface IBotUnitEffectCentre
	{
		int CentrePermille(string personality, string unitType);
	}
}
