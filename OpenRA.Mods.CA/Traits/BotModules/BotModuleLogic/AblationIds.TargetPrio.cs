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
	// TARGET-PRIO (design TARGET_PRIO_01..07). TP-1 (Fable) registered the first four ids; stage 2 slice S1 (Workhorse) reads them in the
	// ground attack state (SquadManagerBotModuleCA.TargetPrio.cs) and adds tp_alloc.
	public static partial class AblationIds
	{
		// Off = no filter: every scanned enemy is a focus candidate (S1 reads it in the attack-state focus; the Visible tier is TP-2's).
		public const string TargetPrioCombatFirst = "tp_combat_first";

		// Off = artillery and bombers use the Line order; the bomber draw is today's uniform draw over the whole list.
		public const string TargetPrioRoleExceptions = "tp_role_exceptions";

		// Off = the old time-to-kill focus pick.
		public const string TargetPrioEdpsKernel = "tp_edps_kernel";

		// Off = focus fire for Rush squads only.
		public const string TargetPrioFocusAllSquads = "tp_focus_all_squads";

		// Off = no exact-kill allocation: the per-member kernel (06 section 8; needs tp_combat_first).
		public const string TargetPrioAllocator = "tp_alloc";

		// CYCLING-COUNTER-01 only runs inside the ground allocator.
		public const string CyclingCounter = "cycling_counter";

		// TP-2 S1c (needs tp_alloc): off = greedy + trim kill sets; on = the chosen target's set is refined by a bounded exact subset search (least overkill).
		public const string TargetPrioLethalFirst = "tp_lethal_first_02";
		public const string TargetPrioAllocSubset = "tp_alloc_subset";

		// TP-2 S2 (f) (needs tp_alloc): off = the S1 quota (first squad free, charge = shooters x all targets, prep unmetered, no carry);
		// on = the charge is trued up to the real pairs, the prep is charged, and refused squads are carried in FIFO order.
		public const string TargetPrioQuotaFair = "tp_quota_fair";

		// TP-2 S2-LEDGER (needs tp_alloc): off = need is the shown health; on = minus own detected shots in flight and other squads' reservations.
		public const string TargetPrioShotLedger = "tp_ledger";

		// FOCUS-FIRE P0 part B (needs tp_alloc): off = a shooter the plan leaves free keeps the state's own order; on = it joins the best uncovered target inside the secondary horizon.
		public const string TargetPrioSecondary = "tp_secondary";

		// S1b (USER 2026-12-08: focus fire for every squad): one row per squad type. Off = that type keeps its own orders.
		public const string TargetPrioFocusGuerrilla = "tp_focus_guerrilla";
		public const string TargetPrioFocusHarass = "tp_focus_harass";
		public const string TargetPrioFocusStealth = "tp_focus_stealth";
		public const string TargetPrioFocusProtection = "tp_focus_protection";
	}
}
