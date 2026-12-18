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
	// CONSOLIDATE-02 squad pipeline (CONSOLIDATE_02_SQUAD_DESIGN.md 4). The master switch defaults to false: @classic and every block that does not set it run the old code.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("CONSOLIDATE-02 master switch (release; the DEV row is sq_pipeline_02, each rule has its own row). On: one army plan per seat (roles, one defend arbiter, one launcher " +
			"with the order phases Gather, Push, Engaged, Done). Off = the old squad code, unchanged.")]
		public readonly bool SquadPipeline02Enabled = false;

		[Desc("TRICKLE-FIX-01 (row sq_join_wave_min; needs SquadPipeline02Enabled): a follower's pre-push join wave forms only when the whole team's idle pool passes the tier " +
			"WAVE-MIN bars (units AND value). Off = the seat's own pool at the join floor, as before.")]
		public readonly bool TeamJoinWaveMinEnabled = false;

		[Desc("TRICKLE-FIX-01 (row sq_repool_close; needs SquadPipeline02Enabled): when a pushed order closes Done (done_spent or done_max_age), its Rush squads hand their units " +
			"back to the idle pool at once instead of attacking on alone. Off = the squads run out their own fight.")]
		public readonly bool TeamRepoolOnCloseEnabled = false;

		[Desc("TRICKLE-FIX-01 part 3 (row army_remnant; needs SquadPipeline02Enabled): a remnant of a pushed order advances only when its own strength passes the WAVE-MIN bars; below them it holds " +
			"where it is. Off = a remnant resumes the attack at any size, as before.")]
		public readonly bool TeamRemnantWaveMinEnabled = false;

		[Desc("TRICKLE-FIX-01 R16-01 (row tl_arrived_exact; needs the one launcher and TeamLeadJoinMerge): a squad's arrived value at the rally is the value of the units that stand there, " +
			"not pro rata by count. Off = pro rata, as before.")]
		public readonly bool TeamArrivedExact = false;

		[Desc("TRICKLE-FIX-01 R16-02 (row tl_timeout_engage; needs the one launcher): the bar-timeout push also waits for the engage line; a blob still below it regroups instead of " +
			"attacking. Off = the timeout pushes on the bars alone.")]
		public readonly bool TeamTimeoutEngage = false;

		[Desc("CONSOLIDATE-02: the army plan runs at most once per this many ticks per bot (Step 1 roles).")]
		public readonly int ArmyPlanTicks = 100;

		[Desc("CONSOLIDATE-02 Q3 defend arbiter: an own-asset answer (P0/P1) takes units until their value is this percent of the attack the defence there does not cover. Range 100-400.")]
		public readonly int ArbiterDefendMarginPercent = 150;

		[Desc("CONSOLIDATE-02 Q3 defend arbiter: an attacker the bot cannot see is answered by at most this many pool units (nearest first) when no home guard stands yet, instead of the whole pool. Range 0-12.")]
		public readonly int ArbiterBlindDraftUnits = 3;

		[Desc("CONSOLIDATE-02 Q4 order phases: a pushed order is Done at the latest this many ticks after its push (its squads finish their fights, the next order gathers). Range 1500-30000.")]
		public readonly int ArmyEngagedMaxTicks = 6000;

		[Desc("CONSOLIDATE-02 Q4b: a persistent order that holds its push below the bar (it never dissolves at TeamLeadPushBarMaxTicks) is closed this many ticks after its first hold, never earlier than TeamLeadPushBarMaxTicks and at most 30000; its squads go back to the pool.")]
		public readonly int ArmyGatherMaxTicks = 9000;

		[Desc("CONSOLIDATE-02 Q4 (Opus D4): a stalemate-breaker signal on the team board feeds the leader's all-in trigger for this many ticks. Range 100-6000.")]
		public readonly int ArmyStalemateSignalTicks = 1500;

		[Desc("CONSOLIDATE-02 Q8 (row sq_all_in_late; Opus ruling: the decisive gate is tick 30000): from this tick every team order is an all-in order (once, no steps), but only while the Q4 stagnation signal (no-kill clock, ArmyStalemateSignalTicks) also holds: a fixed tick is only a stagnation fallback (ALLIN-TRIGGER-01, Opus ruling). 0 = off.")]
		public readonly int ArmyAllInLateTick = 24000;

		[Desc("CONSOLIDATE-02 Q8 (row sq_hunt_one_cell): the team's one hunt cell is kept this long (ticks) unless a bot of the team sees it first; then the next asker picks a new one. Range 300-9000.")]
		public readonly int ArmyHuntCellHoldTicks = 2250;
	}
}
