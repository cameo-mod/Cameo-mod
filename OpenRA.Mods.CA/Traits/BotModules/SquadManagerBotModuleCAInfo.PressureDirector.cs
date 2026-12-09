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
	// PRESSURE-02 D0b (USER 12-08/12-09). The switch defaults to false (@classic keeps it); the personalities arm it in ai.yaml with the plays.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("PRESSURE-02 (release switch; the DEV row is pd_director). On: one director owns the early-pressure budget of the seat and a registry of plays (tank sneak, ...). " +
			"The budget is one share of the shared military allocation (protection, main wave, pressure). Off = the plays run exactly as before.")]
		public readonly bool PressureDirector = false;

		[Desc("PRESSURE-02: PRIOR of the share of the army value the shared allocation may give to early pressure (learned; clamped 5-60).")]
		public readonly int PressureBudgetPct = 25;

		[Desc("PRESSURE-02: PRIOR of the pressure budget floor in credits (learned, must stay above 0 so the opening funds the first play; clamped 500-4000).")]
		public readonly int PressureBudgetFloor = 2000;

		[Desc("PRESSURE-02: cap of the pressure budget in credits (a safety bound, not learned).")]
		public readonly int PressureBudgetCap = 6000;

		[Desc("PRESSURE-02: PRIOR of the share of the army value the shared allocation keeps for the main wave (learned; clamped 20-80).")]
		public readonly int PressureMainReservePct = 50;

		[Desc("PRESSURE-02: ticks between two director scans (a safety bound, not learned). Range 10-100.")]
		public readonly int PressureScanTicks = 25;
	}
}
