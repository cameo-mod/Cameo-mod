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

		[Desc("TARGET-PRIO (DEV row tp_focus_all_squads). On: focus fire for every ground squad type in the attack state except raids " +
			"(Guerrilla, Harass), Stealth and Protection. Off = Rush squads only.")]
		public readonly bool TargetPrioFocusAllSquads = false;

		[Desc("TARGET-PRIO (DEV row tp_alloc; needs TargetPrioCombatFirst). On: exact-kill group allocation (USER 2026-12-07): each seen target gets exactly " +
			"the members whose next volleys kill it, the rest go on to the next target; no spread, no overkill. Off = the per-member kernel.")]
		public readonly bool TargetPrioAllocator = false;

		[Desc("TARGET-PRIO: tp.alloc_margin prior, per mille of the need that a kill set must reach (learned; clamp 1000..1500).")]
		public readonly int TargetPrioAllocMarginPermille = 1000;

		[Desc("TARGET-PRIO: tp.alloc_horizon_ticks prior, H: a volley that lands later than this is not planned (learned; clamp 10..150).")]
		public readonly int TargetPrioAllocHorizonTicks = 40;

		[Desc("TARGET-PRIO: work quota per world tick per bot, in shooter-target pairs (06 section 7). A squad over the quota keeps its last plan.")]
		public readonly int TargetPrioPairQuota = 2000;
	}
}
