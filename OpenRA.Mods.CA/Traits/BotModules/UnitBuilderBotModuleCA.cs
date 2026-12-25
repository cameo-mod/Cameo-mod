#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	[Desc("Controls AI unit production.")]
	public class UnitBuilderBotModuleCAInfo : ConditionalTraitInfo
	{
#if CAMEO_DEV_LOGGING
		[Desc("DEV-only partial queue reason receipts; default off.")]
		public readonly bool QueueReasonMatrix = false;
#endif
		// TODO: Investigate whether this might the (or at least one) reason why bots occasionally get into a state of doing nothing.
		// Reason: If this is less than SquadSize, the bot might get stuck between not producing more units due to this,
		// but also not creating squads since there aren't enough idle units.
		[Desc("Only produce units as long as there are less than this amount of units idling inside the base.")]
		public readonly int IdleBaseUnitsMaximum = 12;

		[Desc("Production queues AI uses for producing units.")]
		public readonly string[] UnitQueues = { "VehicleSQ", "InfantrySQ", "AircraftSQ", "ShipSQ", "VehicleMQ", "InfantryMQ", "AircraftMQ", "ShipMQ" };

		[Desc("Basic combat units that may be produced from the starting-cash surplus while the opening refinery is unfinished.")]
		public readonly HashSet<string> OpeningDefenseUnitTypes = new HashSet<string>();

		[Desc("What units to the AI should build.", "What relative share of the total army must be this type of unit.")]
		public readonly Dictionary<string, int> UnitsToBuild = null;

		[Desc("What units should the AI have a maximum limit to train.")]
		public readonly Dictionary<string, int> UnitLimits = null;

		[Desc("When should the AI start train specific units.")]
		public readonly Dictionary<string, int> UnitDelays = null;

		[Desc("Minimum duration between building a specific unit.")]
		public readonly Dictionary<string, int> UnitIntervals = null;

		[Desc("S1 (FINDINGS_2026-10-12 §3): live capturer units (engineers and kin) at most this percent",
			"of live armed infantry — the engineer:combat-infantry ratio. 0 disables. BotLimits",
			".CapturerInfantryLimitPct overrides per difficulty; the switch gate keeps it off classic.")]
		public readonly int CapturerInfantryLimitPct = 0;

		[Desc("S1: live capturers below this floor are always admitted — the capture capability",
			"survives even before the infantry army exists.")]
		public readonly int CapturerMinimumUnits = 2;

		[Desc("S1b (ENGINEER-CAP-10PCT, maintainer 2026-10-12): most extra capturers admitted on top",
			"of the ratio cap while KNOWN uncaptured capturable targets remain (+1 per fog-fair target",
			"the engineer owner reports through IBotCapturerTargetAllowance). 0 = no allowance.")]
		public readonly int CapturerAllowanceMax = 4;

		[Desc("S1b: fallback for BotLimits.EngineerCompletionIntervalTicks on a ruleset without the",
			"difficulty line — minimum ticks between capturer completions. 0 = off.")]
		public readonly int EngineerCompletionIntervalTicks = 0;

		[Desc("How often should the unit builder check to build more units")]
		public readonly int UnitBuilderInterval = 0;

		[Desc("Only queue construction of a new unit when above this requirement.")]
		public readonly int ProductionMinCashRequirement = 2000;

		[Desc("UPGRADE-QUEUE-01: the upgrade-like queues (UpgradeServiceQueues) get their own service that runs before the cash floor and the K5 reserve, so an",
			"upgrade, add-on, research or promotion queue with an affordable item is never idle (free items, promotions, always start). Paid items still wait for a unit-production pause vote.",
			"False = those queues are only visited by the ordinary unit sweep, behind the floor.")]
		public readonly bool UpgradeService = true;

		[Desc("UPG-ADDONS: the BuildingAddons queue (the army_* level 2-3 upgrades) is served by the upgrade service when it is listed in UpgradeServiceQueues. False = it is skipped (row upg_building_addons).")]
		public readonly bool UpgradeBuildingAddons = false;

		[Desc("ADDON-PLACE-01: an item queued behind a finished head item of its queue does not count as a paid start in flight (row addon_place_01). False = every unpaid queued item counts.")]
		public readonly bool UpgradeSlotSkipsBlocked = false;

		[Desc("UPGRADE-COVERAGE: the once-done registry's gameplay effect (row upg_once_registry): a completed type (or a member of a completed symmetric exclusive set) is not offered again, an ordered item stays reserved",
			"until its order settles, and the oldest-available candidate goes first. The DEV rows ub_upgrade_available / ub_upgrade_done do not depend on it. Ships OFF until it has a PASS.")]
		public readonly bool UpgradeOnceRegistry = false;

		[Desc("UPGRADE-COVERAGE: ticks an ordered upgrade item may stay unseen in its queue before the order is released (not done) and the item may be offered again.")]
		public readonly int UpgradePendingTimeout = 300;

		[Desc("UPGRADE-GATE-01 (row upg_gate; ARMY_SIZE_RCA_01 cause 2): the upgrade service starts a PAID upgrade-like item only one at a time, only while the own army value is at",
			"least UpgradeGateArmyFloor, and only when spendable - commitments - UpgradeGateCashReserve covers its full cost (expected income never counts). Free items are never held.",
			"False = paid items start as before.")]
		public readonly bool UpgradeGate = false;

		[Desc("Reserve preloaded unarmed aircraft for a budgeted drop mission.")]
		public readonly bool AirDropRaid = false;

		[Desc("Buy empty unarmed carriers only for a live transport request.")]
		public readonly bool TransportNeed = false;

		[Desc("Rank paid upgrades by the units they improve.")]
		public readonly bool UpgradeRoleValue = false;

		[Desc("Require an eligible owned or queued user of a linked paid upgrade. Needs UpgradeRoleValue.")]
		public readonly bool UpgradeHasUsers = false;

		[Desc("UPGRADE-GATE-01: the protected cash reserve (credits) an upgrade start must leave. Prior of the learned knob ub.upg_cash_reserve.")]
		public readonly int UpgradeGateCashReserve = 1500;

		[Desc("UPGRADE-GATE-01: the own mobile army value (credits) below which no paid upgrade starts. Prior of the learned knob ub.upg_army_floor.")]
		public readonly int UpgradeGateArmyFloor = 3000;

		[Desc("PROD-FIX-02 D (research 13 A7; row upg_army_floor_exit_01): the army floor gets a time exit and an unlock exemption. A paid item held by the floor for",
			"longer than the learned ub.upg_army_floor_max_hold gets ONE paid start past the floor, then the timer restarts; an item that provides a prerequisite some",
			"unit, building or support power needs (rules, at load) is never held by the floor. The one-at-a-time, unmeasured-army and cash rules stay. Off = today.")]
		public readonly bool UpgradeArmyFloorExit = false;

		[Desc("PROD-FIX-02 D: PRIOR of the learned knob ub.upg_army_floor_max_hold (ticks, bounds 750-18000): the longest the army floor may hold a paid item.")]
		public readonly int UpgradeArmyFloorMaxHoldTicks = 4500;

		[Desc("CONSOLIDATE-03 P6 (b), row pst_settle_authoritative: the upgrade settle reads the owned prerequisites from the player's own TechTree (the engine's owner-only check). False = the bot's own scan (today's behaviour). @generic false.")]
		public readonly bool PstSettleAuthoritative = false;

		[Desc("ub_capturer_strict (row of the same name): the capturer cap and the armed-infantry denominator count a unit as a capturer only when one of its Captures traits can capture one of CapturerCaptureTypes",
			"(the Capturable.Types of enemy buildings). Garrison and driver-kill captures never count. False = the old rule: any Captures trait.")]
		public readonly bool CapturerStrict = false;

		public readonly string[] CapturerCaptureTypes = { "building", "defense", "tech" };

		[Desc("ub_capturer_workers (row of the same name): a unit with the Harvester trait (the worker / peasant / militia of the WC2 packs, which also carries a building Captures trait) is invisible to the capturer cap:",
			"it is neither a capturer nor an armed infantry for the cap's count and denominator. False = today's rule (the worker counts as a capturer).")]
		public readonly bool CapturerSkipsWorkers = false;

		[Desc("ub_unitmix_capturer (row of the same name): the unit-mix census classifies a unit with the same capturer rule as the cap (IsCapturer, workers out), not with the raw Captures trait.",
			"The raw test made every infantry with a garrison Captures trait fall in the None category. False = the raw test.")]
		public readonly bool UnitMixCapturerClass = false;

		[Desc("PROD-BUSY-01 (USER P0): every idle factory of a category is served on every pass (the offer budget is the factory count), not one",
			"(two while the bank is saturated). Gated by SwitchCondition; row pb_all_factories. False = the old width.")]
		public readonly bool ServeAllFactories = false;

		[Desc("PROD-BUSY-01 (USER P0): the unit sweep serves every category on every pass while the bank left after this pass's orders is at or",
			"above ProductionMinCashRequirement; no MaximiseProductionCash break. Gated by SwitchCondition; row pb_all_categories.")]
		public readonly bool ServeAllCategories = false;

		[Desc("PROD-BUSY-03 (V01 RCA): the proportional-share test never idles a queue. With IdleBaseUnitsMaximum or more units idle at base",
			"the pick is share-only, and a met mix returned null (no_desire) unless the bank was saturated. On: the share-free fallback",
			"(votes, limits and the aircraft cap still apply) runs whatever the bank. Gated by SwitchCondition; row pb_idle_cap.")]
		public readonly bool ShareTestNeverIdles = false;

		[Desc("PROD-BUSY-03b (USER 11-24): the idle-unit limit is the tier's BotLimits.IdleBaseUnitsMaximum (25 Noob .. 75 Cameo God,",
			"steps of 5) instead of IdleBaseUnitsMaximum here, which stays the fallback. Gated by SwitchCondition; row pb_idle_cap_tiered.")]
		public readonly bool TieredIdleCap = false;

		[Desc("INFANTRY-IDLE-01 (USER P0, V03: the infantry queues sat 67-75% idle with ~10k banked): an idle queue of IdleQueueFloorQueues that the",
			"role mix, the share table or a composition left without a pick falls back to the best buildable unit of the queue: highest UnitsToBuild",
			"weight, then cheapest, then name. Delays, intervals, limits, the capturer cap, the aircraft cap, the cash and reserve gates all still apply.",
			"Gated by SwitchCondition; row pb_idle_queue_floor.")]
		public readonly bool IdleQueueFloor = false;
		[Desc("LANE-IDLE-01 (row pb_lane_idle): one idle definition (CashLedger.LaneIsIdle) for the floors, the opening defence, the legacy pick and the DEV reject row. ",
			"A parallel-slot queue is idle while it has a free slot; a serial queue while it holds nothing. Off = the per-site definitions as before (held == 0; no queued item).",
			"Gated by SwitchCondition; row pb_lane_idle.")]
		public readonly bool LaneIdleOne = false;

		[Desc("PROD-FIX-01 F-A (AUDIT_PRODUCTION_01): the K5 reserve gate of a unit order leaves the unpaid cost of the UpgradeServiceQueues types",
			"(upgrades, research, add-ons, promotions) out of the spent bank and does not apply the production reserve P, so units keep being",
			"built at low cash while upgrades run. Gated by SwitchCondition; row pb_unit_reserve_excl_upgrades.")]
		public readonly bool UnitReserveExclUpgrades = false;

		[Desc("PROD-FIX-01 F-B (AUDIT_PRODUCTION_01): the category sweep start advances one step every pass, so infantry is not always last.",
			"Gated by SwitchCondition; row pb_rotate_start.")]
		public readonly bool RotateStart = false;

		[Desc("UNIT-QUEUE-ROTATION-01: with RotateStart, the pass starts at the next category that has an own enabled queue and is not served by the upgrade",
			"service, so each such category is first in turn and list names without a queue change nothing. Off = the start moves one list position per pass.",
			"Gated by SwitchCondition; row pb_rotate_live_queues.")]
		public readonly bool RotateLiveQueues = false;

		[Desc("PROD-FIX-01 F-B: the bank-saturation verdict of every category visit reads the bank left after this pass's orders, the same value the in-fill",
			"saturation break reads, not the pass-start snapshot. Gated by SwitchCondition; row pb_sat_batch_consistent.")]
		public readonly bool SatBatchConsistent = false;

		[Desc("PROD-FIX-01 F-D: UnitIntervals count elapsed game ticks (the world tick delta since the last bot visit) instead of bot visits.",
			"Gated by SwitchCondition; row pb_interval_elapsed.")]
		public readonly bool IntervalElapsed = false;

		[Desc("PROD-FIX-01 F-F: the pass-level ProductionMinCashRequirement floor no longer ends the unit pass or the category sweep; an affordable unit is",
			"still built (the batch bank and the reserve gate still apply). Gated by SwitchCondition; row pb_no_unit_floor.")]
		public readonly bool NoUnitFloor = false;
		[Desc("Retire the owner cash-saving vetoes. Preserve upfront payment and non-cash admission rules.")]
		public readonly bool RemoveSavingCashHolds = false;


		[Desc("INFANTRY-IDLE-01: the queue types the idle floor serves.")]
		public readonly string[] IdleQueueFloorQueues = { "Infantry", "RAInfantry", "SCZergInfantry" };

		[Desc("UNIT-MIX-01 (USER 11-24, V05: infantry queue busy 9%, aircraft 5%, mostly tanks): the army keeps a minimum VALUE share per category (the squad manager personality sets",
			"UnitMixInfantryFloorPct 20 and UnitMixAircraftFloorPct 10). Once the queue exists, a category below its floor is served first on every pass and its idle queue takes the best",
			"buildable unit; the cash, reserve, limit and aircraft-cap gates still apply and no queue waits. Gated by SwitchCondition; row um_category_floor.")]
		public readonly bool UnitMixCategoryFloor = false;

		[Desc("CONSOLIDATE-01 C8 (P3 round-robin): every unit pass runs a FIRST-ITEM round over all categories before the depth round, so a queue never takes a second item before",
			"every other queue has had its first. Gated by SwitchCondition; row ub_first_item_round.")]
		public readonly bool UnitFirstItemRound = false;

		[Desc("UNIT-ALL-01 (USER 11-25, V07: no Mammoth, OI tank or Duelist ever built): the unit pick is ONE fraction roll over every UnitsToBuild entry the queue can build now (prerequisites met).",
			"weight = fraction x personality bias x observed-enemy counter demand x role deficit x learned prior, floored at UnitRollFloorPct of the mean weight so every listed type keeps a chance;",
			"a listed type this bot never ordered is picked first, one at a time. The composition, derived-weight, counter, wave-mix, role-deficit, share-test and idle-floor layers are not consulted.",
			"Harvesters stay out of the roll (their own target). Needs FairProducerService. Gated by SwitchCondition; row ub_unit_roll.")]
		public readonly bool UnitRoll = false;

		[Desc("Grade the kept units in a queue by weapon effectiveness per credit against fresh remembered enemy combat value.")]
		public readonly bool CounterMix01A = false;

		[Desc("Weight each remembered combat unit by its own sighting age for the counter roll.")]
		public readonly bool CounterMix01B = false;

		[Desc("ARTILLERY-DEMAND-01 (row artillery_demand_01; needs UnitRoll): a siege unit weighs more in the unit roll while the remembered enemy defences",
			"that the army does not out-range are worth more than the artillery the bot has. Nothing seen = as before.")]
		public readonly bool ArtilleryDemand01 = false;

		[Desc("Give the types the bot already has, or has paid upgrades for, a small learned extra roll weight. A better counter to a seen enemy never gets a smaller extra. Needs UnitRoll.")]
		public readonly bool UnitKeepTypes = false;

		[Desc("OUTMATCH-01 stage 1 (row outmatch_01; needs UnitRoll). The seat wants an army worth the enemy army it has SEEN x OutmatchExpectPermille x the tier's outmatch factor",
			"(1000 + 50 (r + 1) per mille, Hard = 1.25), split over the living seats of its team. While it is short of that, the unit roll's counter strength grows (it builds what answers",
			"the seen army) and the base builder keeps extra cash for units before S9/S10 buildings. Observation only: the input is this module's observed-enemy memory. Off = as before.")]
		public readonly bool Outmatch = false;

		[Desc("Use the published fog estimate for the Outmatch target when available.")]
		public readonly bool EnemyEstimateOutmatch = false;

		[Desc("OUTMATCH-01 prior, learned (om.boost_k_permille): boost per mille = deficit x this / own army value, capped at 200. Range 50-1000.")]
		public readonly int OutmatchBoostKPermille = 200;

		[Desc("OUTMATCH-01 prior, learned (om.expect_permille): the expected enemy army as per mille of the seen one. Range 1000-1500.")]
		public readonly int OutmatchExpectPermille = 1100;

		[Desc("OUTMATCH-01 prior, learned (om.counter_gain_pct): percent the unit roll's counter strength grows by at the full boost. Range 0-300.")]
		public readonly int OutmatchCounterGainPct = 100;

		[Desc("UNIT-ALL-01: the epsilon of the roll: a candidate's weight is at least this percent of the mean candidate weight.")]
		public readonly int UnitRollFloorPct = 5;

		[Desc("R3 (a): renormalise the role-mix deficit targets over the roles this queue can build now (largest remainder, exactly 100), so a role with no buildable member holds no deficit. Off = the RoleMix targets as they are.")]
		public readonly bool UnitRoleShareFeasible = false;

		[Desc("R3 (b): accumulate each role's owed share over the roll picks (priority only, never money). A feasible role owes its target share per pick and pays one when picked; the owed boost adds to the roledeficit term. Off = no accumulation.")]
		public readonly bool UnitRoleOwed = false;

		[Desc("R3 (b) prior, learned (ub.roll.owed_horizon): the picks over which an owed share saturates at the full boost. Range 1-1000.")]
		public readonly int UnitRoleOwedHorizon = 20;

		[Desc("UNIT-ALL-01 mode bias profiles: profile name -> strength percent (0 or absent = off). A profile is a folded layer that multiplies the roll weight only while its existing trigger holds; it never gates.",
			"composition: units of the active composition, +strength x share/best share. counter: up to +strength for the best answer to the OBSERVED enemy army (the fog memory only).",
			"wavemix: +strength for units of a wave role the idle pool lacks. roledeficit: the personality RoleMix deficit term, scaled by strength/100.",
			"opening: +strength for OpeningDefenseUnitTypes while the base builder's opening-defence window holds. learned: the IBotProductionWeight prior, scaled by strength/100.",
			"Each profile has its own ablation row (ub_roll_<name>); the category floors keep their own row um_category_floor (serve order).")]
		public readonly Dictionary<string, int> UnitRollProfiles = null;

		[Desc("UNIT-ALL-01: the personality names the bias tables are keyed by; the bot reads its own from the granted personality-<name> condition.")]
		public readonly string[] UnitRollPersonalities = [];

		[Desc("UNIT-ALL-01: personality bias table. Keys are <personality>.<role> (BotUnitRole names), values percent (100 = neutral). Missing = neutral.")]
		public readonly Dictionary<string, int> UnitRollBias = null;

		[Desc("UNIT-ALL-01: the same table at UnitRollRampTicks; the bias moves linearly from UnitRollBias to this value (a key missing here stays at its early value).")]
		public readonly Dictionary<string, int> UnitRollBiasLate = null;

		[Desc("UNIT-ALL-01: game ticks over which UnitRollBias moves to UnitRollBiasLate. 0 = no ramp.")]
		public readonly int UnitRollRampTicks = 0;

		[Desc("UNIT-ALL-01 first-build boost (a weight multiplier, never a gate): a listed type this bot never built is rolled with this multiplier on top of the table weight; it doubles for every",
			"UnitRollFirstRampTicks the type stays buildable but unbuilt, up to UnitRollFirstCap, so every available type is built at least once. All three live in the learnable parameter table.")]
		public readonly int UnitRollFirstBoost = 8;

		public readonly int UnitRollFirstRampTicks = 3000;

		public readonly int UnitRollFirstCap = 64;

		[Desc("TIER-MIX-01 (row ub_tech_lean; needs UnitRoll): the dearest part of a queue's pool, in percent of its dearest type, whose LATE picks are admitted pay-as-you-go (the full price is not needed up front,",
			"like the first build of a type) on an empty queue. 0 = off. Late = from UnitRollRampTicks.")]
		public readonly int TechLeanTopPct = 0;

		[Desc("TIER-MIX-01: the share of the price (percent) the bank must already hold for a lean pick; the rest is paid progressively as income arrives.")]
		public readonly int TechLeanBankPct = 30;

		[Desc("FIRST-COPY-DUE-01 (row ub_first_copy_due; needs UnitRoll; RULES_AUDIT_04 A5): a real first-copy deadline. A listed type this bot never ordered is picked BEFORE the roll once its due clock passes",
			"UnitRollFirstDueTicks; the type overdue longest goes first, a tie goes to the cheaper type. Pay-as-you-go: a bank below the full price does not stop the start while income exists; the clock only pauses",
			"with no cash (bank at or below UnitRollFirstDueCash) AND no income. OFF by default (the weight-only first-copy boost stays); the yaml arms it.")]
		public readonly bool FirstCopyDue = false;

		[Desc("ENG-REARM-01 (row ub_capturer_rearm; needs UnitRoll; PT1214-ENG, USER 12-12 \"no engineers = a regression\"): a capturer type (an engineer) counts as a first copy of the roll AGAIN while the bot has no capturer alive, queued or just started",
			"and the engineer owner reports a capturable target. The first-copy weight, the pay-as-you-go first-copy admission and the first-copy deadline are the existing ones; the capturer cap, the completion interval and one capturer in production",
			"at a time still apply. OFF by default (the first-copy flag stays a lifetime flag); the yaml arms it.")]
		public readonly bool CapturerRearm = false;

		[Desc("FIRST-COPY-DUE-01: credited ticks until a never-ordered type is due. Prior 3000 = about two minutes. Lives in the learnable parameter table (UnitRollTable key firstdue).")]
		public readonly int UnitRollFirstDueTicks = 3000;

		[Desc("FIRST-COPY-DUE-01: the bank at or below which the player counts as having no cash. Prior 0. Lives in the learnable parameter table (UnitRollTable key firstduecash).")]
		public readonly int UnitRollFirstDueCash = 0;

		[Desc("HANS-PROFILE-01 (row ub_core_focus; needs UnitRoll): the share (percent of the roll weight of the types this bot has built once) that the CoreFocusCount dearest affordable types of a queue should hold.",
			"A weight multiplier on the core only (capped by CoreFocusMaxPct); every other weight, never-built types included, stays as the roll made it. 0 = off.")]
		public readonly int CoreFocusSharePct = 0;

		[Desc("CONSOLIDATE-03 P5 (DEV only, record only): write unit_pick_trace.csv, one row per roll draw, empty roll, post-draw outcome and queue pass (the equivalence trace of the unit pick). The calls are compiled out of release builds; changes no decision.")]
		public readonly bool UnitPickTrace = false;

		[Desc("HANS-PROFILE-01: how many types form the core of a queue.")]
		public readonly int CoreFocusCount = 3;

		[Desc("HANS-PROFILE-01: the largest weight multiplier of the core, in percent (800 = x8).")]
		public readonly int CoreFocusMaxPct = 800;

		[Desc("HANS-PROFILE-01: a type is affordable for the core once the bank holds this percent of its price (the same bar as TechLeanBankPct).")]
		public readonly int CoreFocusBankPct = 30;

		[Desc("PERF-BOTTICK-01 (row ub_affordable_pool; needs UnitRoll): the roll draws only among the pool members that pass the cash/afford check a pick meets after the roll. The mask cuts the",
			"roll inputs before UnitPickArbiter.Decide, so the floor and the core lift are computed over the kept members; none passes = the queue's fill ends for this visit.",
			"Off = the roll over the whole pool, a refused pick re-rolled.")]
		public readonly bool AffordablePool = false;

		[Desc("UNIT-INTERVAL-EMPTY-QUEUE-01 (row ub_interval_giveway; needs UnitRoll): UnitIntervals only chooses between combat units. When the roll has nothing it can order and the queue holds nothing,",
			"the roll runs once more with the intervals of mobile combat units set aside (unarmed types such as the Overlord, transports and MCVs keep theirs); every other gate is asked as before.",
			"Off = the queue stands empty until the interval ends.")]
		public readonly bool IntervalGiveWay = false;

		[Desc("UNIT-FOCUS-01 (ub_unit_effect): move weight between repeats using visible damage per exposed cost and the existing learned centre.",
			"First copies, scouts and unscored types keep their weights. Off until measured.")]
		public readonly bool UnitEffectEnabled = false;

		[Desc("UNIT-EFFECT-01: the evidence decay per 25 ticks, per mille (990 = half-life about 1724 ticks).")]
		public readonly int UnitEffectDecayPermille = 990;

		[Desc("UNIT-EFFECT-01: the gain g of the factor F = 1 + g x w x (z - 1), percent (200 = 2).")]
		public readonly int UnitEffectGainPct = 200;

		[Desc("UNIT-EFFECT-01: the pseudo-cost K of the confidence w = X / (X + K), credits of exposure.")]
		public readonly int UnitEffectPseudoCost = 4000;

		[Desc("UNIT-EFFECT-01: the lowest factor, percent.")]
		public readonly int UnitEffectMinPct = 50;

		[Desc("UNIT-EFFECT-01: the highest factor, percent.")]
		public readonly int UnitEffectMaxPct = 200;

		[Desc("UNIT-EFFECT-01: score heal/repair units that also carry a damaging weapon. False (default) = every type with a heal or repair armament is unscored.")]
		public readonly bool UnitEffectScoreHealers = false;

		[Desc("PERF-BOTTICK-01 FIX 4 (row cost_cache_visit): memoise ProductionQueue.GetProductionCost for one bot visit, per (queue actor, queue type, actor type). The same integer as the live call,",
			"so no decision changes. Off = every call reads the cost live.")]
		public readonly bool CostCacheVisit = false;

		[Desc("PERF-UB-01 census (row ub_visit_census; needs the own-asset index armed): the own-actor walks of this module (unit mix, capturer counts, unit limits, offensive",
			"pool, role mix, roll deficits, share and counter picks) read one per-tick census over the own-asset index instead of the world. Same actors, no decision changes.",
			"Off = every site walks the world.")]
		public readonly bool UnitVisitCensus = false;

		[Desc("CONSOLIDATE-03 P5 (row ub_admit_one; needs the core focus): the core also reads the fill's admission forecast (paygo, tech lean, full price, then the afford, reserve and depth-cash gates), so a type the gates would refuse right now",
			"is not lifted and then re-rolled to a cheaper unit. Off in code, on in the generic block.")]
		public readonly bool UnitAdmitOne = false;

		[Desc("CONSOLIDATE-03 P5 (row ub_gates_up; needs the unit roll): the in-pass limit headroom, the capturer cap with the batch's pending capturers and the aircraft caps with the batch's pending aircraft are asked before the draw,",
			"so a type they refuse is not in the pool, the floors, the core or the draw bound (not distribution-equal: the RNG stream changes). Off in code, on in the generic block.")]
		public readonly bool UnitGatesUp = false;

		[Desc("CASH-LIVENESS-01 (row cl_stale_release; user D6, Opus 11-27): a unit-production pause vote that has held for StaleHoldMaxTicks while the bank holds",
			"StaleHoldSpareCash is released (the base builder's refinery pause on its own clock, every other vote on one shared clock). A cap (IBotItemAwareUnitCap, e.g.",
			"BotGlobalUnitBudget) is a live state and is never released. Off in code.")]
		public readonly bool CashLivenessStaleRelease = false;

		[Desc("CASH-LIVENESS-01: the age at which a unit pause vote counts as stale, in ticks (750 = 30 s). Learnable (DEV training only); clamped 75..7500.")]
		// TODO(LA02 integration, after the playtest): learnables row, prior 750, clamp 75..7500, switch cl_stale_release.
		public readonly int StaleHoldMaxTicks = 750;

		[Desc("CASH-LIVENESS-01: the bank (cash + resources) a stale vote needs before it is released; above a refinery's price, so a bot saving for its refinery",
			"is not released into spending the savings. Learnable (DEV training only); clamped 0..20000.")]
		// TODO(LA02 integration, after the playtest): learnables row, prior 3000, clamp 0..20000, switch cl_stale_release.
		public readonly int StaleHoldSpareCash = 3000;

		[Desc("UNIT-MIX-01: the queue types that make an airfield (aircraft floor); the infantry floor uses IdleQueueFloorQueues.")]
		public readonly string[] UnitMixAircraftQueues = { "Aircraft", "RAAircraft" };

		[Desc("UPGRADE-QUEUE-01: queue types served by the upgrade service. Each one is served on its own: a queue with nothing buildable, or a busy one, never holds back the next.")]
		public readonly string[] UpgradeServiceQueues = { "Promotions", "Upgrades", "Research", "Addons" };

		[Desc("PROD-BUSY-02 (USER P0: all queues stay busy): the served queue types whose PAID items are NOT held by a unit-production pause vote.",
			"OpenRA pays progressively, so such an item advances with income next to whatever the vote protects. Promotions are free and never held, so",
			"they are not listed. Each type has its own ablation row (pb_research_through_pause, pb_upgrade_through_pause, pb_addon_through_pause).",
			"Empty = every pause vote holds paid upgrade-service items (the UPGRADE-QUEUE-01 rule).")]
		public readonly string[] UpgradeServiceThroughPause = { "Upgrades", "Research", "Addons" };

		[Desc("PROD-FIX-02 C (research 13 R13-02; row upg_pause_parity_01): pause parity by capability, not by queue label. UpgradeServiceThroughPause is not read;",
			"a paid served item is held by a unit-production pause vote only when it produces a mobile unit (Mobile or Aircraft), so a paid BuildingAddons plug and",
			"the same paid item on the Upgrades queue get the same verdict. Off = the label list as before.")]
		public readonly bool UpgradePauseParity = false;

		[Desc("Only queue construction of a new unit when above this requirement.",
			"BotLimits.MaximiseProductionCashRequirement overrides this per difficulty (DESIGN §19.1).")]
		public readonly int MaximiseProductionCashRequirement = 10000;

		[Desc("M13 tempo (BV_m13_liveness): non-zero arms the bank-saturation override on this instance.",
			"The cash bar itself is the tier's BotLimits.BankSaturationCash; SwitchCondition must exclude",
			"classic on this shared @generic instance. 0 = off, bit-identical.")]
		public readonly int BankSaturationCash = 0;

		[Desc("Ticks between samples of the enemy army for adaptive counter-production (BotLimits.AdaptiveCounterWeight).")]
		public readonly int AdaptiveObservationInterval = 250;

		[Desc("Maximum number of aircraft AI can build.",
			"If MaintainAirSuperiority is true this only applies to units not listed in AirToAirUnits.")]
		public readonly int MaxAircraft = 4;

		[Desc("If true, will always attempt to match the number of enemy air threats.")]
		public readonly bool MaintainAirSuperiority = false;

		[ConsumedConditionReference]
		[Desc("Increment switches on this shared instance (CountQueuedAircraft, ObservedAirThreats) take effect only while this condition is true",
			"(e.g. genericbot), so a shared module can be A/B-switched without changing the classic reference. Null = switches apply to every owner.")]
		public readonly BooleanExpression SwitchCondition = null;

		[Desc("CA F2p2 (71754fc06): aircraft already queued for production count towards the aircraft limits,",
			"and allied air-to-air aircraft count as part of the current air-to-air count instead of lowering the limit.",
			"Default false keeps the previous behaviour.")]
		public readonly bool CountQueuedAircraft = false;

		[Desc("CA F2p2 / DESIGN 19.5 / FOG-AIR-01: count enemy air threats (for MaintainAirSuperiority) from the observed enemy composition instead of",
			"scanning every actor in the world. While it is on, a missing provider or an empty observation counts 0 (nothing seen), never the world count.",
			"The world count is used only while it is off. Default false keeps the previous behaviour.")]
		public readonly bool ObservedAirThreats = false;

		[Desc("If MaintainAirSuperiority is true and this is non-zero,",
			"sets an upper limit for the number of air superiority aircraft.")]
		public readonly int MaxAirSuperiority = 0;

		[Desc("List of actor types to be used for air superiority.")]
		public readonly HashSet<string> AirToAirUnits = new HashSet<string>();

		[Desc("List of actor types to measure against for air superiority.")]
		public readonly HashSet<string> AirThreatUnits = new HashSet<string>();

		[Desc("If true, the bot will use compositions defined in the UnitCompositionsBotModule to determine what units to build.",
			"If false, the bot will ignore compositions and just use UnitsToBuild.")]
		public readonly bool UseCompositions = false;

		[Desc("AI_ARCHITECTURE.md §2.8b item 3 (UW-1): derive the UnitsToBuild weights from the enabled",
			"personality's RoleMix and each candidate's Versus-weighted strength instead of using the",
			"yaml shares. The yaml rows stay the membership gate; rows for units with no combat role",
			"pass through as overrides, and an active composition still wins. Off until the next",
			"increment A/B (switch group I_derived_unit_weights). Inert on classic: it carries no",
			"RoleMix and no IBotUnitRoles provider.")]
		public readonly bool UseDerivedUnitWeights = false;

		[Desc("BM_live_combat_model: the derived-weights strength term uses the balance",
			"pipeline's effective-damage model instead of the classic main-warhead DPS.",
			"False = classic numbers, bit-identical.")]
		public readonly bool UseEffectiveDamageModel = false;

		[Desc("Minimum ticks before selecting a new composition.")]
		public readonly int MinCompositionSelectInterval = 750;

		[Desc("Maximum ticks before selecting a new composition.")]
		public readonly int MaxCompositionSelectInterval = 7500;

		[Desc("TF-2 (turtle regression increment 2): percentage of spendable cash held for mobile",
			"production while the offensive pool needs replenishment — optional buildings must leave",
			"it unspent. 0 = off; essential items (yard/refinery/power/first factory) are exempt.")]
		public readonly int ReserveMobileProductionShare = 0;

		[Desc("TF-2: alive offensive-role units below which the pool counts as needing replenishment.",
			"The reserve holds only while the pool is under this floor.")]
		public readonly int ReserveArmyFloor = 8;

		[Desc("U1 (production service contract §3): feasible-candidate/fair-producer service —",
			"capable producer matched before slot, admissible candidates before the pick,",
			"bounded per-candidate retry (a rejected name leaves the set alone instead of",
			"excluding every limited name), per-category rotation over stable queue keys,",
			"and ephemeral in-pass slot/cost reservations. Gated by SwitchCondition;",
			"default off keeps the legacy path byte-identical.")]
		public readonly bool FairProducerService = false;

		[Desc("P4 (combat demand): while alive armed infantry sit below this floor, an",
			"infantry-capable queue that can legally produce one prefers it — highest combat",
			"value per cost, name tiebreak — before the normal pick. Engineers/capturers and",
			"support actors never count toward the floor (armed Infantry target-type only).",
			"0 = off. Requires FairProducerService.")]
		public readonly int CombatInfantryFloor = 0;

		[Desc("U2 (service-contract §5, Sol EB513352): retain external-request intents",
			"through local order disposition — an emitted request keeps counted coverage",
			"(EmittedPending, Unresolved after a save) instead of being consumed at emit.",
			"Distinct default-off control from FairProducerService: OFF preserves legacy",
			"request removal/count/save semantics byte-identically, including under the",
			"armed fair service. ON keeps the documented liveness limitation: no",
			"produced/death settlement exists in this slice, so a delivered unit that",
			"later dies leaves its intent counted and replacement re-request may stay",
			"suppressed — accepted bound of the experimental slice, not repaired",
			"recovery. Gated by SwitchCondition.")]
		public readonly bool BuildIntentTracking = false;

		[Desc("PROD-TRANSFER-01: a planned unit type that cannot be built hands its share to its mapped replacement (a ReplacedInQueue",
			"declaration or the single token candidate) when that replacement is buildable in the queue; the share table, or the unit roll's fraction (ub_unit_roll). Off = the old selection.")]
		public readonly bool ProdTransfer = false;

		[Desc("MCV-REBUILD-01: no construction yard, no MCV and none queued starts an MCV at once in any queue that can build one, bypassing share, idle cap, cash floor,",
			"UnitIntervals and UnitDelays. Gated by SwitchCondition; row mcv_rebuild_first.")]
		public readonly bool McvRebuildFirst = false;

		[Desc("NW-REGRESS-01 fix 1 (USER 11-28): no unit is excluded for its price. The afford, reserve and depth gates read cost 0 (the flat reserve line and the unpaid-queue overhang stay), and a roll candidate whose price",
			"is at most the bank left gets its weight times UnitAffordWeightPercent as the last step on the weights. Gated by SwitchCondition; row unit_afford_weight.")]
		public readonly bool UnitAffordWeight = false;

		[Desc("NW-REGRESS-01 fix 1: the PRIOR of the learned affordable multiplier (knob ub.afford_mult), percent, clamped 100 - 500. 200 = x2 (USER 11-28).")]
		public readonly int UnitAffordWeightPercent = 200;

		[Desc("NW-REGRESS-01 fix 1 (USER 11-28): harvesters are always built. No bank minimum on the HARV-01 target path, and a waiting harvester request starts before the pause votes with no price, reserve or share test.",
			"HarvesterOverCap stays. Needs HvHarvesterTarget for the counts and the cap. Gated by SwitchCondition; row harv_paygo.")]
		public readonly bool HarvPaygo = false;

		[Desc("Recheck harvester demand when refinery, producer or slot availability changes, and use the free producers below demand.")]
		public readonly bool HarvRequestEvent01 = false;

		[Desc("HARV-VALUE-FIRST-FREE-01: harvester value under the learned norm and no free queue: the harvester is ordered right behind the running item of the queue",
			"that finishes it first. Nothing is cancelled. Needs HvHarvesterTarget and the value target (row harv_value_target_01).")]
		public readonly bool HarvValueFirstFree = false;

		[Desc("M8-CASHGATE-01 (USER 12-12, pay-as-you-go; row paygo_upgrade): the upgrade gate never holds a paid upgrade for its full cost or for a cash reserve. " +
			"One paid upgrade at a time and the army floor stay. Needs UpgradeGate. Off = today, bit for bit.")]
		public readonly bool PaygoUpgrade = false;

		[Desc("M8-CASHGATE-01 (row paygo_opening_defence): the opening defence unit starts without its full cost banked, and the starting-cash budget is not asked. " +
			"The cap is OpeningDefenceNeedUnits. Off = today, bit for bit.")]
		public readonly bool PaygoOpeningDefence = false;

		[Desc("M8-CASHGATE-01: PRIOR of the learned number of opening defence units (knob ub.opening_defence_need, clamped 0 - 12). A quantity, never a cash amount.")]
		public readonly int OpeningDefenceNeedUnits = 3;

		[Desc("M8-CASHGATE-01 (row paygo_stale_release): a stale unit hold is released by its age alone (StaleHoldMaxTicks); StaleHoldSpareCash is not asked. " +
			"Needs CashLivenessStaleRelease. Off = today, bit for bit.")]
		public readonly bool PaygoStaleRelease = false;

		[Desc("NW-REGRESS-01 fix 1 (USER 11-28): a construction-MCV request starts before the pause votes. A rebuild (no construction yard) always; an expansion MCV only with McvExpansionCash in hand at that moment; then it builds",
			"pay-as-you-go. At most one MCV in production. Gated by SwitchCondition; row mcv_paygo.")]
		public readonly bool McvPaygo = false;

		[Desc("NW-REGRESS-01 fix 1: the PRIOR of the learned cash an expansion MCV counts as and needs to start (knob ub.mcv_expand_cash). 1000 (USER 11-28). Not read while mcv_paygo_no_cash is armed (MCV-PAYGO-CASH-01).")]
		public readonly int McvExpansionCash = 1000;

		[Desc("MCV-PAYGO-CASH-01 (USER 12-12 pay-as-you-go; PROD-R06-01): an expansion MCV needs only the live long-range opportunity, not the expansion cash. The delay, the opportunity and the single-MCV checks stay. Gated by SwitchCondition; row mcv_paygo_no_cash.")]
		public readonly bool McvPaygoNoCash = false;

		[Desc("MCV-PROMO-GATE-01 (PT1217_USER_VS_BOT_01 row 7; row mcv_promo_gate_01): an EXPANSION MCV (a construction yard stands) starts only with the mobile army at the ",
			"learned floor ub.upg_army_floor and a spare factory (a second producer, or a free place at the only one); after the learned max hold one may start. The no-yard rebuild is ",
			"never held. Promotion half: items that spend a player point are ordered only while the points exceed the point items queued or ordered, and an unlock only ",
			"while a producer of a unit it unlocks stands (the same max hold exits); the unlock whose units the army mix weights most goes first. Gated by SwitchCondition. Off = as before.")]
		public readonly bool McvPromoGate = false;

		[Desc("MCV-PROMO-GATE-01: the prior of the learned knob ub.mcv_gate_max_hold (ticks an expansion MCV may be held before one starts).")]
		public readonly int McvGateMaxHoldTicks = 4500;

		[Desc("MCV-ONLY-FACTORY-01 (row mcv_only_factory_01): with exactly one factory that can build it, an EXPANSION MCV does not start while the own fighting value is below the bot's ",
			"share of the enemy army seen in the last 1500 ticks, or while the bank is empty and the base is under attack. A rebuild without a yard and a finished MCV are never ",
			"held. Meanwhile no harvester above the learned value norm starts. Gated by SwitchCondition. Off = as before.")]
		public readonly bool McvOnlyFactory = false;

		[Desc("MCV-ONLY-FACTORY-01: the longest hold in ticks; after it one expansion MCV may start.")]
		public readonly int McvOnlyFactoryMaxHoldTicks = 1500;

		[Desc("MCV-ONLY-FACTORY-01: the bank counts as empty at or below this many credits.")]
		public readonly int McvOnlyFactoryEmptyBank = 250;

		[Desc("UPG-ARMY-BEHIND-01 (row upg_army_behind_01): a PAID upgrade-like item does not start while the own fighting value is below the bot's share of the enemy army seen in the ",
			"last 1500 ticks and the bank cannot pay for it on top of everything queued; the learned ub.upg_army_floor_max_hold ends the hold for one paid start. An item that unlocks ",
			"something waits only when no own fighting unit is left. Needs UpgradeGate. Gated by SwitchCondition. Off = as before.")]
		public readonly bool UpgradeArmyBehind = false;

		[Desc("YARD-RECOVERY-01 (row mcv_topup_slot_01): a construction MCV may take the top-up slot of a serial queue, the slot the unit roll takes before the running ",
			"item ends. Without it the roll fills the queue first and a waiting MCV request never finds an empty queue. Gated by SwitchCondition. Off = as before.")]
		public readonly bool McvTopUpSlot = false;

		[Desc("YARD-RECOVERY-01 (row yard_first_01): with no construction yard and no MCV the rebuild runs before the harvester steps, and harvesters (while one lives), ",
			"units and paid upgrades wait while the bank does not cover the MCV (at most 1500 ticks from the loss, again from its start, 3000 in all). ",
			"YARD-LOST-ONE-HARVESTER-01: until that MCV has started (3000 ticks from the loss at most), at most one harvester starts, and only with none alive and a refinery standing. Gated by SwitchCondition.")]
		public readonly bool YardFirst = false;

		[Desc("HARV-EARLY-SLOT-01 (row harv_topup_slot_01): a wanted harvester may take the top-up slot of a serial queue, before the expansion MCV and the unit roll, ",
			"while no other harvester is in a queue. Target, cap and money rules stay. Gated by SwitchCondition. Off = a harvester needs an empty queue.")]
		public readonly bool HarvTopUpSlot = false;

		[Desc("YARD-RECOVERY-01 (USER 12-22; row yard_cancel_head_01): with no yard, no MCV and every factory busy, the running item of one serial factory is cancelled ",
			"with a refund and the MCV starts there, when bank plus refund cover it. Gated by SwitchCondition. Off = the MCV waits for a slot.")]
		public readonly bool YardCancelHead = false;

		[Desc("YARD-RECOVERY-01: the prior of the learned knob yard.cancel_wait_ticks (a running item with at most this many ticks left is waited for, not cancelled).")]
		public readonly int YardCancelWaitTicks = 250;

		[Desc("HARV-01: harvesters per refinery in both directions (HarvesterTarget). Below the target (HarvesterTargetPerRefinery, code default 2,",
			"per refinery) with the bank at HarvesterTargetMinCash, a harvester starts first, before the pause votes, cash floor and army mix. At the cap (target +",
			"HarvesterCapSlackPerRefinery per refinery) no harvester type is built on any path. Gated by SwitchCondition; row hv_harvester_target.")]
		public readonly bool HvHarvesterTarget = false;

		[Desc("DEV only: observe eligible combat-unit cash admission decisions and effective economy role lists.")]
		public readonly bool UnitCashBlockedTelemetry = false;

		[Desc("CONSOLIDATE-03 P9 (b): HarvesterBotModuleCA's harvester need counts the harvesters already in a production queue (this builder's cached queued count) next to the live ones,",
			"so a harvester in the factory satisfies it and no second one is requested behind it. Needs HvHarvesterTarget (the count exists only then). Gated by SwitchCondition; row hv_module_counts_queued.")]
		public readonly bool HvModuleCountsQueued = false;

		[Desc("HARV-01: the bank a priority harvester replacement needs.")]
		public readonly int HarvesterTargetMinCash = 300;

		[Desc("HARV-01: harvesters allowed per refinery above the target before the cap holds.")]
		public readonly int HarvesterCapSlackPerRefinery = 1;

		[Desc("HARV-01: the harvester target per refinery (never below 2). The code default is 2 with a cap of 3; the generic bot sets 4 with a cap of 5 in ai.yaml (USER value rule of 12-06/12-07). The harvester module's own HarvestersPerRefinery (3 on generic) does not move it.")]
		public readonly int HarvesterTargetPerRefinery = 2;

		[Desc("HARV-FIRST-MONEY-01: at or above 2 harvesters per standing refinery a harvester below the target starts first only while money is short: " +
			"the bank does not cover the unpaid rest of everything in the own queues plus that harvester. Otherwise the free slot goes to the army mix. " +
			"Needs HvHarvesterTarget. false = a harvester below the target always starts first, as before.")]
		public readonly bool HarvesterFirstOnlyWhileMoneyShort = true;

		[Desc("HARV-01: ticks a start may stay out of the queue before a refresh treats it as refused. Until then the cached count stands, so a late order cannot exceed the cap.")]
		public readonly int HarvesterOrderLatencyTicks = 30;

		[Desc("MCV-REBUILD-01: a failed external build request frees its slot after RequestDropFailedSweepsFast sweeps instead of 250. Gated by SwitchCondition; row pb_request_slot.")]
		public readonly bool RequestSlotFastDrop = false;

		[Desc("MCV-REBUILD-01: failed sweeps after which a waiting external request is dropped when RequestSlotFastDrop is armed.")]
		public readonly int RequestDropFailedSweepsFast = 25;

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);

			if (MinCompositionSelectInterval < 0)
				throw new YamlException("MinCompositionSelectInterval must not be negative.");

			if (MaxCompositionSelectInterval < 0)
				throw new YamlException("MaxCompositionSelectInterval must not be negative.");

			if (MinCompositionSelectInterval != 0 && MaxCompositionSelectInterval != 0 &&
				MaxCompositionSelectInterval < MinCompositionSelectInterval)
				throw new YamlException("MaxCompositionSelectInterval cannot be less than MinCompositionSelectInterval.");
		}

		public override object Create(ActorInitializer init) { return new UnitBuilderBotModuleCA(init.Self, this); }
	}

	// U2 (service-contract §5, Sol dispositions 0CB8EF18/6919D6E4/EB513352): one
	// external request is an intent — Waiting until emitted, EmittedPending while
	// its local routing is unproven (and forever after IssuedToWorld: routing
	// released it, which is not delivery), Unresolved after a save boundary. Every
	// state counts once toward RequestedProductionCount so a caller can never
	// duplicate an in-flight commitment; a replayed StartProduction post-load is
	// exactly why pending coverage is never released on assumed loss.
	//
	// EB513352 mode split (BuildIntentTracking, distinct from FairProducerService):
	// OFF — emission consumes the intent outright (legacy request removal), only
	// Waiting names can exist live, and Unresolved can appear only via an
	// armed-save -> off-load crossing (coverage stays withheld and counted, never
	// reissued — the explicit off-load policy; post-armed parity is not claimed).
	// ON — emission retains coverage as EmittedPending. Liveness limitation kept
	// explicit: this slice has no produced/death settlement, so a delivered unit
	// that later dies leaves its intent counted and a replacement re-request can
	// stay suppressed (the HarvesterBotModuleCA RequestedProductionCount==0 gate).
	// That bound is accepted for the experimental slice only — it is not repaired
	// harvester/MCV recovery and not complete U2.
	public enum BuildIntentState { Waiting, EmittedPending, Unresolved }

	public sealed class BuildIntent
	{
		public readonly string Name;
		public BuildIntentState State;
		public BotOrderOutcome LastDisposition;
		internal Func<bool> HullLive;
		internal Func<bool> HullSupplied;

		// U1 review F2: consecutive failed service visits while Waiting — a request
		// that can never be served is dropped at the cap instead of logging forever.
		public int FailedSweeps;

		public BuildIntent(string name, BuildIntentState state)
		{
			Name = name;
			State = state;
			LastDisposition = BotOrderOutcome.LocallyQueued;
		}

		// Record-only: a refusal moves the intent back to Waiting — that order
		// instance never issues, so retry is legal. LocallyQueued/Deferred/
		// IssuedToWorld only annotate; the intent stays pending. The restored
		// intent gets a fresh failed-sweep budget — it DID emit once.
		public void NoteDisposition(BotOrderOutcome outcome)
		{
			LastDisposition = outcome;
			if (outcome == BotOrderOutcome.RefusedLocally)
			{
				State = BuildIntentState.Waiting;
				FailedSweeps = 0;
			}
		}
	}

	public sealed class BuildIntentLedger
	{
		readonly List<BuildIntent> intents = new List<BuildIntent>();

		public IEnumerable<BuildIntent> Entries => intents;
		public bool HasWaiting => intents.Any(i => i.State == BuildIntentState.Waiting);

		// Coverage counts every state once — withheld rather than risk a duplicate.
		// Under BuildIntentTracking=OFF only Waiting names can exist live (emit
		// consumes); Unresolved entries can only arrive via an armed-save load and
		// keep counting once so off-mode never re-requests an in-flight commitment.
		public int Count(string name) { return intents.Count(i => i.Name == name); }

		/// <summary>Requests of this name not yet emitted. Under BuildIntentTracking=ON an emitted request stays counted by <see cref="Count"/> while the production census counts it too.</summary>
		public int WaitingCount(string name) { return intents.Count(i => i.Name == name && i.State == BuildIntentState.Waiting); }

		// The production-used off/on selection (Sol EB513352). retainCoverage=false
		// is the legacy boundary: a successful emission consumes the request —
		// the intent leaves the ledger and the count drops so callers may
		// re-request. retainCoverage=true marks EmittedPending: coverage stays
		// withheld under the armed slice's documented liveness limitation.
		// Returns true iff the caller should route the order through tracking.
		public bool NoteEmitted(BuildIntent intent, bool retainCoverage)
		{
			if (!retainCoverage)
			{
				intents.Remove(intent);
				return false;
			}

			intent.State = BuildIntentState.EmittedPending;
			return true;
		}

		public BuildIntent Request(string name)
		{
			var intent = new BuildIntent(name, BuildIntentState.Waiting);
			intents.Add(intent);
			return intent;
		}

		public BuildIntent NextWaiting() { return intents.FirstOrDefault(i => i.State == BuildIntentState.Waiting); }
		public List<BuildIntent> WaitingSnapshot() { return intents.Where(i => i.State == BuildIntentState.Waiting).ToList(); }
		public bool Remove(BuildIntent intent) { return intents.Remove(intent); }
		public void Clear() { intents.Clear(); }

		public string[] WaitingNames()
		{
			return intents.Where(i => i.State == BuildIntentState.Waiting).Select(i => i.Name).ToArray();
		}

		public string[] PendingNames()
		{
			return intents.Where(i => i.State != BuildIntentState.Waiting).Select(i => i.Name).ToArray();
		}

		// Legacy QueuedBuildRequests strings are consumed into Waiting intents —
		// the ledger replaces the old list, so nothing counts twice.
		public void MigrateWaiting(IEnumerable<string> names)
		{
			foreach (var name in names)
				intents.Add(new BuildIntent(name, BuildIntentState.Waiting));
		}

		// Anything emitted at save loads Unresolved (Sol 6919D6E4): order replay
		// may reconstruct the commitment, so loss is never assumed and the intent
		// never re-requests — coverage stays withheld.
		public void LoadPending(IEnumerable<string> names)
		{
			foreach (var name in names)
				intents.Add(new BuildIntent(name, BuildIntentState.Unresolved));
		}
	}

	// U2: the runtime order→intent binding map — reference-keyed (Order has no
	// Equals override), bound before a tracked enqueue so a synchronous
	// LocallyQueued disposition resolves, and consumed by terminal outcomes.
	public sealed class BuildIntentOrderBindings
	{
		readonly Dictionary<Order, BuildIntent> byOrder = new Dictionary<Order, BuildIntent>();

		public void Bind(Order order, BuildIntent intent) { byOrder[order] = intent; }
		public void Unbind(Order order) { byOrder.Remove(order); }
		public void Clear() { byOrder.Clear(); }

		public void NoteDisposition(Order order, BotOrderOutcome outcome)
		{
			if (order == null || !byOrder.TryGetValue(order, out var intent))
				return;

			if (outcome == BotOrderOutcome.RefusedLocally || outcome == BotOrderOutcome.IssuedToWorld)
				byOrder.Remove(order);

			intent.NoteDisposition(outcome);
		}
	}

	public partial class UnitBuilderBotModuleCA : ConditionalTrait<UnitBuilderBotModuleCAInfo>, IBotTick, IBotNotifyIdleBaseUnits, IBotRequestUnitProduction, IGameSaveTraitData, IBotAircraftBuilder, INotifyActorDisposing, IBotUnitProductionGateInfo, IBotMobileSpendReserve, IBotOrderDisposition, IBotHarvesterCounts
	{
		public const int FeedbackTime = 30; // ticks; = a bit over 1s. must be >= netlag.

		// U1 review F2: failed service visits after which a Waiting external request drops.
		// Visits are FeedbackTime-spaced (~30t), so 250 sweeps is ~7500t — far beyond every
		// transient gate (UnitDelays/UnitIntervals/limits>0/cash/queue-busy all clear in
		// bounded time); a request still refused then is treated as never-passable, matching
		// the reviewer's drop-or-cap remedy (legacy dropped on first failure).
		const int RequestDropFailedSweeps = 250;

		// S1b (maintainer 2026-10-12): the flat capturer-ratio ceiling — a difficulty line may only
		// go LOWER, never higher. Clamped inside CapturerCapAdmits so the invariant is testable.
		public const int CapturerLimitPctCeiling = 10;

		readonly World world;
		readonly Player player;

		// SwitchCondition result; true when no condition is configured.
		bool switchesActive;
		bool CountQueued => Info.CountQueuedAircraft && switchesActive;
		bool ObservedThreats => Info.ObservedAirThreats && switchesActive && !ablateFogAir.Off(player, AblationIds.FogAirObserved);

		UnitComposition activeComposition;
		int activeCompositionProducedValue;
		int activeCompositionSelectedTick;
		int nextCompositionSelectTick;

		// Record-only observability for the AI match log (schema 2): the id of the
		// currently selected composition, and a transition notification keyed by tick.
		public string ActiveCompositionId => activeComposition?.Id ?? string.Empty;
		public event Action<int, string> ActiveCompositionChanged;
		readonly Dictionary<string, int> compositionLastUsedTickById = new Dictionary<string, int>();

		// U2: the intent ledger is the single request store in BOTH modes — see
		// the type block above. Under BuildIntentTracking=OFF it reproduces the
		// legacy name list exactly (Waiting names only; a successful emission
		// consumes the request); under ON it retains emitted coverage.
		// intentBindings ties an emitted Order instance to its intent until the
		// local routing disposition arrives — only ever populated while armed.
		readonly BuildIntentLedger buildIntents = new BuildIntentLedger();
		ReplacementMapCA replacementMap;
		string[] rollReplacementPlans;
		readonly HashSet<string> rollReplacementNames = new(StringComparer.Ordinal);

		// T7: the shared production census (resolved once; null = none installed, then nothing is recorded).
		IBotProductionCensus productionCensus;
		bool productionCensusResolved;
		readonly BuildIntentOrderBindings intentBindings = new BuildIntentOrderBindings();
		ActorIndex.OwnerAndNames unitsToBuild;
		readonly Dictionary<string, int> activeUnitIntervals = new Dictionary<string, int>();

		UnitCompositionsBotModule compositionsModule;
		List<UnitComposition> possibleActiveCompositions;
		TechTree techTree;

		IBotRequestPauseUnitProduction[] requestPause;
		IBotItemAwareUnitCap[] itemAwareCaps;
		IBotItemAwareUnitCap[] cappedOut = [];
		IBotUnitProductionObserver[] unitObservers;
		int idleUnitCount;
		int currentQueueIndex = 0;
		PlayerResources playerResources;
		CashBook cashBook;
		BotLimits botLimits;
		BaseBuilderBotModuleCA baseBuilder;

		// TF-2: the mobile-production reservation ledger (world-free) and the offensive-pool
		// replenish check — recomputed at the module's own cadence, so the standing share can
		// flap off the moment the pool is full while in-flight items stay tracked per sweep.
		readonly UnitSpendReservation mobileReserve = new();
		int nextPoolCheckTick;
		bool poolNeedsReplenish;

		static readonly HashSet<string> OffensiveRoles = new(StringComparer.Ordinal)
		{
			BotUnitRole.Frontline, BotUnitRole.Skirmisher, BotUnitRole.AntiInfantry,
			BotUnitRole.AntiArmour, BotUnitRole.Artillery, BotUnitRole.AntiAir,
			BotUnitRole.Gunship, BotUnitRole.Fighter, BotUnitRole.Bomber
		};

		// STAGGER-06 B044 / B045 (TIMER_TABLE_06, R2 keep the freeze): the two never-reset / episode call counters of
		// IBotTick.BotTick become BotCallPeriod (F3 c0=0, K = FeedbackTime + UnitBuilderInterval). `buildCalls` counts only
		// the calls that pass both pause guards (the old `ticks++`); `openingDefenseCalls` counts calls inside a base-builder
		// pause episode and is re-armed (`= default`) when the episode ends (the old `openingDefenseTicks = 0`). A call
		// under a foreign pause counts for neither, so the gap to the next counted call is frozen time (R2). Not saved:
		// both restarted at 0 after a load, and a default BotCallPeriod re-arms on its first call.
		BotCallPeriod buildCalls;
		BotCallPeriod openingDefenseCalls;
		int unitDelayModifier = 100;
		int unitIntervalModifier = 100;
		bool firstTick = true;

		readonly AdaptiveCounterProduction counters;
		IBotEnemyCompositionProvider compositionProvider;
		IBotPersonalityLeadProvider[] leadProviders;
		IBotUnitRoles unitRoles;

		// Cameo (§12.23, PP-1): lazy — resolved on first BuildUnit; null keeps the upstream one-queue fill.
		IBotProductionWidth productionWidth;
		IBotScaleTargets[] scaleTargets;
		readonly DerivedUnitWeights derivedUnitWeights = new DerivedUnitWeights();

		// ARMY-MIX-01 (USER P0): per queue type, the wave roles this builder could build at its last pick (tick-stamped), and the tick up to
		// which a pick for a missing role counts as covering it. Both stay empty while the squad manager's WaveMixEnabled is off.
		readonly Dictionary<string, (int Tick, HashSet<string> Roles)> waveMixAvailable = [];
		readonly Dictionary<string, int> waveMixCoveredUntil = new(StringComparer.Ordinal);
		const int WaveMixAvailableFreshTicks = 600;

		// U1 (service-contract §3): the switch-gated fair-service arm and its per-category
		// rotation cursor over stable queue keys ("actorID|queueType") — a visit resumes
		// AFTER the last examined producer instead of always re-walking the head.
		bool FairService => switchesActive && Info.FairProducerService && !ablateFairProducer.Off(player, AblationIds.FairProducer);

		// B6 (M8 addendum 06/07/09): the unit-pass cash gates are off while this is true. The switch lives on the base builder
		// (BaseBuilderBotModuleCAInfo.UnitAdmissionB6, armed in BaseBuilderBotModuleCA@generic); no base builder = off = today.
		bool B6On => baseBuilder != null && baseBuilder.UnitAdmissionB6On;
		AblationLatch ablateCashReserveRemoval;
		bool CashReserveRemovalOn => Info.RemoveSavingCashHolds && !ablateCashReserveRemoval.Off(player, AblationIds.CashReserveRemoval);


		// ABLATE-01 hooks (DEV-only provider; absent in release = always on): one cached answer per row.
		AblationLatch ablateFairProducer, ablateRoleMix, ablateDerivedWeights, ablateQueueDepth, ablateRecovery, ablateUpgradeService, ablateUpgradeBuildingAddons, ablateUpgradeOnce, ablateCapturerStrict, ablateCapturerWorkers, ablateUnitMixCapturer;
		AblationLatch ablateMcvRebuild, ablateRequestSlot; // MCV-REBUILD-01
		AblationLatch ablateFogAir; // FOG-AIR-01 (row fog_air_observed): off = the legacy world count of enemy aircraft
		bool McvRebuildOn => switchesActive && Info.McvRebuildFirst && !ablateMcvRebuild.Off(player, AblationIds.McvRebuildFirst);
		int RequestDropSweeps => McvRebuildCA.DropLimit(switchesActive && Info.RequestSlotFastDrop && !ablateRequestSlot.Off(player, AblationIds.RequestSlot),
			RequestDropFailedSweeps, Info.RequestDropFailedSweepsFast);

		// PROD-BUSY-01: one switch and one ablation row each. With both on, every queue is served every pass, so the PR-2 depth horizon
		// (visitGapTicks = the gap to this bot's next pass) is also the gap to that queue's next service.
		AblationLatch ablateIdleCap, ablateIdleCapTiered, ablateIdleQueueFloor, ablateUnitMix, ablateFirstRound, ablateLaneIdle;

		// PROD-FIX-01: one switch and one ablation row each.
		AblationLatch ablateUnitReserve, ablateRotateStart, ablateSatBatch, ablateIntervalElapsed, ablateNoUnitFloor;
		bool UnitReserveExclOn => switchesActive && Info.UnitReserveExclUpgrades && !ablateUnitReserve.Off(player, AblationIds.ProdFixUnitReserveExclUpgrades);
		bool RotateStartOn => switchesActive && Info.RotateStart && !ablateRotateStart.Off(player, AblationIds.ProdFixRotateStart);
		AblationLatch ablateRotateLive;
		bool RotateLiveOn => switchesActive && Info.RotateLiveQueues && !ablateRotateLive.Off(player, AblationIds.ProdFixRotateLiveQueues);
		int liveTurnIndex = -1;
		bool SatBatchOn => switchesActive && Info.SatBatchConsistent && !ablateSatBatch.Off(player, AblationIds.ProdFixSatBatchConsistent);
		bool IntervalElapsedOn => switchesActive && Info.IntervalElapsed && !ablateIntervalElapsed.Off(player, AblationIds.ProdFixIntervalElapsed);
		bool NoUnitFloorOn => switchesActive && Info.NoUnitFloor && !ablateNoUnitFloor.Off(player, AblationIds.ProdFixNoUnitFloor);
		int lastIntervalTick = -1;
		bool IdleQueueFloorOn => switchesActive && Info.IdleQueueFloor && !ablateIdleQueueFloor.Off(player, AblationIds.ProdBusyIdleQueueFloor);
		bool LaneIdleOn => switchesActive && Info.LaneIdleOne && !ablateLaneIdle.Off(player, AblationIds.ProdBusyLaneIdle);

		// UNIT-MIX-01 (um_category_floor): the army keeps a minimum VALUE share in infantry (and aircraft once an airfield exists). The queue types of a category below its floor
		// are served first on every pass and their idle queue takes the best buildable unit (fair-service pick below). One census per world tick.
		bool UnitMixOn => switchesActive && Info.UnitMixCategoryFloor && !ablateUnitMix.Off(player, AblationIds.UnitMixCategoryFloor);
		// CONSOLIDATE-01 C8: firstItemRoundPass is true only while the first-item round of a pass runs (a queue that already holds an item is left for the depth round).
		bool FirstItemRoundOn => switchesActive && Info.UnitFirstItemRound && FairService && !ablateFirstRound.Off(player, AblationIds.UnitFirstItemRound);

		// UNIT-ALL-01 (ub_unit_roll): one fraction roll over the listed types; see ChooseRollUnit. rollOrdered = the types this bot has ever ordered (first-of-each),
		// rollPersonality = the granted personality-<name> condition, rollFirst = the pick in hand is a first-of-each pick (the aircraft caps are waived once per type).
		AblationLatch ablateUnitRoll;
		bool UnitRollOn => switchesActive && Info.UnitRoll && FairService && !ablateUnitRoll.Off(player, AblationIds.UnitRoll);
		readonly HashSet<string> rollOrdered = new(StringComparer.Ordinal);

		// UNIT-ALL-01 parameter table: the one place the roll reads its numbers from (fractions, personality bias, ramp, profile strengths, floor); a learner overrides per player through it (LEARN-MULT-01).
		UnitRollTable rollTable;
		public UnitRollTable RollParameters => rollTable ??= new UnitRollTable(Info.UnitsToBuild, Info.UnitRollBias, Info.UnitRollBiasLate, Info.UnitRollProfiles, Info.UnitRollFloorPct, Info.UnitRollRampTicks,
				Info.UnitRollFirstBoost, Info.UnitRollFirstRampTicks, Info.UnitRollFirstCap,
				Info.CoreFocusSharePct, Info.CoreFocusCount, Info.CoreFocusMaxPct, Info.CoreFocusBankPct, Info.TechLeanTopPct, Info.TechLeanBankPct,
				Info.UnitRollFirstDueTicks, Info.UnitRollFirstDueCash);
		internal UpgradeRoleIndexCA UpgradeRoles { get; private set; }
		// ub.roll.* learnables (the table's override seam): a learned value is the yaml prior scaled by the provider's permille (RefineryLearn's rule) and clamped to the knob's bounds.
		// With no provider, or no value for the knob, the override is cleared and the yaml value stands (behaviour unchanged).
		IBotLearnedKnobs rollKnobs;
		bool rollKnobsResolved;
		int rollKnobsTick = int.MinValue;

		// The floor's fixed hard bound (not learned): min > 0 so production never fully stops, max <= 100.
		const int RollFloorMin = 1;
		const int RollFloorMax = 100;

		void ResolveRollKnob(string key, int prior, int min, int max) => ResolveRollKnob(key, "ub.roll." + key, prior, min, max);

		void ResolveRollKnob(string key, string knob, int prior, int min, int max)
		{
			if (rollKnobs != null && rollKnobs.TryResolvePermille(knob, out var permille))
				RollParameters.Override(key, (int)Math.Clamp(((long)prior * Math.Max(0, permille) + 500) / 1000, min, max));
			else
				RollParameters.ClearOverride(key);
		}

		// A perf budget, not a behaviour number: the pass runs once per this many ticks (LearnAll refreshes its own cache on the same period). Every roll in between sees the same values.
		const int RollKnobsPeriod = 250;

		// ALLOC-BOT-REUSE-01 site 2: the table key, the learned knob and the yaml value of every listed type, in the order of UnitsToBuild. Built at the
		// first pass and kept, because the names and the yaml values never change in a game; only the learned value is read at every pass.
		(string Key, string Knob, int Prior)[] rollFractionKnobs;

		(string Key, string Knob, int Prior)[] FractionKnobs()
		{
			var knobs = new (string Key, string Knob, int Prior)[Info.UnitsToBuild.Count];
			var i = 0;
			foreach (var unit in Info.UnitsToBuild)
			{
				var key = UnitRollTable.FractionKey(unit.Key);
				knobs[i++] = (key, "ub.roll." + key, unit.Value);
			}

			return knobs;
		}

		// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
		void ApplyLearnedRollKnobs()
		{
			if (rollKnobsTick != int.MinValue && world.WorldTick - rollKnobsTick < RollKnobsPeriod)
				return;

			rollKnobsTick = world.WorldTick;
			if (!rollKnobsResolved)
			{
				rollKnobsResolved = true;
				rollKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			// R3 (b): the owed horizon rides this seam (the 250-tick cadence): the prior scaled by the learned ub.roll.owed_horizon, clamped 1..1000; the prior alone with no provider.
			rollOwedHorizon = Math.Clamp(Info.UnitRoleOwedHorizon, 1, 1000);
			if (rollKnobs != null && rollKnobs.TryResolvePermille("ub.roll.owed_horizon", out var owedPermille))
				rollOwedHorizon = (int)Math.Clamp(((long)Info.UnitRoleOwedHorizon * Math.Max(0, owedPermille) + 500) / 1000, 1, 1000);

			ResolveRollKnob(UnitRollTable.FloorKey, Info.UnitRollFloorPct, RollFloorMin, RollFloorMax);

			// The family knobs: each listed type's fraction, each personality bias (early and late) and each mode-profile strength. The priors are the yaml values; the keys are the table's own.
			rollFractionKnobs ??= FractionKnobs();
			foreach (var (key, knob, prior) in rollFractionKnobs)
				ResolveRollKnob(key, knob, prior, 0, UnitRollTable.MaxValue);

			if (Info.UnitRollBias != null)
				foreach (var bias in Info.UnitRollBias)
					ResolveRollKnob("bias." + bias.Key, bias.Value, 0, UnitRollTable.MaxValue);

			if (Info.UnitRollBiasLate != null)
				foreach (var bias in Info.UnitRollBiasLate)
					ResolveRollKnob("biaslate." + bias.Key, bias.Value, 0, UnitRollTable.MaxValue);

			if (Info.UnitRollProfiles != null)
				foreach (var profile in Info.UnitRollProfiles)
					ResolveRollKnob(UnitRollTable.StrengthKey(profile.Key), profile.Value, 0, UnitRollTable.MaxValue);
		}

		string rollPersonality = "";
		bool rollFirst;

		// P5 a3: the roll's one draw (this module's RNG stream, one Next(bound) call) handed to the pick arbiter; created once, no allocation per roll.
		Func<int, int> rollDraw;

		Func<int, int> RollDraw => rollDraw ??= n => BotRng.For(player, nameof(UnitBuilderBotModuleCA)).Next(n);

		// TIER-MIX-01 (row ub_tech_lean): the dearest price in the pool of the fill in hand (set by ChooseRollUnit, read by the afford gate; stays 0 while the row is off).
		AblationLatch ablateTechLean;
		bool TechLeanOn => UnitRollOn && Info.TechLeanTopPct > 0 && !ablateTechLean.Off(player, AblationIds.UnitTechLean);
		int rollPoolMaxCost;
		readonly List<long> rollScores = [];

		// FIRST-COPY-DUE-01 (row ub_first_copy_due): per never-ordered type, the credited ticks of its due clock and the tick of the last advance. Both only move while the row is on.
		AblationLatch ablateFirstCopyDue;
		bool FirstCopyDueOn => UnitRollOn && Info.FirstCopyDue && !ablateFirstCopyDue.Off(player, AblationIds.UnitFirstCopyDue);
		readonly Dictionary<string, long> rollDueCredit = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> rollDueAt = new(StringComparer.Ordinal);

		// PERF-BOTTICK-01 (row ub_affordable_pool): the fill's cash state for the roll's afford filter, set just before each pick; rollNoneAffordable = the last roll found no member that passes.
		readonly record struct RollCash(ProducerServiceBatch Batch, int Held, bool DepthQueue, long UnpaidQueued);
		AblationLatch ablateAffordablePool;
		bool AffordablePoolOn => UnitRollOn && Info.AffordablePool && !ablateAffordablePool.Off(player, AblationIds.UnitAffordablePool);
		RollCash rollCash;
		bool rollNoneAffordable;

		// The first tick each listed type was seen buildable in a roll (the first-build boost escalates with the time it stays unbuilt).
		readonly Dictionary<string, int> rollAvailableSince = new(StringComparer.Ordinal);
		bool firstItemRoundPass;
		readonly Dictionary<string, string> firstRoundSavedCursors = new(StringComparer.Ordinal);
		int unitMixTick = -1;
		List<string> unitMixDeficitQueues = [];
		readonly Dictionary<string, UnitMixCategory> unitMixCategoryByName = new(StringComparer.Ordinal);

		UnitMixCategory UnitMixCategoryOf(ActorInfo info)
		{
			if (AirDropOn && DropTypes.ContainsKey(info.Name))
				return UnitMixCategory.None;

			if (unitMixCategoryByName.TryGetValue(info.Name, out var category))
				return category;

			// Unarmed units (harvesters, transports), capturers and carrier slaves are not army value. ub_unitmix_capturer: the capturer is the cap's own IsCapturer (strict, workers out) instead of the raw Captures trait.
			var capturer = UnitMixCapturerOn ? IsCapturer(info) || IsWorker(info) : info.HasTraitInfo<CapturesInfo>();
			var counts = info.TraitInfos<ArmamentInfo>().Any(arm => arm.WeaponInfo != null) && !capturer && !info.HasTraitInfo<CarrierSlaveInfo>();
			category = !counts ? UnitMixCategory.None
				: info.HasTraitInfo<AircraftInfo>() ? UnitMixCategory.Aircraft
				: IsArmedInfantry(info, capturer) ? UnitMixCategory.Infantry
				: info.HasTraitInfo<MobileInfo>() ? UnitMixCategory.Other
				: UnitMixCategory.None;
			return unitMixCategoryByName[info.Name] = category;
		}

		List<string> UnitMixDeficitQueues()
		{
			if (unitMixTick == world.WorldTick)
				return unitMixDeficitQueues;

			unitMixTick = world.WorldTick;
			unitMixDeficitQueues = [];
			var infantryQueues = Info.IdleQueueFloorQueues.Where(t => AIUtils.FindQueues(player, t).Any()).ToList();
			var aircraftQueues = Info.UnitMixAircraftQueues.Where(t => AIUtils.FindQueues(player, t).Any()).ToList();
			if (infantryQueues.Count == 0 && aircraftQueues.Count == 0)
				return unitMixDeficitQueues;

			var manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstEnabledTraitOrDefault();
			var census = new Dictionary<UnitMixCategory, long>();
			foreach (var a in OwnPositionable())
				if (a.Owner == player && !a.IsDead && a.IsInWorld)
					UnitMixFloorCA.Add(census, UnitMixCategoryOf(a.Info), a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);

			// what is already in production counts too, so a queue is not pushed again for units it has on order
			foreach (var q in AIUtils.SharedQueues(world).Where(p => p.Actor.Owner == player).Select(p => p.Trait))
				foreach (var item in q.AllQueued())
					UnitMixFloorCA.Add(census, UnitMixCategoryOf(item.ActorInfo), item.ActorInfo.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);

			foreach (var category in UnitMixFloorCA.Deficits(census, infantryQueues.Count > 0, manager?.Info.UnitMixInfantryFloorPct ?? 20,
				aircraftQueues.Count > 0, manager?.Info.UnitMixAircraftFloorPct ?? 10))
				unitMixDeficitQueues.AddRange(category == UnitMixCategory.Infantry ? infantryQueues : aircraftQueues);

			return unitMixDeficitQueues;
		}
		bool IdleCapOn => switchesActive && Info.ShareTestNeverIdles && !ablateIdleCap.Off(player, AblationIds.ProdBusyIdleCap);
		bool TieredIdleCapOn => switchesActive && Info.TieredIdleCap && !ablateIdleCapTiered.Off(player, AblationIds.ProdBusyIdleCapTiered);

		/// <summary>PROD-BUSY-03b: this bot's idle-unit limit (the tier value while pb_idle_cap_tiered is on, else IdleBaseUnitsMaximum).</summary>
		public int IdleUnitsLimit => ProdBusyCA.IdleLimit(TieredIdleCapOn, botLimits?.Info.IdleBaseUnitsMaximum ?? -1, Info.IdleBaseUnitsMaximum);

		/// <summary>PROD-BUSY-03b: idle base units as last reported by the squad manager.</summary>
		public int IdleUnitCount => idleUnitCount;

		/// <summary>PROD-BUSY-03b: idle base units at or over the limit (TEAM-LEAD forced-push trigger).</summary>
		public bool IdleAtLimit => idleUnitCount >= IdleUnitsLimit;

		// INFANTRY-REJECT-LOG-01 (DEV only): why the infantry queues end a pass idle. Compiled in only with CAMEO_DEV_LOGGING (official builds: constant false, nothing fed).
		readonly InfantryRejectLogCA infantryRejectLog = new();
#if CAMEO_DEV_LOGGING
		bool InfantryRejectLogOn => world.WorldActor.TraitOrDefault<CameoLogHub>()?.Sink.Enabled == true;
#else
		bool InfantryRejectLogOn => false;
#endif
		AblationLatch ablateAllFactories, ablateAllCategories, ablateThroughPauseResearch, ablateThroughPauseUpgrade, ablateThroughPauseAddon;
		bool AllFactoriesOn => switchesActive && Info.ServeAllFactories && !ablateAllFactories.Off(player, AblationIds.ProdBusyAllFactories);
		bool AllCategoriesOn => switchesActive && Info.ServeAllCategories && !ablateAllCategories.Off(player, AblationIds.ProdBusyAllCategories);

		// PROD-BUSY-02: a served queue type whose paid items ignore the pause votes (per-type switch + ablation row).
		bool ServedThroughPause(string queueType)
		{
			if (Array.IndexOf(Info.UpgradeServiceThroughPause, queueType) < 0)
				return false;

			return queueType switch
			{
				"Research" => !ablateThroughPauseResearch.Off(player, AblationIds.ProdBusyResearchThroughPause),
				"Upgrades" => !ablateThroughPauseUpgrade.Off(player, AblationIds.ProdBusyUpgradeThroughPause),
				"Addons" => !ablateThroughPauseAddon.Off(player, AblationIds.ProdBusyAddonThroughPause),
				_ => false,
			};
		}

		bool UpgradeServiceOn => switchesActive && Info.UpgradeService && !ablateUpgradeService.Off(player, AblationIds.UpgradeService);

		bool UpgradeOnceOn => Info.UpgradeOnceRegistry && !ablateUpgradeOnce.Off(player, AblationIds.UpgradeOnceRegistry);

		// ub_capturer_strict: a capturer for the cap / the armed-infantry denominator (genericbot only through switchesActive; classic keeps the old rule)
		bool CapturerStrictOn => switchesActive && Info.CapturerStrict && !ablateCapturerStrict.Off(player, AblationIds.CapturerStrict);

		// ub_capturer_workers: a Harvester-trait unit is invisible to the capturer cap, both as a capturer and as armed infantry (classic: switchesActive false = the old rule)
		bool CapturerWorkersOn => switchesActive && Info.CapturerSkipsWorkers && !ablateCapturerWorkers.Off(player, AblationIds.CapturerWorkers);
		bool IsWorker(ActorInfo info) => CapturerWorkersOn && info.HasTraitInfo<HarvesterInfo>();

		// ub_unitmix_capturer: the unit-mix census asks the cap's own capturer rule
		bool UnitMixCapturerOn => switchesActive && Info.UnitMixCapturerClass && !ablateUnitMixCapturer.Off(player, AblationIds.UnitMixCapturer);

		BitSet<CaptureType> capturerTypes;
		bool capturerTypesSet;
		HashSet<string> capturerClassLogged;

		bool IsCapturer(ActorInfo info)
		{
			var old = info.HasTraitInfo<CapturesInfo>();
			if (!old)
				return false;

			if (!CapturerStrictOn)
				return CapturerClass.CountsForCap(true, IsWorker(info));

			if (!capturerTypesSet)
			{
				capturerTypes = new BitSet<CaptureType>(Info.CapturerCaptureTypes);
				capturerTypesSet = true;
			}

			var strict = CapturerClass.IsStrict(info.TraitInfos<CapturesInfo>().Select(c => c.CaptureTypes), capturerTypes);
			var worker = IsWorker(info);
			CapturerClassLog(info.Name, strict, worker);
			return CapturerClass.CountsForCap(strict, worker);
		}

		// ub_capturer_class (DEV, once per type): tick,seat,ub_capturer_class,type,,1 when strict calls it a capturer (the old rule said yes for every type that reaches this row);
		// 2 when ub_capturer_workers takes a Harvester-trait unit out of the cap (the militia and the peasant)
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CapturerClassLog(string name, bool strict, bool worker)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			capturerClassLogged ??= new HashSet<string>(StringComparer.Ordinal);
			if (capturerClassLogged.Add(name))
				RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_capturer_class,{name},,{(worker ? 2 : strict ? 1 : 0)}");
		}

		// UPG-ADDONS: the BuildingAddons queue is its own toggle (the rest of the service is unchanged by it).
		bool UpgradeQueueServed(string category) =>
			category != "BuildingAddons" || (Info.UpgradeBuildingAddons && !ablateUpgradeBuildingAddons.Off(player, AblationIds.UpgradeBuildingAddons));

		// UPGRADE-COVERAGE: the once-done registry of this player's upgrade-like items (fed when the item completes).
		readonly UpgradeCompletions upgradeDone = new();

		/// <summary>The once-done registry (the DEV coverage rows read it).</summary>
		public UpgradeCompletions UpgradeRegistry => upgradeDone;

		// PR-2 queue depth (fair path only): world ticks between this bot's last two passes. Round-robin makes it long;
		// a single-slot queue is topped up while its loaded build time is shorter than this gap (QueueDepthCA).
		// 0 until two passes were seen, which keeps the old "fill only an empty queue" rule on the first pass.
		int lastPassTick = -1;
		int visitGapTicks;
		bool DepthOn => FairService && visitGapTicks > 0 && !ablateQueueDepth.Off(player, AblationIds.QueueDepth);
		bool DerivedWeightsOn => Info.UseDerivedUnitWeights && !ablateDerivedWeights.Off(player, AblationIds.DerivedWeights);

		// U2 (Sol EB513352): the intent ledger's coverage-retaining semantics arm
		// only behind their own default-off switch — OFF keeps request removal,
		// count and save output byte-identical to the pre-U2 module (a successful
		// emission consumes the request), under either FairService branch.
		bool IntentTracking => switchesActive && Info.BuildIntentTracking;
		readonly Dictionary<string, string> serviceCursorByCategory = new(StringComparer.Ordinal);

		int CounterWeight => botLimits?.Info.AdaptiveCounterWeight ?? 0;

		// PROD-IDLE_PLAN_05: the TOTAL share of all unnamed buildable roles together, on the difficulty
		// line (10 + r). Negative (line not written) = no unnamed share. Read by both RoleMix consumers.
		int RoleMixUnnamedPct => botLimits != null ? botLimits.Info.RoleMixUnnamedTotalPct : -1;

		int MaximiseProductionCash => botLimits != null && botLimits.Info.MaximiseProductionCashRequirement >= 0
			? botLimits.Info.MaximiseProductionCashRequirement : Info.MaximiseProductionCashRequirement;

		// S1 (FINDINGS_2026-10-12 §3): engineer:combat-infantry ratio cap — OFF for classic
		// (switchesActive is only ever true under genericbot), so a bot's share of the
		// unit mix can never stack capturers past the difficulty-scaled portion of its
		// infantry. Difficulty ladder wins over the module default, like every BotLimits override.
		int CapturerLimitPct
		{
			get
			{
				if (!switchesActive)
					return 0;
				if (botLimits != null && botLimits.Info.CapturerInfantryLimitPct >= 0)
					return botLimits.Info.CapturerInfantryLimitPct;
				return Info.CapturerInfantryLimitPct;
			}
		}

		// S1 pure seam: cap = floor(armed infantry * pct / 100) + the capturable-target allowance,
		// floored at capturerMinimumUnits so capture capability survives an empty infantry count.
		// S1b tightens it (ENGINEER-CAP-10PCT): pct never exceeds CapturerLimitPctCeiling (a
		// difficulty may only go lower), at most one capturer sits in production, and completions
		// keep a minimum interval while no known target justifies the allowance. Self-correcting:
		// over-cap engineers die back or succeed before more queue.
		public static bool CapturerCapAdmits(int capturerLimitPct, int capturerUnits, int armedInfantryUnits,
			int capturerMinimumUnits, int capturerAllowanceMax, int knownCapturableTargets,
			int queuedCapturers, int ticksSinceLastCompletion, int completionIntervalTicks)
		{
			var pct = Math.Min(CapturerLimitPctCeiling, Math.Max(0, capturerLimitPct));
			if (pct <= 0)
				return true;

			// One capturer in production at a time: a queued or building one blocks the next.
			if (queuedCapturers >= 1)
				return false;

			var allowance = Math.Min(Math.Max(0, capturerAllowanceMax), Math.Max(0, knownCapturableTargets));

			// Minimum interval between completions — skipped while free targets remain.
			if (allowance <= 0 && completionIntervalTicks > 0 && ticksSinceLastCompletion >= 0 &&
				ticksSinceLastCompletion < completionIntervalTicks)
				return false;

			var cap = Math.Max(capturerMinimumUnits, (int)Math.Floor(armedInfantryUnits * (long)pct / 100.0)) + allowance;
			return capturerUnits < cap;
		}

		// F1 (lead ruling 2026-10-12): the cap is armed only above 0 — hoisted ahead of
		// the world scan so an off cap (classic, where CapturerLimitPct reads 0) never
		// pays the army walk. CapturerCapAdmits keeps its own <=0 admit as the invariant.
		public static bool CapturerCapActive(int capturerLimitPct) => capturerLimitPct > 0;

		// "Combat infantry" for the ratio: an actor the enemy would target as Infantry
		// (the Infantry targetable type, the same marker squads use) that actually carries
		// a weapon. Capture bodies, unarmed medics/mechanics and slaved units never count.
		static readonly BitSet<TargetableType> InfantryTargetTypes = new("Infantry");

		static bool IsArmedInfantry(ActorInfo info, bool capturer) =>
			info.GetAllTargetTypes().Overlaps(InfantryTargetTypes) &&
			!capturer &&
			!info.HasTraitInfo<CarrierSlaveInfo>() &&
			info.TraitInfos<ArmamentInfo>().Any(arm => arm.WeaponInfo != null);

		// the cap's armed-infantry test: the capturer rule of IsCapturer, and a worker (ub_capturer_workers) is never one (peasants and militia carry weapons and would inflate the denominator)
		bool IsArmedInfantryForCap(ActorInfo info) => !IsWorker(info) && IsArmedInfantry(info, IsCapturer(info));

		// Counts are world-state per tick; ShouldBuild may see several capturer
		// candidates in one queue pass, so scan once and cache.
		int capturerCountsTick = -1, capturerUnitsCached, armedInfantryCached;
		int capturerUnitsLastSample, lastCapturerCompletionTick = -1;

		void CapturerArmyCounts(out int capturerUnits, out int armedInfantryUnits)
		{
			if (capturerCountsTick == world.WorldTick)
			{
				capturerUnits = capturerUnitsCached;
				armedInfantryUnits = armedInfantryCached;
				return;
			}

			capturerCountsTick = world.WorldTick;
			capturerUnitsCached = 0;
			armedInfantryCached = 0;
			foreach (var actor in OwnInWorld().Where(actor => actor.Owner == player && !actor.IsDead && actor.IsInWorld))
			{
				var info = actor.Info;
				if (IsWorker(info))
					continue;

				if (IsCapturer(info))
					capturerUnitsCached++;
				else if (IsArmedInfantryForCap(info))
					armedInfantryCached++;
			}

			// S1b: a rising capturer count is a completion (or any gain): stamp it so the pacing
			// interval measures from the last capturer that actually finished.
			if (capturerUnitsCached > capturerUnitsLastSample)
				lastCapturerCompletionTick = capturerCountsTick;
			capturerUnitsLastSample = capturerUnitsCached;

			capturerUnits = capturerUnitsCached;
			armedInfantryUnits = armedInfantryCached;
		}

		// S1b: KNOWN uncaptured capturable targets, reported by the engineer owner (none = 0).
		// Resolved lazily — the provider's own conditions settle after Created; per-tick cached.
		IBotCapturerTargetAllowance capturerAllowanceProvider;
		int capturerAllowanceTick = -1, capturerAllowanceCached;

		int CapturerAllowance()
		{
			if (capturerAllowanceTick != world.WorldTick)
			{
				capturerAllowanceTick = world.WorldTick;
				capturerAllowanceProvider ??= player.PlayerActor
					.TraitsImplementing<IBotCapturerTargetAllowance>().FirstEnabledTraitOrDefault();
				capturerAllowanceCached = capturerAllowanceProvider?.CapturerTargetAllowance ?? 0;
			}

			// Cache only real targets. A scout death or completion can close the floor within the tick.
			return ScoutAllowance(capturerAllowanceCached, capturerAllowanceCached == 0 &&
				capturerAllowanceProvider?.CapturerScoutOpportunity == true, TicksSinceLastCapturerCompletion(), EngineerCompletionInterval);
		}

		public static int ScoutAllowance(int known, bool opportunity, int elapsed, int interval)
		{
			if (known != 0 || !opportunity || (elapsed >= 0 && elapsed < interval))
				return known;

			return 1;
		}

		// S1b: capturers sitting in our own production queues — one in production at a time.
		// PERF-UB-SHARED-LISTS-01: counted once per tick, from the shared queue list. Nothing queues or removes an item inside a bot visit: the bot's orders act
		// in a later tick, and what this visit has already emitted is in PendingCapturers, which every caller adds itself.
		int queuedCapturersTick = -1, queuedCapturersCached;

		int QueuedCapturers()
		{
			if (queuedCapturersTick != world.WorldTick)
			{
				queuedCapturersTick = world.WorldTick;
				queuedCapturersCached = CountCapturers(AIUtils.FindEnabledQueues(player));
			}

#if CAMEO_DEV_LOGGING
			QueuedCapturersParity();
#endif
			return queuedCapturersCached;
		}

		int CountCapturers(IEnumerable<ProductionQueue> queues)
		{
			var count = 0;
			foreach (var q in queues)
				foreach (var item in q.AllQueued())
					if (world.Map.Rules.Actors.TryGetValue(item.Item, out var queued) && IsCapturer(queued))
						count++;

			return count;
		}

#if CAMEO_DEV_LOGGING
		int queuedCapturersUses;

		// DEV proof: on every 8th use the kept count must equal the old walk of the whole world. The first check writes one row, a difference always does.
		void QueuedCapturersParity()
		{
			if (queuedCapturersUses++ % 8 != 0)
				return;

			using var check = DevCheckClock.Check();
			var fresh = CountCapturers(OpenRA.Mods.Common.AIUtils.FindQueuesByCategory(player).SelectMany(group => group));
			if (fresh != queuedCapturersCached || queuedCapturersUses == 1)
				Log.Write("debug", $"UB-SHARED-LISTS-01 {(fresh == queuedCapturersCached ? "ok" : "MISMATCH")} list=queued_capturers player={player.InternalName} kept={queuedCapturersCached} fresh={fresh} tick={world.WorldTick}");
		}
#endif

		// S1b: the difficulty-line pacing interval (BotLimits value; 0 = off) and the ticks since
		// the last detected capturer completion (-1 until the first one finishes).
		int EngineerCompletionInterval =>
			botLimits != null && botLimits.Info.EngineerCompletionIntervalTicks >= 0
				? botLimits.Info.EngineerCompletionIntervalTicks : Info.EngineerCompletionIntervalTicks;

		int TicksSinceLastCapturerCompletion() =>
			lastCapturerCompletionTick < 0 ? -1 : world.WorldTick - lastCapturerCompletionTick;

		// BV_m13_liveness arm: the module field is only a flag, the cash bar is the tier's
		// BotLimits value. Classic shares this instance but never carries genericbot, so
		// SwitchCondition keeps the whole override inert there.
		int BankSaturationThreshold => switchesActive && Info.BankSaturationCash > 0 && botLimits != null
			? Math.Max(0, botLimits.Info.BankSaturationCash) : 0;

		public UnitBuilderBotModuleCA(Actor self, UnitBuilderBotModuleCAInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			counters = new AdaptiveCounterProduction(world, player);
			switchesActive = info.SwitchCondition == null;
		}

		public override IEnumerable<VariableObserver> GetVariableObservers()
		{
			foreach (var observer in base.GetVariableObservers())
				yield return observer;

			if (Info.SwitchCondition != null)
				yield return new VariableObserver(SwitchConditionChanged, Info.SwitchCondition.Variables);

			if (Info.UnitRoll && Info.UnitRollPersonalities.Length > 0)
				yield return new VariableObserver(RollPersonalityChanged, Info.UnitRollPersonalities.Select(p => "personality-" + p));
		}

		// UNIT-ALL-01: the personality this bot runs, read from its granted personality-<name> condition (first listed name that is granted).
		void RollPersonalityChanged(Actor self, IReadOnlyDictionary<string, int> conditions)
		{
			rollPersonality = UnitRoll.PersonalityOf(Info.UnitRollPersonalities, p => conditions.TryGetValue("personality-" + p, out var granted) && granted > 0);
		}

		void SwitchConditionChanged(Actor self, IReadOnlyDictionary<string, int> conditions)
		{
			switchesActive = Info.SwitchCondition.Evaluate(conditions);
		}

		protected override void Created(Actor self)
		{
			if (Info.ProdTransfer)
			{
				replacementMap = ReplacementMapCA.Build(ReplacementMapCA.FactsFrom(self.World.Map.Rules.Actors.Values));
				if (Info.UnitsToBuild != null)
					rollReplacementPlans = replacementMap.MappedPlans(Info.UnitsToBuild.Keys);
			}

			// Special case handling is required for the Player actor.
			// Created is called before Player.PlayerActor is assigned,
			// so we must query player traits from self, which refers
			// for bot modules always to the Player actor.
			RegisterDecisionLog();
			requestPause = self.TraitsImplementing<IBotRequestPauseUnitProduction>().ToArray();
			itemAwareCaps = self.TraitsImplementing<IBotItemAwareUnitCap>().ToArray();
			playerResources = self.Owner.PlayerActor.Trait<PlayerResources>();
			cashBook = self.Owner.PlayerActor.Trait<CashBook>();
			techTree = self.Owner.PlayerActor.TraitOrDefault<TechTree>();

			// PROD-FIX-02 D (Fable 237873a4 N4, Orchestrator GO; USER perf rule: static work at load): the unlock set is a rules scan, built here, never mid-game.
			// TECH-UPGRADE-01: the upgrade service orders its items by it, so it is built for the service too.
			if (Info.UpgradeService || Info.UpgradeArmyFloorExit)
				UpgradeUnlockRequired();

			IndexAirDrops();
			IndexEmptyHulls();
			if (Info.UpgradeRoleValue)
				UpgradeRoles = UpgradeRoleIndexCA.For(self.World, Info.UpgradeServiceQueues);

			// UB-PICK-FU-01 (c): the aircraft and Buildable facts of every actor type are read once here, at load; the ruleset is fixed for a game.
			foreach (var info in self.World.Map.Rules.Actors.Values)
				aircraftTypeFacts[info] = new AircraftTypeFacts(info.TraitInfoOrDefault<AircraftInfo>() != null, info.HasTraitInfo<BuildableInfo>());

			// MCV-PROMO-GATE-01: the unlock index of the promotion half is static and built here, at load.
			if (Info.McvPromoGate)
				PromoGateIndex(self.World.Map.Rules);

			compositionProvider = self.TraitsImplementing<IBotEnemyCompositionProvider>().FirstOrDefault();
			leadProviders = self.TraitsImplementing<IBotPersonalityLeadProvider>().ToArray();
			compositionsModule = Info.UseCompositions ? self.World.WorldActor.TraitOrDefault<UnitCompositionsBotModule>() : null;

			var referencedUnitTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (Info.UnitsToBuild != null)
				referencedUnitTypes.UnionWith(Info.UnitsToBuild.Keys);

			if (compositionsModule != null && compositionsModule.UnitCompositions.Count != 0)
			{
				foreach (var composition in compositionsModule.UnitCompositions)
					if (composition?.UnitsToBuild != null)
						referencedUnitTypes.UnionWith(composition.UnitsToBuild.Keys);

				possibleActiveCompositions = compositionsModule.UnitCompositions
					.Where(c => c != null && !c.IsBaseline &&
						(c.EnabledChance == 100 || BotRng.For(player, nameof(UnitBuilderBotModuleCA)).Next(100) < c.EnabledChance))
					.ToList();

				nextCompositionSelectTick = GetNextCompositionSelectTick();
			}

			unitsToBuild = new ActorIndex.OwnerAndNames(world, referencedUnitTypes, player);
			StartHarvSupplyEvents();
#if CAMEO_DEV_LOGGING
			world.ActorAdded += RollUnitBuilt;
#endif
		}

		// UPGRADE-COVERAGE completion, decided from AUTHORITATIVE STATE at the service visits (Sol FIX of 425f1fab): every item the service orders is settled (UpgradeCompletions.Settle) against the
		// prerequisites it REALLY grants (its ITechTreePrerequisiteInfo traits, not its name) held by the player (ITechTreePrerequisite, the tech tree's own source), so an item that finished between two
		// visits is still found. The init scan finds what is already held (a restored game, a pre-existing completion). An item that grants no prerequisite (condition-only) has no state to read: the
		// engine has no per-item completion seam we can hook from a bot module, so it is done by APPROXIMATION when it left the queue and is no longer offered (source=approx). Rows carry upg_done_source=grant|approx|init.
		bool upgradeScanned;
		int upgradeSettleTick = -1000;
		readonly Dictionary<string, string[]> upgradeGrants = new(StringComparer.Ordinal);

		HashSet<string> OwnedPrerequisites()
		{
			var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var pair in world.ActorsWithTrait<ITechTreePrerequisite>())
			{
				if (pair.Actor.Owner != player || !pair.Actor.IsInWorld || pair.Actor.IsDead)
					continue;

				foreach (var p in pair.Trait.ProvidesPrerequisites)
					if (p != null)
						owned.Add(p);
			}

			return owned;
		}

		// the prerequisites the item's own traits grant (cached: rules are static)
		IReadOnlyCollection<string> UpgradeGrantsOf(string name)
		{
			if (!upgradeGrants.TryGetValue(name, out var grants))
			{
				grants = world.Map.Rules.Actors.TryGetValue(name, out var info)
					? info.TraitInfos<ITechTreePrerequisiteInfo>().SelectMany(t => t.Prerequisites(info)).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
					: [];
				upgradeGrants[name] = grants;
			}

			return grants;
		}

		bool ServedByUpgradeService(ActorInfo a) =>
			a.TraitInfos<BuildableInfo>().Any(bi => bi.Queue.Any(q => Array.IndexOf(Info.UpgradeServiceQueues, q) >= 0));

		void UpgradeScanOnce()
		{
			if (upgradeScanned)
				return;

			upgradeScanned = true;
			var owned = OwnedPrerequisites();
			if (owned.Count == 0)
				return;

			foreach (var a in world.Map.Rules.Actors.Values)
				if (ServedByUpgradeService(a) && UpgradeGrantsOf(a.Name).Any(owned.Contains) && upgradeDone.Complete(a.Name, UpgradeCompletions.SourceInit))
					UpgradeDoneLog(a.Name, UpgradeCompletions.SourceInit);
		}

		static string UpgradeQueueKey(ProductionQueue queue) => queue.Actor.ActorID + "|" + queue.Info.Type;

		void UpgradeSettle(IReadOnlyDictionary<string, string> queuedIn)
		{
			// the seen bit is taken at every visit (the queue was just read); the world scan below runs only while an ordered item is unsettled, and at most every 25 ticks
			if (!upgradeDone.AnyPending)
				return;

			upgradeDone.NoteQueued(queuedIn);
			if (world.WorldTick - upgradeSettleTick < 25)
				return;

			upgradeSettleTick = world.WorldTick;
			foreach (var (name, source) in upgradeDone.Settle(world.WorldTick, queuedIn, UpgradeGrantsOf, SettleOwned(), OfferedUpgradeNames, UpgradeQueueAlive, UpgradePrerequisitesHeld, Info.UpgradePendingTimeout))
				UpgradeDoneLog(name, source);

			foreach (var (name, reason) in upgradeDone.Released)
			{
				UpgradeReleaseLog(name, reason);
				PendingStreamNote("settle_release", name + ":" + reason, world.WorldTick, 0); // CONSOLIDATE-03 P6 DEV hash (Sonnet nit a)
			}
		}

		// the EXACT queue instance that showed the item is still there and enabled (another queue of the same category does not stand in for a dead producer)
		bool UpgradeQueueAlive(string queueKey)
		{
			if (queueKey == null)
				return false;

			foreach (var category in Info.UpgradeServiceQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					if (UpgradeQueueKey(queue) == queueKey)
						return queue.Enabled && !queue.Actor.IsDead && queue.Actor.IsInWorld && queue.Actor.Owner == player;

			return false;
		}

		// every positive prerequisite of the item is still held ("!x" terms are exclusions, "~" only hides a prerequisite): a lost prerequisite stops the offer without a completion
		bool UpgradePrerequisitesHeld(string name, ISet<string> owned)
		{
			if (!world.Map.Rules.Actors.TryGetValue(name, out var info))
				return false;

			foreach (var bi in info.TraitInfos<BuildableInfo>())
				foreach (var prerequisite in bi.Prerequisites)
				{
					// CONSOL-DUP-04: the one positive-token rule (TechDepthCA.Positive); owned is case-insensitive. Pinned equal to the old rule on every shipped token (ConsolDup04PrerequisiteTest).
					var need = TechDepthCA.Positive(prerequisite);
					if (need != null && !owned.Contains(need))
						return false;
				}

			return true;
		}

		HashSet<string> OfferedUpgradeNames()
		{
			var offered = new HashSet<string>(StringComparer.Ordinal);
			foreach (var category in Info.UpgradeServiceQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					foreach (var item in queue.BuildableItems())
						offered.Add(item.Name);

			return offered;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void UpgradeStartLog(string name, string queueType, int cost)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},upg_start,{name},{queueType},{(cost <= 0 ? "free" : "paid")};since={upgradeDone.Since(name)}");
		}

		// upg_unseen_timeout (Opus 11-25 ruling, DEV only): an order the queue never showed within PendingTimeout (a never-seen order is never done by approximation); the running count tells the
		// first armed game whether never-seen orders are real after the seen-at-every-visit fix
		int upgradeUnseenTimeouts;

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void UpgradeReleaseLog(string name, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},upg_pending_release,{name},,{reason}");
			if (reason == "timeout")
				RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},upg_unseen_timeout,{name},,{++upgradeUnseenTimeouts}");
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void UpgradeDoneLog(string name, string source)
		{
#if CAMEO_DEV_LOGGING
			if (source != UpgradeCompletions.SourceInit && upgradeIssued.Remove(name, out var parts))
			{
				UpgradeEvidence("bought", name, $"source={source} {parts}");
				upgradeFollow[name] = world.WorldTick + 1500;
			}

			if (!InfantryRejectLogOn)
				return;
#endif

			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},upg_done,{name},,{upgradeDone.DoneCount};upg_done_source={source}");
		}

#if CAMEO_DEV_LOGGING
		// UNIT-ALL-01 DEV (Opus 11-25, coverage scorer): one unit_roll.csv row per unit that completes for this bot ("completed" = it enters the world after tick 0, so the starting
		// units are not counted): tick,seat,ub_unit_built,<type>,,<1 when the type is in UnitsToBuild else 0>. Only the enabled module instance writes. Compiled out of release.
		readonly HashSet<uint> rollBuiltSeen = [];

		void RollUnitBuilt(Actor a)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			if (IsTraitDisabled || world.WorldTick == 0 || a.Owner != player || !a.Info.HasTraitInfo<IPositionableInfo>() || a.Info.HasTraitInfo<BuildingInfo>())
				return;

			// a unit leaving a transport enters the world a second time: only the first entry of an actor id is a completed unit
			if (!rollBuiltSeen.Add(a.ActorID))
				return;

			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_unit_built,{a.Info.Name},,{(Info.UnitsToBuild != null && Info.UnitsToBuild.ContainsKey(a.Info.Name) ? 1 : 0)}");
		}
#endif

		protected override void TraitEnabled(Actor self)
		{
			RefreshDifficultyTraits();
		}

		void RefreshDifficultyTraits()
		{
			botLimits = player.PlayerActor.TraitsImplementing<BotLimits>().FirstEnabledTraitOrDefault();
			baseBuilder = player.PlayerActor.TraitsImplementing<BaseBuilderBotModuleCA>().FirstEnabledTraitOrDefault();
			unitDelayModifier = botLimits?.Info.UnitDelayModifier ?? 100;
			unitIntervalModifier = botLimits?.Info.UnitIntervalModifier ?? 100;
		}

		void IBotNotifyIdleBaseUnits.UpdatedIdleBaseUnits(List<UnitWposWrapper> idleUnits)
		{
			idleUnitCount = idleUnits.Count;
		}

		// UB-SUBSTEP-PERF-01 (DEV only, Opus 11-25): sub-step clock of one BotTick visit. Slots: 0 pick (the unit pick call; it holds slot 1 when the roll is on),
		// 1 reject (every ShouldBuildReject call), 2 coverage (UpgradeScanOnce + UpgradeSettle), 3 refresh (the queue lists read by the upgrade snapshot and by BuildUnitFairService), 4 visit total.
		// The fields and the clock reads exist only under CAMEO_DEV_LOGGING: a release instance allocates nothing, and the [Conditional] helpers keep empty release bodies whose call sites the compiler omits.
#if CAMEO_DEV_LOGGING
		readonly long[] ubSubStart = new long[5];
		readonly long[] ubSubAcc = new long[5];
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void UbSubStart(int slot)
		{
#if CAMEO_DEV_LOGGING
			ubSubStart[slot] = DevCheckClock.Now();
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void UbSubStop(int slot)
		{
#if CAMEO_DEV_LOGGING
			ubSubAcc[slot] += DevCheckClock.Now() - ubSubStart[slot];
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void UbVisitBegin()
		{
#if CAMEO_DEV_LOGGING
			Array.Clear(ubSubAcc, 0, ubSubAcc.Length);
			UbSubStart(4);
			UbPickCountReset();
#endif
		}

		// ub_perf (DEV): one row per visit, only when the visit total is at least 5 ms. Fields: total_us, pick_us (contains reject_us when the roll is on), reject_us, coverage_us, refresh_us,
		// then PERF-UB-PICK-01's roll counters (UbPickCounts: rolls, picks, examined, pool, examined_per_pick).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void UbVisitEnd()
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

#if CAMEO_DEV_LOGGING
			UbSubStop(4);
			ubPhases.Next("csv");
			double Us(int slot) => ubSubAcc[slot] * 1e6 / System.Diagnostics.Stopwatch.Frequency;
			var total = Us(4);
			if (total < 5000.0)
				return;

			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_perf,,,total_us={total:0};pick_us={Us(0):0};reject_us={Us(1):0};coverage_us={Us(2):0};refresh_us={Us(3):0}{UbPickCounts()}");
#endif
		}

		// PERF-BOTTICK-01 FIX 4 (row cost_cache_visit): the production cost memoised for this visit only (ProductionCostCache); every cost read of the module goes through Cost().
		readonly ProductionCostCache costCache = new();
		AblationLatch ablateCostCache;
		bool CostCacheOn => switchesActive && Info.CostCacheVisit && !ablateCostCache.Off(player, AblationIds.CostCacheVisit);

		int Cost(ProductionQueue queue, ActorInfo unit) => costCache.Get(queue, unit);

		// PERF-UB-01 census (row ub_visit_census, design PERF_UB_CENSUS_01_DESIGN_01 706b9fb6): the own actors this module used to find by walking the world, read
		// once per world tick from the shared own-asset index (OwnUnitCensus: Unit + Stowed for the positionable walks, Unit + Building for the world.Actors walks).
		// Every site keeps its own filters and only swaps its source, so it reads the same actors. With the row off, or the index not armed, every site walks the world
		// as before. The census is keyed on the world tick, never on the index Version (S23 ruling items 9/10: Version is own-building membership only).
		readonly OwnUnitCensus<Actor> unitCensus = new();
		IBotOwnAssets censusAssets;
		bool censusAssetsResolved;
		AblationLatch ablateVisitCensus;

		bool CensusOn
		{
			get
			{
				if (!switchesActive || !Info.UnitVisitCensus || ablateVisitCensus.Off(player, AblationIds.UnitVisitCensus))
					return false;

				if (!censusAssetsResolved)
				{
					censusAssetsResolved = true;
					censusAssets = player.PlayerActor.TraitsImplementing<IBotOwnAssets>().FirstOrDefault();
				}

				return censusAssets != null && censusAssets.Armed;
			}
		}

		/// <summary>The census of this world tick, built on its first read. The index lists are walked once; no world walk.</summary>
		OwnUnitCensus<Actor> Census()
		{
			if (unitCensus.Tick == world.WorldTick)
				return unitCensus;

			unitCensus.Begin(world.WorldTick);
			foreach (var a in censusAssets.Of(OwnAssetClass.Unit))
				unitCensus.AddUnit(a, a.Info.Name, a.IsDead, a.IsInWorld);

			foreach (var a in censusAssets.Of(OwnAssetClass.Stowed))
				unitCensus.AddStowed(a, a.IsDead);

			foreach (var a in censusAssets.Of(OwnAssetClass.Building))
				unitCensus.AddBuilding(a, a.Info.Name, a.IsDead, a.IsInWorld, a.Info.HasTraitInfo<IPositionableInfo>());

			CensusParityLog();
			return unitCensus;
		}

		/// <summary>The source of a world.Actors walk: the census in-world list (own Unit + Building entries in the world), or the world.</summary>
		IEnumerable<Actor> OwnInWorld() => CensusOn ? Census().InWorld : world.Actors;

		/// <summary>The source of an ActorsHavingTrait&lt;IPositionable&gt; walk: the census Unit + Stowed list (dead Stowed entries skipped), or the trait walk.</summary>
		IEnumerable<Actor> OwnPositionable() => CensusOn ? Census().Positionable : world.ActorsHavingTrait<IPositionable>();

		/// <summary>Own in-world alive actors of one name (the UnitLimits count).</summary>
		int OwnAliveInWorldCount(string name) =>
			CensusOn ? Census().AliveInWorld(name) : world.Actors.Count(a => !a.IsDead && a.Owner == player && a.Info.Name == name);

		// PERF-UB-01 DEV parity (ub_census_parity, record only): every 250th census build also walks the world the way the sites did and counts what each census source
		// gets wrong. One unit_roll.csv row: tick,seat,ub_census_parity,,,inworld=N;byname=N;positionable=N;stowed_gap=N;stowed=N;stowed_dead=N (0 wrong everywhere = exact parity).
		// inworld = own alive in-world actors in one source but not the other (G2: an own in-world actor that is neither a unit nor a building shows here); byname = names
		// whose alive in-world count differs; positionable = own alive positionable actors in one source but not the other. stowed_gap (Fable N1) = own live units out
		// of the world that the index does not hold as Stowed (the known gap: a passenger that became ours inside its transport, or cargo created after load); it is
		// also inside positionable. stowed = the Stowed list size, for scale. stowed_dead (Fable ruling 1) = dead Stowed entries this build skipped: the passengers killed this
		// tick that the :3063/:3252 walks (no IsDead filter) still counted; a declared delta, not a parity failure.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CensusParityLog()
		{
			if (unitCensus.Builds % 250 != 1)
				return;

			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub == null || !hub.Sink.Enabled)
				return;

			// 2c (c): the cost of this walk itself (parity_us, at the end of the row), so the walk is a known number, not a guess.
			var parityStart = System.Diagnostics.Stopwatch.GetTimestamp();
			var walkInWorld = new HashSet<uint>();
			var walkByName = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var a in world.Actors)
			{
				// The player actor is in the world but is no asset; it is in no site's count (no name in UnitLimits, no role, no capturer).
				if (a.Owner != player || a.IsDead || a == player.PlayerActor)
					continue;

				walkInWorld.Add(a.ActorID);
				walkByName[a.Info.Name] = walkByName.GetValueOrDefault(a.Info.Name) + 1;
			}

			var censusInWorld = new HashSet<uint>(unitCensus.InWorld.Where(a => !a.IsDead).Select(a => a.ActorID));
			var censusByName = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var a in unitCensus.InWorld)
				if (!a.IsDead)
					censusByName[a.Info.Name] = unitCensus.AliveInWorld(a.Info.Name);

			var inWorldWrong = walkInWorld.Count(id => !censusInWorld.Contains(id)) + censusInWorld.Count(id => !walkInWorld.Contains(id));
			var byNameWrong = walkByName.Count(kv => unitCensus.AliveInWorld(kv.Key) != kv.Value) + censusByName.Keys.Count(n => !walkByName.ContainsKey(n));

			var stowedIds = new HashSet<uint>(censusAssets.Of(OwnAssetClass.Stowed).Select(a => a.ActorID));
			var walkPositionable = new HashSet<uint>();
			var stowedGap = 0;
			foreach (var a in world.ActorsHavingTrait<IPositionable>())
			{
				if (a.Owner != player || a.IsDead)
					continue;

				walkPositionable.Add(a.ActorID);
				if (!a.IsInWorld && !stowedIds.Contains(a.ActorID))
					stowedGap++;
			}

			var censusPositionable = new HashSet<uint>(unitCensus.Positionable.Where(a => !a.IsDead).Select(a => a.ActorID));
			var positionableWrong = walkPositionable.Count(id => !censusPositionable.Contains(id)) + censusPositionable.Count(id => !walkPositionable.Contains(id));

			var parityUs = (System.Diagnostics.Stopwatch.GetTimestamp() - parityStart) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
			hub.Sink.InfantryRejectRow(Array.IndexOf(world.Players, player), "unit_roll.csv",
				$"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_census_parity,,,inworld={inWorldWrong};byname={byNameWrong};positionable={positionableWrong};stowed_gap={stowedGap};stowed={stowedIds.Count};stowed_dead={unitCensus.StowedDeadSkipped};parity_us={parityUs}",
				world.WorldTick);
		}

		void IBotTick.BotTick(IBot bot)
		{
#if CAMEO_DEV_LOGGING
			using var unitVisitTiming = new UnitVisitTiming(this);
#endif
			// B1 (Orchestrator 12-13): UB's own tick starts with the aircraft tick caches dropped, so a value read earlier in this world tick
			// (an outside caller, before MasterAi's fog refresh) never stands in for this tick's reads.
			ResetAircraftTickCaches();
			UbVisitBegin();
			costCache.BeginVisit(CostCacheOn);
			BotTickVisit(bot);
			costCache.EndVisit();
			UbVisitEnd();
		}

		// UB-SUBSTEP-PERF-01: the visit body, unchanged, one call deeper than before (the clock wraps the call).
		void BotTickVisit(IBot bot)
		{
			if (firstTick)
			{
				RefreshDifficultyTraits();
				firstTick = false;
			}

			// IDLE-QUEUE F0 (DEV only, [Conditional]): every visit, also a held one, samples the unit queues for the unit_queue_busy row (UnitBuilderBotModuleCA.IdleQueueF0.cs).
#if CAMEO_DEV_LOGGING
			ubPhases.Next("sample");
#endif
			F0SampleQueues(false);

			// FIRST-COPY-DUE-01: the due clocks are sampled on every bot visit, also while a queue is busy or production is paused (the roll alone would visit too rarely).
#if CAMEO_DEV_LOGGING
			ubPhases.Next("first_clocks");
#endif
			if (FirstCopyDueOn)
				SweepFirstCopyClocks(false);

			// TF-2: keep the reservation live even while unit production is paused — the floor
			// must decay the moment its conditions stop holding, not linger until the next build.
#if CAMEO_DEV_LOGGING
			ubPhases.Next("reserve");
#endif
			UpdateMobileReserve();

			// UNIT-ALL-01: the roll's counter term reads the OBSERVED enemy memory only (the composition provider's fog memory); no provider = no observation, never the omniscient sample.
#if CAMEO_DEV_LOGGING
			ubPhases.Next("counters");
#endif
			if (UnitRollOn && CounterMixOn)
				counters.ObserveFogOnly(Info.AdaptiveObservationInterval, compositionProvider, true, CounterMixAgeOn, rollKnobs);
			else if (UnitRollOn)
				counters.ObserveFogOnly(Info.AdaptiveObservationInterval, compositionProvider);
			else if (CounterWeight > 0)
				counters.Observe(Info.AdaptiveObservationInterval, compositionProvider);

			ArtilleryDemandRefresh();

			// Decrement any active unit intervals, removing any that reach zero
			// PROD-FIX-01 F-D: pb_interval_elapsed counts the game ticks since the last visit (round-robin visits are many ticks apart).
#if CAMEO_DEV_LOGGING
			ubPhases.Next("intervals");
#endif
			var intervalStep = ProdBusyCA.IntervalStep(IntervalElapsedOn, lastIntervalTick, world.WorldTick);
			lastIntervalTick = world.WorldTick;
			foreach (KeyValuePair<string, int> i in activeUnitIntervals.ToList())
			{
				activeUnitIntervals[i.Key] -= intervalStep;
				if (activeUnitIntervals[i.Key] <= 0)
					activeUnitIntervals.Remove(i.Key);
			}

			// NW-REGRESS-01 fix 1 (row harv_paygo): economy first, a harvester takes a shared free slot before the MCV; with the row off the order is the original one.
#if CAMEO_DEV_LOGGING
			ubPhases.Next("harv_first");
#endif
			// YARD-RECOVERY-01 (row yard_first_01): with the yard known gone the MCV looks for its slot before the harvesters; the call below then returns at once.
			if (YardFirstOn && McvRebuildOn && yardDead && YardMcvFirst())
				TryRebuildMcv(bot);

			var harvesterFirst = HarvPaygoOn;
			if (harvesterFirst && HarvesterTargetOn)
				TryServeHarvesterTarget(bot);

			// MCV-REBUILD-01: runs first, before the pause votes, the cash floor, the shares and the unit intervals and delays.
#if CAMEO_DEV_LOGGING
			ubPhases.Next("mcv");
#endif
			if (McvRebuildOn)
				TryRebuildMcv(bot);

			// HARV-01: a harvester below the target starts before the pause votes and the army mix (UnitBuilderBotModuleCA.HarvesterTarget.cs).
			// Under harv_paygo the call above already ran this visit and this one meets the 25-tick throttle at once.
#if CAMEO_DEV_LOGGING
			ubPhases.Next("harv");
#endif
			if (HarvesterTargetOn)
				TryServeHarvesterTarget(bot);

			// NW-REGRESS-01 fix 1 (rows harv_paygo, mcv_paygo): the waiting harvester requests, then the waiting construction-MCV request, before the pause votes (UnitBuilderBotModuleCA.NwPaygo.cs).
#if CAMEO_DEV_LOGGING
			ubPhases.Next("paygo");
#endif
			// HARV-EARLY-SLOT-01 (row harv_topup_slot_01): a harvester below its target takes a top-up slot before the expansion MCV (Orchestrator 12-23) and the unit roll. One is in
			// production at a time, so the MCV gets the next slot. The rebuild of a lost yard ran above and stays first.
			TryServeHarvesterEarlySlot(bot);

			McvOnlyFactoryObserve();
			TryServePaygoRequests(bot);

			// UPGRADE-QUEUE-01: runs before the pause votes and the cash floor (see ServeUpgradeQueues for what it keeps).
			// No period and no re-check delay (user rule: no delay): every bot visit looks at every served queue.
#if CAMEO_DEV_LOGGING
			ubPhases.Next("upgrade");
#endif
			if (UpgradeServiceOn)
				ServeUpgradeQueues(bot);

#if CAMEO_DEV_LOGGING
			ubPhases.Next("gate");
#endif
			var baseBuilderPause = requestPause.FirstOrDefault(rp => ReferenceEquals(rp, baseBuilder));

			// PROD-IDLE item-aware cap: under the fair service a cap that says which items it counts stops only those
			// (ShouldBuild below), so an army parked at its cap can still rebuild a harvester or MCV. Every other vote,
			// and every vote under the legacy service, still stops all unit production here.
			cappedOut = FairService ? ItemAwareCapsReached() : [];
			// ChatGPT RECOVERY_04 (purity): the first voter is captured in the one gate expression (same calls, same short-circuit as Any),
			// so the decision log never re-reads a PauseUnitProduction getter (the base builder's mutates bot state).
			var firstPauseVoter = requestPause.FirstOrDefault(rp => !ReferenceEquals(rp, baseBuilderPause) && rp.IsTraitEnabled() && rp.PauseUnitProduction
				&& !(FairService && rp is IBotItemAwareUnitCap));
			var held = firstPauseVoter != null;

			// CASH-LIVENESS-01 (cl_stale_release): a stale vote is released (UnitBuilderBotModuleCA.CashLiveness.cs); the clocks run on every visit.
			if (StaleVoteReleased(held, baseBuilderPause))
				held = false;

			if (held)
			{
#if CAMEO_DEV_LOGGING
				if (Info.QueueReasonMatrix)
					QueueReasonObserve(null, "global_hold", "global_owner_hold", null, -1, -1, false, false);
#endif
				NoteProductionGate("held", firstVoter: firstPauseVoter);
				return;
			}

			var clock = BotVisitClock.Of(bot);
			var refineryHeld = baseBuilderPause != null && baseBuilderPause.PauseUnitProduction;
			if (StaleRefineryReleased(refineryHeld))
				refineryHeld = false;

			if (refineryHeld)
			{
				NoteProductionGate("held_by_base_builder");
				if (openingDefenseCalls.Call(clock.VisitTick, clock.Elapsed, FeedbackTime + Info.UnitBuilderInterval))
					TryBuildOpeningDefense(bot);

				return;
			}

			openingDefenseCalls = default;

			// REFINERY-FIRST-01: a started refinery for a reached field has the first call on cash until it is paid (bounded; not under attack).
			if (baseBuilder != null && baseBuilder.RefineryFirstCashHold)
			{
				NoteProductionGate("held_refinery_first");
				return;
			}

			// YARD-RECOVERY-01: no yard and no MCV: the MCV has the first call on cash until the bank covers it (bounded).
			if (YardCashHold())
			{
				NoteProductionGate("held_yard_mcv");
				return;
			}

			if (buildCalls.Call(clock.VisitTick, clock.Elapsed, FeedbackTime + Info.UnitBuilderInterval))
			{
#if CAMEO_DEV_LOGGING
				ubPhases.Next("composition");
#endif
				visitGapTicks = lastPassTick < 0 ? 0 : world.WorldTick - lastPassTick;
				lastPassTick = world.WorldTick;
				CatPass(visitGapTicks); // INF-STARVE-01, DEV only

				// UNIT-ALL-01: compositions are a mode bias profile under the roll: one is selected (and expires) only while the composition profile is on; they never replace the table.
				if (!UnitRollOn || RollProfileOn(UnitRoll.Composition))
					UpdateComposition();

				// U1 (Sol F1): one ephemeral reservation batch shared by the external
				// request scan and every category visit this pass — no call site can
				// oversubscribe a slot, cash or headroom another site already claimed.
				// Discarded when the pass ends; nothing durable. Flag off never allocates.
#if CAMEO_DEV_LOGGING
				ubPhases.Next("batch");
#endif
				var batch = FairService ? new ProducerServiceBatch(CashLedger.Bank(playerResources)) : null;
				SeedBatchWithPaygoStarts(batch); // CR-009: the recovery / paygo starts of this visit already hold their slots
				CashLedgerRow(); // CONSOLIDATE-03 P2 (b), DEV only

#if CAMEO_DEV_LOGGING
				ubPhases.Next("intents");
#endif
				if (FairService && buildIntents.HasWaiting)
				{
					// U1 (service-contract §4): every pending external request is examined
					// once per visit in request order — an emitted or permanently-invalid
					// request leaves the waiting set, a temporarily blocked one survives
					// for the next visit. An impossible head request cannot hide a legal
					// later one, and a deferred order is never duplicated.
					// U2 (EB513352): under BuildIntentTracking=ON an emitted request is not
					// removed — the intent stays as EmittedPending coverage so the requester
					// cannot emit a second order while the first is unproven. OFF consumes it
					// at emit exactly like the pre-U2 request list.
					foreach (var intent in buildIntents.WaitingSnapshot())
					{
						if (BuildUnit(bot, intent, batch))
							continue;

						// Review F2: a request that can never be served — provably invalid
						// (unknown actor, no owned queue route, UnitLimits<=0) or refused on
						// every service visit for a sustained run — drops once instead of
						// pinning the waiting set and logging each pass (legacy callers
						// dropped on first failure; this is the bounded fair-service form).
						// The capped drop emits "request_dropped" so a stuck request is
						// visible in the skip telemetry, not silently removed.
						if (PermanentlyInvalidBuildRequest(intent.Name))
							buildIntents.Remove(intent);
						else if (++intent.FailedSweeps >= RequestDropSweeps)
						{
							foreach (var observer in UnitObservers)
								observer.UnitProductionSkipped(player, world.WorldTick, intent.Name, "request_dropped");
							buildIntents.Remove(intent);
						}
					}
				}
				else
				{
					var intent = buildIntents.NextWaiting();
					if (intent != null)
					{
						// Legacy semantics in BOTH modes: a failed attempt drops the
						// request. A successful emission consumes it under
						// BuildIntentTracking=OFF (pre-U2 boundary) and retains it as
						// EmittedPending coverage under ON (see EmitIntentProduction).
						if (!BuildUnit(bot, intent))
							buildIntents.Remove(intent);
					}
				}

				// §12.14 PL-1: a trailing Steamroller lead relaxes both cash floors
				// toward spending sooner — at target (or leads off) the multiplier
				// is 1 and the floors are unchanged.
#if CAMEO_DEV_LOGGING
				ubPhases.Next("cash");
#endif
				var cashLean = BotPersonalityLeads.Lean(leadProviders, "steamroller");

				// Don't produce if we don't have enough cash
				// PROD-FIX-01 F-F: pb_no_unit_floor lets an affordable unit through whatever the bank (the batch still gates the spend).
				var noUnitFloor = NoUnitFloorOn;
				if (!CashReserveRemovalOn && !noUnitFloor && CashLedger.Bank(playerResources) < BotPersonalityLeads.Scaled(Info.ProductionMinCashRequirement, cashLean))
				{
					NoteProductionGate("cash_floor", BotPersonalityLeads.Scaled(Info.ProductionMinCashRequirement, cashLean));
					return;
				}

				NoteProductionGate("open");

				// PROD-FIX-01 F-B: pb_rotate_start moves the sweep start on every pass.
				if (RotateStartOn)
				{
					// UNIT-QUEUE-ROTATION-01 (row pb_rotate_live_queues): the first turn passes between the categories that have a queue; the loop below pre-increments.
					var first = RotateLiveOn ? ProdBusyCA.NextTurn(liveTurnIndex, Info.UnitQueues.Length, HoldsFirstTurn) : -1;
					if (first >= 0)
					{
						liveTurnIndex = first;
						currentQueueIndex = (first + Info.UnitQueues.Length - 1) % Info.UnitQueues.Length;
					}
					else
						currentQueueIndex = ProdBusyCA.RotateStart(currentQueueIndex, Info.UnitQueues.Length);
				}

				// UNIT-MIX-01: a category below its value floor is served first this pass (same batch, same cash and unit rules); the rotation below goes on after it.
#if CAMEO_DEV_LOGGING
				ubPhases.Next("mix");
#endif
				if (UnitMixOn)
					foreach (var queueType in UnitMixDeficitQueues().ToList())
						BuildUnit(bot, queueType, idleUnitCount < IdleUnitsLimit, false,
							ProductionSaturationCA.Saturated(CashLedger.Bank(playerResources), BankSaturationThreshold), batch);

				// CONSOLIDATE-01 C8: with ub_first_item_round the category loop runs twice. Round 1 gives every queue its FIRST item (a 4-deep tank queue can no longer take
				// four items before infantry has one); round 2 is today's loop and fills the depth. Round 1 restores the rotation cursors, so the pass rotates exactly once.
#if CAMEO_DEV_LOGGING
				ubPhases.Next("round");
#endif
				if (FirstItemRoundOn)
				{
					var firstRoundStopped = false;
					var savedIndex = currentQueueIndex;
					firstRoundSavedCursors.Clear();
					foreach (var pair in serviceCursorByCategory)
						firstRoundSavedCursors[pair.Key] = pair.Value;

					firstItemRoundPass = true;
					try
					{
						firstRoundStopped = ServeCategories();
					}
					finally
					{
						firstItemRoundPass = false;
						// A cash stop in round 1 is a stop for the whole pass: the cursors stay where the sweep ended (the old single loop left them there), so later queues are not starved.
						if (!firstRoundStopped)
						{
							currentQueueIndex = savedIndex;
							serviceCursorByCategory.Clear();
							foreach (var pair in firstRoundSavedCursors)
								serviceCursorByCategory[pair.Key] = pair.Value;
						}
					}

					// The cash stop of round 1 (StopCategorySweep) ends the pass: round 2 would call BuildUnit before its own stop check and could spend under the bar.
					if (firstRoundStopped)
						return;
				}

#if CAMEO_DEV_LOGGING
				ubPhases.Next("categories");
#endif
				ServeCategories();

				// Returns true when StopCategorySweep ended the sweep (the cash bar), false when every category was served.
				bool ServeCategories()
				{
					for (var i = 0; i < Info.UnitQueues.Length; i++)
					{
						if (++currentQueueIndex >= Info.UnitQueues.Length)
							currentQueueIndex = 0;

						if (UpgradeServiceOn && Array.IndexOf(Info.UpgradeServiceQueues, Info.UnitQueues[currentQueueIndex]) >= 0)
						{
							CatSkip(Info.UnitQueues[currentQueueIndex], "upgrade_service"); // INF-STARVE-01, DEV only
							continue;
						}

						if (AIUtils.FindQueues(player, Info.UnitQueues[currentQueueIndex]).Any())
						{
							// BV_m13_liveness: re-evaluated per category with the same cash accounting —
							// while the bank stays at/above the tier bar the MaximiseProductionCash break is skipped.
							// B6 (addendum 07:23): the saturation verdict reads live cash on the armed path, never the virtual bank.
							var saturated = ProductionSaturationCA.Saturated(
								ProdBusyCA.SaturationBank(SatBatchOn && !B6On && !CashReserveRemovalOn, CashLedger.BankLong(playerResources), batch?.BankLeft), BankSaturationThreshold);

							// PERF: We tick only one type of valid queue at a time
							// if AI gets enough cash, it can fill all of its queues with enough ticks
							CatSkip(Info.UnitQueues[currentQueueIndex], firstItemRoundPass ? "visited_round1" : "visited"); // INF-STARVE-01, DEV only
							BuildUnit(bot, Info.UnitQueues[currentQueueIndex], idleUnitCount < IdleUnitsLimit, false, saturated, batch);

							// The fair path's batch nets this pass's orders; the legacy path (FairProducerService ablated, DEV only) has no batch,
							// so its bank never drops during the pass and only the reserve-gated item checks stop spending (Sonnet LOW 2).
							var bankNow = CashLedger.BankLong(playerResources);
							if (ProdBusyCA.SweepStops(B6On || CashReserveRemovalOn, AllCategoriesOn, saturated, bankNow,
								BotPersonalityLeads.Scaled(MaximiseProductionCash, cashLean), batch?.BankLeft ?? bankNow,
								noUnitFloor ? 0 : BotPersonalityLeads.Scaled(Info.ProductionMinCashRequirement, cashLean)))
							{
								CatSkip(Info.UnitQueues[currentQueueIndex], "sweep_stop"); // INF-STARVE-01, DEV only: the categories after this one were not visited
								return true;
							}
						}
						else
							CatSkip(Info.UnitQueues[currentQueueIndex], "no_queue"); // INF-STARVE-01, DEV only: the category has no production queue, so no row in the others means not reached
					}

					return false;
				}
			}
		}

		// UNIT-QUEUE-ROTATION-01: a list position holds a first turn when the sweep would serve it: not left to the upgrade service, and the player has an
		// enabled queue of that category (read from the shared queue index).
		bool HoldsFirstTurn(int index)
		{
			var category = Info.UnitQueues[index];
			if (UpgradeServiceOn && Array.IndexOf(Info.UpgradeServiceQueues, category) >= 0)
				return false;

			return AIUtils.FindQueues(player, category).Any();
		}

		// UPGRADE-QUEUE-01. Every queue of every served type is its own producer: an idle one starts the best buildable item NOW.
		// Gates it skips: the ProductionMinCashRequirement floor, the K5 army reserve and any bank check (the user rule is no cash floor; OpenRA pays
		// progressively, so an unfunded item advances with income). Gates it keeps: paid items wait while a unit-production pause vote is up (the base
		// builder's refinery pause included); FREE items (promotions) start whatever the votes say. Delays, intervals and limits are honoured through
		// ShouldBuild. An item already in production in ANY queue is not started again (Scrin has a second Upgrades queue).
		// Choice: UpgradeServiceCA.Choose (pure): free first, then UnitsToBuild weight, then cost, then name; no random draw.
		// MCV-REBUILD-01: the engine's MCV module only REQUESTS an MCV, and the request then passes every unit gate (pause votes, cash floor, shares, interval, delay,
		// queue slot, mobile reserve) before it starts - V04 seats with no yard and 1.6-17k banked never got one. This rule starts the MCV itself.
		McvExpansionManagerBotModule mcvManager;
		int mcvNeedCheckTick = -1;
		bool mcvNeeded;
#if CAMEO_DEV_LOGGING
		int nextMcvNoQueueLogTick;
#endif

		void TryRebuildMcv(IBot bot)
		{
			mcvManager ??= player.PlayerActor.TraitsImplementing<McvExpansionManagerBotModule>().FirstEnabledTraitOrDefault();
			if (mcvManager == null)
				return;

			var mcvInfo = mcvManager.Info;
			var types = mcvInfo.ConstructionMcvTypes.Count > 0 ? mcvInfo.ConstructionMcvTypes : mcvInfo.McvTypes;
			if (types.Count == 0 || mcvInfo.ConstructionYardTypes.Count == 0)
				return;

			var now = world.WorldTick;
			if (mcvVisitTick == now)
				return;

			mcvVisitTick = now;
			var queues = AIUtils.SharedQueues(world).Where(a => a.Actor.Owner == player && a.Trait.Enabled).Select(a => a.Trait).ToArray();

			// The need is recomputed every 25 ticks; while it holds, every visit looks for a free slot so the MCV wins it before the ordinary fill.
			if (mcvNeedCheckTick < 0 || now - mcvNeedCheckTick >= 25)
			{
				mcvNeedCheckTick = now;
				var yards = world.ActorsHavingTrait<Building>().Count(a => a.Owner == player && !a.IsDead && mcvInfo.ConstructionYardTypes.Contains(a.Info.Name));
				var mcvs = world.ActorsHavingTrait<Transforms>().Count(a => a.Owner == player && !a.IsDead && types.Contains(a.Info.Name));
				var queued = queues.Any(q => q.AllQueued().Any(i => types.Contains(i.Item)));
				mcvNeeded = McvRebuildCA.NeedsMcv(yards, mcvs, queued);
				YardNote(yards, mcvs);
			}

			YardPowerRow(queues); // YARD-RECOVERY-01, DEV only

			if (!mcvNeeded)
				return;

			ProductionQueue best = null;
			ActorInfo bestItem = null;
			yardMcvPrice = int.MaxValue;
#if CAMEO_DEV_LOGGING
			var capableButBusy = false;
#endif
			foreach (var queue in queues)
			{
				// Visit the queue's live ordered offers once. An exact tie keeps the first offer.
				var item = McvRebuildCA.SelectOffer(queue.BuildableItems(), (Builder: this, Queue: queue, Types: types),
					static (offer, state) => state.Types.Contains(offer.Name) ? (offer.Name, state.Builder.Cost(state.Queue, offer)) : null);

				if (item == null)
					continue;

				yardMcvPrice = Math.Min(yardMcvPrice, Cost(queue, item));

				// harv_paygo: the slot a harvester took this visit is not free for the MCV (PaygoFreeSlots = the live slots with the row off)
				if (PaygoFreeSlots(queue) <= 0 && !McvTopUpFree(queue))
				{
#if CAMEO_DEV_LOGGING
					capableButBusy = true;
#endif
					continue;
				}

				if (best == null || Cost(queue, item) < Cost(best, bestItem))
				{
					best = queue;
					bestItem = item;
				}
			}

			if (best == null)
			{
				if (YardCancelOn && TryYardCancelHead(bot, queues))
					return;

#if CAMEO_DEV_LOGGING
				// DEV: nothing can build an MCV now (no factory, a missing prerequisite or every capable queue busy) - logged once per 1500 ticks.
				if (now >= nextMcvNoQueueLogTick)
				{
					nextMcvNoQueueLogTick = now + 1500;
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): no yard and no MCV, but {(capableButBusy ? "every queue that can build an MCV is busy" : "no queue can build an MCV")} at tick {now}");
				}
#endif
				return;
			}

			mcvNeeded = false; // re-evaluated in 25 ticks: by then the order has landed and the MCV counts as queued
			mcvNeedCheckTick = now;
			bot.QueueOrder(Order.StartProduction(best.Actor, bestItem.Name, 1));
#if CAMEO_DEV_LOGGING
			SpendShadow.For(player)?.Started(this, "unit_builder", "mcv_request", best, bestItem, Cost(best, bestItem), SpendLanes.Units, SpendLane.Grow);
#endif
			NotifyStarted(bestItem.Name, best.Info.Type);
			mcvStartTick = now; // mcv_paygo: the order is not in the queue scan yet, so the request step does not start a second MCV
			if (HarvPaygoOn || McvPaygoOn)
				PaygoNoteStart(best);
			AIUtils.BotDebug("AI: {0} decided to build {1}: yard and MCV are gone (mcv_rebuild_first).", player, bestItem.Name);
			F0McvStarted(best, bestItem.Name); // IDLE-QUEUE F0 (DEV only, [Conditional]): mcv_paygo start
		}

		// UQ-02 BuildLimit gap: BuildableItems does not check BuildLimit, and ResolveOrder refuses an at-limit start silently (no item queued),
		// so the same item was offered and refused on every service pass. Same count as ProductionQueue.BuildLimitCount (owned + queued + reserved).
		// The BuildLimit the engine enforces for this item in this queue (0 = none).
		static int BuildLimitFor(ProductionQueue queue, ActorInfo item)
		{
			return BuildableInfo.GetTraitForQueue(item, queue.Info.Type)?.BuildLimit ?? 0;
		}

		int BuildLimitCountFor(ActorInfo item)
		{
			// Orchestrator 12-13 (per-candidate scans): the owned, queued and reserved terms come from the per-tick tally below, not a world walk per candidate.
			var tally = BuildLimitTallyNow();
			var reserved = 0;
			foreach (var r in buildLimitReservers)
				reserved += r.ReservedCount(item);

			return BuildLimitTallyCA.CountFor(tally, item.Name, reserved);
		}

		// The engine's ProductionQueue.BuildLimitCount terms for every name, read once per world tick: owned Buildable actors (the owned
		// count) plus the items of every owned shared queue (the queued count). The reservation traits are listed once per tick and read
		// live per name. A bot order shows in no queue until the next tick, so within a tick this is the figure the per-candidate walk read.
		readonly Dictionary<string, int> buildLimitTally = new(StringComparer.Ordinal);
		readonly List<IBuildLimitReservations> buildLimitReservers = new();
		int buildLimitTallyTick = int.MinValue;

		Dictionary<string, int> BuildLimitTallyNow()
		{
			if (buildLimitTallyTick == world.WorldTick)
				return buildLimitTally;

			buildLimitTallyTick = world.WorldTick;
			buildLimitTally.Clear();
			buildLimitReservers.Clear();
			foreach (var a in world.ActorsHavingTrait<Buildable>())
				if (a.Owner == player)
					BuildLimitTallyCA.CountOwned(buildLimitTally, a.Info.Name);

			foreach (var pair in AIUtils.SharedQueues(world))
				if (pair.Actor.Owner == player)
					foreach (var queued in pair.Trait.AllQueued())
						BuildLimitTallyCA.CountOwned(buildLimitTally, queued.Item);

			foreach (var r in world.ActorsWithTrait<IBuildLimitReservations>())
				if (r.Actor.Owner == player)
					buildLimitReservers.Add(r.Trait);

			return buildLimitTally;
		}

		void ServeUpgradeQueues(IBot bot)
		{
			var inProduction = new HashSet<string>(StringComparer.Ordinal);
#if CAMEO_DEV_LOGGING
			if (DecisionLogOn)
				servicePass++;
#endif
			var queuedIn = new Dictionary<string, string>(StringComparer.Ordinal); // item name -> key of the exact queue instance holding it
			UbSubStart(3);
			var paidQueued = 0; // UPGRADE-GATE-01: queued upgrade-like items that still draw cash
			foreach (var category in Info.UpgradeServiceQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					foreach (var queued in queue.AllQueued())
					{
						inProduction.Add(queued.Item);
#if CAMEO_DEV_LOGGING
						if (ServiceWindow(queue) is { } occupied)
							occupied.BusyPass = servicePass;
#endif
						queuedIn[queued.Item] = UpgradeQueueKey(queue);

						// ADDON-PLACE-01: it waits behind a finished item and draws no cash, so it holds no paid start.
						if (UpgradeSlotBlocked(queue, queued))
							continue;

						TechUpgradeQueued(queued.Item, queued.RemainingCost); // TECH-UPGRADE-01 DEV: the item holding the one paid start
						if (queued.RemainingCost > 0)
							paidQueued++;
					}
			UbSubStop(3);

			UbSubStart(2);
			UpgradeScanOnce();
			UpgradeSettle(queuedIn);
			UbSubStop(2);

			// REFINERY-FIRST-01: an unpaid refinery for a reached field counts as the one paid start.
			if (baseBuilder != null && baseBuilder.RefineryFirstCashHold)
				paidQueued++;

			// YARD-RECOVERY-01: so does the unpaid MCV of a player with no yard.
			if (YardCashHold())
				paidQueued++;

			// UPGRADE-GATE-01 (row upg_gate): the facts of this visit, read once (UnitBuilderBotModuleCA.UpgradeGate.cs). It reads only
			// queuedIn, paidQueued, its own outstanding list and cash, none of which the scan or the settle above changes.
			var gateOn = UpgradeGateOn;
			if (gateOn)
				UpgradeGateBegin(queuedIn, paidQueued);

			// an ordered item the queue has not shown yet stays reserved: it is not offered again while its order is outstanding (upg_once_registry)
			var onceOn = UpgradeOnceOn;
			if (onceOn)
				foreach (var pendingName in upgradeDone.PendingNames)
					inProduction.Add(pendingName);

			// MCV-PROMO-GATE-01 (row mcv_promo_gate_01): on a queue whose items spend a player point, a point item is offered only while a point is not yet
			// committed to queued or ordered point items (TECH-UPGRADE-01: the queue's other items are not held by points), and an unlock is admitted only
			// while a producer of a unit it unlocks stands (ruling A).
			var promoOn = McvPromoGateOn;
			if (promoOn)
				PromoVisitBegin();

			var paused = requestPause.Any(rp => rp.IsTraitEnabled() && rp.PauseUnitProduction && rp is not IBotItemAwareUnitCap);
			// TECH-UPGRADE-01: with the gate on one paid start serves every queue. A queue only bids the paid item its own admission chose; the best bid is
			// started after the last queue, so an item one queue refused never decides another queue's turn. Free items start at once.
			var roleOn = UpgradeRoles != null && switchesActive && gateOn && CensusOn;
			if (roleOn)
			{
				UpgradeValueBegin();
#if CAMEO_DEV_LOGGING
				upgradeParts.Clear();
				if (upgradeFollow.Count != 0)
					UpgradeFollowUp();
#endif
			}

			var paidBids = new List<(ProductionQueue Queue, ActorInfo Item, UpgradeServiceCA.Candidate Candidate)>();
			upgradeTickableTypes = null; // the producers are read again every visit
			foreach (var category in Info.UpgradeServiceQueues)
			{
				if (!UpgradeQueueServed(category))
					continue;

				// PROD-FIX-02 C (row upg_pause_parity_01): with parity the pause is judged per item below (capability), never by the queue label.
				var parityOn = UpgradePauseParityOn;
				var heldByPause = !parityOn && UpgradeServiceCA.HeldByPause(paused, ServedThroughPause(category));
				foreach (var queue in AIUtils.FindQueues(player, category))
				{
					var slots = LiveFreeSlots(queue);
#if CAMEO_DEV_LOGGING
					var observation = ServiceWindow(queue);
					if (observation != null)
						observation.Begin(slots > 0 && observation.BusyPass != servicePass);
#endif
					if (slots <= 0)
#if CAMEO_DEV_LOGGING
					{
						observation?.End(world.WorldTick);
#endif
						continue;
#if CAMEO_DEV_LOGGING
					}
#endif

					var spender = promoOn ? PromoSpender(queue) : null;
					var promoPoints = 0;
					var promoHeld = 0;
					var promoAdmitted = 0;
					var promoExit = false;
					if (spender != null)
					{
						promoPoints = spender.Points;
						PromoBudget(spender); // read the committed point items now: the queue's promo row lists them even when no point item is offered
					}

					TechUpgradeQueueBegin();
					var shares = GetUnitsToBuildForCategory(queue.Info.Type);
					var runnable = UpgradeQueueRunnable(queue);
					var bidding = false;
					for (; slots > 0; slots--)
					{
						var candidates = new List<UpgradeServiceCA.Candidate>();
						var infos = new List<ActorInfo>();
						var byName = new Dictionary<string, ActorInfo>(StringComparer.Ordinal);
						var heldThisPass = 0; // MCV-PROMO-GATE-01: each slot pass reads the same items; the queue's held count is the largest pass
						foreach (var item in queue.BuildableItems())
						{
#if CAMEO_DEV_LOGGING
							observation?.Candidate();
#endif
							if (!ShouldBuild(item.Name, true, queue.Info.Type))
#if CAMEO_DEV_LOGGING
							{
								observation?.Reject(ServiceVeto.Policy);
#endif
								continue;
#if CAMEO_DEV_LOGGING
							}
#endif

							// the once-done registry: first sight of the type stamps its available tick; a completed type (or a member of a completed exclusive set) is not started again
							upgradeDone.Observe(item.Name, world.WorldTick, item.TraitInfoOrDefault<BuildableInfo>()?.Prerequisites);
							if (onceOn && upgradeDone.IsDone(item.Name))
#if CAMEO_DEV_LOGGING
							{
								observation?.Reject(ServiceVeto.Registry);
#endif
								continue;
#if CAMEO_DEV_LOGGING
							}
#endif

							var itemCost = Cost(queue, item);
							var tierUnlock = UpgradeUnlocks(item.Name); // TECH-UPGRADE-01: from the rules' prerequisites, cached per name

							// TECH-UPGRADE-01: a queue bids one paid item; its other free slots still take free items
							if (bidding && itemCost > 0)
#if CAMEO_DEV_LOGGING
							{
								observation?.Reject(ServiceVeto.SameVisit);
#endif
								continue;
#if CAMEO_DEV_LOGGING
							}
#endif

							// PROD-FIX-02 C: a paid mobile unit waits for the pause vote like any unit; every other served item advances (pay-as-you-go).
							if (parityOn && UpgradePauseParityCA.HeldByPause(paused, itemCost, ProducesMobileUnit(item)))
#if CAMEO_DEV_LOGGING
							{
								observation?.Reject(ServiceVeto.Pause);
#endif
								continue;
#if CAMEO_DEV_LOGGING
							}
#endif

							// UPGRADE-GATE-01: a paid item the gate holds is not offered (one at a time, army floor, affordability); free items always pass.
							if (CashReserveRemovalOn && !CashLedger.AdmitWithoutSaving(queue, item, CashLedger.Bank(playerResources), itemCost))
								continue;

							// TECH-UPGRADE-01: the one paid start goes only to a queue whose producer can tick it now
							if (itemCost > 0 && !runnable)
#if CAMEO_DEV_LOGGING
							{
								observation?.Reject(ServiceVeto.Pause);
								TechUpgradeHeld("producer_paused", item.Name, tierUnlock);
#endif
								continue;
#if CAMEO_DEV_LOGGING
							}
#endif

							if (gateOn && !UpgradeGateAdmits(item.Name, itemCost, tierUnlock))
#if CAMEO_DEV_LOGGING
							{
								observation?.Gate(serviceVerdict, upgradeGateBoughtThisVisit);
								TechUpgradeHeld(serviceVerdict, item.Name, tierUnlock);
#endif
								continue;
#if CAMEO_DEV_LOGGING
							}
#endif

							// MCV-PROMO-GATE-01 ruling A: a point item with no standing producer of a unit it unlocks is held (the learned max hold exits);
							// an admitted one is weighted by the army-mix weight of the units it unlocks, and that weight alone orders the point items (Since 0).
							if (spender != null && spender.Spends(item.Name))
							{
								if (upgradeDone.IsPending(item.Name))
#if CAMEO_DEV_LOGGING
								{
									observation?.Reject(ServiceVeto.Registry);
#endif
									continue; // already ordered: it holds its point in the budget and is never ordered twice (also with upg_once_registry off)
#if CAMEO_DEV_LOGGING
								}
#endif

								// TECH-UPGRADE-01: the point budget is judged per point item, never for the queue
								if (PromoBudget(spender) <= 0)
#if CAMEO_DEV_LOGGING
								{
									observation?.Reject(ServiceVeto.Points);
									TechUpgradeHeld("no_points", item.Name, tierUnlock);
#endif
									continue;
#if CAMEO_DEV_LOGGING
								}
#endif

								var verdict = PromoUnlockVerdict(item.Name, out var unlockWeight);
								if (verdict == McvPromoGateCA.Verdict.Held)
								{
									promoHeld = Math.Max(promoHeld, ++heldThisPass);
#if CAMEO_DEV_LOGGING
									observation?.Reject(ServiceVeto.Unlock);
#endif
									TechUpgradeHeld("unlock_held", item.Name, tierUnlock);
									continue;
								}

								promoExit |= verdict == McvPromoGateCA.Verdict.Exit;
#if CAMEO_DEV_LOGGING
								observation?.Offer(gateOn && serviceBypass && itemCost > 0 && itemCost > serviceCashBeforeBypass);
#endif
								candidates.Add(new UpgradeServiceCA.Candidate(item.Name, itemCost, unlockWeight, 0, tierUnlock));
								infos.Add(item);
								byName[item.Name] = item;
								continue;
							}

#if CAMEO_DEV_LOGGING
							observation?.Offer(gateOn && serviceBypass && itemCost > 0 && itemCost > serviceCashBeforeBypass);
#endif
							candidates.Add(new UpgradeServiceCA.Candidate(item.Name, itemCost,
								shares != null && shares.TryGetValue(item.Name, out var w) ? Math.Max(w, 0) : -1, onceOn ? upgradeDone.Since(item.Name) : 0, tierUnlock));
							infos.Add(item);
							byName[item.Name] = item;
						}

						if (roleOn)
							UpgradeScore(candidates, infos);

						// UQ-02 BuildLimit gap: ChooseBelowLimit drops an at-limit item before the choice (ResolveOrder refuses it silently); the count is read only for limited items.
						var index = UpgradeServiceCA.ChooseBelowLimit(candidates, inProduction, heldByPause,
							name => BuildLimitFor(queue, byName[name]), name => BuildLimitCountFor(byName[name]), (int)player.PlayerActor.ActorID);
#if CAMEO_DEV_LOGGING
						if (index < 0)
							observation?.NoChoice(candidates.Count);
#endif
						if (index < 0)
							break; // nothing startable now (all researched, next tier locked, unaffordable); looked at again on the next visit

						var item2 = infos[index];
						inProduction.Add(item2.Name);
						if (gateOn && candidates[index].Cost > 0)
						{
							paidBids.Add((queue, item2, candidates[index]));
							bidding = true;
							TechUpgradeBid();
						}
						else
							StartUpgrade(queue, item2, candidates[index]);

						// TECH-UPGRADE-01: committing the last point does not end the loop; the queue's next free slot can still take a cash item
						if (spender != null && spender.Spends(item2.Name))
						{
							promoAdmitted++;
							PromoStarted();
						}
					}

					TechUpgradeQueueEnd(UpgradeQueueKey(queue), queue.Info.Type);
					if (spender != null)
						PromoQueueEnd(promoPoints, promoHeld, promoAdmitted, promoExit);
#if CAMEO_DEV_LOGGING
					if (!bidding)
						observation?.End(world.WorldTick); // a bidding queue's window ends when its bid is decided
#endif
				}
			}

			if (paidBids.Count > 0)
			{
				var best = UpgradeServiceCA.BestBid(paidBids.Select(b => b.Candidate).ToList(), (int)player.PlayerActor.ActorID);
				for (var i = 0; i < paidBids.Count; i++)
				{
					var (queue, item2, chosen) = paidBids[i];
					if (i == best)
						StartUpgrade(queue, item2, chosen);
#if CAMEO_DEV_LOGGING
					else
						ServiceWindow(queue)?.Reject(ServiceVeto.SameVisit);

					ServiceWindow(queue)?.End(world.WorldTick);
#endif
				}
			}

			// the one issue path of the service: a free item (every item with the gate off) at once, the paid start after all queues have bid
			void StartUpgrade(ProductionQueue queue, ActorInfo item2, UpgradeServiceCA.Candidate chosen)
			{
				SetUnitInterval(item2.Name);
				bot.QueueOrder(Order.StartProduction(queue.Actor, item2.Name, 1));
#if CAMEO_DEV_LOGGING
				SpendShadow.For(player)?.Started(this, "upgrades", "unknown", queue, item2, chosen.Cost, SpendLanes.Tech, SpendLane.Tech);
				if (roleOn && !item2.HasTraitInfo<PlugInfo>())
				{
					string parts;
					if (upgradeParts.TryGetValue(chosen, out var details))
						parts = details.Describe(chosen);
					else if (chosen.Cost > 0)
						parts = "unpriced";
					else
						parts = string.Join(",", UpgradeRoles.Users(chosen.Name).Select(l => $"{l.Unit.Role}/{l.Effect}").Distinct().Prepend("free"));
					upgradeIssued[item2.Name] = parts;
					UpgradeEvidence("order", item2.Name, parts);
				}
				ServiceWindow(queue)?.Issued(gateOn && serviceBypass && chosen.Cost > 0 && chosen.Cost > serviceCashBeforeBypass);
#endif
				NotifyStarted(item2.Name, queue.Info.Type);
				upgradeDone.Started(item2.Name, world.WorldTick);
				PendingStreamNote("upg_start", item2.Name, world.WorldTick, 0); // CONSOLIDATE-03 P6 DEV hash
				UpgradeStartLog(item2.Name, queue.Info.Type, Cost(queue, item2));
				AIUtils.BotDebug("AI: {0} upgrade service starts {1} in {2}.", player, item2.Name, queue.Info.Type);
				if (gateOn)
					UpgradeGateStarted(item2.Name, chosen.Cost);

				TechUpgradeStarted(UpgradeQueueKey(queue), queue.Info.Type, item2.Name, chosen.TierUnlock);
			}

			if (gateOn)
				UpgradeGateEnd();

#if CAMEO_DEV_LOGGING
			if (roleOn)
				UpgradeOffers();
#endif

			if (promoOn)
				PromoVisitEnd();
		}

		void TryBuildOpeningDefense(IBot bot)
		{
			if (baseBuilder == null || !baseBuilder.CanTrainOpeningDefense || Info.OpeningDefenseUnitTypes.Count == 0)
				return;

			foreach (var queue in Info.UnitQueues.SelectMany(category => AIUtils.FindQueues(player, category)).Distinct())
			{
				if (!IsIdleQueue(queue))
					continue;

				var unit = queue.BuildableItems()
					.FirstOrDefault(a => Info.OpeningDefenseUnitTypes.Contains(a.Name) && ShouldBuild(a.Name, false, queue.Info.Type));
				if (unit == null)
					continue;

				var cost = Cost(queue, unit);
				// M8-CASHGATE-01 row paygo_opening_defence: no full-cost test and no cash budget; the cap is a learned number of units.
				if (PaygoOpeningDefenceOn)
				{
					if (!OpeningDefenceWanted(openingDefenceStarted, OpeningDefenceNeed()))
						return;

					openingDefenceStarted++;
				}
				else if (CashLedger.Bank(playerResources) < cost || !baseBuilder.TryCommitOpeningDefenseCost(cost))
					return;

				SetUnitInterval(unit.Name);
				bot.QueueOrder(Order.StartProduction(queue.Actor, unit.Name, 1));
#if CAMEO_DEV_LOGGING
				SpendShadow.For(player)?.Started(this, "unit_builder", "opening_defence", queue, unit, cost, SpendLanes.Units);
#endif
				NotifyStarted(unit.Name, queue.Info.Type);
				AIUtils.BotDebug("AI: {0} decided to build {1} from the opening defense budget.", player, unit.Name);
				return;
			}
		}

		// Record-only diagnostics seam (WBL-P1): resolved lazily from the world actor like the
		// placement observer — absent observers keep the production path allocation-free.
		IBotUnitProductionObserver[] UnitObservers =>
			unitObservers ??= world.WorldActor.TraitsImplementing<IBotUnitProductionObserver>().ToArray();

		void NotifyStarted(string name, string queueType)
		{
			NoteDropStart(name);
			if (switchesActive && Info.UnitRoll)
				rollOrdered.Add(name); // also while the row is ablated, so a mid-game flip does not re-pick built types

			RearmNoteStarted(name); // ENG-REARM-01: the order puts a lifted first-copy flag back and blocks a second rearm in this tick

			if (HarvesterTargetOn)
				HarvesterStarted(name); // HARV-01: every start path ends here, so the cached queued count stays exact between refreshes

			RollStartLog(name, queueType);

			foreach (var observer in UnitObservers)
				observer.UnitProductionStarted(player, world.WorldTick, name, queueType);
		}

		// Record-only gate view (WBL-P1): the poll reads enforced truth from the same
		// fields this module's own gates consult, so it never approximates internals.
		// baseBuilder's pause vote DOES starve every ordinary unit queue (the module
		// only exempts its opening-defense path inside BotTick), so it stays a voter.
		int IBotUnitProductionGateInfo.UnitProductionCashFloor =>
			BotPersonalityLeads.Scaled(Info.ProductionMinCashRequirement,
				BotPersonalityLeads.Lean(leadProviders, "steamroller"));

		int IBotUnitProductionGateInfo.UnitProductionSaturationCash => BankSaturationThreshold;

#if CAMEO_DEV_LOGGING
		AblationLatch ablateUnitCashBlocked;
		long unitCashBlocked;
		long unitCashEligible;

		bool UnitCashBlockedOn =>
			switchesActive && Info.UnitCashBlockedTelemetry && !ablateUnitCashBlocked.Off(player, AblationIds.UnitCashBlocked);

		(long Blocked, long Eligible)? IBotUnitProductionGateInfo.UnitCashAdmission =>
			UnitCashBlockedOn ? (unitCashBlocked, unitCashEligible) : null;

		(IEnumerable<string> Harvesters, IEnumerable<string> Refineries)? IBotUnitProductionGateInfo.UnitEconomyRoles
		{
			get
			{
				if (!UnitCashBlockedOn)
					return null;

				var module = player.PlayerActor.TraitsImplementing<HarvesterBotModuleCA>().FirstEnabledTraitOrDefault();
				return module == null ? null : (module.Info.HarvesterTypes, module.Info.RefineryTypes);
			}
		}
#endif

		/// <summary>Classify a full-cost admission attempt. Null is unobserved for the cash decision ratio.</summary>
		public static bool? UnitCashDecision(int cost, bool admitted, bool affordFail)
		{
			if (cost <= 0 || (!admitted && !affordFail))
				return null;

			return !admitted;
		}
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ObserveUnitCashAdmission(ActorInfo unit, int cost, bool admitted, bool affordFail)
		{
#if CAMEO_DEV_LOGGING
			if (!UnitCashBlockedOn || !unit.HasTraitInfo<AttackBaseInfo>() || unit.HasTraitInfo<HarvesterInfo>())
				return;

			// The spend batch includes earlier commitments. Reserve/depth-only refusals and
			// pay-as-you-go decisions supply no classified cash evidence here.
			if (UnitCashDecision(cost, admitted, affordFail) is not bool blocked)
				return;

			unitCashEligible++;
			if (blocked)
				unitCashBlocked++;
#endif
		}

		string[] IBotUnitProductionGateInfo.UnitProductionReservedBy =>
			requestPause == null
				? []
				: requestPause
					.Where(rp => rp.IsTraitEnabled() && rp.PauseUnitProduction)
					.Select(rp => rp.GetType().Name)
					.OrderBy(n => n, StringComparer.Ordinal)
					.ToArray();

		bool IBotUnitProductionGateInfo.UnitProductionLimited(string actor, int owned, int queued) =>
			Info.UnitLimits != null && Info.UnitLimits.TryGetValue(actor, out var limit) && owned >= limit;

		void IBotRequestUnitProduction.RequestUnitProduction(IBot bot, string requestedActor)
		{
			if (NeedsTransportIntent(requestedActor))
				return;

			foreach (var observer in UnitObservers)
				observer.UnitProductionRequested(player, world.WorldTick, requestedActor);
			buildIntents.Request(requestedActor);
		}

		int IBotRequestUnitProduction.RequestedProductionCount(IBot bot, string requestedActor)
		{
			return buildIntents.Count(requestedActor);
		}

		/// <summary>R16-13: requests of this name still waiting to be emitted; an emitted one is the production census's to count.</summary>
		public int WaitingRequestCount(string requestedActor) => buildIntents.WaitingCount(requestedActor);

		void BuildUnit(IBot bot, string category, bool buildRandom, bool excludeLimited, bool saturated = false,
			ProducerServiceBatch batch = null)
		{
			// For queues that support parallel production (e.g. Zerg hatchery), find one with a free slot.
			// For standard queues, require the queue to be completely empty.
			// Cameo (§12.21, PP-1): an enabled IBotProductionWidth provider lifts the one-queue-per-call
			// cap — three war factories produce in parallel instead of feeding one and idling the rest.
			// No provider = first free queue only, byte-identical to upstream; classic mounts none.
			productionWidth ??= player.PlayerActor.TraitsImplementing<IBotProductionWidth>().FirstEnabledTraitOrDefault();
			var maxQueues = ProdBusyCA.QueuesPerCategory(AllFactoriesOn, saturated, productionWidth?.MaxQueuesPerCategory ?? 0);

			// U1 (service-contract §3): under the switch the category is served by the fair
			// path — rotation cursor, capability-matched slots, pre-pick admissibility and
			// the shared ephemeral batch reservations. Flag off runs the legacy loop
			// byte-identically (batch is null and unused).
			if (FairService)
			{
				BuildUnitFairService(bot, category, buildRandom, excludeLimited, saturated, maxQueues, batch);
				return;
			}

			var queues = AIUtils.FindQueues(player, category)
				.Where(q =>
				{
					if (q is IHasParallelQueueSlots p)
						return p.AvailableSlots > 0;
					return !q.AllQueued().Any();
				})
				.Take(maxQueues);

			foreach (var queue in queues)
			{
				// Fill all available parallel slots in one pass so that every larva stays occupied.
				var slotsToFill = (queue is IHasParallelQueueSlots parallelQueue)
					? parallelQueue.AvailableSlots
					: 1;

				for (var slot = 0; slot < slotsToFill; slot++)
				{
					// Saturation lapses mid-fill: stop slotting the moment the bank drops below the bar.
					if (saturated && !ProductionSaturationCA.Saturated(
						CashLedger.Bank(playerResources), BankSaturationThreshold))
						break;

					var unit = buildRandom ?
						ChooseRandomUnitToBuild(queue, excludeLimited) :
						ChooseUnitToBuild(queue, excludeLimited, saturated);

					if (unit == null)
					{
						if (activeComposition != null && CompositionAppliesToCategory(activeComposition, queue.Info.Type))
							RevertToBaselineComposition();

						break;
					}

					var name = unit.Name;

					if (!ShouldBuild(name, false, queue.Info.Type))
					{
						if (!excludeLimited)
						{
							BuildUnit(bot, category, buildRandom, true, saturated);
							return;
						}

						break;
					}

					SetUnitInterval(name);
					bot.QueueOrder(Order.StartProduction(queue.Actor, name, 1));
#if CAMEO_DEV_LOGGING
					SpendShadow.For(player)?.Started(this, "unit_builder", "unknown", queue, unit, Cost(queue, unit), SpendLanes.Units);
#endif
					NotifyStarted(name, queue.Info.Type);
					counters.Record(unit);
					if (activeComposition != null && CompositionAppliesToCategory(activeComposition, queue.Info.Type))
						AddToActiveCompositionProducedValue(unit);
				}
			}
		}

		// U1 (service-contract §3): bounded fair producer service for one category visit.
		// Queues are visited in stable key order resuming AFTER the last examined producer
		// (busy producers advance the cursor without consuming an offer); a slot is filled
		// only from candidates admissible BEFORE the pick — membership, delays, intervals,
		// limits, capturer cap and aircraft admissibility — so a rejected candidate leaves
		// the retry set alone rather than excluding every limited name. Emitted orders hold
		// ephemeral reservations on the shared batch — slots, bank, cap headroom — which is
		// why an unaffordable pick retries the remaining (cheaper) candidates instead of
		// ending the fill. An active composition that yields no admissible unit falls back
		// to the declared baseline shares once per queue before reverting.
		void BuildUnitFairService(IBot bot, string category, bool buildRandom, bool excludeLimited, bool saturated, int maxQueues,
			ProducerServiceBatch batch)
		{
			UbSubStart(3);
			var queues = AIUtils.FindQueues(player, category)
				.OrderBy(q => q.Actor.ActorID)
				.ThenBy(q => q.Info.Type)
				.ToList();
			UbSubStop(3);
			if (queues.Count == 0)
				return;

			// Sol F3: same-actor/same-type siblings are distinct producers — the nth
			// occurrence suffix keeps service keyed per queue instance while a missing
			// or mismatched cursor still resumes at the documented first key.
			var keys = queues
				.GroupBy(q => (q.Actor.ActorID, q.Info.Type))
				.SelectMany(g => g.Select((q, i) => QueueServiceKey(q, i)))
				.ToList();
			var start = UnitProducerServiceCA.ResumeIndex(keys, serviceCursorByCategory.GetValueOrDefault(category));
			var offers = UnitProducerServiceCA.OfferBudget(queues.Count, maxQueues);

			// PR-2: single-slot queues are topped up to cover the gap to this bot's next pass; extra items are
			// paid from spare cash only, so the unpaid remainder of what is already queued is protected.
			// Parallel-slot queues keep their own slots. Off (no gap yet, ablated) = the old empty-queue rule.
			var depth = DepthOn;
			var unpaidQueued = depth ? UnpaidQueuedCost() : 0L;
			// (the K5 reserve gate reads the same per-tick figure through ReserveAdmits)

			// P4: armed-infantry floor — in-pass emissions count toward it so one batch
			// cannot overshoot; the census is one tick-cached scan, skipped when off.
			var armedInfantryFloor = Info.CombatInfantryFloor;
			var armedInfantryAlive = 0;
			if (armedInfantryFloor > 0)
				CapturerArmyCounts(out _, out armedInfantryAlive);

			// INFANTRY-REJECT-LOG-01: null unless the DEV sink is on; then only the infantry queues are counted.
			var offerBudget = offers; // INF-STARVE-01, DEV only (read by CatSkip after the loop)
			var rejectLog = InfantryRejectLogOn ? infantryRejectLog : null;
			if (firstItemRoundPass)
				rejectLog = null; // C8: round 2 revisits every queue, so DEV rows are written once per queue per pass

			for (var k = 0; k < queues.Count && offers > 0; k++)
			{
				var index = (start + k) % queues.Count;
				var queue = queues[index];
				var logThis = rejectLog != null && Array.IndexOf(Info.IdleQueueFloorQueues, queue.Info.Type) >= 0;

				// The cursor tracks every examined producer — successful or not — but never
				// a producer the budget stopped us from reaching; that one stays in rotation.
				serviceCursorByCategory[category] = keys[index];

				var depthQueue = depth && queue is not IHasParallelQueueSlots;
				var queuedItems = depthQueue ? queue.AllQueued().Count() : 0;
				var loadedTicks = depthQueue ? LoadedBuildTicks(queue) : 0L;
				var freeSlots = depthQueue ? QueueDepthCA.FreeSlots(queuedItems, loadedTicks, visitGapTicks) : LiveFreeSlots(queue);
				if (freeSlots <= 0)
				{
					CatSkip(category, queuedItems > 0 ? "queue_covered" : "no_free_slot"); // INF-STARVE-01, DEV only
					continue;
				}

				// C8 first-item round: a single-slot queue that already holds an item waits for the depth round and costs no offer.
				if (firstItemRoundPass && depthQueue && queuedItems > 0)
				{
					CatSkip(category, "first_round_deferred"); // INF-STARVE-01, DEV only
					continue;
				}

				// Item-aware cap reached: a queue that can build nothing the cap leaves uncounted costs no offer and no scan.
				if (cappedOut.Length > 0 && !queue.BuildableItems().Any(a => !CappedOut(a)))
				{
					F0CappedPick(queue); // IDLE-QUEUE F0 (DEV only, [Conditional]): pick reason pool_empty:no_buildable (empty list) or pool_empty:cappedout
					RollCappedLog(queue.Info.Type);
					CatSkip(category, "capped_out"); // INF-STARVE-01, DEV only
					continue;
				}

				offers--;
				var pendingBefore = batch.PendingOf(queue); // INF-STARVE-01, DEV only (read by CatSkip below)
				var skip = new HashSet<string>(StringComparer.Ordinal);
				var shares = GetUnitsToBuildForCategory(queue.Info.Type);
				var baselineTried = false;
				PickTraceFillStart(queue);

				while (UnitProducerServiceCA.SlotAvailable(freeSlots, batch.PendingOf(queue)))
				{
					// Saturation lapses mid-fill: stop slotting the moment the bank drops below
					// the bar. The reserved bank counts — emitted orders are spent cash.
					if (saturated && !ProductionSaturationCA.Saturated(B6On || CashReserveRemovalOn ? CashLedger.Bank(playerResources) : batch.BankLeft, BankSaturationThreshold))
					{
						// B6 gate 17 (C8): saturation ends here; the rest of the fill follows the normal (not saturated) rule. Off = break, today, with
						// UNIT-PICK's ReserveHeld terminal exactly as before B6 (gate 3 resolution).
						if (!B6On && !CashReserveRemovalOn)
						{
							NoteTerminal(UnitPickTerminal.ReserveHeld);
							break;
						}

						saturated = false;
					}

					// PR-2: the queue (plus what this pass already ordered into it) covers the gap: stop.
					var held = queuedItems + batch.PendingOf(queue);
					TerminalWhen(firstItemRoundPass && depthQueue && held > 0, UnitPickTerminal.Deferred);
					if (firstItemRoundPass && depthQueue && held > 0)
						break;

					if (TerminalWhen(depthQueue && QueueDepthCA.Covered(held, loadedTicks, visitGapTicks), UnitPickTerminal.Deferred))
						break;

					// HANS-PROFILE-01 (ub_core_focus): the bank this roll sees, for the core's affordability test (0 while the row is off).
					rollBankLeft = CoreFocusOn ? batch.BankLeft : 0;
					rollAdmit = AdmitOneOn ? new RollAdmitInputs(batch, held, depthQueue, unpaidQueued) : null;
					rollGateBatch = GatesUpOn ? batch : null;

					// P4: below the armed-infantry floor this queue prefers the best
					// admissible armed infantry it can serve — the normal pick only runs
					// when none is left (a rejected floor pick is retried next-best first).
					// UNIT-ALL-01: with ub_unit_roll the pick is the one fraction roll (ChooseRollUnit); the floor, share, counter, wave-mix and role-deficit layers below are not consulted.
					var roll = UnitRollOn;
					var fromFloor = !roll && armedInfantryFloor > 0 &&
						armedInfantryAlive + batch.PendingArmedInfantry < armedInfantryFloor
						? PickArmedInfantry(queue, shares, skip)
						: null;
					var fromIdleFloor = false;
					rollCash = new RollCash(batch, held, depthQueue, unpaidQueued);
					UbSubStart(0);
					var unit = roll ? ChooseRollUnit(queue, skip) : fromFloor ?? (buildRandom
						? ChooseRandomUnitToBuild(queue, excludeLimited, shares, skip)
						: ChooseUnitToBuild(queue, excludeLimited, saturated, shares, skip));
					UbSubStop(0);
					UbRollDone(roll, unit != null);

					// UNIT-INTERVAL-EMPTY-QUEUE-01 (row ub_interval_giveway): an interval chooses between units; it does not leave an empty queue empty.
					var gaveWay = roll && unit == null && IntervalGiveWayOn && IntervalGiveWayDue(queue.BuildableItems(), activeUnitIntervals, queue.AllQueued().Count(), batch.PendingOf(queue));
					if (gaveWay)
						unit = ChooseWithIntervalsSetAside(queue, skip);

					// UNIT-ALL-01: no candidate left for the roll ends this queue's fill; the composition fallback and the two floor picks below belong to the layers the roll replaces.
					if (roll && unit == null)
					{
						// no_buildable was logged by PickEmpty inside the roll; none_affordable is logged here, once per visit.
						if (rollNoneAffordable)
							PickNone(queue, skip.Count, held, batch);
						CatSkip(category, rollNoneAffordable ? "roll_none_affordable" : "roll_empty"); // INF-STARVE-01, DEV only: the roll path writes no infantry_reject row
						// the composition (now only a bias profile) ends with the fill, as it did when the old pick came up empty
						// ub_affordable_pool: nothing affordable is not an empty composition (refusing every member one by one, as the row-off path does, leaves skip non-empty too)
						if (skip.Count == 0 && !rollNoneAffordable && activeComposition != null && CompositionAppliesToCategory(activeComposition, queue.Info.Type))
							RevertToBaselineComposition();

						break;
					}

					// §3.3/P4: an active composition that provides no feasible unit for this
					// category falls back to the declared baseline shares once — then to the
					// existing revert path if the baseline is also empty.
					// Review F1: only a genuinely empty pick may fall back or revert — when
					// Reject() skipped candidates (skip.Count > 0) the composition still offered
					// units and they were refused on gates, so we break without touching it.
					if (unit == null && !baselineTried && skip.Count == 0 &&
						activeComposition != null && CompositionAppliesToCategory(activeComposition, queue.Info.Type) &&
						Info.UnitsToBuild != null && Info.UnitsToBuild.Count > 0)
					{
						baselineTried = true;
						shares = Info.UnitsToBuild;
						AIUtils.BotDebug("AI: {0} composition {1} has no feasible unit for {2}; falling back to baseline shares",
							player, activeComposition.Id, queue.Info.Type);
						continue;
					}

					// INFANTRY-IDLE-01: an empty queue that the normal pick left idle takes the best buildable unit instead; the admission gates below still apply.
					if (unit == null && IsIdleLane(queue, held, batch) && IdleQueueFloorOn && Array.IndexOf(Info.IdleQueueFloorQueues, queue.Info.Type) >= 0)
					{
						unit = ChooseIdleFloorUnit(queue, shares, skip);
						fromIdleFloor = unit != null;
						if (logThis)
							rejectLog.Floor(queue.Info.Type, fromIdleFloor);
					}

					// UNIT-MIX-01: the same floor pick for a category below its value floor (infantry or aircraft), still behind every admission gate below.
					if (unit == null && IsIdleLane(queue, held, batch) && UnitMixOn && UnitMixDeficitQueues().Contains(queue.Info.Type))
					{
						unit = ChooseIdleFloorUnit(queue, shares, skip);
						fromIdleFloor = unit != null;
						if (logThis)
							rejectLog.Floor(queue.Info.Type, fromIdleFloor);
					}

					if (unit == null)
					{
						// INFANTRY-REJECT-LOG-01: an empty pick is counted only when no candidate was refused before it (those are counted as they were refused).
						if (logThis && skip.Count == 0)
							rejectLog.Reject(queue.Info.Type, shares != null && shares.Count > 0 ? "share_held" : "no_candidate");

						if (skip.Count == 0 && activeComposition != null && CompositionAppliesToCategory(activeComposition, queue.Info.Type))
							RevertToBaselineComposition();

						break;
					}

					var name = unit.Name;

					// Rejections drop only this name from the retry set; a floor-demand
					// rejection is recorded so barracks idle-while-demanded is measurable.
					void Reject()
					{
						skip.Add(name);
						if (fromFloor != null)
							foreach (var observer in UnitObservers)
								observer.UnitProductionSkipped(player, world.WorldTick, name, "combat_floor");
					}

					intervalsSetAside = gaveWay;
					var refusedBy = ShouldBuildReject(name, baselineTried || fromIdleFloor, queue.Info.Type);
					intervalsSetAside = false;
					if (refusedBy != null)
					{
						if (logThis)
							rejectLog.Reject(queue.Info.Type, refusedBy);
						PickRefuse(queue, skip.Count, refusedBy, name, held, -1, -1, batch);
						Reject();
						continue;
					}

					// In-pass cap headroom: UnitLimits counts only living actors, so an order
					// emitted seconds ago is invisible to ShouldBuild — the shared batch
					// spends the headroom the census cannot see.
					if (!LimitHeadroomAdmits(batch, name))
					{
						if (logThis)
							rejectLog.Reject(queue.Info.Type, "headroom");
						PickRefuse(queue, skip.Count, "headroom", name, held, -1, -1, batch);
						Reject();
						continue;
					}

					if (!CapturerCapAdmitsWithPending(unit, batch))
					{
						if (logThis)
							rejectLog.Reject(queue.Info.Type, "capturer");
						PickRefuse(queue, skip.Count, "capturer", name, held, -1, -1, batch);
						PendingStreamNote("refuse_capturer", unit.Name, world.WorldTick, 0); // CONSOLIDATE-03 P6 DEV hash
						Reject();
						continue;
					}

					var isAircraft = unit.HasTraitInfo<AircraftInfo>();
					var isAirToAir = isAircraft && Info.AirToAirUnits.Contains(name);

					// The shared class-delta seam (ECAFF220): same calculation the external
					// path uses — one batch, one headroom, one admission rule.
					var aircraftPending = UnitProducerServiceCA.PendingAircraftDelta(isAircraft, isAirToAir,
						Info.MaintainAirSuperiority, batch);
					// UNIT-ALL-01: the aircraft caps never block the FIRST build of a listed type (rollFirst is the pick just made above).
					if (!(roll && rollFirst) && !CanBuildMoreOfAircraft(unit, aircraftPending))
					{
						if (logThis)
							rejectLog.Reject(queue.Info.Type, "aircraft");
						PickRefuse(queue, skip.Count, "aircraft", name, held, -1, -1, batch);
						PendingStreamNote("refuse_aircraft", unit.Name, world.WorldTick, 0); // CONSOLIDATE-03 P6 DEV hash
						Reject();
						continue;
					}

					// Sol F2: an unaffordable pick retries the remaining candidates — the
					// batch keeps the bank accounting so a cheaper feasible one can land.
					var fullCost = Math.Max(0, Cost(queue, unit));

					// P5 a4: the admission list is ONE function (UnitPickArbiter.Admit), the same two steps in the same order:
					// UNIT-ALL-01 c3 (Opus 11-25): the FIRST build of a listed type is pay-as-you-go like TECHCHAIN-PAYGO: it does not wait for the full price (OpenRA pays progressively): the afford, reserve and
					// depth-cash gates below are evaluated at cost 0 for it, so a bank of 0 or the tier reserve can still hold it; Everything else keeps the full gates.
					// TIER-MIX-01 (row ub_tech_lean): a late pick from the top of this queue's pool, on an empty queue with a share of its price already in the bank, is pay-as-you-go too; the order
					// still reserves its full price below, so the rest of the pass sees the whole commitment.
					var admission = UnitPickArbiter.Admit(roll, rollFirst, batch.BankLeft, fullCost, TechLeanOn, rollPoolMaxCost, held, world.WorldTick, RollParameters.TechLeanStartTicks, RollParameters.TechLeanTopPct, (B6On || CashReserveRemovalOn ? 0 : RollParameters.TechLeanBankPct));
					var paygo = admission.Paygo;
					var leaned = admission.Leaned;
					var cost = admission.GateCost;
					// NW-REGRESS-01 fix 1 (row unit_afford_weight): the price leaves the gates (cost 0); it is a roll weight now (ChooseRollUnit). The order still reserves the full price below.
					cost = UnitGateCost(cost);

					var cashAdmits = CashReserveRemovalOn
						? CashLedger.AdmitWithoutSaving(queue, unit, batch.BankLeft, fullCost)
						: CashLedger.UnitPassAffords(B6On, batch.BankLeft, cost) && ReserveAdmits(batch, cost)
							&& !(!B6On && depthQueue && held > 0 && !CashLedger.UnitDepthAdmits(batch.BankLeft, unpaidQueued, cost));
					if (!cashAdmits)
					{
						ObserveUnitCashAdmission(unit, cost, false, !batch.Affords(cost));
						if (logThis)
							rejectLog.Reject(queue.Info.Type, "afford_cash");
#if CAMEO_DEV_LOGGING
						// ub_affordable_pool: the roll admitted only members that pass this gate, so a refusal here means the two copies of the terms disagree
						if (roll && AffordablePoolOn)
							if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
								Log.Write("debug", $"AI ({player.ClientIndex}): PERF-BOTTICK-01 AFFORD-POOL-DIVERGE {name} queue {queue.Info.Type} bank {batch.BankLeft} cost {cost} tick {world.WorldTick}");
#endif
						CashRefused(batch, cost, depthQueue && held > 0, unpaidQueued); // CONSOLIDATE-03 P2 (b), DEV only
						PickRefuse(queue, skip.Count, "afford_cash", name, held, cost, fullCost, batch);
						Reject();
						continue;
					}

					ObserveUnitCashAdmission(unit, cost, true, false);
					PickAccept(queue, skip.Count, name, held, cost, fullCost, paygo, leaned, batch);
					if (roll)
						RollOwedAccept(name);
					SetUnitInterval(name);
					bot.QueueOrder(Order.StartProduction(queue.Actor, name, 1));
#if CAMEO_DEV_LOGGING
					SpendShadow.For(player)?.Started(this, "unit_builder", "unknown", queue, unit, fullCost, SpendLanes.Units);
#endif
					NotifyStarted(name, queue.Info.Type);
					counters.Record(unit);
					batch.Reserve(queue, fullCost);
					PendingStreamNote("unit_emit", name, world.WorldTick, fullCost); // CONSOLIDATE-03 P6 DEV hash
					if (leaned)
						TechLeanLog(queue.Info.Type, name, fullCost, batch.BankLeft + fullCost, rollPoolMaxCost);
					if (depthQueue)
						loadedTicks += queue.GetBuildTime(unit, BuildableInfo.GetTraitForQueue(unit, queue.Info.Type));
					SpendLimitHeadroom(batch, name);
					if (isAircraft)
					{
						batch.PendingAircraft++;
						if (isAirToAir)
							batch.PendingAirToAir++;
					}
					if (armedInfantryFloor > 0 && IsArmedInfantryForCap(unit))
						batch.PendingArmedInfantry++;
					if (IsCapturer(unit))
						batch.PendingCapturers++;
					if (activeComposition != null && CompositionAppliesToCategory(activeComposition, queue.Info.Type))
						AddToActiveCompositionProducedValue(unit);
				}

				CatSkip(category, batch.PendingOf(queue) > pendingBefore ? "ordered" : "no_order"); // INF-STARVE-01, DEV only
				EndPickTerminal(queue);
				PickTraceFillEnd(queue);

				// INFANTRY-REJECT-LOG-01 (DEV only): this queue's pass ended; idle = nothing queued or ordered in it. One aggregated row per period.
				if (logThis)
				{
					rejectLog.Pass(queue.Info.Type, IsIdleLane(queue, queue.AllQueued().Count() + batch.PendingOf(queue), batch));
					if (rejectLog.TryFlush(queue.Info.Type, world.WorldTick, out var line))
						world.WorldActor.TraitOrDefault<CameoLogHub>()?.Sink.InfantryRejectRow(Array.IndexOf(world.Players, player), "infantry_reject.csv", line, world.WorldTick);
				}
			}

			CatSkip(category, offers <= 0 && offerBudget < queues.Count ? "budget_stopped" : "budget_ok"); // INF-STARVE-01, DEV only: queues after the offer budget were not reached
		}

		static int LiveFreeSlots(ProductionQueue queue) =>
			queue is IHasParallelQueueSlots p ? p.AvailableSlots : (queue.AllQueued().Any() ? 0 : 1);

		// LANE-IDLE-01 (Orchestrator 12-13): the one idle test. A parallel-slot queue is idle while it has a free slot; a serial queue while it holds nothing.
		// held = the queue plus the orders this pass already put in; SlotsFree nets those orders against the live free slots.
		bool IsIdleLane(ProductionQueue queue, int held, ProducerServiceBatch batch) =>
			LaneIdleOn ? CashLedger.LaneIsIdle(queue is IHasParallelQueueSlots, held, batch.SlotsFree(queue, LiveFreeSlots(queue)), QueueForecastCA.PayStall(queue, CashLedger.BankLong(playerResources))) : held == 0;

		// The batch-less form: the live queue only (no orders pending in this pass).
		bool IsIdleQueue(ProductionQueue queue) =>
			LaneIdleOn ? CashLedger.LaneIsIdle(queue is IHasParallelQueueSlots, queue.AllQueued().Count(), LiveFreeSlots(queue), QueueForecastCA.PayStall(queue, CashLedger.BankLong(playerResources))) : !queue.AllQueued().Any();

		// PR-2: build time still loaded in a queue. An item that has not started keeps the placeholder
		// RemainingTime of 1 until it reaches the head, so it counts its full build time instead.
		// S20-R1 + Fable 962dfefc F1: the shared WORK reading (QueueTimeCA.WorkTicks: started = the item's own RemainingTimeActual, no parallel sharing).
		static long LoadedBuildTicks(ProductionQueue queue)
		{
			long ticks = 0;
			var lowPower = QueueTimeCA.LowPower(queue.Actor.Owner);
			foreach (var item in queue.AllQueued())
				ticks += QueueTimeCA.WorkTicks(queue, item, lowPower);

			return ticks;
		}

		// PLAN_03 section 2.2: cash that EVERY queued item of the player (units, buildings, defences) has not paid yet
		// (RemainingCost per item, as TF-2's UpdateMobileReserve counts it). One scan per world tick: a pass and its
		// categories run inside one tick, and this pass's own orders are in the batch, never in this figure.
		// Staleness bound (Code Monkey F1, option b): orders are resolved after every module's tick, so the queues this
		// scan reads are the same for all modules in a tick; what it cannot see are the orders ANOTHER module (the base
		// builder, via the K6 vote) issued earlier in the same tick, i.e. at most the cost of that module's orders of
		// this one tick. The owner's per-tick commitment ledger closes it (G1b, PLAN_03 section 2.4).
		long UnpaidQueuedCost() => cashBook.Unpaid(UnitUnpaidScope());

		// The same figure scanned now, uncached (CONSOLIDATE-03 P2: also read by the DEV cash_ledger row's unpaid_cache_diff).
		long UnitUnpaidScan() => cashBook.UnpaidFresh(UnitUnpaidScope());

		// CASH-ONE-01 S2: the unit figure is one scope of the player's CashBook (one scan per scope per tick, shared with the upgrade gate and ArmyFirst).
		// PROD-FIX-01 F-A (pb_unit_reserve_excl_upgrades): upgrade-service queue commitments leave the unit figure.
		// UNIT-MIX-01 (X5): with the floor on, building and defence queue commitments are the base builder's own budget and leave it too.
		CashScope UnitUnpaidScope()
		{
			var exclUpgrades = UnitReserveExclOn;
			var exclBase = UnitMixOn && baseBuilder != null;
			cashBook.Configure(Info.UpgradeServiceQueues, baseBuilder?.Info.BuildingQueues, baseBuilder?.Info.DefenseQueues);
			return exclUpgrades
				? (exclBase ? CashScope.ExclUpgradesAndBase : CashScope.ExclUpgrades)
				: (exclBase ? CashScope.ExclBase : CashScope.All);
		}

		// The item-aware caps that are pausing right now (empty almost always). Votes are throttled by their owner.
		IBotItemAwareUnitCap[] ItemAwareCapsReached()
		{
			if (itemAwareCaps.Length == 0)
				return [];

			List<IBotItemAwareUnitCap> reached = null;
			foreach (var cap in itemAwareCaps)
				if (cap is IBotRequestPauseUnitProduction vote && vote.IsTraitEnabled() && vote.PauseUnitProduction)
					(reached ??= []).Add(cap);

			return reached?.ToArray() ?? [];
		}

		// True when a pausing cap counts this item; a name the ruleset does not know counts as capped (ItemAwareCapCA).
		bool CappedOut(string name) =>
			ItemAwareCapCA.CappedOut(cappedOut, world.Map.Rules.Actors.TryGetValue(name, out var info) ? info : null);

		bool CappedOut(ActorInfo info) => ItemAwareCapCA.CappedOut(cappedOut, info);

		// PROD-IDLE K5 (PLAN_03 section 2.3): a unit order of the fair path passes the general gate
		// C - x >= max(M, E, P(r)) + R. M, E and R are 0 here: no owner is mounted and units are what M reserves for.
		// C = the bank left after this pass's orders, net of every unpaid queued item. P is the tier's
		// BotLimits.ProductionCashReserve (300 x (11 - r)) scaled by the Steamroller lean (PLAN_04 row 4); an unset line (-1)
		// fails closed. pi_recovery ablates the term.
		bool ReserveAdmits(ProducerServiceBatch batch, int cost)
		{
			// B6 gate 4: the unit reserve line is off on the armed path. Pay-as-you-go spends with no reserve (USER 12-12, no saving).
			if (B6On || ablateRecovery.Off(player, AblationIds.Recovery))
				return true;

			// CONSOLIDATE-03 P2 (a): the reserve line and the gate are the cash ledger's unit admission (the same numbers). No bot limits = -1, closed.
			var line = botLimits != null
				? CashLedger.UnitReserve(botLimits.Info.ProductionCashReserve, BotPersonalityLeads.Lean(leadProviders, "steamroller"), UnitReserveExclOn)
				: -1;
			return CashLedger.UnitReserveAdmits(batch.BankLeft, UnpaidQueuedCost(), cost, line);
		}

		// U1: per-name cap headroom shared across the batch — UnitLimits counts only
		// living actors; in-pass emissions spend the headroom the census cannot see.
		// Scope note (Sol ECAFF220): this preserves the legacy owned-alive census
		// semantics — pre-existing queued items are NOT counted here (the same blind
		// spot ShouldBuild always had); the map adds only this batch's emissions on
		// top of that census. A total committed-unit ceiling (live + queued + pending)
		// is a different cap definition and is NOT claimed by this increment.
		bool LimitHeadroomAdmits(ProducerServiceBatch batch, string name)
		{
			if (batch == null || Info.UnitLimits == null || !Info.UnitLimits.TryGetValue(name, out var limit))
				return true;

			if (!batch.LimitHeadroom.TryGetValue(name, out var headroom))
			{
				headroom = limit - OwnAliveInWorldCount(name);
				batch.LimitHeadroom[name] = headroom;
			}

			return headroom > 0;
		}

		static void SpendLimitHeadroom(ProducerServiceBatch batch, string name)
		{
			if (batch != null && batch.LimitHeadroom.ContainsKey(name))
				batch.LimitHeadroom[name]--;
		}

		// U1: the capturer cap counts queued capturers — an emitted order has not reached
		// AllQueued yet, so the batch's pending capturers join the live count. Identical
		// to ShouldBuild's admit call except for the pending delta.
		bool CapturerCapAdmitsWithPending(ActorInfo candidate, ProducerServiceBatch batch)
		{
			if (!CapturerCapActive(CapturerLimitPct) || !IsCapturer(candidate))
				return true;

			CapturerArmyCounts(out var capturerUnits, out var armedInfantryUnits);
			return CapturerCapAdmits(CapturerLimitPct, capturerUnits, armedInfantryUnits,
				Info.CapturerMinimumUnits, Info.CapturerAllowanceMax, CapturerAllowance(),
				QueuedCapturers() + (batch?.PendingCapturers ?? 0),
				TicksSinceLastCapturerCompletion(), EngineerCompletionInterval);
		}

		// Sol F3: the nth same-actor/same-type sibling gets an ordinal suffix so service is
		// keyed per queue instance. A stored key that no longer matches (reload, replaced
		// producer, rebounded ID) resumes at the documented first key via ResumeIndex.
		static string QueueServiceKey(ProductionQueue queue, int ordinal) =>
			ordinal == 0
				? $"{queue.Actor.ActorID}|{queue.Info.Type}"
				: $"{queue.Actor.ActorID}|{queue.Info.Type}|{ordinal}";

		// P4: the best armed-infantry candidate this queue can serve from the current
		// shares — combat value per production cost, ordinal-name tiebreak. The caller's
		// gates (ShouldBuild, limits, aircraft cap, cost) still decide admissibility;
		// this only orders the preference.
		ActorInfo PickArmedInfantry(ProductionQueue queue, Dictionary<string, int> shares, HashSet<string> skip)
		{
			if (shares == null || shares.Count == 0)
				return null;

			var items = queue.BuildableItems();
			var pickName = UnitProducerServiceCA.CombatValueOrder(items
				.Where(b => shares.ContainsKey(b.Name) && IsArmedInfantryForCap(b) && !skip.Contains(b.Name))
				.Select(b => (b.Name, DerivedUnitStrength(b.Name), Math.Max(1, Cost(queue, b)))))
				.FirstOrDefault();
			return pickName == null ? null : items.First(b => b.Name == pickName);
		}

		// In cases where we want to build a specific unit but don't know the queue name (because there's more than one possibility)
		// U1: returns true only when a StartProduction order was emitted — the fair-service
		// caller keeps a blocked request queued; legacy callers ignore the result. The
		// batch is the shared ephemeral reservation ledger (Sol F1): slot, cash and
		// headroom accounting join the category visits of the same decision pass.
		bool BuildUnit(IBot bot, BuildIntent intent, ProducerServiceBatch batch = null)
		{
			var name = intent.Name;
			var hull = NeedsTransportIntent(name);
			if (hull && (intent.HullLive?.Invoke() != true || intent.HullSupplied == null))
				return buildIntents.Remove(intent);

			using var service = hull ? new HullService(this, name) : default;

			// Actors[] throws KeyNotFoundException for names absent from the ruleset —
			// reachable when a queued request survives a save whose version renamed the actor.
			if (!world.Map.Rules.Actors.TryGetValue(name, out var actorInfo))
				return false;

			// NW-REGRESS-01 fix 1 (USER 11-28, "always buildable"): a harvester under harv_paygo and an MCV that mcv_paygo admits (rebuild always, expansion with the cash in hand, at most one) skip the
			// delay, interval, limit, share, cap, afford and reserve tests; only the harvester over-cap guard stays. Both are false with the rows off: the original ShouldBuild test, unchanged.
			// Sol FIX_STATIC 2c0cd0b4: identity and admission are separate. A recognised construction MCV that mcv_paygo does not admit now (expansion below the cash, or one already in production or started this visit)
			// WAITS here, before any ordinary routing: with unit_afford_weight the ordinary gate cost is 0 and the ordinary path would start it. Every row off = identity false = the original route.
			var paygoHarvester = IsPaygoHarvesterRequest(name);
			var mcvIdentity = !paygoHarvester && IsPaygoMcvRequest(name);
			var route = McvPaygoCA.Route(paygoHarvester, mcvIdentity, mcvIdentity && McvPaygoAdmitsNow(name));
			if (route == McvPaygoCA.RequestRoute.DeferMcv)
			{
				foreach (var observer in UnitObservers)
					observer.UnitProductionSkipped(player, world.WorldTick, name, "mcv_deferred");
				return false;
			}

			var paygoMcv = route == McvPaygoCA.RequestRoute.PaygoMcv;
#if CAMEO_DEV_LOGGING
			string requestFail = "no_buildable_queue"; // PT1214-ENG trace: the last gate that refused this request (DEV only)
#endif

			// Upstream iterates every Buildable trait — an actor with several (alternate
			// queue sets) would otherwise have requests routed only through the first.
			foreach (var buildableInfo in actorInfo.TraitInfos<BuildableInfo>())
			{
				if (!RequestShouldBuild(name, paygoHarvester, paygoMcv))
				{
#if CAMEO_DEV_LOGGING
					RequestFailLog(intent, "should_build:" + (ShouldBuildReject(name, true, null) ?? "paygo_delay"), actorInfo, batch);
#endif
					foreach (var observer in UnitObservers)
						observer.UnitProductionSkipped(player, world.WorldTick, name, "should_build");
					return false;
				}

				ProductionQueue queue = null;
				if (FairService)
				{
					// U1 (service-contract §4): match capability AND a free slot AND the
					// shared batch's reservations together — the legacy first-empty queue
					// can be an incapable producer, and a slot or the bank this batch
					// already spent must not be spent twice.
					// NW-REGRESS-01 fix 1: the paygo names are pay-as-you-go: no afford, no reserve, no unpaid-queue overhang. Under unit_afford_weight every other request reads cost 0 as well (RequestGateCost).
					// All three are the original full-price test with their rows off.
					var paygo = paygoHarvester || paygoMcv;
					queue = McvPaygoCA.PickRequestQueue(
						buildableInfo.Queue
							.SelectMany(pq => AIUtils.FindQueues(player, pq))
							.Where(q => q.BuildableItems().Any(b => b.Name == name))
							.Where(q => !CashReserveRemovalOn || CashLedger.AdmitWithoutSaving(q, actorInfo, batch.BankLeft, Cost(q, actorInfo))),
						LiveFreeSlots, q => RequestGateCost(q, actorInfo), paygo || B6On || CashReserveRemovalOn, batch, ReserveAdmits); // B6 gate 9: the external request reads pay-as-you-go on the armed path (no afford, no reserve)
				}
				else
				{
					foreach (var pq in buildableInfo.Queue)
					{
						queue = AIUtils.FindQueues(player, pq).FirstOrDefault(q => IsIdleQueue(q)
							&& (!CashReserveRemovalOn || (q.BuildableItems().Any(b => b.Name == name)
								&& CashLedger.AdmitWithoutSaving(q, actorInfo, CashLedger.Bank(playerResources), Cost(q, actorInfo)))));
						if (queue != null)
							break;
					}
				}

				var admit = queue != null && queue.BuildableItems().Any(b => b.Name == name);
#if CAMEO_DEV_LOGGING
				requestFail = queue == null ? "no_free_slot" : admit ? requestFail : "queue_cannot_build";
#endif
				if (admit && FairService)
				{
					// Sol ECAFF220: the external request must pass the SAME ordinary
					// aircraft admission BEFORE emit — ShouldBuild does not air-check, so
					// a capped external aircraft (or two external names sharing one
					// headroom unit) would otherwise still emit.
					admit = LimitHeadroomAdmits(batch, name)
						&& CapturerCapAdmitsWithPending(actorInfo, batch)
						&& CanBuildMoreOfAircraft(actorInfo, UnitProducerServiceCA.PendingAircraftDelta(
							actorInfo.HasTraitInfo<AircraftInfo>(), Info.AirToAirUnits.Contains(name),
							Info.MaintainAirSuperiority, batch));
#if CAMEO_DEV_LOGGING
					if (!admit)
						requestFail = !LimitHeadroomAdmits(batch, name) ? "headroom" : !CapturerCapAdmitsWithPending(actorInfo, batch) ? "capturer_pending" : "aircraft";
#endif
				}

				if (admit)
				{
					if (hull)
					{
						// Only after ordinary queue, cash and aircraft admission. No pending
						// request counts itself. A covered job is consumed without an order.
						var queued = HullPending(name);
						if (!TransportNeedCA.NeedsOne(intent.HullLive(), !queued && intent.HullSupplied(), queued,
							hullOrders.GetValueOrDefault(name, -1), world.WorldTick))
							return buildIntents.Remove(intent);

						hullOrders[name] = world.WorldTick;
						// Pending tracking may retain this ledger entry indefinitely.
						intent.HullLive = null;
						intent.HullSupplied = null;
					}

					SetUnitInterval(name);
					EmitIntentProduction(bot, queue.Actor, intent);
#if CAMEO_DEV_LOGGING
					SpendShadow.For(player)?.Started(this, "unit_builder", paygoMcv ? "mcv_request" : "unknown", queue, actorInfo,
						Cost(queue, actorInfo), SpendLanes.Units, paygoMcv ? SpendLane.Grow : null);
#endif
#if CAMEO_DEV_LOGGING
					if (paygoMcv)
						McvDelayGateSnapshot(name, queue);
#endif
					NotifyStarted(name, queue.Info.Type);
					if (paygoMcv)
						mcvStartTick = world.WorldTick; // the same start stamp as the rebuild step and the paygo request step: a second MCV request this visit or the next 30 ticks sees this one as in production
					AIUtils.BotDebug("AI: {0} decided to build {1} (external request)", queue.Actor.Owner, name);
					F0McvStarted(queue, name); // IDLE-QUEUE F0 (DEV only, [Conditional]): mcv_paygo start (any other unit is ignored)
					if (FairService)
					{
						batch.Reserve(queue, Cost(queue, actorInfo));
						PendingStreamNote("unit_emit", actorInfo.Name, world.WorldTick, Cost(queue, actorInfo)); // CONSOLIDATE-03 P6 DEV hash
						SpendLimitHeadroom(batch, name);
						if (actorInfo.HasTraitInfo<AircraftInfo>())
						{
							batch.PendingAircraft++;
							if (Info.AirToAirUnits.Contains(name))
								batch.PendingAirToAir++;
						}
						if (IsArmedInfantryForCap(actorInfo))
							batch.PendingArmedInfantry++;
						if (IsCapturer(actorInfo))
							batch.PendingCapturers++;
					}
					return true;
				}
			}

#if CAMEO_DEV_LOGGING
			RequestFailLog(intent, requestFail, actorInfo, batch);
#endif
			foreach (var observer in UnitObservers)
				observer.UnitProductionSkipped(player, world.WorldTick, name, "no_queue");
			return false;
		}

		// U1: a request that can never be served — the actor is absent from the ruleset, or
		// none of its Buildable queues is among this module's configured UnitQueues — is
		// dropped once instead of pinning the pending list. Every other failure is
		// transient (delays, intervals, limits, a missing free producer) and survives.
		bool PermanentlyInvalidBuildRequest(string name)
		{
			if (!world.Map.Rules.Actors.TryGetValue(name, out var actorInfo))
				return true;

			// Review F2: a UnitLimits entry <= 0 can never pass ShouldBuild — the
			// owned count is always >= the cap. Dropping is exact, not a heuristic.
			if (Info.UnitLimits != null && Info.UnitLimits.TryGetValue(name, out var unitLimit) && unitLimit <= 0)
				return true;

			return !actorInfo.TraitInfos<BuildableInfo>().Any(b =>
				b.Queue != null && b.Queue.Any(pq => Info.UnitQueues.Contains(pq)));
		}

		// U2 (Sol EB513352): BuildIntentTracking=OFF takes the legacy boundary —
		// NoteEmitted removes the intent and the order routes plainly, so request
		// removal and RequestedProductionCount behave exactly as the pre-U2 module.
		// ON marks the intent EmittedPending BEFORE the tracked enqueue so a
		// synchronous LocallyQueued disposition during QueueOrderTracked already
		// sees the emitted state. The order→intent binding is registered first and
		// dropped only when tracking refuses — the fallback is plain QueueOrder:
		// the order still routes and the intent stays honestly pending instead of
		// claiming an observable disposition (Sol 0CB8EF18 §1 fallback; retained
		// coverage under a refused tracking arm is the slice's explicit bound).
		void EmitIntentProduction(IBot bot, Actor producer, BuildIntent intent)
		{
			// T7: the census counts this emitted order as in flight until the engine shows it in a queue, whether or not BuildIntentTracking is armed
			// (with tracking off the intent is dropped at NoteEmitted below, so the request counters alone would show a blind window and re-request).
			if (!productionCensusResolved)
			{
				productionCensusResolved = true;
				productionCensus = player.PlayerActor.TraitOrDefault<IBotProductionCensus>();
			}

			productionCensus?.NoteEmitted(producer, intent.Name);

			var order = Order.StartProduction(producer, intent.Name, 1);
			if (!buildIntents.NoteEmitted(intent, IntentTracking))
			{
				bot.QueueOrder(order);
				return;
			}

			intentBindings.Bind(order, intent);
			if (!(bot is IBotOrderTracking tracking) || !tracking.QueueOrderTracked(order, this))
			{
				intentBindings.Unbind(order);
				bot.QueueOrder(order);
			}
		}

		// Record-only sink for the tracked order's local routing fate — see
		// BuildIntentOrderBindings/BuildIntent.NoteDisposition for the transition.
		void IBotOrderDisposition.OrderDisposition(Order order, BotOrderOutcome outcome)
		{
			intentBindings.NoteDisposition(order, outcome);
		}

		void SetUnitInterval(string name)
		{
			if (Info.UnitIntervals == null || !Info.UnitIntervals.ContainsKey(name))
				return;

			activeUnitIntervals[name] = Info.UnitIntervals[name] * unitIntervalModifier / 100;
		}

		// TF-2: the reservation's per-tick upkeep — reconcile every producer's in-flight items so a
		// refund/cancel/elimination settles promptly, refresh the standing share's conditions at the
		// module cadence (the actor scan is the only expensive part, so it does not run per tick).
		void UpdateMobileReserve()
		{
			if (Info.ReserveMobileProductionShare <= 0)
				return;

			var queues = Info.UnitQueues.SelectMany(c => AIUtils.FindQueues(player, c)).Distinct().ToList();
			var feasible = queues.Any(q => q.Enabled);
			var capacity = queues.Any(q => q is IHasParallelQueueSlots p ? p.AvailableSlots > 0 : !q.AllQueued().Any());
			if (BotPeriod.CarryDue(ref nextPoolCheckTick, world.WorldTick, FeedbackTime))
			{
				poolNeedsReplenish = OffensivePoolNeedsReplenish();
			}

			mobileReserve.SetStanding(feasible, capacity, poolNeedsReplenish,
				Info.ReserveMobileProductionShare, CashLedger.Bank(playerResources));

			// TF-2 F1: feed a LIST — same-name queued units must count per instance, a
			// name-keyed dict would collapse them. F2: after the sweep, producers this
			// enumeration can no longer see (destroyed or disabled) flush their tracked
			// items — a dead producer can never reconcile itself.
			var liveOwners = new HashSet<object>();
			foreach (var queue in queues)
			{
				liveOwners.Add(queue.Actor);
				var items = new List<(string Item, int Total, int Remaining)>();
				foreach (var i in queue.AllQueued())
					items.Add((i.Item, i.TotalCost, i.RemainingCost));
				mobileReserve.ReconcileUnits(queue.Actor, items);
			}

			mobileReserve.FlushUnseenUnits(liveOwners);
		}

		// TF-2: the eligible offensive pool is the alive combat-role mass — under the configured
		// floor it needs replenishment. No roles provider means no eligible pool at all, which is
		// the conservative "needs replenishment" answer (the flag itself is opt-in).
		bool OffensivePoolNeedsReplenish()
		{
			unitRoles ??= player.PlayerActor.TraitsImplementing<IBotUnitRoles>().FirstEnabledTraitOrDefault();
			if (unitRoles == null)
				return true;

			var alive = 0;
			foreach (var a in OwnInWorld())
				if (!a.IsDead && a.Owner == player && OffensiveRoles.Contains(unitRoles.PrimaryRoleOf(a.Info.Name) ?? ""))
					alive++;

			return alive < Info.ReserveArmyFloor;
		}

		int IBotMobileSpendReserve.MobileSpendFloor =>
			Info.ReserveMobileProductionShare > 0 && playerResources != null
				? mobileReserve.Floor(CashLedger.Bank(playerResources)) : 0;

		int IBotMobileSpendReserve.PaidUnitSharePct => mobileReserve.PaidSharePct();

		// RATIO-2X-01 / TECHFIRST-01 float, unit-side leg: the unit side cannot absorb money. Cached for FeedbackTime ticks: the base builder asks
		// only when the storage leg did not float and the bank is over the tier's bar, so the scan below runs at most once per FeedbackTime ticks.
		// "Busy and full" is the live slot measure (LiveFreeSlots: parallel slots, or any queued item on a single queue); the PR-2 depth
		// allowance is not consulted, so a depth queue holding one item reads as full (the looser side; the bank leg of FLOAT still applies).
		bool unitSideSaturated;
		int unitSideSaturatedTick = -1;

		bool IBotMobileSpendReserve.UnitSideSaturated
		{
			get
			{
				var tick = world.WorldTick;
				if (unitSideSaturatedTick >= 0 && tick >= unitSideSaturatedTick && tick - unitSideSaturatedTick < FeedbackTime)
					return unitSideSaturated;

				unitSideSaturatedTick = tick;
				unitSideSaturated = ComputeUnitSideSaturated();
				return unitSideSaturated;
			}
		}

		bool ComputeUnitSideSaturated()
		{
			var queues = Info.UnitQueues.SelectMany(c => AIUtils.FindQueues(player, c)).Distinct().ToList();

			// No unit queue at all: units cannot absorb money (O3).
			if (queues.Count == 0)
				return true;

			Dictionary<string, int> ownedByName = null;
			foreach (var queue in queues)
			{
				if (!queue.Enabled || LiveFreeSlots(queue) <= 0)
					continue;

				// A free slot: the queue absorbs money unless the unit caps leave it nothing to build.
				if (Info.UnitLimits != null && ownedByName == null)
				{
					ownedByName = new Dictionary<string, int>(StringComparer.Ordinal);
					foreach (var a in OwnInWorld())
						if (!a.IsDead && a.Owner == player && Info.UnitLimits.ContainsKey(a.Info.Name))
							ownedByName[a.Info.Name] = ownedByName.TryGetValue(a.Info.Name, out var n) ? n + 1 : 1;
				}

				if (queue.BuildableItems().Any(b => !CappedOut(b) && !UnitLimitReached(b.Name, ownedByName)))
					return false;
			}

			return true;
		}

		bool UnitLimitReached(string name, Dictionary<string, int> ownedByName)
		{
			if (Info.UnitLimits == null || !Info.UnitLimits.TryGetValue(name, out var limit))
				return false;

			return limit <= 0 || (ownedByName != null && ownedByName.TryGetValue(name, out var owned) && owned >= limit);
		}

		void IBotMobileSpendReserve.ReconcileUnitSpend(object owner, IReadOnlyList<(string Item, int Total, int Remaining)> items) =>
			mobileReserve.ReconcileUnits(owner, items);

		void IBotMobileSpendReserve.ReconcileBuildingSpend(object owner, IReadOnlyList<(string Item, int Total, int Remaining, bool Essential)> items) =>
			mobileReserve.ReconcileBuildings(owner, items);

		void IBotMobileSpendReserve.FlushUnitSpendOwners(IReadOnlyCollection<object> liveOwners) =>
			mobileReserve.FlushUnseenUnits(liveOwners);

		void IBotMobileSpendReserve.FlushBuildingSpendOwners(IReadOnlyCollection<object> liveOwners) =>
			mobileReserve.FlushUnseenBuildings(liveOwners);

		bool ShouldBuild(string name, bool ignoreUnitsToBuild, string queueCategory = null) =>
			ShouldBuildReject(name, ignoreUnitsToBuild, queueCategory) == null;

		// INFANTRY-REJECT-LOG-01: the first gate that refuses the candidate, or null when it may be built. The same gates in the same order as
		// ShouldBuild always ran; the reason names are what the DEV reject log counts.
		// UB-SUBSTEP-PERF-01 (DEV timing only): every ShouldBuildReject call is clocked as slot 1; the decision itself is ShouldBuildRejectCore, unchanged.
		string ShouldBuildReject(string name, bool ignoreUnitsToBuild, string queueCategory)
		{
			UbSubStart(1);
			var rejectedBy = ShouldBuildRejectCore(name, ignoreUnitsToBuild, queueCategory);
			UbSubStop(1);
			return rejectedBy;
		}

		string ShouldBuildRejectCore(string name, bool ignoreUnitsToBuild, string queueCategory)
		{
			if (DropRefused(name))
				return "air_drop_plan";

			if (servingHull != name && NeedsTransportIntent(name))
				return "transport_need";

			if (cappedOut.Length > 0 && CappedOut(name))
				return "cappedout";

			if (HarvesterTargetOn && HarvesterOverCap(name))
				return "harvester_cap";

			var unitsToBuildShares = GetUnitsToBuildForCategory(queueCategory);
			// UNIT-ALL-01: under the roll the candidate set is the listed table itself (ChooseRollUnit), so the derived/composition share table is no membership gate.
			if (!ignoreUnitsToBuild && !UnitRollOn && unitsToBuildShares != null && !unitsToBuildShares.ContainsKey(name))
				return "not_in_shares";

			if (UnitDelayRunning(name))
				return "delay";

			if (!IntervalSetAsideFor(name) && Info.UnitIntervals != null &&
				Info.UnitIntervals.ContainsKey(name) &&
				activeUnitIntervals.ContainsKey(name))
				return "interval";

			if (Info.UnitLimits != null &&
				Info.UnitLimits.ContainsKey(name) &&
				OwnAliveInWorldCount(name) >= Info.UnitLimits[name])
				return "limit";

			// S1/F1: the capturer ratio — counts only while the cap is on AND the candidate
			// IS a capturer; the off cap (classic: CapturerLimitPct reads 0) short-circuits
			// before both the ruleset lookup and the army scan — no wasted work.
			if (CapturerCapActive(CapturerLimitPct) &&
				world.Map.Rules.Actors.TryGetValue(name, out var candidate) &&
				IsCapturer(candidate))
			{
				CapturerArmyCounts(out var capturerUnits, out var armedInfantryUnits);
				if (!CapturerCapAdmits(CapturerLimitPct, capturerUnits, armedInfantryUnits, Info.CapturerMinimumUnits,
						Info.CapturerAllowanceMax, CapturerAllowance(), QueuedCapturers(),
						TicksSinceLastCapturerCompletion(), EngineerCompletionInterval))
					return "capturer";
			}

			return null;
		}

		// PROD-TRANSFER-01: the planned shares, with a not-buildable planned type handed to its replacement (ReplacementMapCA). Off = unchanged.
		Dictionary<string, int> TransferShares(ProductionQueue queue, Dictionary<string, int> shares)
		{
			if (shares == null || replacementMap == null)
				return shares;

			return replacementMap.HandOver(shares, queue.BuildableItems().Select(b => b.Name).ToHashSet(StringComparer.Ordinal));
		}

		// PROD-TRANSFER-01 (review F1): the unit roll has no share table to hand over into, so the hand-over enters the roll as a fraction. Returns each buildable
		// replacement of a planned type that is not buildable now, with the largest planned fraction handed to it. Map off = null: the roll is unchanged.
		Dictionary<string, int> RollHandOver(ProductionQueue queue, Dictionary<string, int> table)
		{
			if (replacementMap == null)
				return null;

			var plans = ReferenceEquals(table, Info.UnitsToBuild) ? rollReplacementPlans : replacementMap.MappedPlans(table.Keys);
			if (plans == null || plans.Length == 0)
				return null;

			var buildable = rollReplacementNames;
			buildable.Clear();
			foreach (var item in queue.BuildableItems())
				buildable.Add(item.Name);

			Dictionary<string, int> handed = null;
			foreach (var planned in plans)
			{
				var target = replacementMap.FirstBuildableReplacement(planned, buildable);
				if (target == null)
					continue;

				handed ??= new Dictionary<string, int>(StringComparer.Ordinal);
				var share = RollParameters.Fraction(planned);
				handed[target] = Math.Max(handed.TryGetValue(target, out var seen) ? seen : 0, share);
			}

			return handed;
		}

		ActorInfo ChooseRandomUnitToBuild(ProductionQueue queue, bool excludeLimited,
			Dictionary<string, int> shares = null, HashSet<string> retrySkip = null)
		{
			var unitsToBuildShares = TransferShares(queue, shares ?? GetUnitsToBuildForCategory(queue.Info.Type));
			if (unitsToBuildShares == null || unitsToBuildShares.Count == 0)
				return null;

			var buildableThings = queue.BuildableItems().Where(a => unitsToBuildShares.ContainsKey(a.Name) &&
				(!excludeLimited || Info.UnitLimits == null || !Info.UnitLimits.ContainsKey(a.Name)) &&
				(retrySkip == null || !retrySkip.Contains(a.Name)));
			if (!buildableThings.Any())
				return null;

			var counter = ChooseCounter(buildableThings);
			if (counter != null)
				return counter;

			var waveMix = ChooseWaveMixRole(buildableThings, unitsToBuildShares, excludeLimited, retrySkip, queue.Info.Type);
			if (waveMix != null)
				return waveMix;

			var deficit = ChooseRoleDeficit(buildableThings, unitsToBuildShares, excludeLimited, retrySkip);
			if (deficit != null)
				return deficit;

			var weights = ActiveProductionWeights();
			var unit = weights.Count > 0 ? ChooseWeighted(buildableThings.ToList(), weights) : buildableThings.Random(BotRng.For(player, nameof(UnitBuilderBotModuleCA)));
			return CanBuildMoreOfAircraft(unit) ? unit : null;
		}

		// The ACTIVE IBotProductionWeight providers (Cameo's learned priors, genericbot only, off by default). Resolved
		// from the player actor on each use: their conditions settle after Created, so an empty set is never cached.
		// None active = the unit builder's original path, random draws included.
		List<IBotProductionWeight> ActiveProductionWeights() =>
			player.PlayerActor.TraitsImplementing<IBotProductionWeight>().Where(p => p.IsActive).ToList();

		// Product of the providers' factors, in percent (100 = neutral).
		int LearnedWeightPercent(ActorInfo unit, List<IBotProductionWeight> providers)
		{
			var weight = 100L;
			foreach (var provider in providers)
				weight = weight * provider.WeightPercent(player, unit) / 100;

			return (int)Math.Max(weight, 0);
		}

		ActorInfo ChooseWeighted(List<ActorInfo> candidates, List<IBotProductionWeight> providers)
		{
			var weights = candidates.Select(c => LearnedWeightPercent(c, providers)).ToList();
			var total = weights.Sum();
			if (total <= 0)
				return candidates.Random(BotRng.For(player, nameof(UnitBuilderBotModuleCA)));

			var roll = BotRng.For(player, nameof(UnitBuilderBotModuleCA)).Next(total);
			for (var i = 0; i < candidates.Count; i++)
			{
				roll -= weights[i];
				if (roll < 0)
					return candidates[i];
			}

			return candidates[^1];
		}

		ActorInfo ChooseUnitToBuild(ProductionQueue queue, bool excludeLimited, bool saturated = false,
			Dictionary<string, int> shares = null, HashSet<string> retrySkip = null)
		{
			var buildableThings = queue.BuildableItems();
			if (!buildableThings.Any())
				return null;

			var unitsToBuildShares = TransferShares(queue, shares ?? GetUnitsToBuildForCategory(queue.Info.Type));
			if (unitsToBuildShares == null || unitsToBuildShares.Count == 0)
				return null;

			var counter = ChooseCounter(buildableThings.Where(b => unitsToBuildShares.ContainsKey(b.Name) &&
				(!excludeLimited || Info.UnitLimits == null || !Info.UnitLimits.ContainsKey(b.Name)) &&
				(retrySkip == null || !retrySkip.Contains(b.Name))));
			if (counter != null)
				return counter;

			var waveMix = ChooseWaveMixRole(buildableThings, unitsToBuildShares, excludeLimited, retrySkip, queue.Info.Type);
			if (waveMix != null)
				return waveMix;

			var deficit = ChooseRoleDeficit(buildableThings, unitsToBuildShares, excludeLimited, retrySkip);
			if (deficit != null)
				return deficit;

			var myUnits = OwnPositionable()
				.Where(a => a.Owner == player)
				.Select(a => a.Info.Name).ToList();

			foreach (var unit in unitsToBuildShares.OrderBy(kv => kv.Key).Shuffle(BotRng.For(player, nameof(UnitBuilderBotModuleCA))))
				if (retrySkip == null || !retrySkip.Contains(unit.Key))
					if (buildableThings.Any(b => b.Name == unit.Key))
						if (!excludeLimited || Info.UnitLimits == null || !Info.UnitLimits.ContainsKey(unit.Key))
							if (myUnits.Count(a => a == unit.Key) * 100 < ShareFor(unit.Key, unit.Value) * myUnits.Count)
								if (CanBuildMoreOfAircraft(world.Map.Rules.Actors[unit.Key]))
									return world.Map.Rules.Actors[unit.Key];

			// BV_m13_liveness: with a saturated bank the share test alone must not idle the queue —
			// one deterministic (no extra RNG) retry that skips only the proportional-share check.
			// PROD-BUSY-03: with the switch on the same retry runs whatever the bank.
			if (ProdBusyCA.ShareFallback(IdleCapOn, saturated))
			{
				var fallback = ProductionSaturationCA.PickExcludingShare(
					unitsToBuildShares.OrderBy(kv => kv.Key).Select(kv => kv.Key),
					name => buildableThings.Any(b => b.Name == name),
					name => (!excludeLimited || Info.UnitLimits == null || !Info.UnitLimits.ContainsKey(name))
						&& (retrySkip == null || !retrySkip.Contains(name))
						&& ShouldBuild(name, false, queue.Info.Type)
						&& CanBuildMoreOfAircraft(world.Map.Rules.Actors[name]));

				if (fallback != null)
					return world.Map.Rules.Actors[fallback];
			}

			return null;
		}

		// INFANTRY-IDLE-01: the idle queue's last resort. Every item of the queue the normal pick has not already had refused, through ShouldBuild with the
		// share table ignored (delays, intervals, limits, the capturer cap still count) and the aircraft cap; the best one by IdleQueueFloorCA.Pick.
		ActorInfo ChooseIdleFloorUnit(ProductionQueue queue, Dictionary<string, int> shares, HashSet<string> skip)
		{
			var infos = new List<ActorInfo>();
			var candidates = new List<(string Name, int Cost, int Weight)>();
			foreach (var item in queue.BuildableItems())
			{
				if (skip.Contains(item.Name) || !ShouldBuild(item.Name, true, queue.Info.Type) || !CanBuildMoreOfAircraft(item))
					continue;

				var weight = shares != null && shares.TryGetValue(item.Name, out var w) ? w
					: Info.UnitsToBuild != null && Info.UnitsToBuild.TryGetValue(item.Name, out var baseline) ? baseline : 0;
				infos.Add(item);
				candidates.Add((item.Name, Math.Max(0, Cost(queue, item)), weight));
			}

			var index = IdleQueueFloorCA.Pick(candidates);
			return index < 0 ? null : infos[index];
		}

		int ShareFor(string name, int share)
		{
			var providers = ActiveProductionWeights();
			return providers.Count > 0 ? share * LearnedWeightPercent(world.Map.Rules.Actors[name], providers) / 100 : share;
		}

		// CA-3 (AI_ARCHITECTURE.md 12.5): the enabled personality's RoleMix is a target
		// army composition by role, in percent of own mobile combat units. Each pick
		// fills the largest deficit — counter production still gets first refusal, and
		// a fully satisfied mix falls through to the proportional pick. The unnamed roles
		// this queue can serve share RoleMixUnnamedTotalPct between them (transport and
		// air_transport excluded); the named roles keep their relative weights inside the
		// rest (PROD-IDLE_PLAN_05, DerivedUnitWeights.RoleShares: one function for both consumers).
		// The provider resolves lazily: BotUnitRoles is a genericbot-gated
		// ConditionalTrait whose condition settles after Created.
		ActorInfo ChooseRoleDeficit(IEnumerable<ActorInfo> buildableThings, Dictionary<string, int> unitsToBuildShares, bool excludeLimited,
			HashSet<string> retrySkip = null)
		{
			var manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstEnabledTraitOrDefault();
			var mix = manager?.Info.UseRoleMix == true && !ablateRoleMix.Off(player, AblationIds.RoleMix) ? manager.Info.RoleMix : null;
			if (mix == null || mix.Count == 0)
				return null;

			var roles = unitRoles ??= player.PlayerActor.TraitsImplementing<IBotUnitRoles>().FirstEnabledTraitOrDefault();
			if (roles == null)
				return null;

			var counts = new Dictionary<string, int>(StringComparer.Ordinal);
			var total = 0;
			foreach (var a in OwnPositionable())
			{
				if (a.IsDead || a.Owner != player)
					continue;

				var primary = roles.PrimaryRoleOf(a.Info.Name);
				if (primary == null)
					continue;

				counts[primary] = counts.GetValueOrDefault(primary) + 1;
				total++;
			}

			// The deficit domain is the combat taxonomy: list/doctrine roles (guerrilla,
			// firesupport, navalunit, ...) and the building target tags never become
			// mix dimensions — a unit counts toward exactly one primary role.
			// The gate for the unnamed set is the table this pick is made from, the same table the
			// options below are filtered by. S = 0 gives an empty set and null, as an empty mix does.
			var roleShares = DerivedUnitWeights.RoleShares(mix, RoleMixUnnamedPct, roles, unitsToBuildShares.ContainsKey);
			foreach (var role in roleShares
				.Select(kv => (Role: kv.Key, Target: kv.Value))
				.Where(rt => rt.Target > 0)
				.OrderByDescending(rt => rt.Target - 100.0 * counts.GetValueOrDefault(rt.Role) / Math.Max(1, total))
				.ThenBy(rt => rt.Role, StringComparer.Ordinal))
			{
				var members = roles.RoleMembers.GetValueOrDefault(role.Role);
				if (members == null || members.Count == 0)
					continue;

				var options = buildableThings.Where(b => members.Contains(b.Name) &&
					unitsToBuildShares.ContainsKey(b.Name) &&
					(!excludeLimited || Info.UnitLimits == null || !Info.UnitLimits.ContainsKey(b.Name)) &&
					(retrySkip == null || !retrySkip.Contains(b.Name)) &&
					ShouldBuild(b.Name, false) && CanBuildMoreOfAircraft(b)).ToList();

				if (options.Count == 0)
					continue;

				// A multi-role unit counts toward its primary role only, so prefer
				// members that actually relieve this deficit (e.g. a dual-role Orca
				// fields as fighter, not the gunship share it also belongs to).
				var relieving = options.Where(b => roles.PrimaryRoleOf(b.Name) == role.Role).ToList();
				return (relieving.Count > 0 ? relieving : options).Random(BotRng.For(player, nameof(UnitBuilderBotModuleCA)));
			}

			return null;
		}

		/// <summary>ARMY-MIX-01: the union of the wave roles the builder could build in the last WaveMixAvailableFreshTicks; false when none was reported.</summary>
		internal bool TryAvailableWaveRoles(int now, out HashSet<string> roles)
		{
			roles = [];
			foreach (var entry in waveMixAvailable.Values)
				if (now - entry.Tick <= WaveMixAvailableFreshTicks)
					roles.UnionWith(entry.Roles);

			return roles.Count > 0;
		}

		// ARMY-MIX-01 (USER P0, 2026-11-23): an assault wave mixes the available roles. When the idle pool lacks a wave role this queue can build,
		// pick a unit of the best missing role (WHAT to build - the caller already decided to build; this never adds a build). The roles are ordered
		// by the learned match-up value when a learner is present (4-value hook), else by the fixed wave order; a role stays covered for
		// WaveMixPickCoverTicks after a pick so parallel queues do not all build it. Counters to the observed enemy keep first refusal.
		ActorInfo ChooseWaveMixRole(IEnumerable<ActorInfo> buildableThings, Dictionary<string, int> unitsToBuildShares, bool excludeLimited,
			HashSet<string> retrySkip, string queueType)
		{
			var manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstEnabledTraitOrDefault();
			if (manager == null || !manager.WaveMixActive)
				return null;

			var roles = unitRoles ??= player.PlayerActor.TraitsImplementing<IBotUnitRoles>().FirstEnabledTraitOrDefault();
			if (roles == null)
				return null;

			var options = buildableThings.Where(b => unitsToBuildShares.ContainsKey(b.Name) &&
				(!excludeLimited || Info.UnitLimits == null || !Info.UnitLimits.ContainsKey(b.Name)) &&
				(retrySkip == null || !retrySkip.Contains(b.Name)) &&
				ShouldBuild(b.Name, false) && CanBuildMoreOfAircraft(b)).ToList();
			var now = world.WorldTick;
			var queueRoles = WaveMixCA.DistinctRoles(options.Select(o => roles.PrimaryRoleOf(o.Name)));
			waveMixAvailable[queueType] = (now, queueRoles);
			if (queueRoles.Count == 0 || !TryAvailableWaveRoles(now, out var available))
				return null;

			var pool = manager.WaveMixPoolRoles();
			if (pool.Count >= WaveMixCA.Needed(manager.Info.WaveMixMinRoles, available.Count))
				return null;

			var learning = player.PlayerActor.TraitsImplementing<IBotMixLearning>().FirstEnabledTraitOrDefault();
			var missing = WaveMixCA.MissingRoles(queueRoles, pool,
				role => learning != null && learning.TryRoleValues(role, out var values) ? WaveMixCA.Matchup(values) : 1.0);
			var pick = WaveMixCA.NextMissing(missing, role => waveMixCoveredUntil.GetValueOrDefault(role), now);
			if (pick == null)
				return null;

			waveMixCoveredUntil[pick] = now + manager.Info.WaveMixPickCoverTicks;
			return options.Where(o => roles.PrimaryRoleOf(o.Name) == pick).ToList().Random(BotRng.For(player, nameof(UnitBuilderBotModuleCA)));
		}

		// Adaptive counters (DESIGN §19.1): below this tier's share of counter picks, the best counter to the
		// observed enemy army among the units this composition allows; otherwise the normal choice.
		ActorInfo ChooseCounter(IEnumerable<ActorInfo> allowed)
		{
			counters.LastChoiceAdaptive = false;
			if (!AdaptiveCounterProduction.CounterPickAllowed(counters.AdaptiveSelections, counters.TotalSelections, CounterWeight))
				return null;

			var owned = OwnPositionable().Where(a => a.Owner == player)
				.GroupBy(a => a.Info.Name).ToDictionary(g => g.Key, g => g.Count());
			var choice = counters.Choose(allowed.Where(a => AdaptiveCounterProduction.IsMobileCombat(a) &&
				ShouldBuild(a.Name, false) && CanBuildMoreOfAircraft(a)), n => owned.GetValueOrDefault(n));
			counters.LastChoiceAdaptive = choice != null;
			return choice;
		}

		// UNIT-ALL-01 (ub_unit_roll): the one fraction roll. Candidates = the UnitsToBuild entries (the merged ai.yaml table, raw fractions) this queue can build now, minus harvesters (their own
		// target), minus what the hard gates refuse right now (delay, interval, limit, capturer cap, item-aware cap, the aircraft caps - except for the FIRST build of a type, and a UnitLimits entry of
		// at least 1 admits that first build because nothing is owned yet). One legal pool, no exclusion: a type this bot never ordered carries the FirstBoost weight multiplier (it doubles per UnitRollFirstRampTicks unbuilt, capped); weight = fraction x personality bias x observed counter
		// demand (x role-mix deficit x learned prior), floored at UnitRollFloorPct of the mean. The counter term reads the OBSERVED enemy memory only (counters.ObserveFogOnly).
		ActorInfo ChooseRollUnit(ProductionQueue queue, HashSet<string> skip)
		{
			rollFirst = false;
			rollNoneAffordable = false;
			PickTraceRollStart();
			var table = Info.UnitsToBuild;
			if (table == null || table.Count == 0)
			{
				PickEmpty(queue, skip.Count, new HashSet<string>(StringComparer.Ordinal));
				return null;
			}

			ApplyLearnedRollKnobs();

			// PROD-TRANSFER-01 (review F1): a planned type that is not buildable now hands its fraction to its replacement; the replacement joins the pool below.
			var handed = RollHandOver(queue, table);

			var items = new List<ActorInfo>();
			rollExcluded.Clear();
			rollGated.Clear();
			foreach (var a in RollBuildableSorted(queue))
			{
				if (!table.ContainsKey(a.Name) && (handed == null || !handed.ContainsKey(a.Name)))
					continue;

				// ENG-REARM-01 (row ub_capturer_rearm): a consumed capturer type is a first copy again while a target is known (before every gate and the weights read the flag).
				RearmCapturerType(a);

				if (skip.Contains(a.Name))
				{
					RollExclude(a.Name, "skip");
					continue;
				}

				if (a.HasTraitInfo<HarvesterInfo>())
				{
					RollExclude(a.Name, "harvester");
					continue;
				}

				var rejectedBy = ShouldBuildReject(a.Name, true, queue.Info.Type);
				if (rejectedBy != null)
				{
					RollExclude(a.Name, rejectedBy);
					continue;
				}

				if (rollOrdered.Contains(a.Name) && !CanBuildMoreOfAircraft(a))
				{
					RollExclude(a.Name, "aircraft");
					continue;
				}

				// P5 (b) row ub_gates_up: the batch gates (headroom, capturer with pending, aircraft with pending) before the draw; nothing here while the row is off (no batch handed over).
				if (GatesUpRemoves(a))
					continue;

				items.Add(a);
			}

			GatesUpLog(queue.Info.Type);

			// The squad manager's wave hold reads what this queue can build, whatever the wavemix profile strength (the profile only multiplies; the hold is the ARMY-MIX-01 row's).
			var roles = unitRoles ??= player.PlayerActor.TraitsImplementing<IBotUnitRoles>().FirstEnabledTraitOrDefault();
			var queueRoles = ReportWaveRoles(queue.Info.Type, items, roles);

			if (items.Count == 0)
			{
				PickEmpty(queue, skip.Count, queueRoles);
				RollEmptyLog(queue.Info.Type, rollExcluded.Count > 0 ? "all_excluded" : "none_listed_buildable");
				GatesUpMarkRefused(skip);
				return null;
			}

			// One legal pool (user rule: multipliers, never gates): every listed type this queue can build now is in every roll. The first build of a type is a WEIGHT (FirstBoost, escalating
			// while it stays unbuilt), not an exclusion; the cash protection is the pay-as-you-go progressive payment of that first build.
			var pool = items;
			foreach (var a in pool)
				rollAvailableSince.TryAdd(a.Name, world.WorldTick);

			// PERF-UB-PICK-01 (DEV counter): rollExcluded holds every exclusion of this roll (filled only under CAMEO_DEV_LOGGING, as this call is).
			UbRollPool(pool.Count + rollExcluded.Count, pool.Count);

			// FIRST-COPY-DUE-01 (ub_first_copy_due): the due clocks of the never-ordered types move with the time this pool has been seen (only while the row is on).
			if (FirstCopyDueOn)
			{
				TrackFirstCopyClocks(pool);
				SweepFirstCopyClocks(true);
			}

			// TIER-MIX-01 (ub_tech_lean): the dearest price of this fill's pool, for the afford gate; a re-roll after a refusal keeps the earlier top (the refused pick has left the pool).
			if (TechLeanOn)
			{
				var poolMax = 0;
				foreach (var a in pool)
					poolMax = Math.Max(poolMax, Cost(queue, a));

				rollPoolMaxCost = TechLean.PoolMax(skip.Count, rollPoolMaxCost, poolMax);
			}

			// The mode bias profiles: each is a strength (0 = switched off or ablated) and a trigger; all of them only multiply.
			var strength = new int[UnitRoll.ProfileNames.Length];
			for (var p = 0; p < strength.Length; p++)
				strength[p] = RollStrength(p);

			// OUTMATCH-01 (row outmatch_01): behind the outmatch target = the counter to the seen enemy army weighs more. Row off = the strength as is.
			strength[UnitRoll.Counter] = OutmatchCounterStrength(strength[UnitRoll.Counter]);

			var deficits = strength[UnitRoll.RoleDeficit] > 0 ? RollRoleDeficits(roles, FeasibleRolesOf(pool, roles)) : null;
			rollPickShares = deficits != null ? rollLastShares : null;
			var providers = strength[UnitRoll.Learned] > 0 ? ActiveProductionWeights() : null;
			// PERF-BOTTICK-01: the same scores in pool order, and their maximum (the pool is not empty here), into a reused list instead of a new one per roll.
			List<long> scores = null;
			var best = 0L;
			var counterMix = CounterMixOn && strength[UnitRoll.Counter] > 0;
			if (!counterMix && strength[UnitRoll.Counter] > 0)
			{
				scores = rollScores;
				scores.Clear();
				best = long.MinValue;
				foreach (var a in pool)
				{
					var score = counters.CounterScore(a);
					scores.Add(score);
					best = Math.Max(best, score);
				}
			}
			var missingRoles = strength[UnitRoll.WaveMix] > 0 ? RollMissingWaveRoles(queueRoles) : null;
			var composition = strength[UnitRoll.Composition] > 0 && activeComposition != null && CompositionAppliesToCategory(activeComposition, queue.Info.Type)
				? activeComposition.UnitsToBuild : null;
			var bestShare = composition != null && composition.Count > 0 ? composition.Values.Max() : 0;
			var opening = strength[UnitRoll.Opening] > 0 && baseBuilder != null && baseBuilder.CanTrainOpeningDefense;

			var fractions = new int[pool.Count];
			var biases = new int[pool.Count];
			var counterPcts = new int[pool.Count];
			var owedHorizon = Info.UnitRoleOwed ? OwedHorizon() : 1;
			var boosts = new double[pool.Count];

			// UNIT-FOCUS-01 uses the final pool. Never scale the first-copy fraction.
			var unitEffectOn = UnitEffectOn;
			for (var i = 0; i < pool.Count; i++)
			{
				var name = pool[i].Name;
				boosts[i] = rollOrdered.Contains(name) ? 1.0
					: UnitRoll.FirstBoost(RollParameters.FirstBoost, world.WorldTick - rollAvailableSince[name], RollParameters.FirstRampTicks, RollParameters.FirstCap);
				var role = roles?.PrimaryRoleOf(name);
				// the profile terms (a null term = the profile does not apply to this candidate); UnitPickArbiter.ComposeBias multiplies them in the fixed R2 order
				int? deficitTerm = null, learnedTerm = null, waveMixTerm = null, compositionTerm = null, openingTerm = null;
				if (deficits != null && role != null && deficits.TryGetValue(role, out var deficit))
					deficitTerm = UnitRoll.Scaled(deficit + OwedBoostPct(role, owedHorizon), strength[UnitRoll.RoleDeficit]);

				if (providers != null && providers.Count > 0)
					learnedTerm = UnitRoll.Scaled(LearnedWeightPercent(pool[i], providers), strength[UnitRoll.Learned]);

				if (missingRoles != null && role != null)
					waveMixTerm = UnitRoll.Boost(missingRoles.Contains(role), strength[UnitRoll.WaveMix]);

				if (composition != null && composition.TryGetValue(name, out var compositionShare))
					compositionTerm = UnitRoll.ShareBoost(compositionShare, bestShare, strength[UnitRoll.Composition]);

				if (opening)
					openingTerm = UnitRoll.Boost(Info.OpeningDefenseUnitTypes.Contains(name), strength[UnitRoll.Opening]);

				fractions[i] = RollParameters.Fraction(name);
				if (handed != null && handed.TryGetValue(name, out var handOverShare))
					fractions[i] = Math.Max(fractions[i], handOverShare);

				biases[i] = UnitPickArbiter.ComposeBias(RollParameters.BiasPct(rollPersonality, role, world.WorldTick), deficitTerm, learnedTerm, waveMixTerm, compositionTerm, openingTerm);
				counterPcts[i] = scores == null ? 100 : UnitRoll.CounterPct(scores[i], best, strength[UnitRoll.Counter]);
				counterPcts[i] = UnitRoll.MulPct(counterPcts[i], ArtilleryDemandPct(pool[i], roles));
			}

			// ub_affordable_pool (keep mask, V08H): the cash/afford gate the fill meets after the pick ("afford_cash"), term for term as the P5 fill loop writes it: UnitPickArbiter.Admit
			// (paygo for a type never ordered, tech lean), then bank, reserve and CashLedger.UnitDepthAdmits. A local function (no delegate) keeps the terms inside the roll method and allocates nothing.
			bool RollCashAdmits(ActorInfo a)
			{
				var batch = rollCash.Batch;
				var fullCost = Math.Max(0, Cost(queue, a));
				var admission = UnitPickArbiter.Admit(true, !rollOrdered.Contains(a.Name), batch.BankLeft, fullCost, TechLeanOn, rollPoolMaxCost, rollCash.Held, world.WorldTick,
					RollParameters.TechLeanStartTicks, RollParameters.TechLeanTopPct, (B6On ? 0 : RollParameters.TechLeanBankPct));
				var cost = UnitGateCost(admission.GateCost);
				if (CashReserveRemovalOn)
					return CashLedger.AdmitWithoutSaving(queue, a, batch.BankLeft, fullCost);

				return CashLedger.UnitPassAffords(B6On, batch.BankLeft, cost) && ReserveAdmits(batch, cost)
					&& !(!B6On && rollCash.DepthQueue && rollCash.Held > 0 && !CashLedger.UnitDepthAdmits(batch.BankLeft, rollCash.UnpaidQueued, cost));
			}

			// HANS-PROFILE-01 (ub_core_focus): the dearest affordable types built once get a weight multiplier (a bias; every other weight stays as the roll made it); the arbiter applies it as the last step on the weights.
			// The lift reads the queue and the (kept) pool from rollLiftQueue/rollLiftPool, set just before the draw, through one cached delegate: no closure per roll.
			var coreLift = CoreFocusOn ? coreLiftCached ??= RollCoreLift : null;
			// NW-REGRESS-01 fix 1 (row unit_afford_weight): the affordable multiplier is the LAST step on the weights, after the army-brain, counter and core terms (ComposeAffordLift returns the core lift itself while the row is off).
			coreLift = ComposeAffordLift(coreLift);

			// PERF-BOTTICK-01 (row ub_affordable_pool, default off) as a keep mask on the arbiter's inputs (V08H join with CONSOLIDATE-03 P5): only the members that pass the fill's
			// cash/afford check (RollCashAdmits) enter R2/R3. None passes = this queue's fill ends for the visit. With the row off nothing here runs and the draw is P5's exactly.
			// Note for review: the floor and the core lift are computed over the kept members (the pre-P5 row kept whole-pool weights); the row ships off.
			if (AffordablePoolOn && rollCash.Batch != null)
			{
				var keep = new bool[pool.Count];
				for (var i = 0; i < pool.Count; i++)
				{
					keep[i] = RollCashAdmits(pool[i]);
					if (!keep[i])
						RollExclude(pool[i].Name, "afford_pool");
				}

				var kept = AffordablePool.Count(keep);
				if (kept == 0)
				{
					rollNoneAffordable = true;
					RollEmptyLog(queue.Info.Type, "none_affordable");
					return null;
				}

				if (kept < pool.Count)
				{
					pool = AffordablePool.Keep(pool, keep, kept).ToList();
					fractions = AffordablePool.Keep(fractions, keep, kept);
					biases = AffordablePool.Keep(biases, keep, kept);
					counterPcts = AffordablePool.Keep(counterPcts, keep, kept);
					boosts = AffordablePool.Keep(boosts, keep, kept);
				}
			}

			var counterMixRead = counterMix ? ApplyCounterMix(queue, pool, roles, counterPcts, strength[UnitRoll.Counter]) : default;

			if (KeepTypesOn)
				ApplyKeepTypes(queue, pool, roles, biases, counterPcts, counterMixRead);

			if (unitEffectOn && roles != null && pool.Count > 1 && unitEffect.Count > 0)
				coreLift = FocusRepeats(coreLift, pool, roles, deficits, missingRoles, counterPcts, counterMixRead);

			// R2 weights (floor, then the core lift) and R3 the one draw: the arbiter owns the order and the integer draw; the draw is this module's own RNG stream, exactly one Next call
			rollLiftQueue = queue;
			rollLiftPool = pool;
			var decision = UnitPickArbiter.Decide(fractions, biases, counterPcts, RollParameters.FloorPct, boosts, coreLift, RollDraw);
			rollLiftQueue = null;
			rollLiftPool = null;
			var weights = decision.Weights;
			var units = decision.Units;
			var pick = decision.Pick;

			// FIRST-COPY-DUE-01 (ub_first_copy_due): a never-ordered type past its deadline goes first (the draw above is still taken, so the random stream is the same with the row on or off).
			// The pool is already cash-filtered by ub_affordable_pool when that row is on; otherwise a refused pick is skipped and the next due type is tried at the re-roll.
			if (FirstCopyDueOn)
			{
				var dueIndex = FirstCopyDuePick(queue, pool, out var overdueBy, out var dueCount);
				if (dueIndex >= 0)
				{
					pick = dueIndex;
					FirstCopyDueLog(queue.Info.Type, pool[pick].Name, overdueBy, Math.Max(0, Cost(queue, pool[pick])), dueCount);
				}
			}

			rollFirst = !rollOrdered.Contains(pool[pick].Name);
			RollPickLog(queue.Info.Type, pool, weights, pick, rollFirst, fractions, biases, counterPcts, boosts);
			if (counterMix)
				CounterMixRow(queue, pool, pick, counterPcts[pick], counterMixRead);

			PickTraceDraw(queue, pool, units, pick, skip.Count, queueRoles);
			return pool[pick];
		}

		// The strength of a mode bias profile (UnitRoll.ProfileNames order): the yaml percent, 0 while the profile is absent from UnitRollProfiles or its ablation row is off.
		readonly AblationLatch[] rollProfileLatches = new AblationLatch[UnitRoll.ProfileNames.Length];

		int RollStrength(int profile) =>
			RollParameters.Strength(UnitRoll.ProfileNames[profile]) is var s && s > 0 &&
			!rollProfileLatches[profile].Off(player, AblationIds.UnitRollProfileRows[profile]) ? s : 0;

		bool RollProfileOn(int profile) => switchesActive && Info.UnitRoll && RollStrength(profile) > 0;

		// ARMY-MIX-01 hold feed: this queue's buildable wave roles (every candidate the hard gates admit, not only the never-built ones), reported to the squad manager's wave hold exactly as the
		// old pick did, while the squad manager's wave mix is active. Independent of the wavemix profile. Returns the role set (null when the wave mix is off or no roles provider exists).
		HashSet<string> ReportWaveRoles(string queueType, List<ActorInfo> items, IBotUnitRoles roles)
		{
			var manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstEnabledTraitOrDefault();
			if (manager == null || !manager.WaveMixActive || roles == null)
				return null;

			var queueRoles = WaveMixCA.DistinctRoles(items.Select(a => roles.PrimaryRoleOf(a.Name)));
			waveMixAvailable[queueType] = (world.WorldTick, queueRoles);
			return queueRoles;
		}

		// wavemix profile trigger (the ARMY-MIX-01 one): the idle pool covers fewer wave roles than needed; the roles it lacks that this queue can build are the boosted ones.
		HashSet<string> RollMissingWaveRoles(HashSet<string> queueRoles)
		{
			var manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstEnabledTraitOrDefault();
			if (queueRoles == null || manager == null || queueRoles.Count == 0 || !TryAvailableWaveRoles(world.WorldTick, out var available))
				return null;

			var poolRoles = manager.WaveMixPoolRoles();
			if (poolRoles.Count >= WaveMixCA.Needed(manager.Info.WaveMixMinRoles, available.Count))
				return null;

			return queueRoles.Where(r => !poolRoles.Contains(r)).ToHashSet(StringComparer.Ordinal);
		}

		// The role-mix deficit per role in percent (100 neutral): the personality RoleMix target against the live army, one census per world tick.
		// R3 (a): with UnitRoleShareFeasible the targets are renormalised over the roles this queue can build now (feasible), so the cache key is that set. The census is shared by every key of a tick.
		int rollDeficitTick = -1;
		string rollDeficitKey = null;
		Dictionary<string, int> rollDeficits = [];
		// R3 (b): owed fraction per role, priority only, capped at the horizon (never money).
		readonly Dictionary<string, double> rollOwed = new(StringComparer.Ordinal);
		int rollOwedHorizon;
		// R3 (b): the feasible target shares of the last recompute (keyed like rollDeficits), and of the roll being picked.
		Dictionary<string, double> rollLastShares;
		Dictionary<string, double> rollPickShares;
		Dictionary<string, int> rollCounts = [];
		int rollTotal;

		Dictionary<string, int> RollRoleDeficits(IBotUnitRoles roles, HashSet<string> feasible)
		{
			var feasibleKey = feasible != null ? string.Join(",", feasible.OrderBy(r => r, StringComparer.Ordinal)) : null;
			if (rollDeficitTick == world.WorldTick && rollDeficitKey == feasibleKey)
				return rollDeficits;

			rollDeficitKey = feasibleKey;
			rollDeficits = [];
			rollLastShares = null;
			var manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstEnabledTraitOrDefault();
			var mix = manager?.Info.UseRoleMix == true && !ablateRoleMix.Off(player, AblationIds.RoleMix) ? manager.Info.RoleMix : null;
			if (roles == null || mix == null || mix.Count == 0)
			{
				rollDeficitTick = world.WorldTick;
				return rollDeficits;
			}

			if (rollDeficitTick != world.WorldTick)
			{
				rollDeficitTick = world.WorldTick;
				rollCounts = new Dictionary<string, int>(StringComparer.Ordinal);
				rollTotal = 0;
				foreach (var a in OwnPositionable())
				{
					if (a.IsDead || a.Owner != player)
						continue;

					var primary = roles.PrimaryRoleOf(a.Info.Name);
					if (primary == null)
						continue;

					rollCounts[primary] = rollCounts.GetValueOrDefault(primary) + 1;
					rollTotal++;
				}
			}

			var roleShares = DerivedUnitWeights.RoleShares(mix, RoleMixUnnamedPct, roles, Info.UnitsToBuild.ContainsKey);
			if (feasible != null)
			{
				var feasibleShares = DerivedUnitWeights.FeasibleShares(roleShares, feasible.Contains);
				rollLastShares = feasibleShares;
				if (Info.UnitRoleShareFeasible)
					roleShares = feasibleShares;
			}

#if CAMEO_DEV_LOGGING
			if (feasible != null)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): R3 role_share tick {world.WorldTick} feasible {feasibleKey} roles {roleShares.Count}");
#endif

			foreach (var share in roleShares)
				if (share.Value > 0)
					rollDeficits[share.Key] = UnitRoll.DeficitPct((int)Math.Round(share.Value), (int)(100L * rollCounts.GetValueOrDefault(share.Key) / Math.Max(1, rollTotal)));

			return rollDeficits;
		}

		// R3 (b): the learned horizon of the owed accumulator, in picks. The prior is the yaml value; ub.roll.owed_horizon scales it, clamped to 1..1000.
		int OwedHorizon() => rollOwedHorizon > 0 ? rollOwedHorizon : Math.Clamp(Info.UnitRoleOwedHorizon, 1, 1000);

		// R3 (b): a role's owed boost in percent (0 = nothing owed, 100 = a full horizon owed). It adds to the roledeficit term only; it never gates.
		int OwedBoostPct(string role, int horizon) =>
			Info.UnitRoleOwed && role != null && rollOwed.TryGetValue(role, out var owed) ? RoleOwed.BoostPct(owed, horizon) : 0;

		// R3 (b): after a roll pick is queued, each feasible role of that roll owes its target share of one pick and the picked role pays one. Priority only; never money.
		void RollOwedAccept(string name)
		{
			if (!Info.UnitRoleOwed || rollPickShares == null)
				return;

			var role = unitRoles?.PrimaryRoleOf(name);
			var horizon = OwedHorizon();
			foreach (var share in rollPickShares)
				rollOwed[share.Key] = RoleOwed.Step(rollOwed.GetValueOrDefault(share.Key), share.Value / 100.0, share.Key == role, horizon);

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): R3 owed tick {world.WorldTick} picked {role} horizon {horizon} owed {rollOwed.GetValueOrDefault(role ?? "")}");
#endif
		}

		// R3 (a): the roles with a buildable member in this queue's pool now (the pool before the affordability filter). Null while UnitRoleShareFeasible is off.
		HashSet<string> FeasibleRolesOf(IEnumerable<ActorInfo> pool, IBotUnitRoles roles)
		{
			if (!(Info.UnitRoleShareFeasible || Info.UnitRoleOwed) || roles == null)
				return null;

			var feasible = new HashSet<string>(StringComparer.Ordinal);
			foreach (var a in pool)
			{
				var role = roles.PrimaryRoleOf(a.Name);
				if (role != null)
					feasible.Add(role);
			}

			return feasible;
		}

		// UNIT-ALL-01 DEV log (unit_roll.csv, no header row: all seats append to one file; columns tick,seat,event,type,queue,detail; compiled out of release: [Conditional] drops the calls and their arguments). Rows: "unit_pick" = the roll's candidates and weights, at most
		// one row per queue type per 250 ticks (a first-of-each pick always logs). The listed-set and type-available rows (ub_listed_set, ub_type_available) belong to the DEV players tracker.
		readonly Dictionary<string, int> rollPickLogTick = new(StringComparer.Ordinal);

		void RollLog(string row)
		{
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub == null || !hub.Sink.Enabled)
				return;

			hub.Sink.InfantryRejectRow(Array.IndexOf(world.Players, player), "unit_roll.csv", row, world.WorldTick);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RollPickLog(string queueType, List<ActorInfo> pool, double[] weights, int pick, bool first, int[] fractions, int[] biases, int[] counterPcts, double[] boosts)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			// pick_id: every pick gets one (logged or not); the start row of the same type quotes it, so a pick with no start row is a dropped pick
			var pickId = ++rollPickSeq;
			rollPickIds[pool[pick].Name] = pickId;

			if (!first && rollPickLogTick.TryGetValue(queueType, out var last) && world.WorldTick - last < 250)
				return;

			rollPickLogTick[queueType] = world.WorldTick;
			var candidates = string.Join("|", pool.Select((a, i) => a.Name + ":" + weights[i].ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
			var seat = Array.IndexOf(world.Players, player);
			RollLog($"{world.WorldTick},{seat},unit_pick,{pool[pick].Name},{queueType},{(first ? 1 : 0)};{candidates}");

			// ub_pool: the full candidate list with the factors of each weight (fraction, personality x demand x mode bias percent, counter percent, final weight after the floor)
			var parts = string.Join("|", pool.Select((a, i) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{a.Name}:{fractions[i]}:{biases[i]}:{counterPcts[i]}:x{boosts[i]:0.##}:{weights[i]:0.##}")));
			RollLog($"{world.WorldTick},{seat},ub_pool,{pool[pick].Name},{queueType},{pickId};floor={RollParameters.FloorPct};first={(first ? 1 : 0)};{parts}");
		}

		// ub_tech_lean (DEV, record only): one unit_roll.csv row per order started pay-as-you-go by the tech lean: tick,seat,ub_tech_lean,type,queue,price;bank before the order;dearest price of the pool.
		// The matching ub_unit_built row (same type, same seat) is the check that the lean item was not left stuck.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechLeanLog(string queueType, string name, int price, int bankBefore, int poolMax)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_tech_lean,{name},{queueType},{price};{bankBefore};{poolMax}");
		}

		// ub_pool_empty (DEV, record only): one row per queue type per 250 ticks when the roll has no candidate (or the whole queue is capped out before a roll): tick,seat,ub_pool_empty,,queue,reason;
		// then every listed type the queue could build with its reject reason (skip, harvester, cappedout, delay, interval, limit, capturer, aircraft...). No behaviour is attached to it.
		readonly List<string> rollExcluded = [];
		readonly Dictionary<string, int> rollEmptyLogTick = new(StringComparer.Ordinal);

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RollExclude(string name, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			rollExcluded.Add(name + ":" + reason);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RollEmptyLog(string queueType, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			if (rollEmptyLogTick.TryGetValue(queueType, out var last) && world.WorldTick - last < 250)
				return;

			rollEmptyLogTick[queueType] = world.WorldTick;
			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_pool_empty,,{queueType},{reason};{string.Join("|", rollExcluded)}");
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RollCappedLog(string queueType)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			rollExcluded.Clear();
			foreach (var item in AIUtils.FindQueues(player, queueType).SelectMany(q => q.BuildableItems()).Select(i => i.Name).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal))
				rollExcluded.Add(item + ":cappedout(" + string.Join("+", cappedOut.Select(c => c.GetType().Name)) + ")");

			RollEmptyLog(queueType, "cappedout");
		}

		// UB-PICK-STATIC-01 (12-13): the sorted buildable list of a queue is the same for every visit in one world tick (buildability changes only in
		// world processing), so it is built once per tick per queue instead of once per roll. The per-visit filters (skip, delays, caps, cash) stay live.
		sealed class RollBuildableCache
		{
			public int Tick = -1;
			public ActorInfo[] Sorted;
		}

		readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProductionQueue, RollBuildableCache> rollBuildableCache = new();

		ActorInfo[] RollBuildableSorted(ProductionQueue q)
		{
			var entry = rollBuildableCache.GetValue(q, _ => new RollBuildableCache());
			if (entry.Sorted == null || entry.Tick != world.WorldTick)
			{
				entry.Sorted = q.BuildableItems().OrderBy(b => b.Name, StringComparer.Ordinal).ToArray();
				entry.Tick = world.WorldTick;
			}

			return entry.Sorted;
		}

		int rollPickSeq;
		readonly Dictionary<string, int> rollPickIds = new(StringComparer.Ordinal);

		// ub_unit_start: the production order for a type was emitted (every start path ends in NotifyStarted); pick_id is the roll pick it came from (0 = not a roll pick).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RollStartLog(string name, string queueType)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			rollPickIds.Remove(name, out var pickId);
			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_unit_start,{name},{queueType},{pickId}");
		}

		Dictionary<string, int> GetUnitsToBuildForCategory(string queueCategory)
		{
			var compositionWeights = compositionsModule != null && compositionsModule.UnitCompositions.Count != 0 &&
				activeComposition != null && CompositionAppliesToCategory(activeComposition, queueCategory)
					? activeComposition.UnitsToBuild : null;

			// UW-1 (AI_ARCHITECTURE.md §2.8b item 3): the inputs are resolved only when the flag
			// is on and no composition claims the category — an enabled squad manager carrying a
			// RoleMix plus an enabled IBotUnitRoles provider (genericbot-gated). Flag off skips
			// every lookup and returns the pre-change table byte-identical.
			SquadManagerBotModuleCA manager = null;
			IReadOnlyDictionary<string, int> mix = null;
			IBotUnitRoles roles = null;
			if (compositionWeights == null && DerivedWeightsOn &&
				(manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstEnabledTraitOrDefault()) != null &&
				(mix = manager.Info.RoleMix) != null && mix.Count != 0)
				roles = unitRoles ??= player.PlayerActor.TraitsImplementing<IBotUnitRoles>().FirstEnabledTraitOrDefault();

			return derivedUnitWeights.Select(DerivedWeightsOn, compositionWeights, Info.UnitsToBuild,
				mix, RoleMixUnnamedPct, roles, DerivedUnitStrength);
		}

		// A candidate's strength is read off its own type profile — no enemy is ever
		// enumerated (fog-honest, DESIGN §19.5).
		double DerivedUnitStrength(string name)
		{
			return world.Map.Rules.Actors.TryGetValue(name, out var actorInfo)
				? DerivedUnitWeights.Strength(BotUnitProfiles.Get(world.Map.Rules, actorInfo, Info.UseEffectiveDamageModel),
					Info.UseEffectiveDamageModel)
				: 1.0;
		}

		void UpdateComposition()
		{
			if (compositionsModule == null || compositionsModule.UnitCompositions.Count == 0)
				return;

			if (activeComposition != null)
			{
				var exceededDuration = activeComposition.MaxDuration > 0 &&
					world.WorldTick - activeCompositionSelectedTick >= activeComposition.MaxDuration;
				var exceededValue = activeComposition.MaxProducedValue > 0 &&
					activeCompositionProducedValue >= activeComposition.MaxProducedValue;

				if (exceededDuration || exceededValue)
					RevertToBaselineComposition();
			}
			else if (world.WorldTick >= nextCompositionSelectTick)
			{
				var newActiveComposition = ChooseActiveComposition();
				if (newActiveComposition != null)
				{
					SetActiveComposition(newActiveComposition);
					activeCompositionProducedValue = 0;
					activeCompositionSelectedTick = world.WorldTick;
					if (!string.IsNullOrEmpty(activeComposition.Id))
						compositionLastUsedTickById[activeComposition.Id] = world.WorldTick;
				}
			}
		}

		void RevertToBaselineComposition()
		{
			SetActiveComposition(null);
			activeCompositionProducedValue = 0;
			nextCompositionSelectTick = GetNextCompositionSelectTick();
		}

		void SetActiveComposition(UnitComposition next)
		{
			var nextId = next?.Id ?? string.Empty;
			if (nextId == ActiveCompositionId)
				return;

			activeComposition = next;
			ActiveCompositionChanged?.Invoke(world.WorldTick, nextId);
		}

		UnitComposition ChooseActiveComposition()
		{
			if (possibleActiveCompositions == null || possibleActiveCompositions.Count == 0)
				return null;

			nextCompositionSelectTick = GetNextCompositionSelectTick();

			// PERF-UB-SHARED-LISTS-02: only the types of the player's enabled queues are asked for, read from the shared queue list.
			var playerQueueTypes = AIUtils.FindEnabledQueues(player).Select(q => q.Info.Type).ToHashSet();
#if CAMEO_DEV_LOGGING
			CompositionQueueTypesParity(playerQueueTypes);
#endif
			var candidates = possibleActiveCompositions
				.Where(c => IsCompositionTimeValid(c)
					&& IsCompositionIntervalValid(c)
					&& AreCompositionPrerequisitesMet(c)
					&& CanProduceAnyUnitInCompositionForEachQueueCategory(c, playerQueueTypes))
				.ToArray();

			return candidates.Length != 0 ? candidates.Random(BotRng.For(player, nameof(UnitBuilderBotModuleCA))) : null;
		}

#if CAMEO_DEV_LOGGING
		int compositionQueueTypesUses;

		// DEV proof: on every 8th use the types must equal those of the old walk of the whole world. The first check writes one row, a difference always does.
		void CompositionQueueTypesParity(HashSet<string> kept)
		{
			if (compositionQueueTypesUses++ % 8 != 0)
				return;

			using var check = DevCheckClock.Check();
			var fresh = OpenRA.Mods.Common.AIUtils.FindQueuesByCategory(player).Select(group => group.Key).ToHashSet();
			var same = kept.SetEquals(fresh);
			if (!same || compositionQueueTypesUses == 1)
				Log.Write("debug", $"UB-SHARED-LISTS-02 {(same ? "ok" : "MISMATCH")} list=composition_types player={player.InternalName} kept={kept.Count} fresh={fresh.Count} tick={world.WorldTick}");
		}
#endif

		bool IsCompositionIntervalValid(UnitComposition composition)
		{
			if (composition.MinInterval <= 0 || string.IsNullOrEmpty(composition.Id))
				return true;

			if (!compositionLastUsedTickById.TryGetValue(composition.Id, out var lastTick))
				return true;

			return world.WorldTick - lastTick >= composition.MinInterval;
		}

		bool IsCompositionTimeValid(UnitComposition composition)
		{
			var tick = world.WorldTick;
			if (composition.MinTime > 0 && tick < composition.MinTime)
				return false;
			if (composition.MaxTime > 0 && tick > composition.MaxTime)
				return false;

			return true;
		}

		bool CanProduceAnyUnitInCompositionForQueueCategory(UnitComposition composition, string queueCategory)
		{
			if (string.IsNullOrEmpty(queueCategory))
				return false;

			if (techTree == null)
				return true;

			var byQueue = composition.UnitPrerequisitesByQueue;
			if (byQueue == null || !byQueue.TryGetValue(queueCategory, out var unitPrereqs) ||
				unitPrereqs == null || unitPrereqs.Count == 0)
				return false;

			foreach (var prereqs in unitPrereqs.Values)
				if (prereqs == null || prereqs.Length == 0 || techTree.HasPrerequisites(prereqs))
					return true;

			return false;
		}

		bool CanProduceAnyUnitInCompositionForEachQueueCategory(UnitComposition composition, HashSet<string> playerQueueTypes)
		{
			var byQueue = composition.UnitPrerequisitesByQueue;
			if (byQueue == null || byQueue.Count == 0)
				return false;

			foreach (var queueCategory in byQueue.Keys)
			{
				if (!playerQueueTypes.Contains(queueCategory))
					continue;

				if (!CanProduceAnyUnitInCompositionForQueueCategory(composition, queueCategory))
					return false;
			}

			return true;
		}

		bool CompositionAppliesToCategory(UnitComposition composition, string queueCategory)
		{
			if (composition.UnitQueues == null || composition.UnitQueues.Length == 0)
				return true;

			return composition.UnitQueues.Any(q => q != null && q.Equals(queueCategory, StringComparison.OrdinalIgnoreCase));
		}

		bool AreCompositionPrerequisitesMet(UnitComposition composition)
		{
			if (composition.Prerequisites == null || composition.Prerequisites.Length == 0)
				return true;

			return techTree == null || techTree.HasPrerequisites(composition.Prerequisites);
		}

		int GetNextCompositionSelectTick()
		{
			var min = Math.Max(0, Info.MinCompositionSelectInterval);
			var max = Math.Max(0, Info.MaxCompositionSelectInterval);

			if (min == 0 && max == 0)
				return int.MaxValue / 4;

			if (max < min)
				max = min;

			var interval = min == max ? min : BotRng.For(player, nameof(UnitBuilderBotModuleCA)).Next(min, max + 1);
			return world.WorldTick + interval;
		}

		void AddToActiveCompositionProducedValue(ActorInfo builtUnit)
		{
			if (activeComposition == null || compositionsModule == null || builtUnit == null)
				return;

			compositionsModule.UnitCosts.TryGetValue(builtUnit.Name, out var unitCost);
			if (unitCost <= 0)
				return;

			activeCompositionProducedValue += unitCost;
		}

		// B1 (Orchestrator 12-13): the outside entry (SquadManager, AirStatesCA) reads live and never through the tick caches, so a read made
		// before MasterAi's fog refresh cannot change the air-to-air limit of UB's own tick.
		bool IBotAircraftBuilder.CanBuildMoreOfAircraft(ActorInfo actorInfo)
		{
			return CanBuildMoreOfAircraft(actorInfo, 0, live: true);
		}

		bool CanBuildMoreOfAircraft(ActorInfo actorInfo) => CanBuildMoreOfAircraft(actorInfo, 0);

		// U1: pendingDelta = same-class aircraft emitted earlier in this decision batch —
		// an issued StartProduction has not reached AllQueued yet, so it counts here.
		// live: the outside entry's read (no tick cache); UB's own calls read the tick caches.
		bool CanBuildMoreOfAircraft(ActorInfo actorInfo, int pendingDelta, bool live = false)
		{
			if (!FactsOf(actorInfo).IsAircraft)
				return true;

			// Scale targets (DESIGN 19.10): an enabled provider's aircraft target replaces MaxAircraft, and scales
			// MaxAirSuperiority in the same proportion; without one both are the yaml numbers.
			var limit = Info.MaxAircraft;
			var maxAirSuperiority = Info.MaxAirSuperiority;
			scaleTargets ??= player.PlayerActor.TraitsImplementing<IBotScaleTargets>().ToArray();
			if (scaleTargets.TryTarget("aircraft", out var scaledAircraft))
			{
				if (maxAirSuperiority > 0 && Info.MaxAircraft > 0)
					maxAirSuperiority = Math.Max(1, (int)((long)maxAirSuperiority * scaledAircraft / Info.MaxAircraft));

				limit = scaledAircraft;
			}

			var currentCount = 0;
			var isAirToAir = Info.AirToAirUnits.Contains(actorInfo.Name);

			// PERF-HOT-01 (U:3518,4153-4192): the fleet counts are read once per world tick (AircraftFleetTally), not once per candidate. A live entry recounts.
			var fleet = live ? FleetTally(true) : fleetTallyCache.Get(world.WorldTick, fleetTallyFn ??= new Func<AircraftFleetTally>(() => FleetTally(false)));
			var ownAircraft = fleet.OwnBuildable;
			var numAirToAirUnits = fleet.OwnAirToAir;

			if (Info.MaintainAirSuperiority)
			{
				if (isAirToAir)
				{
					currentCount = numAirToAirUnits;
					var numFriendlyAirToAirUnits = fleet.FriendlyAirToAir;
					var numEnemyAirThreatUnits = EnemyAirThreatCountNow(live);

					if (CountQueued)
					{
						// Upstream: friendly (allied) A2A plus everything queued by the team is the current count.
						currentCount = numFriendlyAirToAirUnits + fleet.QueuedAllAirToAir;
					}

					limit = AirLimits.AirSuperiorityLimit(limit, numEnemyAirThreatUnits, numFriendlyAirToAirUnits, CountQueued, maxAirSuperiority);
				}
				else
				{
					currentCount = ownAircraft - numAirToAirUnits;
					if (CountQueued)
						currentCount += fleet.QueuedOwnTotal - fleet.QueuedOwnAirToAir;
				}
			}
			else
			{
				currentCount = ownAircraft;
				if (CountQueued)
					currentCount += fleet.QueuedOwnTotal;
			}

			return currentCount + pendingDelta < limit;
		}

		// Names of aircraft sitting in production queues: our own queues, plus allied queues unless `ownOnly`
		// (the air-to-air pool is shared with allies, upstream counts their queues too).
		List<string> QueuedAircraft(bool ownOnly)
		{
			// PERF-UB-SHARED-LISTS-02: the queues come from the shared queue list, grouped by type as before, so the names keep their order. What is in a queue is read live.
			var result = QueuedAircraftIn(ownOnly, static p => AIUtils.FindEnabledQueues(p).ToLookup(q => q.Info.Type));
#if CAMEO_DEV_LOGGING
			QueuedAircraftParity(ownOnly, result);
#endif
			return result;
		}

		List<string> QueuedAircraftIn(bool ownOnly, Func<Player, ILookup<string, ProductionQueue>> queuesByType)
		{
			var result = new List<string>();
			foreach (var p in world.Players)
			{
				if (p != player && (ownOnly || !p.IsAlliedWith(player)))
					continue;

				foreach (var group in queuesByType(p))
					foreach (var q in group)
						foreach (var item in q.AllQueued())
							if (world.Map.Rules.Actors.TryGetValue(item.Item, out var ai) && ai.HasTraitInfo<AircraftInfo>())
								result.Add(item.Item);
			}

			return result;
		}

#if CAMEO_DEV_LOGGING
		int queuedAircraftUses;

		// DEV proof: on every 8th use the names must equal those of the old walks of the whole world, in the same order. The first check writes one row, a difference always does.
		void QueuedAircraftParity(bool ownOnly, List<string> kept)
		{
			if (queuedAircraftUses++ % 8 != 0)
				return;

			using var check = DevCheckClock.Check();
			var fresh = QueuedAircraftIn(ownOnly, OpenRA.Mods.Common.AIUtils.FindQueuesByCategory);
			var same = kept.SequenceEqual(fresh);
			if (!same || queuedAircraftUses == 1)
				Log.Write("debug", $"UB-SHARED-LISTS-02 {(same ? "ok" : "MISMATCH")} list=queued_aircraft player={player.InternalName} own_only={ownOnly} kept={kept.Count} fresh={fresh.Count} tick={world.WorldTick}");
		}
#endif

		// Orchestrator 12-13 (per-candidate scans): CanBuildMoreOfAircraft runs once per candidate, so the allied aircraft, the queued names
		// per owner scope and the enemy air-threat count are each read once per world tick (TickCacheCA). A bot order shows in no queue
		// until the next tick, and in-batch emissions are counted by pendingDelta, so within a tick these are the figures each candidate's
		// walk read. B1: ResetAircraftTickCaches drops them at the start of UB's own tick, and the outside entry (live) bypasses them.
		readonly TickCacheCA<List<Actor>> alliedAircraftCache = new();
		readonly TickCacheCA<List<string>> queuedOwnAircraftCache = new();
		readonly TickCacheCA<List<string>> queuedAllAircraftCache = new();
		readonly TickCacheCA<int> enemyAirThreatCache = new();

		void ResetAircraftTickCaches()
		{
			alliedAircraftCache.Reset();
			queuedOwnAircraftCache.Reset();
			queuedAllAircraftCache.Reset();
			enemyAirThreatCache.Reset();
			fleetTallyCache.Reset();
		}

		// PERF-HOT-01: the fleet counts of one read (live, or the tick caches). Each loop is the one CanBuildMoreOfAircraft ran per candidate before this change.
		sealed class AircraftFleetTally
		{
			public int OwnBuildable;
			public int OwnAirToAir;
			public int FriendlyAirToAir;
			public int QueuedOwnTotal;
			public int QueuedOwnAirToAir;
			public int QueuedAllAirToAir;
		}

		Func<AircraftFleetTally> fleetTallyFn;
		readonly TickCacheCA<AircraftFleetTally> fleetTallyCache = new();

		AircraftFleetTally FleetTally(bool live)
		{
			var t = new AircraftFleetTally();
			foreach (var a in AlliedAircraftNow(live))
			{
				if (a.Owner == player)
				{
					if (FactsOf(a.Info).IsBuildable)
						t.OwnBuildable++;

					// N1 (Sonnet review of 0218435a4): the air-to-air count is read only under MaintainAirSuperiority.
					if (Info.MaintainAirSuperiority && Info.AirToAirUnits.Contains(a.Info.Name))
						t.OwnAirToAir++;
				}

				if (Info.MaintainAirSuperiority && a.Owner.RelationshipWith(player) == PlayerRelationship.Ally && Info.AirToAirUnits.Contains(a.Info.Name))
					t.FriendlyAirToAir++;
			}

			if (CountQueued)
			{
				foreach (var n in QueuedAircraftNow(true, live))
				{
					t.QueuedOwnTotal++;
					if (Info.AirToAirUnits.Contains(n))
						t.QueuedOwnAirToAir++;
				}
				if (Info.MaintainAirSuperiority)
					foreach (var n in QueuedAircraftNow(false, live))
						if (Info.AirToAirUnits.Contains(n))
							t.QueuedAllAirToAir++;
			}

			return t;
		}

		List<Actor> WalkAlliedAircraft() => AIUtils.GetActorsWithTrait<Aircraft>(player.World)
			.Where(a => a.Owner.RelationshipWith(player) == PlayerRelationship.Ally || a.Owner == player).ToList();

		// UB-PICK-FU-01 (a, Orchestrator 252c1ca0 review N1): the compute delegates of the cached reads are created once, in these fields, not per read.
		Func<List<Actor>> walkAlliedAircraftFn;
		Func<List<string>> queuedOwnAircraftFn;
		Func<List<string>> queuedAllAircraftFn;
		Func<int> enemyAirThreatFn;

		List<Actor> AlliedAircraftNow(bool live) =>
			live ? WalkAlliedAircraft() : alliedAircraftCache.Get(world.WorldTick, walkAlliedAircraftFn ??= new Func<List<Actor>>(WalkAlliedAircraft));

		// Names of aircraft in production queues, in the same ownOnly scope QueuedAircraft takes.
		List<string> QueuedAircraftNow(bool ownOnly, bool live) => live ? QueuedAircraft(ownOnly) :
			ownOnly
				? queuedOwnAircraftCache.Get(world.WorldTick, queuedOwnAircraftFn ??= new Func<List<string>>(() => QueuedAircraft(true)))
				: queuedAllAircraftCache.Get(world.WorldTick, queuedAllAircraftFn ??= new Func<List<string>>(() => QueuedAircraft(false)));

		int EnemyAirThreatCountNow(bool live) => live ? EnemyAirThreatCount() : enemyAirThreatCache.Get(world.WorldTick, enemyAirThreatFn ??= new Func<int>(EnemyAirThreatCount));

		// UB-PICK-FU-01 (c, Orchestrator 252c1ca0 review N5): the aircraft and Buildable facts of each actor type, read once per type at Created (see the Created hook).
		// A type missing from the table reads its traits live, as before.
		readonly record struct AircraftTypeFacts(bool IsAircraft, bool IsBuildable);
		readonly Dictionary<ActorInfo, AircraftTypeFacts> aircraftTypeFacts = new();

		AircraftTypeFacts FactsOf(ActorInfo info) =>
			aircraftTypeFacts.TryGetValue(info, out var facts) ? facts
				: new AircraftTypeFacts(info.TraitInfoOrDefault<AircraftInfo>() != null, info.HasTraitInfo<BuildableInfo>());

		// CA F2p2 / DESIGN 19.5 + FOG-AIR-01 (Opus): with ObservedAirThreats the enemy air threats come from the OBSERVED enemy composition
		// (fog memory) and from nothing else: no provider, or a provider with nothing seen yet, is 0 - never the omniscient world count.
		// The world count stays reachable only while ObservedThreats is off (the switch off, the ablation row off, or the classic instance,
		// whose SwitchCondition keeps it off), so the classic A/B reference is unchanged.
		int EnemyAirThreatCount()
		{
			if (ObservedThreats)
			{
				if (compositionProvider != null && compositionProvider.TryGetEnemyComposition(out var valueByType))
					return AirLimits.EstimateObservedThreatCount(valueByType, Info.AirThreatUnits,
						type => world.Map.Rules.Actors.TryGetValue(type, out var ai) ? ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0 : 0);

				return 0;
			}

			return player.World.Actors.Count(a => a.Owner.RelationshipWith(player) == PlayerRelationship.Enemy && Info.AirThreatUnits.Contains(a.Info.Name));
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			if (IsTraitDisabled)
				return null;

			var nodes = new List<MiniYamlNode>()
			{
				new("QueuedBuildRequests", FieldSaver.FormatValue(buildIntents.WaitingNames())),
				new("IdleUnitCount", FieldSaver.FormatValue(idleUnitCount)),
				new("ReservePaidUnitCost", FieldSaver.FormatValue(mobileReserve.PaidUnitCost)),
				new("ReservePaidOptionalCost", FieldSaver.FormatValue(mobileReserve.PaidOptionalCost)),
				new("ReservePaidEssentialCost", FieldSaver.FormatValue(mobileReserve.PaidEssentialCost)),
				new("CompositionLastUsed", "", compositionLastUsedTickById
					.Select(kvp => new MiniYamlNode(kvp.Key, FieldSaver.FormatValue(kvp.Value)))
					.ToList())
			};

			// Sol F3: the cursor node exists only when the armed path actually examined a
			// producer — flag-off saves carry no new node, keeping the blob byte-identical.
			if (serviceCursorByCategory.Count > 0)
				nodes.Add(new MiniYamlNode("ServiceCursors", "", serviceCursorByCategory
					.OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
					.Select(kvp => new MiniYamlNode(kvp.Key, kvp.Value))
					.ToList()));

			// U2 (Sol 6919D6E4/EB513352): emitted-but-unproven intents persist by
			// NAME so a loaded game keeps their coverage withheld — a replayed
			// StartProduction may still deliver, and a re-request would duplicate
			// it. Written whenever non-empty, in either mode: under
			// BuildIntentTracking=OFF nothing live can leave Waiting (emit
			// consumes), so only Unresolved names restored from an armed save can
			// appear — re-emitting keeps that withheld coverage across further
			// save cycles instead of silently dropping it. A save with nothing
			// pending adds no node and stays byte-identical.
			var pendingNames = buildIntents.PendingNames();
			if (pendingNames.Length > 0)
				nodes.Add(new MiniYamlNode("PendingBuildIntents", FieldSaver.FormatValue(pendingNames)));

			return nodes.Concat(counters.SaveNodes()).ToList();
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			if (self.World.IsReplay)
				return;

			// U2: trait data is authoritative — stale intents and runtime order
			// bindings never survive a load (replayed orders are new instances).
			buildIntents.Clear();
			intentBindings.Clear();

			var queuedBuildRequestsNode = data.NodeWithKeyOrDefault("QueuedBuildRequests");
			if (queuedBuildRequestsNode != null)
				buildIntents.MigrateWaiting(FieldLoader.GetValue<string[]>("QueuedBuildRequests", queuedBuildRequestsNode.Value.Value));

			// U2: anything emitted at save is Unresolved — coverage withheld, never
			// auto-reissued (Sol 6919D6E4). Order→intent bindings are runtime-only:
			// replayed orders are new instances and are never identity-matched.
			// EB513352 armed-save -> off-load policy, made explicit: the node is
			// honoured in EITHER mode. Under BuildIntentTracking=OFF the restored
			// Unresolved names keep counting once (Count covers every state) so a
			// possibly-reconstructed commitment is never re-requested, yet they
			// are never Waiting — no silent reissue, no post-armed parity claim —
			// and they are re-saved as PendingBuildIntents rather than migrated
			// into the legacy Waiting list.
			var pendingBuildIntentsNode = data.NodeWithKeyOrDefault("PendingBuildIntents");
			if (pendingBuildIntentsNode != null)
				buildIntents.LoadPending(FieldLoader.GetValue<string[]>("PendingBuildIntents", pendingBuildIntentsNode.Value.Value));

			var idleUnitCountNode = data.NodeWithKeyOrDefault("IdleUnitCount");
			if (idleUnitCountNode != null)
				idleUnitCount = FieldLoader.GetValue<int>("IdleUnitCount", idleUnitCountNode.Value.Value);

			// TF-2: the settled paid counters persist across saves; in-flight items re-track
			// themselves on the next reconcile from live queue state.
			mobileReserve.RestoreSettled(
				ReadSaveInt(data, "ReservePaidUnitCost"),
				ReadSaveInt(data, "ReservePaidOptionalCost"),
				ReadSaveInt(data, "ReservePaidEssentialCost"));

			var compositionLastUsedNode = data.NodeWithKeyOrDefault("CompositionLastUsed");
			if (compositionLastUsedNode != null)
			{
				compositionLastUsedTickById.Clear();
				foreach (var n in compositionLastUsedNode.Value.Nodes)
					compositionLastUsedTickById[n.Key] = FieldLoader.GetValue<int>("CompositionLastUsed", n.Value.Value);
			}

			var cursorsNode = data.NodeWithKeyOrDefault("ServiceCursors");
			if (cursorsNode != null)
			{
				serviceCursorByCategory.Clear();
				foreach (var n in cursorsNode.Value.Nodes)
					serviceCursorByCategory[n.Key] = n.Value.Value;
			}

			counters.Load(data);
		}

		static int ReadSaveInt(MiniYaml data, string key)
		{
			var node = data.NodeWithKeyOrDefault(key);
			return node != null ? FieldLoader.GetValue<int>(key, node.Value.Value) : 0;
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
#if CAMEO_DEV_LOGGING
			world.ActorAdded -= RollUnitBuilt;
#endif
			StopHarvSupplyEvents();
			unitsToBuild?.Dispose();
		}
	}
}
