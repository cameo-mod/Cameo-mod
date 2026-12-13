#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>The spending class a cash read belongs to. Each class is its own budget (designer-separate-queues-independent-2026-11-25).</summary>
	public enum CashClass { Building, Defence, Unit, Upgrade }

	/// <summary>Why a cash admission passed or failed.</summary>
	public enum CashReason { Affordable, Paygo, BelowReserve, BankEmpty, DepthCash }

	/// <summary>A cash admission: the verdict, its reason, the bank the gate read and the reserve it kept.</summary>
	public readonly record struct CashAdmission(bool Ok, CashReason Why, long Bank, int Reserve);

	/// <summary>LANE-IDLE-02: the started items of one queue, and how many of them are payment-stalled this tick.</summary>
	public readonly record struct PayStallCount(int Started, int Stalled);

	// CONSOLIDATE-03 P2 (a) (CONSOLIDATE_03_P2_DESIGN_02.md, Sol item 5): the ONE owner of the bot's cash figures and reserve lines, for buildings, defences and units.
	// ACCOUNTING ONLY. No class ever waits for another class's commitments (designer-separate-queues-independent-2026-11-25: "a design that looks shared,
	// the cash pool, is not a reason to add a gate"). Each gate keeps counting its own class exactly as before.
	// (a) is a pure fold: every member returns the number its old helper returned, from the live bank the caller passes in. Nothing is snapshotted here
	// (Sonnet condition 1): the queues pay inside ProductionQueue.Tick, so the bank can move between two modules in one tick. The latches stay where the old
	// code latched them: the base-builder sweep (orderedCostThisSweep) and the unit pass (ProducerServiceBatch).
	public static class CashLedger
	{
		// ---- Buildings and defences (the staged planner, one ledger per BaseBuilderQueueManagerCA, keyed by the manager, not the class) ----

		/// <summary>The bank a building or defence manager reads: the live bank less this manager's own starts of this sweep (when every producer is served).</summary>
		public static int BuildingBank(bool allProducers, int rawNow, int orderedThisManager) =>
			ProdBusyCA.SweepBank(allProducers, rawNow, orderedThisManager);

		/// <summary>A6: the reserve a building start keeps. 0 for S1-S7, the tier ProductionCashReserve (unset = 0) for S8-S10.</summary>
		public static int BuildingReserve(BaseBuildStage stage, int productionCashReserve) =>
			BaseBuildPlanCA.ReserveFor(stage, productionCashReserve);

		/// <summary>P2 (b) cl_one_reserve: the same line with the unit reserve's personality lean (EffectiveReserve). Lean 1.0 (row off, or no trailing lead) =
		/// the unscaled line exactly; any lean only lowers it; unset (-1) stays unset and reads as 0.</summary>
		public static int BuildingReserve(BaseBuildStage stage, int productionCashReserve, double lean) =>
			BaseBuildPlanCA.ReserveFor(stage, RecoverySpendPolicyCA.EffectiveReserve(productionCashReserve, lean));

		/// <summary>A6: the full-price test with the reserve kept. A pay-as-you-go waiver (TechChainPaygo, BuildAllListed) is the caller's next step.</summary>
		public static CashAdmission AdmitBuilding(int bank, int cost, int reserve) =>
			BaseBuildPlanCA.Affordable(bank, cost, reserve)
				? new CashAdmission(true, CashReason.Affordable, bank, reserve)
				: new CashAdmission(false, bank > 0 ? CashReason.BelowReserve : CashReason.BankEmpty, bank, reserve);

		// M8 building admission seam (B1 design 01 section 2): the armed stages, one bit per BaseBuildStage number (bit = stage number). A stage in the set
		// has no A6 test on the armed path; every other start keeps AdmitBuilding. B6 gives S9; B1 gives S2 and S7; B7 gives S4; B5 adds its bits later.
		[System.Flags]
		public enum PaygoStages
		{
			None = 0,
			S1Power = 1 << 1,
			S2ExpansionRefinery = 1 << 2,
			S3Opening = 1 << 3,
			S4AntiRush = 1 << 4,
			S5CoreOnce = 1 << 5,
			S6PassiveIncome = 1 << 6,
			S7RefineryPerField = 1 << 7,
			S8ProductionCycle = 1 << 8,
			S9ExtraDefence = 1 << 9,
			S10Fractions = 1 << 10,
		}

		/// <summary>True when the stage's bit is in the armed set. None is never armed.</summary>
		public static bool Has(PaygoStages armed, BaseBuildStage stage) =>
			stage != BaseBuildStage.None && (armed & (PaygoStages)(1 << (int)stage)) != 0;

		/// <summary>The armed set for the four switches that can carry it: B6 (S9), B1 (S2, S7), B7 (S4) and B5 (S1, S3, S5, S6, S8, S10). All off = None = today.
		/// Every argument is explicit (no defaults): a call that omits one would silently arm a stage (Fable F1).</summary>
		public static PaygoStages PaygoFor(bool b6On, bool b1On, bool b7On, bool b5On) =>
			(b6On ? PaygoStages.S9ExtraDefence : PaygoStages.None)
			| (b1On ? PaygoStages.S2ExpansionRefinery | PaygoStages.S7RefineryPerField : PaygoStages.None)
			| (b7On ? PaygoStages.S4AntiRush : PaygoStages.None)
			| (b5On ? PaygoStages.S1Power | PaygoStages.S3Opening | PaygoStages.S5CoreOnce | PaygoStages.S6PassiveIncome
				| PaygoStages.S8ProductionCycle | PaygoStages.S10Fractions : PaygoStages.None);

		/// <summary>The one building admission seam: an armed stage passes with no A6 test; every other start keeps AdmitBuilding.</summary>
		public static bool AdmitStage(PaygoStages armed, BaseBuildStage stage, int bank, int cost, int reserve) =>
			Has(armed, stage) || AdmitBuilding(bank, cost, reserve).Ok;

		// B6 gate 19 (M8 addendum 09): the S9 extra-defence start has no A6 test on the armed path; every other start keeps AdmitBuilding.
		// Kept as a forwarder so the B6 seam tests read the same; it is the armed-set overload with the B6 bit only.
		public static bool AdmitStage(bool b6On, BaseBuildStage stage, int bank, int cost, int reserve) =>
			AdmitStage(PaygoFor(b6On, false, false, false), stage, bank, cost, reserve);

		// ---- Units (the fair producer pass) ----

		/// <summary>B6 gate 9 (M8 addendum 06): the affordability half of a unit start. Armed = pay-as-you-go: the pass bank, which may be negative, is not tested.</summary>
		public static bool UnitPassAffords(bool b6On, int bankLeft, int cost) => b6On || bankLeft >= System.Math.Max(0, cost);

		/// <summary>K5: the unit reserve line. The tier ProductionCashReserve scaled by the personality lean; 0 when upgrades leave the unit figure
		/// (pb_unit_reserve_excl_upgrades); an unset line (-1) stays -1 and fails closed in the policy.</summary>
		public static int UnitReserve(int productionCashReserve, double lean, bool exclUpgrades) =>
			ProdBusyCA.UnitReserveLine(exclUpgrades, RecoverySpendPolicyCA.EffectiveReserve(productionCashReserve, lean));

		/// <summary>K5: the general gate on the pass bank net of every unpaid unit-queue item (the caller's per-tick scan, its own scope).</summary>
		public static bool UnitReserveAdmits(int bankLeft, long unpaidUnitQueues, int cost, int reserveLine) =>
			RecoverySpendPolicyCA.Admits(SpendCommitmentsCA.Available(bankLeft, unpaidUnitQueues), cost, 0, 0, 0, false,
				RecoverySpendPolicyCA.Admission.General, reserveLine);

		/// <summary>PR-2 depth: an extra item on a queue that already holds one is paid from spare cash only (the unpaid figure latched once per pass).</summary>
		public static bool UnitDepthAdmits(long bankLeft, long unpaidLatched, long cost) =>
			QueueDepthCA.CashAdmits(bankLeft, unpaidLatched, cost);

		// ---- CASH-ONE-01 S0 (design pending/CASH_ONE_01_DESIGN_SONNET.md, Orchestrator PASS ec592ea2): the READ side of the one owner ----
		// Every member returns exactly what the raw read it replaces returns; nothing here changes a decision. The callers move over in S1a-c.

		/// <summary>LANE-IDLE-01 (Orchestrator 12-13): the one idle test used at every call site. Idle means the lane can take a new order now.</summary>
		/// <remarks>
		/// Idle states: a parallel-slot queue (IHasParallelQueueSlots) is idle while it has a free slot, so queued items alone do not make it busy.
		/// A serial queue is idle only while it holds nothing (heldItems is the caller's count of queued and pending items).
		/// Busy, not idle: a serial queue whose item is on hold for lack of cash (payment-stalled) still holds that item, so it is busy.
		/// Parallel queue (LANE-IDLE-02): idle while it has a free slot AND not every started item is payment-stalled. A queue with no started item is never stalled.
		/// Limit (LANE-IDLE-02, Orchestrator nit): each started item is checked against the full bank on its own, so two started items that together exceed the bank both read not stalled. The error leans toward idle.
		/// </remarks>
		public static bool LaneIsIdle(bool parallelSlots, int heldItems, int freeSlots, PayStallCount pay = default) =>
			parallelSlots ? freeSlots > 0 && !(pay.Started > 0 && pay.Stalled == pay.Started) : heldItems == 0;

		/// <summary>The bank: cash plus stored resources, as the engine's PlayerResources cash-and-resources total returns it (same int sum).</summary>
		public static int Bank(int cash, int resources) => cash + resources;

		/// <summary>The bank of one player (see <see cref="Bank(int,int)"/>).</summary>
		public static int Bank(PlayerResources resources) => Bank(resources.Cash, resources.Resources);

		/// <summary>The bank as a long, for the call sites that widen before they add ((long)Cash + Resources).</summary>
		public static long BankLong(PlayerResources resources) => (long)resources.Cash + resources.Resources;

		/// <summary>The cash half of the bank (a DEV log line prints cash and stored resources separately).</summary>
		public static int Cash(PlayerResources resources) => resources.Cash;

		/// <summary>Stored resources (silo and floating decisions are about storage, not cash).</summary>
		public static int Stored(PlayerResources resources) => resources.Resources;

		/// <summary>The storage capacity matching <see cref="Stored"/>.</summary>
		public static int StoredCapacity(PlayerResources resources) => resources.ResourceCapacity;

		/// <summary>Credits earned so far (the income meters' input).</summary>
		public static int Earned(PlayerResources resources) => resources.Earned;

		/// <summary>Credits spent so far (the income meters' input).</summary>
		public static int Spent(PlayerResources resources) => resources.Spent;

		/// <summary>An instant, one-shot purchase (a support power): a price of 0 is always payable, otherwise the bank must cover it. The same test the support power slice wrote by hand.</summary>
		public static bool CanPayNow(long bank, long cost) => cost == 0 || bank >= cost;

		/// <summary>LANE-IDLE-02: the next per-tick installment of a pay-as-you-go item, split as ProductionItem.Tick splits it: the cost still owed less the share the remaining time expects. The last tick pays what is left.</summary>
		public static int NextInstallment(int totalCost, int remainingCost, int remainingTime, int totalTime) =>
			remainingCost - (remainingTime == 1 ? 0 : totalCost * remainingTime / System.Math.Max(1, totalTime));

		/// <summary>LANE-IDLE-02: a started item is payment-stalled when its next installment is not payable from the bank (the CanPayNow test). Read from the item's fields now: no state across ticks.</summary>
		public static bool InstallmentStalled(long bank, int totalCost, int remainingCost, int remainingTime, int totalTime) =>
			!CanPayNow(bank, NextInstallment(totalCost, remainingCost, remainingTime, totalTime));

		/// <summary>The bank net of the unpaid commitments, never negative (SpendCommitmentsCA.Available): the one place that figure is formed.</summary>
		public static int Net(long bank, long unpaid) => SpendCommitmentsCA.Available(bank, unpaid);

		/// <summary>The one door for a cash credit by a bot rescue (DynamicBotInsurance): the same GiveCash it called itself.</summary>
		public static void Credit(PlayerResources resources, int amount) => resources.GiveCash(amount);
	}
}
