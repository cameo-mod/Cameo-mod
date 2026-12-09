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
	// TANK-SNEAK-01 (USER 12-08). The switch defaults to false (@classic keeps it); the personalities arm it in ai.yaml with the PressureDirector it needs.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TANK-SNEAK-01 (release switch; the DEV row is ts_tank_sneak). On, with PressureDirector: once per game a group of about TankSneakBudget credits of tanks is built as soon as a tank is buildable " +
			"and sent along the map-edge ring, away from what the seat sees or remembers of the enemy, to the enemy backline to kill harvesters. The budget is a grant of the shared military allocation.")]
		public readonly bool TankSneak = false;

		[Desc("TANK-SNEAK-01: PRIOR of the tank group value in credits (learned, knob ts.budget; clamped 1200-4000). A prior, not a cap of the grant.")]
		public readonly int TankSneakBudget = 2000;

		[Desc("TANK-SNEAK-01: PRIOR of the ticks between the group being complete and its departure (learned, knob ts.launch_delay; clamped 0-900).")]
		public readonly int TankSneakLaunchDelayTicks = 150;

		[Desc("TANK-SNEAK-01: PRIOR of the percent of its start value the group may lose before it turns back (learned, knob ts.abort_ratio; clamped 10-80).")]
		public readonly int TankSneakAbortRatioPct = 40;

		[Desc("TANK-SNEAK-01: the group turns back when the threat it sees near it exceeds this percent of what it has left (safety bound, not learned; 100-600).")]
		public readonly int TankSneakEnemySeenPct = 250;

		[Desc("TANK-SNEAK-01: the cheapest buildable armed vehicle that counts as a tank, in credits (safety bound, not learned).")]
		public readonly int TankSneakMinTankCost = 500;

		[Desc("TANK-SNEAK-01: ticks the group may take to form before the play expires (safety bound, not learned).")]
		public readonly int TankSneakFormTimeoutTicks = 3000;

		[Desc("TANK-SNEAK-01: ticks the group may hunt at the enemy backline before it ends (safety bound, not learned).")]
		public readonly int TankSneakHuntTicks = 2400;

		[Desc("TANK-SNEAK-01: cells from the map edge of the sneak ring (safety bound, not learned).")]
		public readonly int TankSneakRingInset = 3;

		[Desc("TANK-SNEAK-01: cells between two anchors of the sneak ring (safety bound, not learned).")]
		public readonly int TankSneakRingStep = 8;

		[Desc("TANK-SNEAK-01: an anchor counts as reached within this many cells (safety bound, not learned).")]
		public readonly int TankSneakArriveCells = 7;

		[Desc("TANK-SNEAK-01: ticks a leg may take before its anchor is skipped (safety bound, not learned).")]
		public readonly int TankSneakLegTimeoutTicks = 450;

		[Desc("TANK-SNEAK-01: the payoff value of a SEEN harvester kill, credits (a DEV payoff estimate, not a decision input).")]
		public readonly int TankSneakHarvesterValue = 1400;

		[Desc("TANK-SNEAK-01: the payoff value of a SEEN refinery kill, credits (a DEV payoff estimate, not a decision input).")]
		public readonly int TankSneakRefineryValue = 2000;
	}
}
