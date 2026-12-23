#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// TARGET-PRIO stage 2, slice S1 (design TARGET_PRIO_01..07 + 06_RULINGS_01). Every switch defaults to false (@classic keeps it);
	// the six generic personality blocks arm them in ai.yaml. Each has its own DEV ablation row (AblationIds.TargetPrio*).
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TARGET-PRIO (DEV row tp_combat_first). On: the attack-state focus candidates go through the TARGET-PRIO filter: " +
			"enemy combat units and defences in engagement range first, then high-value buildings (tech buildings included), then the rest. Off = every scanned enemy.")]
		public readonly bool TargetPrioCombatFirst = false;

		[Desc("TARGET-PRIO (DEV row tp_edps_kernel). On: a member's focus target is the candidate it damages most (effective DPS, then least overkill, " +
			"then nearest, then lowest id) instead of the squad's time-to-kill pick. With the allocator on it is the path for members outside the planned block.")]
		public readonly bool TargetPrioEdpsKernel = false;

		[Desc("TARGET-PRIO (DEV row tp_focus_all_squads). On: focus fire for every ground squad type in the attack state that has no " +
			"row of its own (Guerrilla, Harass, Stealth and Protection have theirs; air and naval come in slice S4). Off = Rush squads only.")]
		public readonly bool TargetPrioFocusAllSquads = false;

		[Desc("TARGET-PRIO (DEV row tp_alloc; needs TargetPrioCombatFirst). On: exact-kill group allocation (USER 2026-12-07): each seen target gets exactly " +
			"the members whose next volleys kill it, the rest go on to the next target; no spread, no overkill. Off = the per-member kernel.")]
		public readonly bool TargetPrioAllocator = false;

		[Desc("TARGET-PRIO TP-2 S1c (DEV row tp_alloc_subset; needs TargetPrioAllocator). On: the chosen target's kill set is refined by a bounded exact subset search " +
			"(at most 12 candidates that land no later than the greedy set, 4096 steps per plan, counted in the pair quota): least overkill, then the earlier last shot, " +
			"then fewer shooters; a tie keeps the greedy set. Off = greedy + trim.")]
		public readonly bool TargetPrioAllocSubset = false;

		[Desc("Prefer coverable targets within each priority group and minimize excess over all eligible volleys within the subset budget.")]
		public readonly bool TargetPrioLethalFirst = false;

		[Desc("TARGET-PRIO TP-2 S2 (f) (DEV row tp_quota_fair; needs TargetPrioAllocator). On: the pair quota charges the real planned pairs (true-up after the plan) " +
			"and the prep scans; a refused squad is carried in FIFO order (refusal tick, then squad sequence), the oldest one admitted on a later tick even over the quota, " +
			"at most one per tick. Off = the S1 quota.")]
		public readonly bool TargetPrioQuotaFair = false;

		[Desc("TARGET-PRIO TP-2 S2-LEDGER (DEV row tp_ledger; needs TargetPrioAllocator). On: a target's need is its shown health minus this bot's detected shots in flight " +
			"on it (actual shots only, on the target this module ordered) and minus other squads' reservations; a target that takes no damage from due shots twice is held. Off = the shown health.")]
		public readonly bool TargetPrioShotLedger = false;

		[Desc("TARGET-PRIO P0 part B (DEV row tp_secondary; needs TargetPrioAllocator). On: a shooter the exact-kill plan leaves free (no volley inside the plan horizon) is put on the best uncovered target it can reach inside " +
			"TargetPrioSecondaryHorizonTicks, without pushing that target past lethal (planned damage plus its volley within the target's remaining need, no margin), and only while the pair quota has room. Off = it keeps the state's own order.")]
		public readonly bool TargetPrioSecondary = false;

		[Desc("TARGET-PRIO P0 part B prior, learned (tp.sec_horizon_ticks): the longest wait in ticks (move-in, reload and flight) a free shooter's secondary volley may take. Clamped 10..300.")]
		public readonly int TargetPrioSecondaryHorizonTicks = 100;

		[Desc("TARGET-PRIO S1b (DEV row tp_focus_guerrilla). On: focus fire for Guerrilla squads in their hit state and in the harvester raid's strike, inside their own raid order " +
			"(harvesters and the squad's priority tags first, no combat-first filter). Off = their attack-move.")]
		public readonly bool TargetPrioFocusGuerrilla = false;

		[Desc("TARGET-PRIO S1b (DEV row tp_focus_harass). On: focus fire for Harass squads in the attack state and in the harvester " +
			"raid's strike, inside the raid order (harvesters and the squad's priority tags first, no combat-first filter). Off = their attack-move.")]
		public readonly bool TargetPrioFocusHarass = false;

		[Desc("TARGET-PRIO S1b (DEV row tp_focus_stealth). On: focus fire for Stealth squads once the strike is revealed or in strike distance: the strike " +
			"target first (just enough members to kill it), the rest on what is seen around it. The covert run-in is unchanged. Off = all on the strike target.")]
		public readonly bool TargetPrioFocusStealth = false;

		[Desc("TARGET-PRIO S1b (DEV row tp_focus_protection). On: focus fire for the ground members of Protection squads, armed attackers first " +
			"(the defence pick's rule), then the rest. Off = their attack-move.")]
		public readonly bool TargetPrioFocusProtection = false;

		[Desc("TARGET-PRIO: tp.alloc_margin prior, per mille of the need that a kill set must reach (learned; clamp 1000..1500).")]
		public readonly int TargetPrioAllocMarginPermille = 1000;

		[Desc("TARGET-PRIO: tp.alloc_horizon_ticks prior, H: a volley that lands later than this is not planned (learned; clamp 10..150).")]
		public readonly int TargetPrioAllocHorizonTicks = 40;

		[Desc("TARGET-PRIO: work quota per world tick per bot, in shooter-target pairs (06 section 7). A squad over the quota keeps its last plan.")]
		public readonly int TargetPrioPairQuota = 2000;

		[Desc("TARGET-PRIO TP-2 S2-LEDGER (row tp_ledger only): ledger work per pair unit of the quota above. A visit's ledger work (armament samples plus, per kept " +
			"target, one pass over the ledger's entries and reservations) is charged as ceil(work / this). Floor 1. Unused while the row is off.")]
		public readonly int TargetPrioLedgerCostDivisor = 8;
	}
}
