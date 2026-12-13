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
	// RL_launch_gate (RCA_NO_WAVE_FRONTRUNNER_01 1674ae9a item 3). The switch defaults to false (@classic keeps it); the personalities arm it in ai.yaml
	// (arm-all rule). The three numbers are learned PRIORS read through IBotLearnedKnobs (registry rl.gate_*); only the clamps in
	// Squads/RaidLaunchGate.cs are fixed safety values.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("RL_launch_gate (release switch; the DEV row is raid_launch_gate). On: before a Guerrilla squad leaves Idle it compares its value with the remembered " +
			"threat along its lane and target region and with the remembered army of the enemy it raids; when it is outmatched it does not launch, the squad is " +
			"dissolved into the pool and no Guerrilla squad re-forms for the learned cooldown. Off = the old launch.")]
		public readonly bool RaidLaunchGate = false;

		[Desc("RL_launch_gate: PRIOR of the lane margin in permille (squad value >= margin x remembered lane + target threat; learned rl.gate_lane_margin_permille, clamped 250-4000).")]
		public readonly int RaidGateLaneMarginPermille = 1000;

		[Desc("RL_launch_gate: PRIOR of the army share in permille (squad value >= share x remembered enemy army; learned rl.gate_army_share_permille, clamped 0-2000).")]
		public readonly int RaidGateArmySharePermille = 500;

		[Desc("RL_launch_gate: PRIOR of the ticks no Guerrilla squad re-forms after a held launch (learned rl.gate_reform_cooldown_ticks, clamped 150-3000).")]
		public readonly int RaidGateReformCooldownTicks = 750;
	}
}
