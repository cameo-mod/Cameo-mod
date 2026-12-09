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
	// INFANTRY-RUSH-01 (USER playtest 12-07: "no infantry rush"). The switch defaults to false (@classic keeps it); the six personalities arm it in ai.yaml.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("INFANTRY-RUSH-01 (release switch; the DEV row is ir_infantry_rush). On: one early infantry raid of the cheapest buildable armed infantry is formed inside the guerrilla squad authority, " +
			"asked of the unit builder before admission, held until the onset tick and package value, and sent at a seen or remembered enemy or an unexplored public start position. Off = as before.")]
		public readonly bool InfantryRush = false;

		[Desc("INFANTRY-RUSH-01: PRIOR of the learned onset tick (knob ir.onset_tick; the learned value is clamped to 600-4500).")]
		public readonly int InfantryRushOnsetTick = 1500;

		[Desc("INFANTRY-RUSH-01: PRIOR of the learned package value in credits (knob ir.package_value; clamped to 600-4000). The unit count is this value over the unit price, within 3-8.")]
		public readonly int InfantryRushPackageValue = 1000;

		[Desc("INFANTRY-RUSH-01: ticks before the onset the unit builder is asked (production time; a safety bound, not learned). Range 150-1800.")]
		public readonly int InfantryRushLeadTicks = 900;

		[Desc("INFANTRY-RUSH-01: ticks after the onset the squad may still form; a squad below its package is then released to the pool (a safety bound, not learned). Range 600-6000.")]
		public readonly int InfantryRushWindowTicks = 3000;
	}
}
