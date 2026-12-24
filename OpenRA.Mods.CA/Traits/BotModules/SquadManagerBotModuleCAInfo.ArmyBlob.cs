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
	// ARMY-BLOB-01 (F1, USER 12-09 "please fix everything"). The switches default to false (@classic keeps them); the personalities arm them in ai.yaml.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("ARMY-BLOB-01 F1a (release switch; the DEV row is tl_civilian_last). On: the team order target is a garrisoned civilian building only when the pick finds no other " +
			"observed enemy target (army, production, expansion), or when that building blocks the push: it sits within TeamLeadCivilianBlockCells of the line from home to the target. " +
			"Off = a garrisoned civilian is picked like any enemy building.")]
		public readonly bool TeamLeadCivilianLast = false;

		[Desc("ARMY-BLOB-01 F1a: a garrisoned civilian building within this many cells of the push line blocks the push and is the target first (its garrison's reach plus a margin; 2-15).")]
		public readonly int TeamLeadCivilianBlockCells = 7;

		[Desc("ARMY-BLOB-01 F1b (release switch; the DEV row is tl_push_progress). On: a new team order rally inside the allied base (within TeamLeadRallyBaseClearCells of an " +
			"allied building) moves toward the target until it is clear of the base (at most TeamLeadRallyBaseMaxPercent of the way); a pushed persistent order whose blob neither " +
			"advanced TeamLeadPushStepCells nor fought for TeamLeadPushStallTicks closes (done_stalled) and the leader re-plans. Off = as before.")]
		public readonly bool TeamLeadPushProgress = false;

		[Desc("ARMY-BLOB-01 F1b: a rally within this many cells of an allied building is inside the base.")]
		public readonly int TeamLeadRallyBaseClearCells = 10;

		[Desc("ARMY-BLOB-01 F1b: the moved rally lies at most this percent of the way from the old rally to the target.")]
		public readonly int TeamLeadRallyBaseMaxPercent = 50;

		[Desc("ARMY-BLOB-01 F1b: a pushed blob that neither advances nor fights for this many ticks is stalled (0 = never). Seed value; the learned value replaces it when the learner lands.")]
		public readonly int TeamLeadPushStallTicks = 1500;

		[Desc("ARMY-BLOB-01 F1b: the advance toward the target, in cells, that counts as progress.")]
		public readonly int TeamLeadPushStepCells = 3;

		[Desc("ARMY-BLOB-01 F1c (release switch; the DEV row is tl_blob_all). On: before the team order pushes, a quiet home guard sends every joinable unit above the guard floor " +
			"(needs sq_guard_floor; without the floor the ordinary share stays), and a guerrilla squad with no job (idle with no target for TeamLeadRaiderIdleTicks) joins the " +
			"gathering order at any time, within TeamLeadRaiderBlobPercent of the seat's guerrilla units. New, marching and harass squads and pressure plays keep their job. " +
			"Off = the guard lends its share and raiders join only after the late start.")]
		public readonly bool TeamLeadBlobAll = false;

		[Desc("ARMY-BLOB-01 F1c: a guerrilla squad idle with no target for this many ticks has no job and may join the gathering blob (learned prior; 75-3000: the floor keeps a new squad from being taken before its first own pick).")]
		public readonly int TeamLeadRaiderIdleTicks = 250;

		[Desc("ARMY-BLOB-01 F1c: the share (percent) of the seat's guerrilla units that may gather with the blob; the rest keep raiding (learned prior; 0-100).")]
		public readonly int TeamLeadRaiderBlobPercent = 50;

		[Desc("ARMY-BLOB-01 F1d (release switch; the DEV row is tl_engage_line). On: a due team push is held while the arrived blob value is below the engage line " +
			"(learned army.engage_line_permille, the S11 EngageQuote knob, prior 1100 + 20 (r + 1) from the tier, the F6d contest line; Hard 1220) times the enemy the seat observes at the target (seen now within TeamLeadEngageScanCells, " +
			"or the merged threat grid there, whichever is larger). An all-in order never waits; the push bar timeout still pushes a blob that passes WAVE-MIN. Off = as before.")]
		public readonly bool TeamLeadEngageLine = false;

		[Desc("ARMY-BLOB-01 F1d: the radius around the order target, in cells, in which seen enemy armed actors count as the enemy the blob will meet.")]
		public readonly int TeamLeadEngageScanCells = 12;

		[Desc("ARMY-BLOB-01 F1e E2 (release switch; the DEV row is wave_bar_value_aware; needs WAVE-MIN). On: the WAVE-MIN unit bar is ceil(value bar / mean value of the seat's eligible " +
			"combat roster) when those combat units carry the value bar on their own, never below the learned floor (wave.min_units_floor, clamped to the tier bar) and never above the " +
			"tier unit bar: a heavy roster launches with fewer heads, a light one keeps the tier bar, a support unit never makes a wave ready. The bar is frozen for each team order " +
			"(launch, push bar and bar-timeout push read the same bar). The value bar is unchanged. Off = the tier unit bar.")]
		public readonly bool WaveBarValueAware = false;

		[Desc("ARMY-BLOB-01 F1e E2: the prior of the learned floor of the value-aware unit bar (3-12; never above the seat's tier unit bar).")]
		public readonly int WaveBarMinUnitsFloor = 6;

		[Desc("ATTACK-BAR-LEARNED-01 (release switch; the DEV row is wave_bar_learned; needs WAVE-MIN). On: in a 1v1 (one enemy, no ally) the difficulty line's WAVE-MIN bars are the " +
			"start value, and a learned factor (wave.start_bar_permille) scales the unit and the value bar together. The unit bar never drops below 5 (or the tier bar, if lower). " +
			"The learned unit floor wave.min_units_floor does not act there. Team games keep the difficulty line. Off = the difficulty line everywhere.")]
		public readonly bool WaveBarLearned = false;

		[Desc("ATTACK-BAR-LEARNED-01: the prior of the learned factor, in permille of the difficulty line's bars (500-1250).")]
		public readonly int WaveStartBarPermille = WaveStartBar.Prior;

		[Desc("ARMY-BLOB-01 F1e E2: a unit counts in the eligible combat roster only with at least this share (percent) of its hit points.")]
		public readonly int WaveBarHealthyPct = 50;

		[Desc("ARMY-BLOB-01 F1e E1 (release switch; the DEV row is tl_contest_target; needs the team leader and a contest-target provider, crawl_contest). On: the leader's order-target " +
			"pick takes a published contest target (an enemy-settled field the crawl outmatches) after the focus tier and before the nearest seen enemy, re-checked on the seat's own " +
			"numbers: the ready blob value at publish (the committed value at a rally promotion) against the larger of the enemy it observes at the field cell and the planner's " +
			"observed strength, at the shared engage line (army.engage_line_permille). Stale, superseded or below-line targets are skipped; an all-in order and an active home defence " +
			"never take one. Off = the pick as before.")]
		public readonly bool TeamLeadContestTarget = false;

		[Desc("ARMY-BLOB-01 F1e E1: a contest target older than this many ticks is stale and never taken (the provider's own window is two re-plan periods, 500 at the default 250).")]
		public readonly int TeamLeadContestFreshTicks = 500;
	}
}
