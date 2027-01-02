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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Manages AI base construction.")]
	public class BaseBuilderBotModuleCAInfo : ConditionalTraitInfo, NotBefore<ResourceMapBotModuleInfo>, NotBefore<IResourceLayerInfo>
	{
		[Desc("Retire the owner cash-saving vetoes. Preserve upfront payment and non-cash admission rules.")]
		public readonly bool RemoveSavingCashHolds = false;

		[Desc("SELL-BEFORE-LOSS-01: conservative observed-damage sale and shared sale safety gate. Default off.")]
		public readonly bool SellBeforeLoss = false;

#if CAMEO_DEV_LOGGING
		[Desc("DEV-only partial queue reason receipts; default off.")]
		public readonly bool QueueReasonMatrix = false;

		[Desc("DEV-only slow BaseBuilder visit telemetry. Gated by SwitchCondition and ablation row bb_spike_probe.")]
		public readonly bool BbSpikeProbe = false;

		[Desc("DEV-only whole-domain refinery release intent receipts. Default off.")]
		public readonly bool SiteReleaseReceipt = false;
#endif

		[Desc("Memoises production costs for one BaseBuilder visit when enabled.")]
		public readonly bool CostCacheVisit = false;

		[Desc("Tells the AI what building types are considered construction yards.")]
		public readonly FrozenSet<string> ConstructionYardTypes = FrozenSet<string>.Empty;

		[Desc("Tells the AI what building types are considered vehicle production facilities.")]
		public readonly FrozenSet<string> VehiclesFactoryTypes = FrozenSet<string>.Empty;

		[Desc("Tells the AI what building types are considered refineries.")]
		public readonly FrozenSet<string> RefineryTypes = FrozenSet<string>.Empty;

		[Desc("Tells the AI what building types are considered power plants.")]
		public readonly FrozenSet<string> PowerTypes = FrozenSet<string>.Empty;

		[Desc("Construction yards whose faction has no power plant to build. While one stands, the refinery rule asks for no plant. Filled from the role noplantyard (BotRoleSets).")]
		public readonly FrozenSet<string> NoPlantYardTypes = FrozenSet<string>.Empty;

		[Desc("Allow a budgeted extra defence for an uncovered front objective.")]
		public readonly bool DefenceCoverCap = false;

		[Desc("Require crawl links to extend their own placement area. Use colony links on creep.")]
		public readonly bool ZergCreepCrawl = false;

		[Desc("Rank ordinary READY buildings by added area toward unserved fields. Limit stalled S5 relief.")]
		public readonly bool BuildForward = false;

		[Desc("Prefer a legal crawl cell not recently lost.")]
		public readonly bool LostCellLink = false;

		[Desc("Prefer the cheapest missing chain to the first armed defence among tech offers.")]
		public readonly bool DefencePrereqFirst = false;

		[Desc("POWER-OVERBUILD-01: prevents every base-builder path from ordering power beyond the projected supply target. Gated by SwitchCondition; row power_target_guard.")]
		public readonly bool PowerTargetGuard = false;

		[Desc("POWER-BEFORE-DRAIN-01A: hold zero-draw starts when the existing power floor needs a queueable plant. Requires PowerTargetGuard; gated by SwitchCondition.")]
		public readonly bool PowerBeforeDrain01A = false;

		[Desc("OPENING-POWER-MARGIN-01: during the standard opening, use the 1.2x demand target plus the next opening building drain without the additive reserve; default off.")]
		public readonly bool OpeningPowerMargin01 = false;

		[Desc("POWER-QUEUED-SVC-01: a queued plant counts toward the projected supply only while its queue can progress (enabled, with a live producer, head not on hold). Needs PowerTargetGuard; gated by SwitchCondition; row power_queued_svc_01. Off = every queued plant counts, as before.")]
		public readonly bool PowerQueuedService = false;

		[Desc("FOG-BB-01: the resource-yard enemy count and the sell decision count only enemies this player can see now. Gated by FogSeenOnly (SwitchCondition genericbot, row fog_bb_seen_only); classic keeps the omniscient counts.")]
		public readonly bool FogSeenOnlyEnemies = false;

		[Desc("POWER-OVERBUILD-01: learned prior supply-to-demand ratio in per mille, minimum 1000, with an armed hard floor of 1200 (1.2x).")]
		public readonly int PowerTargetFactorPermille = 1200;

		[Desc("POWER-OVERBUILD-01: learned additive reserve prior in power units, minimum zero, with an armed hard floor of 200.")]
		public readonly int PowerTargetMargin = 200;

		[Desc("Tells the AI what building types are considered infantry production facilities.")]
		public readonly FrozenSet<string> BarracksTypes = FrozenSet<string>.Empty;

		[Desc("Factions that may prioritize their first barracks before their first refinery when enabled by BotLimits.")]
		public readonly FrozenSet<string> BarracksBeforeRefineryFactions = FrozenSet<string>.Empty;

		[Desc("OPENING-ALL-FACTIONS-01: the barracks-first opening asks no faction list, and at most 2 barracks start before the first refinery, which is no later than the 4th non-power start (a defence passes that turn under a base threat).")]
		public readonly bool OpeningAllFactions = false;

		[Desc("Tells the AI what building types are considered anti-air defenses.")]
		public readonly FrozenSet<string> AntiAirTypes = FrozenSet<string>.Empty;

		[Desc("Tells the AI what building types are considered defenses.")]
		public readonly FrozenSet<string> DefenseTypes = FrozenSet<string>.Empty;

		[Desc("Tells the AI what building types are considered production facilities.")]
		public readonly FrozenSet<string> ProductionTypes = FrozenSet<string>.Empty;

		[Desc("Tells the AI what building types are considered naval production facilities.")]
		public readonly FrozenSet<string> NavalProductionTypes = FrozenSet<string>.Empty;

		[Desc("BINDING tech chain (11-23): this faction's T2 and T3 gate buildings. Exempt from the army-first pause and the mobile reserve while none of them is owned or queued. Empty = no exemption.")]
		public readonly FrozenSet<string> TechChainTypes = FrozenSet<string>.Empty;

		[Desc("Rank the unlisted first-copy fallback by semantic tech tiers.")]
		public readonly bool SemanticTechTiers = false;

		[ActorReference]
		public readonly FrozenSet<string> SemanticRadarTypes = FrozenSet<string>.Empty;

		[ActorReference]
		public readonly FrozenSet<string> SemanticTechCentreTypes = FrozenSet<string>.Empty;

		[Desc("Tells the AI what building types are considered silos (resource storage).")]
		public readonly FrozenSet<string> SiloTypes = FrozenSet<string>.Empty;

		[Desc("Production queues AI uses for buildings.")]
		public readonly FrozenSet<string> BuildingQueues = new HashSet<string> { "Building" }.ToFrozenSet();

		[Desc("Production queues AI uses for defenses.")]
		public readonly FrozenSet<string> DefenseQueues = new HashSet<string> { "Defense" }.ToFrozenSet();

		[Desc("Minimum distance in cells from center of the base when checking for building placement.")]
		public readonly int MinBaseRadius = 2;

		[Desc("Radius in cells around the center of the base to expand.")]
		public readonly int MaxBaseRadius = 20;

		[Desc("Maximum number of extra refineries to build (in addition to RefineriesPerBase per construction yard).")]
		public readonly int MaxExtraRefineries = 1;

		[Desc("Number of refineries per construction yard.")]
		public readonly int RefineriesPerBase = 2;

		[Desc("Minimum excess power the AI should try to maintain.")]
		public readonly int MinimumExcessPower = 0;

		[Desc("The targeted excess power the AI tries to maintain cannot rise above this.")]
		public readonly int MaximumExcessPower = 0;

		[Desc("Increase maintained excess power by this amount for every ExcessPowerIncreaseThreshold of base buildings.")]
		public readonly int ExcessPowerIncrement = 0;

		[Desc("Increase maintained excess power by ExcessPowerIncrement for every N base buildings.")]
		public readonly int ExcessPowerIncreaseThreshold = 1;

		[Desc("Number of refineries to build before building any production building.")]
		public readonly int InititalMinimumRefineryCount = 1;

		[Desc("Number of refineries to build additionally after building any production building.")]
		public readonly int AdditionalMinimumRefineryCount = 1;

		[Desc("Additional delay (in ticks) between structure production checks when there is no active production.",
			"StructureProductionRandomBonusDelay is added to this.")]
		public readonly int StructureProductionInactiveDelay = 125;

		[Desc("Additional delay (in ticks) added between structure production checks when actively building things.",
			"Note: this should be at least as large as the typical order latency to avoid duplicated build choices.")]
		public readonly int StructureProductionActiveDelay = 25;

		[Desc("A random delay (in ticks) of up to this is added to active/inactive production delays.")]
		public readonly int StructureProductionRandomBonusDelay = 10;

		[Desc("Delay (in ticks) until retrying to build structure after the last 3 consecutive attempts failed.")]
		public readonly int StructureProductionResumeDelay = 1500;

		[Desc("After how many failed attempts to place a structure should AI give up and wait",
			"for StructureProductionResumeDelay before retrying.")]
		public readonly int MaximumFailedPlacementAttempts = 3;

		[Desc("REF-2 P1a (retained-refinery): preferred anchor offers a law-path refinery tries per",
			"placement sweep before the widened fallback takes over — each failed offer commits-or-parks,",
			"so the bound is the only knob on per-sweep claim churn.")]
		public readonly int RefineryClaimAttemptsPerSweep = 4;

		[Desc("How many randomly chosen cells with resources to check when deciding refinery placement.")]
		public readonly int MaxResourceCellsToCheck = 3;

		[Desc("Cameo (AI_ARCHITECTURE §12.13, EX-2): while an expansion target provider is mounted, refinery placement",
			"samples only resource cells of fields no own refinery serves (no refinery within this many cells of the",
			"field's resource centre), so refineries spread over new fields instead of stacking on the same home field.",
			"Classic mounts no provider and keeps the old farthest-from-refinery ordering.")]
		public readonly int RefineryUnservedRadiusCells = 10;

		[Desc("Cameo (AI_ARCHITECTURE §12.20): when an active IBotPlacementAdvisor is mounted, findPos hands it",
			"this many placeable candidate cells to re-rank instead of keeping the first. With no advisor the",
			"placement scan is byte-identical to upstream.")]
		public readonly int PlacementAdvisorCandidates = 24;

		[Desc("Resume READY placement scans using a deterministic candidate budget. Gated by SwitchCondition and ablation row perf_bb_lane_b.")]
		public readonly bool PerfBbLaneB = false;

		[Desc("PLACE-ANYWHERE-GAP-01 (PT1213-PLACE, USER 12-14, row place_gap_01): the 1-cell gap between buildings is placement legality, against a building of any owner (walls and gates exempt), in every placement search including PLACE-ANYWHERE.",
			"Non-fragile buildings always keep the gap and widen toward the enemy; a fragile building stays in the rear and may skip the gap only there. A whole-area pass with no legal cell is the existing 'no legal space' failure (cancel and refund), also after a READY watchdog hand-off. Gated by SwitchCondition. Off = the legality as before.")]
		public readonly bool PlaceGap = false;

		[Desc("Delay (in ticks) until rechecking for new BaseProviders.")]
		public readonly int CheckForNewBasesDelay = 1500;

		[Desc("Chance that the AI will place the defenses in the direction of the closest enemy building.")]
		public readonly int PlaceDefenseTowardsEnemyChance = 100;

		[Desc("Chance that the AI will place buildings to crawl toward resource patches.")]
		public readonly int BaseCrawlChance = 50;

		[Desc("Maximum range at which to basecrawl.")]
		public readonly int BaseCrawlRadius = 50;

		[Desc("Structures cheaper than this will be used to basecrawl.")]
		public readonly int BaseCrawlCostThreshold = 1000;

		[Desc("Minimum range at which to build defensive structures near a combat hotspot.")]
		public readonly int MinimumDefenseRadius = 5;

		[Desc("Maximum range at which to build defensive structures near a combat hotspot.")]
		public readonly int MaximumDefenseRadius = 20;

		[Desc("Try to build another production building if there is too much cash.")]
		public readonly int NewProductionCashThreshold = 10000;

		[Desc("BZ_production_scaling: queue another production building when banked cash holds above the",
			"difficulty line for the persist window and every unit-production queue is busy, or when net",
			"income per producer exceeds the difficulty line. Armed by the increment switch; false keeps",
			"today's behaviour bit-identical.")]
		public readonly bool UseProductionScaling = false;

		[Desc("BZ: banked cash must exceed this to feed the persist counter (easiest pole; difficulty line via BotDifficultyLadder).")]
		public readonly int ProductionScalingCashEasy = 6000;

		[Desc("BZ: banked cash bar (hardest pole).")]
		public readonly int ProductionScalingCashHard = 2500;

		[Desc("BZ: ticks the cash bar must hold uninterrupted (easiest pole).")]
		public readonly int ProductionScalingPersistEasy = 1500;

		[Desc("BZ: persist window (hardest pole).")]
		public readonly int ProductionScalingPersistHard = 500;

		[Desc("BZ: net income per producer per tick that alone admits a new production building (easiest pole).")]
		public readonly int ProductionScalingSpareEasy = 40;

		[Desc("BZ: net income per producer per tick (hardest pole).")]
		public readonly int ProductionScalingSpareHard = 15;

		[Desc("Only queue construction of a new building when above this requirement.")]
		public readonly int BuildingProductionMinCashRequirement = 1750;

		[Desc("Cash-starvation escape: a building queue whose wanted item has been held by the",
			"BuildingProductionMinCashRequirement floor this many ticks admits it at its own cost instead,",
			"so unit production draining the bank below the floor cannot starve construction forever.",
			"The item still needs cash >= its own cost; power, prerequisites and placement are unchanged.",
			"300 ticks (12 s at 25 tps, roughly two building sweeps) ignores the brief dip after a unit buy",
			"yet ends the observed 1500-tick idle spells quickly. 0 or less disables the escape (floor only).")]
		public readonly int BuildingCashStarvationTicks = 300;

		[Desc("Only queue construction of a new defense when above this requirement.")]
		public readonly int DefenseProductionMinCashRequirement = 2250;

		[Desc("RATIO-2X-01: a new static defence may start only if the mobile army value is at least 2x (static defence value + the new defence), "
			+ "by cost. The first copy of each defence type is exempt, and so is a start while the bank floats: storage at least half full, or every "
			+ "unit queue saturated with Cash+Resources at the tier's bank-saturation bar. A held defence waits and is never cancelled. Off by default; the R2X_mobile_static_ratio increment switch turns it on.")]
		public readonly bool MobileStaticRatioEnabled = false;

		[Desc("DEF-RATIO-PERS-01 (rulebook amendment 3, user 11-27): the RATIO-2X factor per personality (learned later as defence.ratio; these are the priors). Off = 2000 for every personality.")]
		public readonly bool DefRatioPersonality = false;

		[Desc("DEF-RATIO-PERS-01: the rush personality's RATIO-2X factor in permille (2000 = 2.0). Code default 2000.")]
		public readonly int DefRatioRush = 2000;

		[Desc("DEF-RATIO-PERS-01: the guerrilla personality's RATIO-2X factor in permille. Code default 2000.")]
		public readonly int DefRatioGuerrilla = 2000;

		[Desc("DEF-RATIO-PERS-01: the steamroller personality's RATIO-2X factor in permille. Code default 2000.")]
		public readonly int DefRatioSteamroller = 2000;

		[Desc("DEF-RATIO-PERS-01: the expansion personality's RATIO-2X factor in permille. Code default 2000.")]
		public readonly int DefRatioExpansion = 2000;

		[Desc("DEF-RATIO-PERS-01: the tech personality's RATIO-2X factor in permille. Code default 2000.")]
		public readonly int DefRatioTech = 2000;

		[Desc("DEF-RATIO-PERS-01: the turtle personality's RATIO-2X factor in permille. Code default 2000.")]
		public readonly int DefRatioTurtle = 2000;

		[Desc("DEF-RATIO-PERS-01 / audit A4: the early-defence waiver ends this many ticks after the first production building stands (or when the early count is built). Prior 3000 (the existing MaxStartOffsetTicks); the B3 timing prior is not located in the fleet docs.")]
		public readonly int EarlyDefWaiverTicks = 3000;

		[Desc("PROD-BUSY-01 (USER P0): every building/defence producer of a category may start an item in the same sweep (the old rule: one",
			"start per category per sweep, so a second construction yard waited). Cash gates are unchanged. Gated by SwitchCondition; row",
			"pb_all_building_producers.")]
		public readonly bool ServeAllBuildingProducers = false;

		[Desc("PROD-BUSY-01 (USER P0): a sweep that started nothing re-checks after StructureProductionActiveDelay instead of",
			"StructureProductionInactiveDelay, so a queue idles at most the short delay once cash or a prerequisite arrives. Gated by",
			"SwitchCondition; row pb_building_idle_sweep.")]
		public readonly bool BuildingIdleSweepActive = false;

		[Desc("ESSENTIALS-01 (USER 11-24): below the tier MaximiseProductionCash line (BotLimits) the base builder admits only essentials: each available",
			"building once, tech-chain prerequisites, refineries, power while short, passive-income generators, and planner/demand-driven starts (threat",
			"defence). Extras wait for the bank to reach the line. Gated by SwitchCondition; row pb_essentials_low_cash.")]
		public readonly bool EssentialsOnlyBelowTierLine = false;

		[Desc("UPGRADE-PRODUCERS-01 (USER P0, V03: upgrade and research producers such as the GDI communication center were never built, so no upgrade ever",
			"started): every buildable structure type with NO BuildingFractions row is built once when its prerequisites are met (cheapest first), is an",
			"army-first essential while none is owned or queued, and passes the low-cash hold as a first copy. Walls, defences, fakes, proxies, construction",
			"yards, refineries, power plants and silos are excluded (they have their own rules). Gated by SwitchCondition; row af2_unlisted_once.")]
		public readonly bool UnlistedBuildingsOnce = false;

		[Desc("ESSENTIAL-PASS-01 (USER P0, Opus 11-24): the first copy of every building type (not a wall, defence, fake or proxy) and every cash trickler is an",
			"army-first essential, so neither the projected-share and reserve votes nor the mobile-spend reserve hold it (the low-cash hold already passes it).",
			"Gated by SwitchCondition; row af2_essential_pass.")]
		public readonly bool EssentialPassFirstCopies = false;

		[Desc("BASE-02 (USER standard order, a soft guideline): power, barracks, refinery, war factory, refinery, 2nd barracks OR 2nd war factory, radar, airfield, the other 2nd",
			"production building, tech center, 3rd production buildings, passive income. For every faction each step is mapped through the building role lists and skipped when",
			"the faction lacks it. The next missing step outranks the wanted-refinery pick, random extras and sustained cash; power is inserted when short; threat defence and an",
			"expansion yard interrupt it; the planner takes over afterwards. Gated by SwitchCondition; row opening_standard_order.")]
		public readonly bool OpeningStandardOrder = false;

		[Desc("BASE-02: world ticks after which the standard order stops forcing picks.")]
		public readonly int OpeningStandardMaxTicks = 20000;

		[Desc("BASE-02: a step that has been the next step for this many ticks without being satisfied is skipped (no claimable refinery, no space): the order never deadlocks.")]
		public readonly int OpeningStepStuckTicks = 3000;

		[Desc("BASE-02: factions whose 2nd production building is a barracks before the 2nd war factory (every other faction: war factory first).")]
		public readonly FrozenSet<string> OpeningSecondBarracksFirstFactions = FrozenSet<string>.Empty;

		[Desc("Factions whose basic combat units need a tech building before duplicate production buildings are useful. " +
			"Try the first tech step after the second refinery in the standard opening.")]
		public readonly FrozenSet<string> OpeningTechBeforeDuplicatesFactions = FrozenSet<string>.Empty;

		[Desc("BASE-03 (AUDIT_BASE_01, Opus ruling): while SUSTAINED-CASH is active, the first copy of every building type (the tech chain and each building once)",
			"still comes BEFORE the sustained production pick. Gated by SwitchCondition; row pb_sustained_keeps_essentials.")]
		public readonly bool SustainedKeepsEssentials = false;

		[Desc("BASE-05 (AUDIT_BASE_01): the overflow, production-scaling, threshold, naval, silo and radar picks are filtered by the same admission votes TickQueue asks",
			"BEFORE they are returned, so a held pick never ends the sweep and the lower picks still run. Gated by SwitchCondition; row pb_prefilter_picks.")]
		public readonly bool PrefilterBuildingPicks = false;

		[Desc("BASE-04 (AUDIT_BASE_01): ground defences from the fraction roll are built only after a threat is seen (an enemy armed unit seen near a construction yard,",
			"or the threat analysis reports an active threat or a nemesis); threat-driven defence stays. Gated by SwitchCondition; row af2_defence_need_gate.")]
		public readonly bool DefenceNeedGate = false;

		[Desc("BASE-04: cells around a construction yard in which a seen enemy armed unit counts as a threat.")]
		public readonly int DefenceNeedRadius = 28;

		[Desc("BASE-13 (AUDIT_BASE_01): caps the growing power margin (MinimumExcessPower + ExcessPowerIncrement per building group) at PowerMarginCap, never below",
			"MinimumExcessPower, so the low-power rung cannot outrank everything. Gated by SwitchCondition; row pb_power_margin_cap.")]
		public readonly bool PowerMarginCapEnabled = false;

		[Desc("BASE-13: the cap itself (power units).")]
		public readonly int PowerMarginCap = 300;

		[Desc("C-04 (AUDIT_CONFIG_01): the first copy of a defence type no longer skips RATIO-2X (mobile army >= 2x static defence) unless a threat is seen. Gated by",
			"SwitchCondition; row af2_defence_first_copy (shared with the ArmyFirstBotModule cap).")]
		public readonly bool DefenceFirstCopyCounts = false;

		[Desc("EARLY-DEF-01 (USER 11-24): right after the first production building the bot builds a small anti-rush set of ground defences (AntiRushBaseMin at the lowest tier,",
			"AntiRushBaseMax at the highest). The set is an essential at low cash and exempt from the defence-need gate, the seen-threat rule and the defence cash floor; the AF2 cap",
			"and RATIO-2X still count it. Gated by SwitchCondition; row bb_antirush_base.")]
		public readonly bool AntiRushBase = false;

		[Desc("EARLY-DEF-01: the anti-rush set size at the lowest tier.")]
		public readonly int AntiRushBaseMin = 2;

		[Desc("EARLY-DEF-01: the anti-rush set size at the highest tier.")]
		public readonly int AntiRushBaseMax = 3;

		[Desc("CONSOLIDATE-03 P1 (b), row early_def_learn (EARLY_DEF_LEARN_01_DESIGN.md, user 11-26): the anti-rush count = clamp(prior x M(map) x L, 0..EarlyDefCountMax), the prior",
			"being AntiRushBaseMin..Max on the tier line. M = reference / spawn path (EarlyDefReferencePathCells, 0 = neutral); L = the learned 4-value aggregate (neutral until a learned",
			"snapshot exists). Needs BbAntiRushSet; gated by SwitchCondition. Off = the prior, as before.")]
		public readonly bool EarlyDefLearn = false;

		[Desc("early_def_learn: the most early anti-rush defences the learned count may ask for.")]
		public readonly int EarlyDefCountMax = 4;

		[Desc("early_def_learn: the reference spawn-path length in cells for the map factor M (set from EARLY_RUSH_STATS_01). 0 = M neutral.")]
		public readonly int EarlyDefReferencePathCells = 0;

		[Desc("TEAM-DEFEND-02 (USER 11-24): while own or allied buildings are attacked, every ready ground turret is placed where it covers the current attackers: as close as possible to",
			"exactly its maximum weapon range from them, on the defended side, never next to the enemy; the nearest legal in-range cell otherwise; with none the turret is held (the READY",
			"watchdog places it at a base cell later). Solo (own base attacked) and team (an ally attacked) use the same rule; building next to an ally follows the lobby option through the",
			"engine placement check. Gated by SwitchCondition; row tm_ally_turret_support.")]
		public readonly bool TeamTurretSupport = false;

		[Desc("TURRET-NOHOLD-01 (row turret_no_hold, needs TeamTurretSupport for the support-cell case): a READY ground turret is never held. With no legal cell inside its weapon range it takes the",
			"legal cell of the attacked building's cluster nearest the attackers (never closer than the safe gap), and with none the normal own-base placement runs; the front/back advisor's",
			"hold is skipped for a turret at an outpost. Off = the old hold (the turret waits for the READY watchdog). Gated by SwitchCondition.")]
		public readonly bool TurretNoHold = false;

		[Desc("FOG-DEFENCE-TARGET-01 (row fog_defence_target, Leader order, R03-10 side): the defence placement's \"closest enemy structure\" anchor (the BuildingType.Defense fallback and the",
			"crawl base-cell fallback) is read from what the bot OBSERVED: enemy buildings in sight now, plus remembered ones (a frozen ghost: valid, not hidden, not wholly in shroud).",
			"A building that was never seen, or that no longer exists but was last seen standing, is judged only by what was seen. With none known the base centre is the anchor.",
			"Off = the old scan over every enemy building in the world (classic keeps it). Gated by SwitchCondition.")]
		public readonly bool FogObservedDefenceTarget = false;

		[Desc("BWM step 5 slice 6 S6-4 (row fog_defence_centre, Orchestrator ruling 2026-12-19): a hit own building sets the defence centre at its own position; the attacker's position is used only when the attacker is visible now (DefenceCentreCA).",
			"Off = the attacker's position, seen or not (classic keeps it). Gated by SwitchCondition.")]
		public readonly bool FogHonestDefenceCentre = false;

		[Desc("BWM step 5 slice 8b (row fog_resource_sites, capability; needs fog_resource_view): the ore this bot's base builder, its queue managers and the refinery site search read (conyard choice, refinery dock and site legality, the sell rule for a refinery with no ore left) is live where a team member sees the cell now, else what the team remembers. " +
			"Off = the live resource layer (classic keeps it). Gated by SwitchCondition.")]
		public readonly bool FogResourceSites = false;

		[Desc("REF-YARD-01 (row ref_yard_fix, RCA-R03): the refinery economy rung's yard bypass and pipeline stage S2 honour only an EXPANSION yard (every yard but the first one seen), plus any yard while no own",
			"refinery stands. A main yard whose refineries stand beyond RefineryYardRadiusCells no longer skips ref1, war factory, ref2, the interval and the first-copy yield. Off = the old rule for every yard",
			"(a yard with no own refinery within the radius). Gated by SwitchCondition.")]
		public readonly bool RefYardMainOnly = false;

		[Desc("CONSOLIDATE-01 C9 (P7, X6): the unit-production pause for a missing refinery applies only until the first refinery has ever stood (the opening). After that a bot that loses",
			"its refineries keeps building units, because that is exactly when it needs them. Gated by SwitchCondition; row ub_refinery_pause_opening.")]
		public readonly bool RefineryPauseOpeningOnly = false;

		[Desc("TEAM-DEFEND-02: cells around an own or allied building in which a seen enemy armed unit counts as attacking it.")]
		public readonly int TurretSupportRadiusCells = 14;

		[Desc("TEAM-DEFEND-02: at least this many seen enemy armed units near one building count as an attack (a lone scout does not pull the turrets).")]
		public readonly int TurretSupportMinAttackers = 2;

		[Desc("TEAM-DEFEND-02: a turret keeps at least this many cells from the attackers (never next to the enemy), or three fifths of its range when that is smaller.")]
		public readonly int TurretSupportMinGapCells = 4;

		[Desc("TEAM-DEFEND-02: how often the attack picture is refreshed while a turret waits to be placed.")]
		public readonly int TurretSupportScanTicks = 25;

		[Desc("BOT-WORLD-MODEL-01 step 4 (row team_visible_turret_scan): the turret support attack picture counts the enemy armed mobile units the team's one visible-enemy scan lists for this bot instead of walking every mobile actor. Same units, same counts, same centroid; the order of the units does not matter to the picture. Off or no armed observation = the old walk.")]
		public readonly bool UseTeamVisibleTurretScan = false;

		[Desc("BOT-WORLD-MODEL-01 step 4 DEV check (compiled into DEV logging builds only): each turret picture compares the team candidates with the old walk, after the same predicates, and logs a TEAM-VISIBLE MISMATCH line on a difference. Costs the old scan.")]
		public readonly bool VerifyTeamVisibleTurretScan = false;

		[Desc("C-07 / BASE-09 (AUDIT_CONFIG_01): army-first essential buildings (yards, refineries, power, tech chain, first copies, upgrade producers) ride at their own",
			"cost like a planner want: the building cash floor (BuildingProductionMinCash) does not hold them. Gated by SwitchCondition; row pb_floor_essentials_exempt.")]
		public readonly bool FloorEssentialsExempt = false;

		[Desc("BASE-06 (AUDIT_BASE_01): a READY building held for crawl or front/back placement is placed at a base cell after ReadyWatchdogTicks (the old 75-tick watchdog covered only",
			"refineries). Gated by SwitchCondition; row ready_watchdog_all.")]
		public readonly bool ReadyWatchdogAll = false;

		[Desc("CONSOLIDATE-01 c1 (B07/X11): the buildings in flight on every building queue (and their power) are recounted every bot tick whatever the bank.",
			"Off = the old recount, which ran only at bank >= BuildingProductionMinCashRequirement, so below it the first-copy, limit and refinery counts",
			"missed buildings already being produced. Gated by SwitchCondition; row bb_recount_in_flight.")]
		public readonly bool RecountInFlightAlways = false;

		[Desc("CONSOLIDATE-01 c2: master switch of the staged build planner (BaseBuildPlanCA, CONSOLIDATE_01_DESIGN.md 3.1). Armed, each building and defence",
			"producer starts the first candidate of the ordered stages (c2: S1 power, S3 opening order, S10 fraction roll) that passes the feasibility tests A1-A7;",
			"a held candidate falls through to the next one, with no veto after the pick, and at most 8 tests per producer per sweep. Off = the old pick ladder",
			"and its post-pick vetoes, unchanged. Gated by SwitchCondition; row bb_pipeline_01.")]
		public readonly bool BbPipeline01 = false;

		[Desc("CONSOLIDATE-01 c4 (R8): stage S6 of the staged planner offers the cash-trickler (passive income) buildings up to their BuildingLimits value (a type with no",
			"limit once) and a silo when storage is nearly full, at reserve 0. Needs BbPipeline01. Off = S6 offers nothing. Gated by SwitchCondition; row bb_passive_income.")]
		public readonly bool BbPassiveIncome = false;

		[Desc("CONSOLIDATE-01 c5 (R3): stage S4 of the staged planner offers the anti-rush base defence set right after the first production building: ground defences, the type with",
			"the fewest copies first, then the cheapest, up to AntiRushBaseMin..AntiRushBaseMax by tier (the same set as AntiRushBase), at reserve 0. RATIO-2X never holds the",
			"set (the start is still recorded); the need gate and the seen-threat rule do not apply; it counts toward the defence cap. Needs BbPipeline01. Off = S4 offers",
			"nothing. Gated by SwitchCondition; row bb_antirush_set.")]
		public readonly bool BbAntiRushSet = false;

		[Desc("CONSOLIDATE-01 c5 (R6): stage S9 of the staged planner offers the extra defences (the armed defences of BuildingFractions, in a synced random order) after a threat is",
			"seen: defence need gate (extras only), the threat-scaled defence cap (DefenceCapBase), RATIO-2X with its FLOAT exemption. Needs BbPipeline01. Off = S9 offers nothing",
			"and the defences stay in the S10 fraction roll, which carries the same cap. Gated by SwitchCondition; row bb_extra_defence.")]
		public readonly bool BbExtraDefence = false;

		[Desc("DEFENCE-ON-SIGHT-01 (USER 12-23; row defence_on_sight_01): until the second refinery stands no ground defence starts from S4, S9 or S10, unless an armed enemy",
			"was seen near or heading for a yard, or a base building was hit. Opens once per game. A turtle may start one before. Needs BbPipeline01. Off = as before.")]
		public readonly bool DefenceOnSight = false;

		[Desc("DEFENCE-ON-FIRST-SIGHT-01 (row defence_on_first_sight_01, needs DefenceOnSight): the second refinery opens that hold only once the bot has seen an enemy,",
			"and until then no armed ground defence starts from any stage. An enemy near the base or hitting it opens it as before. Off = as before.")]
		public readonly bool DefenceOnFirstSight = false;

		[Desc("DEFENCE-ON-FIRST-SIGHT-01: from this tick a bot that never saw an enemy is treated as if it had. The longest a build-order opening runs (OpeningMaxTicks).")]
		public readonly int DefenceFirstSightExitTicks = 7500;

		[Desc("EARLY-DEF-SET-01 (row early_def_set_01, needs BbAntiRushSet): the early set is built without a sighting; its size and start come from the ground way to the",
			"nearest possible enemy start and the map size. Defences beyond it keep waiting for a threat. Off = as before.")]
		public readonly bool EarlyDefenceSet = false;

		[Desc("EARLY-DEF-SET-01: at this map distance ((ground way + map side) / 2, cells) or below, the set is largest and starts at once.")]
		public readonly int EarlyDefenceSetNearCells = 40;

		[Desc("EARLY-DEF-SET-01: the middle map distance: AntiRushBaseMin..Max defences, half of the latest start.")]
		public readonly int EarlyDefenceSetMidCells = 100;

		[Desc("EARLY-DEF-SET-01: at this map distance or above, and with no ground way, the set is smallest and starts latest.")]
		public readonly int EarlyDefenceSetFarCells = 160;

		[Desc("EARLY-DEF-SET-01: the set size at the near distance, lowest tier.")]
		public readonly int EarlyDefenceSetNearMin = 3;

		[Desc("EARLY-DEF-SET-01: the set size at the near distance, highest tier.")]
		public readonly int EarlyDefenceSetNearMax = 4;

		[Desc("EARLY-DEF-SET-01: the set size at the far distance.")]
		public readonly int EarlyDefenceSetFar = 1;

		[Desc("EARLY-DEF-SET-01: DEV logging only: from this tick the result row of the early set is written, once per bot.")]
		public readonly int EarlyDefenceSetResultTick = 7500;

		[Desc("CAPTURE-TECH-01: stage S5 of the staged planner also offers another faction's power plant, silo or refinery (the player owns one of that category, none of the type)",
			"when it provides a prerequisite the player lacks that gates another building type, so a captured construction yard unlocks its faction's tech. Needs BbPipeline01.",
			"Off = S5 is unchanged. Gated by SwitchCondition; row cs_capture_unlock.")]
		public readonly bool CsCaptureUnlock = false;

		[Desc("CONSOLIDATE-03 P1 (b), row bb_s5_capture_reason: with listed-only first copies (BbBuildAllListed) S5 still offers the capture-unlock types (CsCaptureUnlock) after the",
			"listed roll; the tech-depth fallback stays off. Off = S5 stops after the roll, so the capture rule never fires on the staged path. Needs both rows armed; gated by SwitchCondition.")]
		public readonly bool BbS5CaptureReason = false;

		[Desc("CONSOLIDATE-03 P2 (b), row cl_one_reserve: the S8-S10 building reserve (test A6) is the same personality-lean scaled line as the unit reserve",
			"(RecoverySpendPolicyCA.EffectiveReserve of the tier ProductionCashReserve, the steamroller lean): a trailing lead lowers it, nothing raises it, S1-S7 stay 0.",
			"Needs BbPipeline01. Off = the unscaled tier reserve. Gated by SwitchCondition.")]
		public readonly bool CashOneReserve = false;

		[Desc("TECHCHAIN-PAYGO-01: stages S3 (the tech-centre opening role) and S5 of the staged planner admit a TechChainTypes pick when the bank is above 0 instead of at",
			"its full cost (test A6), because the engine pays production as it goes. At most one tech-chain item in flight; every other pick keeps the full-cost test.",
			"Needs BbPipeline01. Off = A6 unchanged. Gated by SwitchCondition; row bb_techchain_paygo.")]
		public readonly bool BbTechChainPaygo = false;

		[Desc("BUILD-ALL-B (user ruling 2026-11-25): stage S5 of the staged planner builds every BuildingFractions entry that is buildable now once, and nothing else:",
			"no depth fallback of unlisted types (D2k concrete slabs remove themselves, so they never counted as owned and were offered again and again), the refinery",
			"included (a lost last refinery comes back as a first copy). Every S5 first copy rides with any bank above 0 while no other S5 first copy is in flight,",
			"instead of the TechChainTypes list. Needs BbPipeline01. Off = S5 and A6 unchanged. Gated by SwitchCondition; row bb_build_all_listed.")]
		public readonly bool BbBuildAllListed = false;

		[Desc("NO-CANCEL-01 (BS-03 c10 port, designs _17/_17B; Opus V08G): a building in production is never cancelled for a choice. A removal site keeps its existing",
			"condition and adds a guard: only a READY item with proof that no legal cell exists may still be removed (demand unwind, relocation latch, limit reached,",
			"refinery exhaustion, placement saturation, episode certificate). In-progress entries are held or finished instead. Gated by SwitchCondition; row bb_no_cancel (off = the six sites as before).")]
		public readonly bool BbNoCancel = false;

		[Desc("S8-STARVE-01 (Sol 58ADBC25, Opus V08G): under SUSTAINED cash an S8 (production cycle) type that is only OFFERED and then rejected (stage hold, failed feasibility, refused claim)",
			"no longer holds S9 (extra defence) and S10 (fractions) back for the sweep; they run through their ordinary checks. An admitted S8 type still wins first, an empty cycle,",
			"the low-cash cut, the feasibility budget and the S2/S7 refinery stages are unchanged. Gated by SwitchCondition; row bb_s8_rejected_fallthrough (off = the offer alone holds S9 and S10).")]
		public readonly bool BbS8RejectedFallthrough = false;

		[Desc("S8-CASH-HOLD (Opus V08G ruling, S8_STARVE_01 line 35): with bb_s8_rejected_fallthrough armed, an S8 production type that is eligible (buildable, within its limit, not delayed,",
			"no power or space refusal, not rejected earlier this walk) and fails ONLY the cash test while the bank is at least S8HoldMinBankPercent of its cost holds back the S10 fractions of the",
			"building queue for at most S8HoldMaxTicks (reason s8_cash_hold in the DEV rows). S9 defence, units and upgrades are never held. Gated by SwitchCondition; row bb_s8_cash_hold (off = no hold).")]
		public readonly bool BbS8CashHold = false;

		[Desc("B6 (M8 addendum 06, 07, 09): the unit-pass cash gates are off on the armed path (gates 4, 9, 14 to 18 and N4), and the S9 extra-defence reserve (gate 19) is removed for S9 only.",
			"Pay-as-you-go: no afford, reserve or depth-cash refusal, no sweep cash stop, no bank-share core or lean test. The need hold and its UnitCapSpare waiver, air admission, ratio, votes and caps stay.",
			"Read through UnitAdmissionB6On (switches active and this flag). Armed in BaseBuilderBotModuleCA@generic only; classic is out. Off = today, bit for bit.")]
		public readonly bool UnitAdmissionB6 = false;

		[Desc("M8 B1 (B1 design 01 section 3, addendum 01): a start at S2 (expansion refinery and the S2b planner wants) or S7 (refinery per field) has no A6 test on the armed path.",
			"Its other checks (A1-A5, the power-target check, the A7 claim, the duplicate-demand guard) stay as they are. Read through StageAdmissionB1On. Off = today, bit for bit.",
			"Code default OFF; armed in ai.yaml under BaseBuilderBotModuleCA@generic (the arming commit, as B6), so the suite and the first armed DEV game test it.")]
		public readonly bool StageAdmissionB1 = false;

		[Desc("M8 B7 (B7 design 16ec5bdd section 4, addendum 01 N1): the S4 anti-rush starts are no longer cut by the bank. Site 1 (the candidate filter) keeps the ground defences the bank cannot pay yet; site 2 (the A6 line) has no test for S4 on the armed path.",
			"The rank (AntiRushCA.Order, ValuedCost) decides the pick, so a slow defence can be chosen under a rush. A time-to-finish term is an order input (addendum N1), never a bank filter.",
			"Code default OFF (the C# default stays false). Armed on BaseBuilderBotModuleCA@generic in ai.yaml (catalogue row B7_stage_admission). Off = today, bit for bit.")]
		public readonly bool StageAdmissionB7 = false;
		[Desc("M8 B5 (B5 design 01 section 5, addendum 01 K1): a start at S1 (power), S3 (opening), S5 (core once), S6 (passive income), S8 (production cycle) or S10 (fractions)",
			"has no A6 test on the armed path, and the two waivers (TechChainPaygo, BuildAllListed) and the S8 cash hold are never asked. Read through StageAdmissionB5On. Off = today, bit for bit.",
			"Code default OFF; armed in ai.yaml under BaseBuilderBotModuleCA@generic in its own commit, before the gate, so the suite and the first armed DEV game test it.")]
		public readonly bool StageAdmissionB5 = false;

		[Desc("S8-CASH-HOLD: the longest a cash-only S8 hold lasts, in ticks, counted from the first sweep that saw the type blocked. Learnable (DEV training only).")]
		public readonly int S8HoldMaxTicks = 750;

		[Desc("CASH-LIVENESS-01 (row cl_cap_spend; user D6, Opus 11-27): while this bot is at its unit-count cap (an IBotItemAwareUnitCap votes PauseUnitProduction,",
			"e.g. BotGlobalUnitBudget) with at least CapSpareCash banked, the S8-S10 building reserve is 0 (it keeps cash for units, which the cap stops) and the S9",
			"extra-defence need gate is waived. The AF2 defence cap, RATIO-2X and the admission votes still apply; upgrades never wait for the cap. Gated by",
			"SwitchCondition. Off in code.")]
		public readonly bool CashLivenessCapSpend = false;

		[Desc("CASH-LIVENESS-01: the bank (cash + resources) a capped bot needs before the cap spend applies. Learnable (DEV training only); clamped 0..20000.")]
		// TODO(LA02 integration, after the playtest): learnables row, prior 1000, clamp 0..20000, switch cl_cap_spend.
		public readonly int CapSpareCash = 1000;

		[Desc("S8-CASH-HOLD: the hold applies only when the bank is at least this percent of the blocked type's cost (an affordable-soon factory). Learnable (DEV training only).")]
		public readonly int S8HoldMinBankPercent = 75;

		[Desc("REF-PREFETCH-FRESH (Sol V08F_CUMREV_SOL_01 finding 2, Opus V08G): a relaxed (fallback spacing) refinery site promoted into the K-list before the building is READY",
			"is dropped at the READY flip (the candidate stream restarts its pass, so the next relaxed use rests on a current certificate), and a newly found strict site",
			"outranks any relaxed one whatever the score classes say. Strict sites and an issued order are untouched. Gated by SwitchCondition; row ref_prefetch_fresh (off = as before).")]
		public readonly bool RefPrefetchFresh = false;

		[Desc("CONSOLIDATE-03 P4 (PowerArbiter): the emergency power picks (stage S1 and the legacy low-power override) count the power of the plants already in production, so no second",
			"emergency plant is chosen while one is in flight. Gated by SwitchCondition; row pw_inflight_emergency (off = the raw surplus, as before).")]
		public readonly bool PwInflightEmergency = false;

		[Desc("CONSOLIDATE-03 P4 (PowerArbiter): a building is admitted by the power test when the plants in production cover its draw. Gated by SwitchCondition;",
			"row pw_inflight_admit (off = the raw surplus, as before).")]
		public readonly bool PwInflightAdmit = false;

		[Desc("BUILD-ALL-B (user ruling 2026-11-25): the base builder never queues a terrain foundation (D2k concrete: a building without health that removes",
			"itself unconditionally, FoundationExclusion) on any path, listed or not. Concrete use is planned by CONCRETE-PLAN-01 after the playtest.",
			"Off = as before. Gated by SwitchCondition; row bb_no_foundation.")]
		public readonly bool BbNoFoundation = false;

		[Desc("QUEUE-SPLIT-01 (user correction 2026-11-25): with a separate defence queue, the building-queue walk of the staged planner skips the defence-only",
			"stages (S4 anti-rush, S9 extra defences) and the defence-queue walk runs only S4, S9 and the S10 roll, never the refinery or economy stages.",
			"A faction whose defences share the building queue keeps today's order. Needs BbPipeline01. Off = as before. Gated by SwitchCondition; row bb_queue_split.")]
		public readonly bool BbQueueSplit = false;

		[Desc("REF-S2-01 (Opus ruling 2026-11-25, V08C RCA: S7 was rarely reached): with REF-DEMAND active, stage S2 of the building queue also serves unmet refinery",
			"zone demand through the wanted-refinery helper (its economy gate ref1 -> war factory -> ref2 and interval stay), one refinery in flight per player.",
			"Off = S2 only for a yard without a refinery. Gated by SwitchCondition; row bb_refinery_s2.")]
		public readonly bool BbRefineryAtS2 = false;

		[Desc("REF2-FIRST-01 (USER BINDING 11-26, Opus): at least 2 refineries early. While fewer than 2 own refineries stand or are in production and a reachable field has room, the second refinery",
			"(1) lifts the planner's zone cap by one, (2) outranks the refinery interval wait (the first-war-factory wait stays: ref1, war factory, ref2), (3) is placed BEFORE a radar provider",
			"(TECH personality exempt; row ref2_before_radar) and BEFORE the 2nd or later production building of a role (RUSH personality exempt; row ref2_before_prod2). Never cancels; the hold ends",
			"when ref2 is queued, after Ref2StallTicks startable without a refinery starting (row ref2_stall_release) or after Ref2FirstBoundTicks. No reachable field under its cap = no hold. Gated by SwitchCondition; rows ref2_before_radar, ref2_before_prod2, ref2_floor, ref2_stall_release.")]
		public readonly bool Ref2First = false;

		[Desc("REF2-FIRST-01: ticks after ref2 first became due at which the radar / 2nd production hold ends for good (the order never deadlocks).")]
		public readonly int Ref2FirstBoundTicks = 3000;

		[Desc("REF2-FIRST-01, row ref2_stall_release: ticks ref2 may stay startable (due, and the first-war-factory wait of the refinery economy gate is over) without a refinery starting before the",
			"radar / 2nd production hold ends for good (the old order runs). The outer Ref2FirstBoundTicks bound stays. Rides the Ref2First switch.")]
		public readonly int Ref2StallTicks = 750;

		[Desc("REF2-FIRST-01, row ref2_stand_clock: the stall clock counts only samples where refinery 1 stands AND ref2 could start now (due, no war-factory wait, a building queue that can build the refinery is empty).",
			"The hold ends after Ref2StallTicks counted ticks. DueSince restarts once when refinery 1 stands; the outer Ref2FirstBoundTicks bound stays. Off = the consecutive startable clock.")]
		public readonly bool Ref2StandClock = false;

		[Desc("REF2-FIRST-HOLD-02 (REF2-LATE-01): while the bot has exactly one refinery, a claimable field and a bank below the refinery price, no other new building start is offered",
			"(never held: refinery, power, defence, the first barracks or vehicle factory; TECH keeps its radar and RUSH its 2nd production exemption). A hold older than the learned ref2.hold_max_ticks lets one start through. Row ref2_hold_02.")]
		public readonly bool Ref2Hold02 = false;

		[Desc("REF-TIER-01 (USER BINDING 11-26, Opus): the refinery target is a FLOOR for refinery demand, not a hold: RefTierEarlyTarget early, plus RefTierRadarStep once an own radar provider stands, plus",
			"RefTierTechStep once an own tech-centre building (TechChainTypes) stands (2 / 4 / 6), scaled by the personality prior (RefTierExpansionPct for expansion, RefTierRushPreRadarPct for rush while no radar",
			"stands; row ref_tier_personality), rounded and clamped 1..8. While fewer own refineries stand or are in production the planner lifts every zone cap by one and the refinery interval wait is outranked",
			"(the first-war-factory wait, the bounded first-copy yield and the expansion-refinery rules stay). The map caps it: only reachable fields with room and a claimable anchor are lifted. A lost radar or tech",
			"centre drops the tier; refineries above the target are never sold. Gated by SwitchCondition; rows ref_tier_floor, ref_tier_personality.")]
		public readonly bool RefTierFloor = false;

		[Desc("REF-TIER-01: the refinery target before the radar provider stands (the prior the learning can replace).")]
		public readonly int RefTierEarlyTarget = 2;

		[Desc("REF-TIER-01: refineries added to the target once an own radar provider stands.")]
		public readonly int RefTierRadarStep = 2;

		[Desc("REF-TIER-01: refineries added to the target once an own tech-centre building stands.")]
		public readonly int RefTierTechStep = 2;

		[Desc("REF-TIER-01, row ref_tier_personality: the expansion personality's percent of the tier target (125 = x1.25).")]
		public readonly int RefTierExpansionPct = 125;

		[Desc("REF-TIER-01, row ref_tier_personality: the rush personality's percent of the tier target while no radar provider stands (75 = x0.75; 2 x 0.75 rounds back to 2, the ref2 minimum).")]
		public readonly int RefTierRushPreRadarPct = 75;

		[Desc("MODE-BIAS-01 (user ruling 2026-11-25), profile essentials: while the low-cash essentials logic is active (EssentialsOnlyBelowTierLine armed, a tier line, bank under it), the BuildingFractions",
			"weights of the types that logic does not hold (EssentialsLowCashCA.Holds) are raised by MbEssentialsStrength in the staged planner's roll. Never a gate: every entry keeps a positive weight.",
			"Needs BbPipeline01. Off = unchanged. Gated by SwitchCondition; row mb_essentials.")]
		public readonly bool MbEssentials = false;

		[Desc("MODE-BIAS-01, profile techchain: while a TechChainTypes type is buildable and none is owned or queued, those types are raised by MbTechChainStrength. Needs BbPipeline01. Row mb_techchain.")]
		public readonly bool MbTechChain = false;

		[Desc("MODE-BIAS-01, profile antirush: while the anti-rush base set is wanted (AntiRushCA.Wants), the ground defences are raised by MbAntiRushStrength. Needs BbPipeline01. Row mb_antirush.")]
		public readonly bool MbAntiRush = false;

		[Desc("MODE-BIAS-01, profile opening: while the opening standard order is active, the types of its next open role are raised by MbOpeningStrength. Needs BbPipeline01. Row mb_opening.")]
		public readonly bool MbOpening = false;

		[Desc("MODE-BIAS-01: the milli multiplier (1000 = neutral) of each mode bias profile on the weights of its types. Initial values of ModeBiasParams; a learner may override them per player.")]
		public readonly int MbEssentialsStrength = 2000;

		[Desc("MODE-BIAS-01: see MbEssentialsStrength.")]
		public readonly int MbTechChainStrength = 2000;

		[Desc("MODE-BIAS-01: see MbEssentialsStrength.")]
		public readonly int MbAntiRushStrength = 2000;

		[Desc("MODE-BIAS-01: see MbEssentialsStrength.")]
		public readonly int MbOpeningStrength = 2000;

		[Desc("MODE-BIAS-01: the cap (milli) of the composed multiplier of all active profiles on one type.")]
		public readonly int MbStrengthCap = 20000;

		[Desc("CONSOLIDATE-01 c5: the threat-scaled defence cap of the staged planner (the ARMY-FIRST-02 cap, DefenceCapCA): a defence is held while the armed defences owned or in",
			"flight number at least this base plus DefenceCapPerThreat x the threat intensity. -1 = no cap. Row af2_defence_cap (shared with the ArmyFirstBotModule cap).")]
		public readonly int DefenceCapBase = -1;

		[Desc("CONSOLIDATE-01 c5: extra defences allowed at full threat intensity (IBotThreatAnalysis, the highest of the anti-air, anti-armour and anti-infantry intensities, 0..1). Rounded down.")]
		public readonly int DefenceCapPerThreat = 0;

		[Desc("CONSOLIDATE-01 c5: saturation of the threat intensity, in percent of the react threshold (300 = intensity 1 at 3x the threshold).")]
		public readonly int DefenceThreatSaturationPercent = 300;

		[Desc("CONSOLIDATE-01 c5: while the personality is turtle and the game is before TurtleDefenceUntilTick the cap is scaled by this percent. 100 = no turtle bonus.")]
		public readonly int TurtleDefenceCapPercent = 100;

		[Desc("CONSOLIDATE-01 c5: end of the turtle defence bonus (world tick).")]
		public readonly int TurtleDefenceUntilTick = 0;

		[Desc("BASE-06: ticks a READY building may be held before it is placed at a base cell.")]
		public readonly int ReadyWatchdogTicks = 75;

		[Desc("PROTOSS-STALL-FIX-01: ready-watchdog handoffs a READY refinery gets before its whole-area search runs. Each handoff keeps it READY with a visible hold; after the retries a complete whole-area pass with no legal cell cancels and refunds it. Prior of the learnable ref.handoff_retries (rank 338). Range 1-6.")]
		public readonly int RefineryHandoffRetries = 3;

		[Desc("DEFENCE-READY-01 slice 1 (USER D1, DEFENCE_READY_DESIGN_03 5b; row def_ready): a READY defence may wait for a forecast arrival on its lane, only on the",
			"READY watchdog's clock (never longer than ReadyWatchdogTicks) and never while the watchdog is off. Inert without an IBotDefenceReadiness provider. Gated by SwitchCondition.")]
		public readonly bool DefenceReadyHold = false;

		[Desc("DEFENCE-READY-01: the forecast arrival must lie within this many ticks for a hold; the effective window is min(this, ReadyWatchdogTicks). Prior of the learned def_ready.hold_window_ticks.")]
		public readonly int DefenceReadyHoldWindowTicks = 75;

		[Desc("BASE-07: a type that failed its placement budget is banned from the overflow, cycled, each-once, tech-chain, opening and fraction picks for NoSpaceBanTicks, or until a new base provider appears.",
			"Gated by SwitchCondition; row pb_nospace_ban.")]
		public readonly bool NoSpaceBan = false;

		[Desc("BASE-07: how long a no-space ban lasts.")]
		public readonly int NoSpaceBanTicks = 3000;

		[Desc("LATCH-SCOPE-01 (playtest 12-09, triage #3): a placement-cancelled item (not a protected refinery, not a defence) is banned for itself only, until NoSpaceBanTicks or a new base provider; the queue carries on. Gated by SwitchCondition; row latch_scope_01.")]
		public readonly bool LatchScope = false;

		[Desc("PLACE-ANYWHERE-01 (playtest 12-09, USER: there is always a space somewhere): a READY building is placed at any legal cell of our own buildable area when the preferred zone (front/back advisor, base radius) has none; the front/back hold never vetoes; the saturation cancel fires only after a bounded whole-area search found no legal cell. Gated by SwitchCondition; row place_anywhere_01.")]
		public readonly bool PlaceAnywhere = false;

		[Desc("PERF-BB-01 Lane A (row perf_bb_sweep_memo): the own-building gap buffer is built once per sweep and gap, and the placement advisor's legal-cell list once per tick and key, instead of on every placement search. Same cells, same picks, less time per READY visit. Gated by SwitchCondition. Off = every search rebuilds both.")]
		public readonly bool PerfSweepMemo = false;

		[Desc("PLACEMENT-SCAN-NARROW-01 (row placement_scan_narrow_01): the scan for legal building cells skips cells that cannot touch the base, and the support turret's first scan",
			"stops at its weapon range. Same cells, same order, same picks, fewer tests. Gated by SwitchCondition. Off = every cell of the annulus is tested, as before.")]
		public readonly bool PlacementScanNarrow = false;

		[Desc("PERF-BB-01 Lane C (row perf_bb_one_scan_per_tick): at most one PlaceAnywhere step per manager per tick, and none in a tick with a classic placement search of the same queue; a deferred item resumes on its next visit. Off = every failed placement search runs its PlaceAnywhere step in the same tick, as before.")]
		public readonly bool OneScanPerTick = false;

		[Desc("READY-PLACE-TIME-01: when a building turns ready, that visit runs its queue manager and its sweep is due. Still one manager per visit.")]
		public readonly bool ReadyPlaceWake = false;

		[Desc("READY-PLACE-TIME-01: a hold on a ready building ends two visit gaps before ReadyWatchdogTicks, so the order arrives inside it. Needs ReadyWatchdogAll.")]
		public readonly bool ReadyPlaceDeadline = false;

		[Desc("Resume pending crawl placement between manager visits.")]
		public readonly bool ReadySearchPace = false;

		[Desc("PLACE-ANYWHERE-02 (ChatGPT S10 review, row place_anywhere_02): the whole-area search of PLACE-ANYWHERE-01 covers the engine's own placement domain. A building with no RequiresBuildableArea is also searched over the whole map; with the lobby ally build option the allied buildable-area buildings in view are searched too; a pass that ended with no cell runs again (at most 3 times) when a provider appeared or left while it ran. Needs PlaceAnywhere. Gated by SwitchCondition. Off = PLACE-ANYWHERE-01 as it was.")]
		public readonly bool PlaceAnywhereFullDomain = false;

		[Desc("REFINERY-GAP-DEADLINE-01: after 75 ticks from the first released gap visit, place its best legal cell or hand to the bounded whole-area search; a complete no-site pass cancels immediately, and an unfinished pass ends at release age 250. Needs PlaceAnywhereFullDomain. Gated by SwitchCondition. Off = existing gap and placement path.")]
		public readonly bool RefineryGapDeadline = false;

		[Desc("Share the effective READY deadline between preferred and released refinery placement.")]
		public readonly bool RefineryReadyClock = false;

		[Desc("CRAWL-POWER-01: legacy episode cap. Under the hard floor a link request alone never authorizes surplus power.")]
		public readonly bool CrawlPowerExempt = false;

		[Desc("CRAWL-HOLD-01 (row crawl_hold_01): a temporarily blocked crawl search keeps the READY building until ReadyWatchdogTicks, a front order restarts that clock once, no second order is sent for the same item while one can still land, and when the wait ends a crawl-ranked non-fragile building or war factory takes the legal cell nearest the crawl aim before the base fallback. Gated by SwitchCondition; inert without the READY watchdog.")]
		public readonly bool CrawlHoldNearest = false;

		[Desc("CRAWL-SPREAD-DIR-01 (USER 12-22; row crawl_spread_dir_01): a READY crawl building (not fragile, no refinery, defence, plug or service depot) takes the best site of a ",
			"bounded scan nearest the open crawl goal: progress in cells plus free cells to the own buildings, both weighted (knobs bb.crawl_progress_weight, bb.crawl_gap_weight). ",
			"A goal within bb.crawl_goal_reach_cells of the base edge is done and the next field, then the observed enemy side, takes over. With no forward cell: the widest site at ",
			"the base edge toward the goal. Ranks legal sites only; the wait ends with the READY watchdog. Off = the first cell with any gain, as before.")]
		public readonly bool CrawlSpreadDir = false;

		[Desc("CRAWL-PATH5-01 (USER 12-25; row crawl_path5_01): the bot plans its next buildings ahead toward the open crawl goal (knob bb.crawl_ahead_pieces, five), each with its real ",
			"footprint, and no other building or defence is placed on that ground. A finished building takes its own spot; without a legal cell the plan gives way to it. ",
			"Needs CrawlSpreadDir and PlaceAnywhere. Gated by SwitchCondition.")]
		public readonly bool CrawlPath5 = false;

		[Desc("QUEUE-BUSY-01 (playtest 12-09, USER: the building queue should never stay empty): with the pipeline armed, an empty Building queue whose planner found nothing takes a rescue pick on the same sweep (the MCV prerequisite want first, then the cheapest legal, affordable, unbanned first copy). A placement latch or a hold of another item no longer stops the pick; BuildingDelays and BuildingLimits still exclude their item. Each empty sweep is classified in the decision log (topic queue_empty). Gated by SwitchCondition; row queue_busy_01.")]
		public readonly bool QueueBusy = false;

		[Desc("QUEUE-BUSY-02 (ChatGPT S10 review, row queue_busy_02): the rescue pick of an empty Building queue ranks the further copies by need, not by price (power only while the power margin is short, production by the cash left idle above the reserve, the rest in between), and a first copy is admitted as the planner's own first copies are (reserve 0). Needs QueueBusy. Gated by SwitchCondition. Off = QUEUE-BUSY-01 as it was.")]
		public readonly bool QueueBusyNeedRank = false;

		[Desc("MCV-START-01 (playtest 12-09 NW, F5; USER rule: the MCV prerequisite takes the next Building-queue slot on the tick its delay ends): the due MCV prerequisite is the first S2 candidate, ahead of the refinery demand that used to take the slot (its delays, cost, power and limits are still checked by the planner). Row mcv_start_01 off = the old S2 order. Gated by SwitchCondition.")]
		public readonly bool McvStart = false;

		[Desc("MCV-NEEDS-EARLY-01 (USER game 12-23, Orchestrator; row mcv_needs_early_01): with the opening done and no refinery due, the building the wanted MCV still misses is tried ahead of the tech first copies and their power plants. Its start delay, cost, power, limits and place are still checked; a refusal holds nothing. Off = after the tech turn, as before. Gated by SwitchCondition.")]
		public readonly bool McvNeedsEarly = false;

		[Desc("QUEUE-BUSY-02: PRIOR of the learned need weight of a power plant in the rescue ranking, per mille (knob queue_busy.need_power, bounds 0-3000).")]
		public readonly int QueueBusyNeedPower = 1000;

		[Desc("QUEUE-BUSY-02: PRIOR of the learned need weight of a production building in the rescue ranking, per mille (knob queue_busy.need_production, bounds 0-3000).")]
		public readonly int QueueBusyNeedProduction = 1000;

		[Desc("QUEUE-BUSY-02: PRIOR of the learned need weight of every other building in the rescue ranking, per mille (knob queue_busy.need_other, bounds 0-3000).")]
		public readonly int QueueBusyNeedOther = 1000;

		[Desc("PROD-CAP-01 (USER playtest 12-09, row prod_cap_01): while the bank above the reserve is more than the busy unit queues can spend in ProdCapHorizonTicks, " +
			"the production cycle (one more production building, fewest copies first, under ProductionTypeLimit) is walked right behind the opening and needs no tier line. " +
			"Off = the cycle keeps its place behind the one-off buildings and refineries.")]
		public readonly bool ProdCap = false;

		[Desc("RICH-BANK-BEFORE-TECH-01 (USER, build 4 game 4; row rich_bank_before_tech_01): the production buildings of RichBankProduction are also tried ahead of the tech turn, which runs before every stage. " +
			"After two of them in a row the next free slot is the tech turn's. Needed power and the refineries that never yield stay first. Needs RichBankProduction. Off = the tech turn first.")]
		public readonly bool RichBankBeforeTech = false;

		[Desc("RICH-BANK-01 (row rich_bank_production_01): with the PROD-CAP-01 bank test met, a production building whose own unit queues are all busy starts ahead of a further refinery " +
			"of a field that already has one, and an idle queue of another type does not stop it. One at a time. Needs ProdCap. Off = the order as before.")]
		public readonly bool RichBankProduction = false;

		[Desc("Restore a lost unit producer before discretionary building starts.")]
		public readonly bool ProducerLostFirst = false;

		[Desc("M8-CASHGATE-01 (USER 12-12, pay-as-you-go; row paygo_defence_queue): cash never closes the defence queue. Below the tier line S9 and S10 stay open, " +
			"and a defence the mobile/static ratio would hold only for a low bank is admitted. Stage order and the essentials weights are unchanged. Off = today, bit for bit.")]
		public readonly bool PaygoDefenceQueue = false;

		[Desc("PROD-CAP-01: PRIOR of the learned spend horizon in ticks (knob prod_cap.horizon_ticks, bounds 250-1500).")]
		public readonly int ProdCapHorizonTicks = 750;

		[Desc("PROD-CAP-01: PRIOR of the learned surplus factor, per mille of one horizon of unit spending the free bank must exceed (knob prod_cap.surplus_permille, bounds 500-3000).")]
		public readonly int ProdCapSurplusPermille = 1000;

		[Desc("PROD-FIX-01 (PT1213_PROD_AUDIT_01, USER 12-14; row econ_state_01): one economy state machine per bot (EconStateCA: Balanced, Starved, Surplus) decides when a NEW production or tech building may start. ",
			"S8 and S10, and the QUEUE-BUSY rescue's non-power picks, start only in Surplus (every eligible unit queue busy AND the bank rising over the learned window), ONE start per Surplus, ",
			"then the state falls back to Balanced. No reserve and no full-cost test. Off = today, bit for bit.")]
		public readonly bool EconState = false;

		[Desc("ECON-LOWCASH-01: before the first own-faction refinery is queued, a building-queue spend yields when it would leave less than the live refinery price; the refinery itself is pay-as-you-go exempt. Generic bots only. Off = the old pick and cash gates.")]
		public readonly bool EconLowCashFirstRefinery = false;

		[Desc("PROD-FIX-02 B (PT1213_PROD_AUDIT_01 section 4; row defence_queue_first_copies_01): a split defence queue also walks S5 and builds there, once each, its ",
			"listed BuildingFractions first copies that are no armed defence (superweapon hosts, gap and stealth generators). The kind comes from traits only. S4 and S9 keep ",
			"the armed defences. Off = the split defence queue walks S4, S9 and S10 as before.")]
		public readonly bool DefenceQueueFirstCopies = false;

		[Desc("ROLL-BUILDABLE-01 (row roll_buildable_01): the first-copy roll (S5) and the fraction roll (S10) weigh and draw only the listed BuildingFractions types this ",
			"queue can build now, not every type of every faction. The rest was always refused after its draw, so every buildable type keeps its odds; only the number of ",
			"random draws falls. Caps, counts and cash are tested after the draw as before. Off = every listed type is weighed and drawn.")]
		public readonly bool RollBuildable = false;

		[Desc("AA-FIRST-01 (USER game 2; row aa_first_01): once enemy aircraft have been seen, S9 offers a buildable anti-air defence ahead of the front objective and the ",
			"shuffled extras while the bot owns fewer than the learned number (bb.aa_first_need). The role comes from the weapons, never from a type list. Caps, votes and ",
			"feasibility are unchanged. Off = S9 as before.")]
		public readonly bool AaFirst = false;

		[Desc("AA-SEEN-AIR-01 (SMART-B4, USER game 2; row aa_seen_air_01): the number of anti-air defences AA-FIRST-01 offers first grows with the enemy air value the bot ",
			"remembers: own anti-air value wanted = the learned share (aa.seen_air_gain_pct) of that value, counted in the cheapest buildable anti-air defence, at most 12. ",
			"Past the doctrine hold only twice the AA-FIRST-01 number goes. Needs AaFirst. Caps, votes and feasibility are unchanged. Off = the fixed AA-FIRST-01 need.")]
		public readonly bool AaSeenAir = false;

		[Desc("AA-NEED-SEEN-01: at most one speculative dedicated anti-air defence per game, then starts require observed aircraft value.")]
		public readonly bool AaNeedSeen01 = false;

		[Desc("REF-LOSS-CANCEL-01 (USER 12-14; row ref_loss_cancel_01): with no refinery standing and none queued or ready, a living yard and a placeable refinery, the ",
			"building queue cancels the building in production (one provable entry; never a refinery, defence or yard) so the refinery goes next, and that refinery skips ",
			"the A5 power swap and S1. The only NO-CANCEL-01 exception. Needs BbPipeline01. Off = today.")]
		public readonly bool RefLossCancel = false;

		[Desc("PROD-OPENER-01 (USER 12-18; row econ_headroom_01): production headroom opens the economy state's Surplus. Supply per window = income + the bank's share over the prod_cap horizon; ",
			"capacity = what the busy unit queues spend on their current items (cost over build time) plus the average queue rate once per production building in flight. While every served unit ",
			"queue is busy and supply is at least the learned multiple of the capacity, ONE growth start (a production or tech building) is admitted (then Balanced, the dwell applies). No reserve; the bank is a signal. Needs EconState. Off = PROD-FIX-01 as is.")]
		public readonly bool EconHeadroom = false;

		[Desc("FACTORY-GROWTH-01 (USER game 3dc39282; row factory_growth_01): a growth start (S8, S10, a non-power rescue pick) does not end Surplus while the free money ",
			"(bank less the unpaid cost of everything queued, less the start itself) is at least EconGrowthKeepPermille of the price of the building just started. ",
			"The state machine's exits (queue_idle, bank_draining, income_low, headroom_lost) still end it. No reserve. Needs EconState. Off = one growth start per Surplus.")]
		public readonly bool EconGrowthKeepOpen = false;

		[Desc("FACTORY-GROWTH-01: PRIOR of the learned share in permille of the started building's price that must stay free for Surplus to stay open ",
			"(knob bb.econ_growth_keep_permille, bounds 250-8000; 1000 = the bot could pay the same building once more).")]
		public readonly int EconGrowthKeepPermille = 1000;

		[Desc("PROD-OPENER-01: PRIOR of the supply-to-capacity ratio in permille that opens the headroom (knob bb.prod_headroom_enter_permille, bounds 1000-4000).")]
		public readonly int EconHeadroomEnterPermille = 1250;

		[Desc("PROD-OPENER-01: PRIOR of the ratio in permille below which a headroom Surplus ends (knob bb.prod_headroom_exit_permille, bounds 500-4000, never above the enter value).")]
		public readonly int EconHeadroomExitPermille = 1000;

		[Desc("BQ-ORDER-01 (USER 12-18; row bq_order_01): while a production building is wanted (the opening's first barracks is missing, or the economy state is Surplus and none is in flight) the crawl link ",
			"waits behind it in the Building queue; the link type and place stay the crawl planner's, power keeps its own target. The hold decays after the learned window. Needs Pipeline01. Off = the planner order as it was.")]
		public readonly bool BqOrder = false;

		[Desc("DOCTRINE-FINISH-01 (Orchestrator 12-22; row tier_finish_hold_01): while a tier-unlocking doctrine in production cannot be paid, only the extra defences (S9) and the optional ",
			"crawl link wait. Ends when the doctrine is done or lost, when the bank covers its rest, or after twice its build time. Off = they compete with it.")]
		public readonly bool TierFinishHold = false;

		[Desc("DOCTRINE-FINISH-01 (row tier_producer_rear_01): the only producer of a tier-unlocking doctrine that is still open is placed at the rear like a fragile building and is no crawl link. ",
			"From the rules (Production queue and prerequisites), no type list. Off = it is placed like any building.")]
		public readonly bool TierProducerRear = false;

		[Desc("PASSIVE-RANK-01 (USER game 3dc39282; row passive_rank_01): in the Surplus economy state (every served unit queue busy and the bank rising) the passive-income ",
			"stage S6 is walked directly behind the production cycle S8, so a feasible production building wins the sweep; with none the walk reaches S6 in the same sweep. ",
			"Power, the expansion refinery, the opening and the first copies keep their place. Order only: no hold, no reserve. Needs EconState. Off = the stage order as before.")]
		public readonly bool PassiveRank = false;

		[Desc("DEPOT-BEHIND-FRONT-01 (USER 12-22; row depot_behind_front_01): the one service depot stands just behind the front defences instead of at the very front: ",
			"among the legal sites of the crawl search, those entirely behind the forward-most own ground defence (with none: the front-defence cell) and off the planned ",
			"crawl footprint come first, nearest to a spot DepotSetbackCells behind that line. With no such site: the legal site closest to the line. A site with a ",
			"free approach always beats one without. A site choice only.")]
		public readonly bool DepotBehindFront = false;

		[Desc("DEPOT-BEHIND-FRONT-01: PRIOR of the learned distance in cells behind the front line at which the service depot is wanted ",
			"(knob bb.depot_setback_cells, bounds 1-12).")]
		public readonly int DepotSetbackCells = 3;

		[Desc("CLEAR-PLAN-CELLS-01 1b part 2a (USER 12-18; row clear_plan_move_off_01): a planned crawl footprint whose only refusal is OWN mobile units keeps its cell; the units are moved off and the plan does not move on. Off = the planner re-plans as it was.")]
		public readonly bool ClearPlanMoveOff = false;

		[Desc("CLEAR-PLAN-CELLS-01 (knob clear_plan.wait_ticks, learnable rank 410): PRIOR of the ticks a held plan cell waits for its units to move off before the next-best cell. Learnable; clamped 30..900 in code.")]
		public readonly int ClearPlanWaitTicks = 150;

		[Desc("BQ-ORDER-01: PRIOR of the window in ticks after which a production want that cannot start no longer holds the crawl link (knob bb.bq_order_window_ticks, bounds 300-3000).")]
		public readonly int BqOrderWindowTicks = 1200;

		[Desc("PROD-OPENER-01: PRIOR of the weight in permille with which a production building in flight counts as one more average queue of capacity (knob bb.prod_headroom_pending_weight_permille, bounds 0-2000).")]
		public readonly int EconHeadroomPendingWeightPermille = 1000;

		[Desc("PROD-OPENER-01: earliest tick for production headroom (bb.prod_headroom_grace_ticks, 0-3000). Scale after adding the configured EconWindowTicks prior, then subtract that shift. A full window is still required.")]
		public readonly int EconHeadroomGraceTicks = 0;

		[Desc("PROD-FIX-01: PRIOR of the learned window in ticks over which the bank rise and the income are read (knob bb.econ_window_ticks, bounds 250-3000).")]
		public readonly int EconWindowTicks = 750;

		[Desc("PROD-FIX-01: PRIOR of the learned minimum dwell in ticks between two state changes (knob bb.econ_dwell_ticks, bounds 0-3000; hysteresis).")]
		public readonly int EconDwellTicks = 250;

		[Desc("PROD-FIX-01: PRIOR of the learned opening grace in ticks before the first state change (knob bb.econ_grace_ticks, bounds 0-9000).")]
		public readonly int EconGraceTicks = 1500;

		[Desc("PROD-FIX-01: PRIOR of the learned bank rise per window (credits) that enters Surplus with every eligible unit queue busy (knob bb.econ_surplus_enter_rise, bounds 0-20000; a rise above 0 is always needed).")]
		public readonly int EconSurplusEnterRise = 250;

		[Desc("PROD-FIX-01: PRIOR of the learned bank drop per window (credits) that leaves Surplus (knob bb.econ_surplus_exit_drop, bounds 0-20000).")]
		public readonly int EconSurplusExitDrop = 250;

		[Desc("PROD-FIX-01: PRIOR of the learned income per window (credits) below which the bot enters Starved (knob bb.econ_starve_enter_income, bounds 0-20000).")]
		public readonly int EconStarveEnterIncome = 300;

		[Desc("PROD-FIX-01: PRIOR of the learned income per window (credits) at which Starved is left (knob bb.econ_starve_exit_income, bounds 0-20000; never below the enter value).")]
		public readonly int EconStarveExitIncome = 900;

		[Desc("PROD-FIX-01: PRIOR of the learned longest time (ticks) growth may stay closed: after it ONE new production or tech start is admitted whatever the reading says,",
			"and the timer restarts (knob bb.econ_growth_max_closed, bounds 750-18000; the decay-or-exit rule).")]
		public readonly int EconGrowthMaxClosedTicks = 4500;

		[Desc("BASE-12: the expansion-refinery safety test iterates every wanting claim (the first safe one wins) and also gates the fraction roll's refinery. Needs ExpansionRefinerySafety.",
			"Gated by SwitchCondition; row pb_refinery_safety_all_claims.")]
		public readonly bool RefinerySafetyAllClaims = false;

		[Desc("REF-FIELD-02 (USER PRIORITY 11-24, refinery spam; AUDIT_BASE_01 BASE-01): the economy rung's refinery pick waits for the first vehicle",
			"factory after ref1 (ref1, war factory, ref2), keeps RefineryMinIntervalTicks between refineries once every yard has one, and from the third",
			"refinery on yields to a pending first copy for at most RefineryEssentialYieldTicks. Gated by SwitchCondition; row rf_economy_gate.")]
		public readonly bool RefineryEconomyGate = false;

		[Desc("REF-FIELD-02: minimum ticks between two refineries once every construction yard has one.")]
		public readonly int RefineryMinIntervalTicks = 1500;

		[Desc("REF-INTERVAL-LADDER (BS-03 step 4 port, USER VALUE 2100 - 150 r): the minimum ticks between two refineries are read from the difficulty ladder instead of the flat",
			"RefineryMinIntervalTicks: Noob 2250, Easiest 2100, Hard 1500, God 750 (equal steps). Needs RefineryEconomyGate. Gated by SwitchCondition; row rf_interval_ladder (off = the flat value).")]
		public readonly bool RefineryIntervalLadder = false;

		[Desc("REF-INTERVAL-LADDER: the interval at the easiest tier.")]
		public readonly int RefineryMinIntervalEasiest = 2100;

		[Desc("REF-INTERVAL-LADDER: the interval at the hardest tier.")]
		public readonly int RefineryMinIntervalHardest = 750;

		[Desc("REF-INTERVAL-LADDER: the interval for an owner that is not on the ladder (the hard value).")]
		public readonly int RefineryMinIntervalUnranked = 1500;

		[Desc("REF-FIELD-02: longest a refinery pick yields to a pending first copy before it may go ahead anyway.")]
		public readonly int RefineryEssentialYieldTicks = 1500;

		[Desc("REF-FIELD-02 c2 (CM FIX, Opus ruling): the war-factory wait before ref2 ends this many ticks after ref1 completed; it also ends at once when",
			"a vehicle factory type is no-space banned or used up its placement budget (MaximumFailedPlacementAttempts), or none is buildable.")]
		public readonly int RefineryFactoryWaitTicks = 1500;

		[Desc("REF-FIELD-02: a yard with no own refinery within this many cells skips the refinery economy gate (the expansion refinery is next).")]
		public readonly int RefineryYardRadiusCells = 14;

		[Desc("PROD-BUSY (USER 11-24): while the bank stays above the tier MaximiseProductionCash line the base builder adds production buildings, cycled",
			"across the types (barracks, war factory, airfield, naval yard with water access, then again), bounded by the build limits and by the failed-",
			"placement latch; power is added as needed. Gated by SwitchCondition; row pb_cycle_production.")]
		public readonly bool CycleProductionAboveLine = false;

		[Desc("SUSTAINED-CASH-01 (USER 11-24): when the bank stays above the tier MaximiseProductionCash line (BotLimits) for SustainedCashTicks, the NEXT",
			"building started is a production building (the pb_cycle_production pick), whatever the planner wants, the opening or the expansion demand say.",
			"Types at their build limit are skipped; with every type at its limit normal building resumes. Power stays allowed when the production building",
			"would leave power short. The defence queue is untouched. Gated by SwitchCondition; row pb_sustained_cash_production.")]
		public readonly bool SustainedCashProduction = false;

		[Desc("pb_expansion_refinery_safety (USER 11-24): the refinery wanted for an expansion yard goes into the very-next slot only while that yard is SAFE.",
			"Unsafe = the yard took damage from an enemy, or a visible (fog-honest) enemy combat unit is within ExpansionSafetyScanCells of it; it is safe",
			"again ExpansionSafetyQuietTicks after the last threat. While unsafe the refinery is dropped from the slot (not held) and the order goes on.",
			"Gated by SwitchCondition; row pb_expansion_refinery_safety.")]
		public readonly bool ExpansionRefinerySafety = false;

		[Desc("pb_expansion_refinery_safety: quiet ticks after the last threat before the expansion yard counts as safe again.")]
		public readonly int ExpansionSafetyQuietTicks = 750;

		[Desc("pb_expansion_refinery_safety: cells around the expansion yard scanned for visible enemy combat units.")]
		public readonly int ExpansionSafetyScanCells = 12;

		[Desc("EXP-FOLLOWUP-01 (c) (EXP_FOLLOWUP_01_RULING A1 + A2; row exp_yard_p1_refinery): the expansion yard's own refinery (P1) is started at that yard's queue",
			"as soon as the yard wants it, ahead of every bot-side gate (cash, economy interval, power-first, failed set, rescue exclusion, shared-queue yield, adequacy,",
			"latch, one start per category, the old unsafe-field hold). Kept: producibility, the engine's own queue admission (BuildLimit) and the placement ladder.",
			"The only hold is a TRULY unsafe site: observed enemy strength near the site beats its defending strength by the engage margin and arrives before",
			"the refinery completes (ExpansionSafetyScanCells is the site radius). Gated by SwitchCondition. Off = the old path unchanged.")]
		public readonly bool ExpYardP1RefineryEnabled = false;

		[Desc("EXP-REF-EARLY-SEARCH-01 (row exp_ref_early_search_01): the farther-site search of an expansion yard's own refinery starts while that refinery is in production, in the same bounded steps,",
			"and the ready refinery tests the found cells again before it is ordered. A yard that waits behind another building reports queue_busy:<item>. Gated by SwitchCondition. Off = the search starts at ready.")]
		public readonly bool ExpRefEarlySearch = false;

		[Desc("REFINERY-FIRST-01 (row refinery_first_01): a refinery for a reached, safe field without one is the next building start of the lane. Only a power plant may go first, when the refinery",
			"would stay below the power floor. A refused one keeps items that cost more than the bank off its lane, a started one has the first call on cash until it is paid; both end after a",
			"fixed time and nothing in production is cancelled. Needs BbPipeline01 and the planner's RefDemand. Gated by SwitchCondition. Off = the old order.")]
		public readonly bool RefineryFirst = false;

		[Desc("REF-FIRST-SERVICE-01: an unserved reachable field takes the next refinery before a second refinery at a served field. Optional building starts have a learned allowance while below target.")]
		public readonly bool RefFirstService01 = false;

		[Desc("Hold post-opening tech for a bounded time behind an affordable first refinery and prevent duplicate tech orders in flight.")]
		public readonly bool RefineryBeforeTech01 = false;

		[Desc("REFINERY-FIRST-01, second part (row ref_flush_empty_01): the crawl target's flush scan runs on the law field nearest the target's centre (not on the list entry with the " +
			"target's own index), and a verdict None of a field with no candidate at all is no proof: it reads Pending. Needs RefineryFirst. Gated by SwitchCondition. Off = build 3.")]
		public readonly bool RefFlushEmpty01 = false;

		[Desc("Give a reached field the bounded Ready refinery search before a served-field fallback, and wait for placement order receipt.")]
		public readonly bool RefMiddleSite01 = false;

		[Desc("Place fragile buildings on the safest legal ground, preferring defended home ground and preserving refinery sites.")]
		public readonly bool FragileRearReal01 = false;

		[Desc("REFINERY-FIRST-01, second part (row ref_one_order_01): a ready refinery has one placement order at a time; the order mark stays while the ordered cell is still legal, " +
			"for at most the crawl hold's order limit. Needs RefineryFirst. Gated by SwitchCondition. Off = build 3 (the mark lapses after 24 ticks).")]
		public readonly bool RefOneOrder01 = false;

		[Desc("REF-SITE-PROTECT-01 (row ref_site_protect_01): at every field in demand that still waits for its refinery, no other building takes the best legal refinery site " +
			"(with one cell around it). A ready building with no other legal cell is let through. Needs RefineryFirst and PlaceAnywhere. Gated by SwitchCondition. Off = build 3.")]
		public readonly bool RefSiteProtect01 = false;

		[Desc("EXP-FOLLOWUP-01 (d) (M7 site ladder, row exp_site_ladder; EXP_FOLLOWUP_01_RULING items 2-4): the expansion yard's site ladder after its refinery",
			"(P2 sized defences, P3 one production building of each type, P4 depot and radar). d1 adds the switch only: nothing reads it yet. The ladder state and",
			"its DEV rows live on the expansion planner (ExpansionPlannerBotModule.ExpSiteLadder). Gated by SwitchCondition. Off = no ladder.")]
		public readonly bool ExpSiteLadderEnabled = false;

		[Desc("G-REF-1 (CONSOLIDATE_FINISH_ROW_G_BRIEF_01_G_REF_1): the refinery law compares the LIVE unclaimed-anchor count (the last replan's claim order minus the anchors held right now)",
			"with the UNBOUND refineries in the base-builder queues (every position of every queue; an entry that already holds an anchor is not counted), instead of the cached",
			"count against the head-only recount. Both sides switch together; the planner's own in-flight number reads the unbound count too. Armed only after the ref_owner_shadow",
			"rows of a DEV playtest are read. Off = the law is byte-identical to today.")]
		public readonly bool RefInFlightUnbound = false;

		[Desc("SUSTAINED-CASH-01: ticks the bank must stay above the tier line, unbroken.")]
		public readonly int SustainedCashTicks = 1500;

		[Desc("Radius in cells around a factory scanned for rally points by the AI.")]
		public readonly int RallyPointScanRadius = 8;

		[Desc("Radius in cells around each building with ProvideBuildableArea",
			"to check for a 3x3 area of water where naval structures can be built.",
			"Should match maximum adjacency of naval structures.")]
		public readonly int CheckForWaterRadius = 8;

		[Desc("Terrain types which are considered water for base building purposes.")]
		public readonly FrozenSet<string> WaterTerrainTypes = new HashSet<string> { "Water" }.ToFrozenSet();

		[Desc("What buildings to the AI should build.", "What integer percentage of the total base must be this type of building.")]
		public readonly FrozenDictionary<string, int> BuildingFractions = null;

		[Desc("What buildings should the AI have a maximum limit to build.")]
		public readonly FrozenDictionary<string, int> BuildingLimits = null;

		[Desc("When should the AI start building specific buildings.")]
		public readonly FrozenDictionary<string, int> BuildingDelays = null;

		[Desc("Minimum duration between building specific buildings.")]
		public readonly FrozenDictionary<string, int> BuildingIntervals = null;

		[Desc("Delay (in ticks) between reassigning rally points.")]
		public readonly int AssignRallyPointsInterval = 100;

		[Desc("Delay (in ticks) for finding a good resource to place a refinery next to.")]
		public readonly int CheckBestResourceLocationInterval = 151;

		[Desc("Interval (in ticks) between checking whether to sell a redundant refinery. Set to -1 to disable.")]
		public readonly int SellRefineryInterval = 5000;

		[Desc("Distance (in cells) for refineries finding redundant refineries.")]
		public readonly int SellRefineryTooCloseCellDistance = 6;

		[Desc("Maximum distance (in cells) from resources before refineries are eligible to be sold.")]
		public readonly int SellRefineryNoResourceDistance = 12;

		[Desc("Maximum refinery count per area. Area size is defined in " + nameof(ResourceMapBotModule) + ".")]
		public readonly int MaxRefineryPerIndice = 2;

		[Desc($"AI will move mcv when those numbers of refinery <= productions + tech - {nameof(ExpansionTolerate)}.")]
		public readonly ImmutableArray<int> ExpansionTolerate = [0, 1];

		[Desc($"AI will move the only mcv when those numbers of refinery <= productions + tech - {nameof(ForceExpansionTolerate)}.")]
		public readonly ImmutableArray<int> ForceExpansionTolerate = [2, 3];

		[Desc("Decrease the expansion tolerate by Cash / this. Used to prevent AI from expanding when it has enough cash.")]
		public readonly int PerExpansionTolerateOnCash = 12000;

		[Desc("Enemy building target types I can ignore construction distance from.")]
		public readonly BitSet<TargetableType> IgnoredEnemyBuildingTargetTypes = default(BitSet<TargetableType>);

		[Desc("Unit target types I should not count when scanning for sell condition .")]
		public readonly BitSet<TargetableType> IgnoredUnitTargetTypes = default(BitSet<TargetableType>);

		[Desc("Radius in cells around building being considered for sale to scan for units")]
		public readonly int SellScanRadius = 8;

		[Desc("ECON-A (SPEC_2026-10-05_econ_logistics Part A): while an expansion MCV drives to its committed",
			"deploy target, pre-build the outpost's refinery (and the strongest affordable defence) so each",
			"reaches Ready ~= the ETA, hold it at the head of its queue, and place it the tick the conyard lands.",
			"Armed by increment switch BT_expansion_prebuild; false keeps today's behaviour bit-identical.")]
		public readonly bool UseExpansionPrebuild = false;

		[ConsumedConditionReference]
		[Desc("Increment switches on this shared instance (UseExpansionPrebuild) take effect only while this",
			"condition is true (e.g. genericbot), so a shared module can be A/B-switched without changing the",
			"classic reference. Null = switches apply to every owner.")]
		public readonly BooleanExpression SwitchCondition = null;

		[Desc("ECON-A: the defence pre-build is skipped while it would hold a Ready item on the bot's only",
			"building-producer queue, unless the deploy ETA is already this close.")]
		public readonly int ExpansionHoldSlack = 500;

		[Desc("ECON-A: a demand expires this many ticks after its MCV stops having a live activity",
			"(stuck, redirected, or dead — the spec's ~100-tick lapse window).")]
		public readonly int ExpansionDemandIdleTicks = 100;

		[Desc("ECON-A: ticks between recomputing a demand's ETA from the MCV's live path (it may detour).")]
		public readonly int ExpansionEtaIntervalTicks = 25;

		[Desc("ECON-A: flat tick allowance for the deploy transform itself (turn-to-facing + placement).",
			"TransformsInfo exposes no duration field, so this is the conservative constant.")]
		public readonly int ExpansionDeployTicks = 25;

		[Desc("ECON-A: projected income for the defence pick's affordability check is measured over the",
			"last window of this many ticks (Earned delta / window length, integers only).")]
		public readonly int ExpansionIncomeWindowTicks = 500;

		[Desc("E1 observational slice (lead-accepted 2026-10-17; SwitchCondition-gated like the other",
			"increment arms): record storage-capacity commitments (P = P_queued + P_pending) and emit",
			"would-be admission verdicts to the bot debug log. NEVER gates any admission — behaviour,",
			"orders, RNG and save output are unchanged either flag-state. PERMANENT DOUBLE-COUNT: a",
			"successfully emitted reservation never settles on queue-item arrival (no proven order-item",
			"correlation seam exists), so once its item lands the capacity counts TWICE — in P_queued",
			"and in P_pending — for the reservation's lifetime; conservative overcounting that can",
			"overstate would-be refusals but cannot affect actual behavior. In-memory only; resets on load.")]
		public readonly bool StorageAdmissionObservational = false;

		[Desc("E1 observational: base storage-capacity target term for the would-be verdict",
			"(Ctarget = min(ceiling, max(this, S + hysteresis)); admission uses strict <).",
			"0 = unset — terms-only lines, no verdict.")]
		public readonly int StorageAdmissionTarget = 0;

		[Desc("E1 observational: hard capacity ceiling term (admission at the bound is allowed, <=).",
			"0 = unset.")]
		public readonly int StorageAdmissionCeiling = 0;

		[Desc("E1 observational: hysteresis margin folded into Ctarget (max(base, S + this)). 0 = none.")]
		public readonly int StorageAdmissionHysteresis = 0;

		[Desc("E1 observational: cooldown term — the emitted verdict additionally requires the gap since",
			"the previous storage emit be >= this. Observed only; 0 = unset.")]
		public readonly int StorageAdmissionCooldownTicks = 0;

		public override object Create(ActorInitializer init) { return new BaseBuilderBotModuleCA(init.Self, this); }
	}

	public partial class BaseBuilderBotModuleCA : ConditionalTrait<BaseBuilderBotModuleCAInfo>, IGameSaveTraitData,
		IBotTick, IBotPositionsUpdated, IBotRespondToAttack, IBotRequestPauseUnitProduction, IBotSuggestRefineryProduction, INotifyActorDisposing,
		IBotPlacementVeto, IBotRef2First, IBotRefTier, IBotPowerAssessment
	{
		public CPos GetRandomBaseCenter()
		{
			var randomConstructionYard = ConstructionYardBuildings.Actors.Where(a => !a.IsDead)
				.OrderBy(a => a.ActorID)
				.RandomOrDefault(BotRng.For(player, nameof(BaseBuilderBotModuleCA)));

			return randomConstructionYard?.Location ?? initialBaseCenter;
		}

		// Resolves the exact construction yard actor type that this building's Prerequisites
		// (after inheritance flattening) requires, or null if it doesn't require one specific
		// construction yard type (e.g. faction-agnostic shared buildings like ra1_powerplant
		// which use a generic "~rafact" token satisfied by any RA1 construction yard).
		public string GetRequiredConstructionYardType(ActorInfo actorInfo)
		{
			var bi = actorInfo.TraitInfoOrDefault<BuildableInfo>();
			if (bi == null)
				return null;

			foreach (var prereq in bi.Prerequisites)
			{
				var name = prereq.Replace("~", string.Empty).Replace("!", string.Empty);
				if (Info.ConstructionYardTypes.Contains(name))
					return name;
			}

			return null;
		}

		// Anchor placement/expansion checks on a construction yard belonging to the same
		// faction as the building being placed, rather than a random construction yard from
		// any faction. This matters when the player owns construction yards from multiple
		// factions at once (e.g. a stray enemy MCV of a different faction deployed into an
		// existing base) - otherwise a crowded main base can starve a smaller secondary base
		// of the same faction from ever finding room to build, since GetRandomBaseCenter()
		// might repeatedly anchor searches on the wrong (unrelated) faction's construction yard.
		public CPos GetBaseCenterForActor(ActorInfo actorInfo)
		{
			var conyardType = GetRequiredConstructionYardType(actorInfo);
			if (conyardType != null)
			{
				var matchingConstructionYard = ConstructionYardBuildings.Actors
					.Where(a => !a.IsDead && a.Info.Name == conyardType)
					.OrderBy(a => a.ActorID)
					.RandomOrDefault(BotRng.For(player, nameof(BaseBuilderBotModuleCA)));

				if (matchingConstructionYard != null)
					return matchingConstructionYard.Location;
			}

			return GetRandomBaseCenter();
		}

		public CPos GetDefenseBaseCenter()
		{
			var defenceConstructionYard = DefenseCenter != null ? ConstructionYardBuildings.Actors.OrderBy(a => (DefenseCenter.Value - a.Location).LengthSquared)
				.ThenBy(a => a.ActorID)
				.FirstOrDefault(a => !a.IsDead) : null;

			return defenceConstructionYard?.Location ?? GetRandomBaseCenter();
		}

		public CPos? DefenseCenter { get; private set; }

		/// <Summary> Actor, ActorCount </Summary>
		public Dictionary<string, int> BuildingsBeingProduced = [];
		public IBotBaseExpansion[] BaseExpansionModules;
		public ResourceMapBotModule ResourceMapModule;
		public Actor RelocationHoldConyard { get; set; }

		readonly World world;
		readonly Player player;
		readonly ProductionCostCache costCache = new();

		// FRAGILE-TEMPLATE-01: the fragile set = BotFragileRule.IsFragile over the ruleset; built once in Created.
		FrozenSet<string> fragileNames = FrozenSet<string>.Empty;
		internal int ProductionCost(ProductionQueue queue, ActorInfo actorInfo) => costCache.Get(queue, actorInfo);
		PlayerResources playerResources;
		IResourceLayer resourceLayer;
		IPathFinder pathFinder;
		IBotPositionsUpdated[] positionsUpdatedModules;
		IBotExpansionTargetProvider[] expansionTargetProviders;
		CPos initialBaseCenter;
		public CPos? ResourceConyardCenter;

		// Cameo (AI_ARCHITECTURE §12.13, EX-1): the field an expansion planner wants the base to walk toward, if any.
		public CPos? ExpansionTarget()
		{
			if (expansionTargetProviders == null)
				return null;

			foreach (var provider in expansionTargetProviders)
			{
				var target = provider.ExpansionTarget;
				if (target != null)
					return target;
			}

			return null;
		}

		// Cameo (§12.13, EX-2): a provider whose target field is in reach and unclaimed wants a refinery there, so the
		// refinery count is not adequate yet, whatever the fixed optimum says: every field in reach gets one.
		/// <summary>BASE-12: true when at least one provider wants a refinery at a field and none of those fields is safe (a want with no field is not gated).</summary>
		public bool ExpansionRefineryBlockedByAllUnsafe()
		{
			if (expansionTargetProviders == null)
				return false;

			var safe = new List<bool>();
			foreach (var provider in expansionTargetProviders)
			{
				if (!(provider.WantsRefineryAtExpansionTarget && (provider.ExpansionTarget != null || provider.RefineryLawActive)))
					continue;

				var field = provider.RefineryClaimTarget ?? provider.ExpansionTarget;
				safe.Add(field == null || ExpansionRefinerySafe(field.Value));
			}

			return BaseFix02CA.SafetyBlocksAll(safe);
		}

#if CAMEO_DEV_LOGGING
		// CRAWL FULL COMMIT S1 (design 02 section 7), DEV log only: hand a sent placement order to the planner for its placement_plan row. Changes nothing.
		internal void NotePlacementPlanDev(string item, CPos cell, string type, bool placeBuilding, bool advisedDefence, bool refineryClaimed)
		{
			if (expansionTargetProviders == null)
				return;

			foreach (var provider in expansionTargetProviders)
				provider.PlacementPlanDev(item, cell, type, placeBuilding, advisedDefence, refineryClaimed);
		}
#endif

		/// <summary>BASE-12: the first wanting provider whose field is safe (or has no field); null when none. The refinery's SITE follows this claim, not the head claim.</summary>
		public IBotExpansionTargetProvider ExpansionWantsRefinerySafe()
		{
			if (expansionTargetProviders == null)
				return null;

			var wanting = new List<IBotExpansionTargetProvider>();
			var safe = new List<bool>();
			foreach (var provider in expansionTargetProviders)
			{
				if (!(provider.WantsRefineryAtExpansionTarget && (provider.ExpansionTarget != null || provider.RefineryLawActive)))
					continue;

				var field = provider.RefineryClaimTarget ?? provider.ExpansionTarget;
				wanting.Add(provider);
				safe.Add(field == null || ExpansionRefinerySafe(field.Value));
			}

			var index = BaseFix02CA.FirstSafe(safe);
			return index < 0 ? null : wanting[index];
		}

		public IBotExpansionTargetProvider ExpansionWantsRefinery()
		{
			if (expansionTargetProviders == null)
				return null;

			foreach (var provider in expansionTargetProviders)
				if (provider.WantsRefineryAtExpansionTarget && (provider.ExpansionTarget != null || provider.RefineryLawActive))
					return provider;

			return null;
		}

		// Cameo (§12.13, EX-2): an expansion planner is mounted at all (genericbot). Classic shares this module but
		// mounts no provider, so refinery placement keyed on this stays bit-identical there.
		public bool HasExpansionGuidance => expansionTargetProviders is { Length: > 0 };

		// Cameo (§12.24, FE-1): the provider enforcing one refinery per anchor, if its switch is on. Null = every refinery
		// rule below is the old one (classic mounts no provider; genericbot with the switch off publishes false).
		public IBotExpansionTargetProvider RefineryLawProvider()
		{
			if (expansionTargetProviders == null)
				return null;

			foreach (var provider in expansionTargetProviders)
				if (provider.RefineryLawActive)
					return provider;

			return null;
		}

		/// <summary>
		/// §12.13 EX-2: keep only the resource cells whose field no own refinery serves — a field counts as served
		/// when a refinery stands within <paramref name="servedRadiusCells"/> of the field's resource centre
		/// (<paramref name="fieldCenterOf"/> maps a cell to its index centre, e.g. ResourceMapBotModule's).
		/// Cell-to-refinery distance alone is wrong: a big field's far edge is still the same field. Own-actor
		/// cells only, so fog-honest. Falls back to the full list when every field in reach is already served.
		/// </summary>
		public static IEnumerable<CPos> PreferUnservedResourceCells(IEnumerable<CPos> candidates,
			Func<CPos, CPos> fieldCenterOf, IReadOnlyCollection<CPos> ownRefineryCells, int servedRadiusCells)
		{
			var list = candidates as IReadOnlyList<CPos> ?? candidates.ToList();
			if (ownRefineryCells.Count == 0)
				return list;

			var radiusSquared = (long)servedRadiusCells * servedRadiusCells;
			var unserved = list.Where(c =>
			{
				var center = fieldCenterOf(c);
				return ownRefineryCells.All(r => (r - center).LengthSquared > radiusSquared);
			}).ToList();
			return unserved.Count > 0 ? unserved : list;
		}

		public Dictionary<Actor, (CPos ConyardLoc, CPos ResourceLoc)> RequestedRefineries = [];

		// ECON-A (SPEC_2026-10-05_econ_logistics Part A): the per-MCV expansion demand metadata that
		// rides alongside the RequestedRefineries record — ETA, defence pick, queue bindings, expiry.
		// Keyed on the same actor and re-keyed with it when a Transform replaces the actor mid-journey.
		public readonly Dictionary<Actor, ExpansionDemand> ExpansionDemands = [];

		// SwitchCondition result; true when no condition is configured (F2 pattern — @generic is shared
		// by genericbot AND classicbot, so the increment switch must not leak into the classic reference).
		bool switchesActive;
		public bool ExpansionPrebuildEnabled => Info.UseExpansionPrebuild && switchesActive;

		// BZ_production_scaling: same switch-gate as ExpansionPrebuildEnabled — the shared @generic
		// instance serves classic too, so the arm is inert there (bit-identical A/B reference).
		public bool ProductionScalingEnabled => Info.UseProductionScaling && switchesActive;
		public bool FogSeenOnly => Info.FogSeenOnlyEnemies && switchesActive;

		// PROD-BUSY-01: switch-gated like the arms above (the shared @generic instance serves classic too).
		public bool AllBuildingProducersArmed => Info.ServeAllBuildingProducers && switchesActive;
		public bool BuildingIdleSweepArmed => Info.BuildingIdleSweepActive && switchesActive;
		public bool ExpansionSafetyArmed => Info.ExpansionRefinerySafety && switchesActive;
		public bool ExpYardP1RefineryArmed => Info.ExpYardP1RefineryEnabled && switchesActive; // EXP-FOLLOWUP-01 (c)
		public bool ExpRefEarlySearchArmed => Info.ExpRefEarlySearch && switchesActive; // EXP-REF-EARLY-SEARCH-01
		public bool ExpSiteLadderArmed => Info.ExpSiteLadderEnabled && switchesActive; // EXP-FOLLOWUP-01 (d1): no reader yet (d2/d3)

		// Reuse the same home/remote boundary as expansion-refinery safety.
		public bool IsRemoteExpansionCell(CPos cell) => initialBaseCenter != default
			&& ExpansionSafetyCA.IsExpansionYard((cell - initialBaseCenter).LengthSquared, 28);
		readonly Dictionary<uint, int> yardThreatTick = new();
		int nextYardScanTick;

		/// <summary>Records the last tick an enemy threatened an own expansion yard (a visible combat unit in range); damage is recorded in RespondToAttack.</summary>
		void RecordYardThreats(int now)
		{
			// The base centre is unknown (0,0) until UpdatedBaseCenter has run: then no yard can be told from the main one.
			if (now < nextYardScanTick || initialBaseCenter == default)
				return;

			nextYardScanTick = now + 25;
			var radius = WDist.FromCells(Info.ExpansionSafetyScanCells);
			foreach (var yard in ConstructionYardBuildings.Actors)
			{
				if (yard.IsDead || !yard.IsInWorld)
					continue;

				if (!ExpansionSafetyCA.IsExpansionYard((yard.Location - initialBaseCenter).LengthSquared, 28))
					continue;

				// Fog-honest: only enemy combat units this player can see right now.
				if (world.FindActorsInCircle(yard.CenterPosition, radius).Any(a => IsEnemyGroundUnit(a) && a.Info.HasTraitInfo<AttackBaseInfo>() && a.CanBeViewedByPlayer(player)))
					yardThreatTick[yard.ActorID] = now;
			}
		}

		/// <summary>
		/// False when the own expansion yard nearest to <paramref name="target"/> is unsafe. The main base, and a target with no live yard, are never gated.
		/// </summary>
		public bool ExpansionRefinerySafe(CPos target)
		{
			Actor nearest = null;
			var best = long.MaxValue;
			foreach (var yard in ConstructionYardBuildings.Actors)
			{
				if (yard.IsDead || !yard.IsInWorld)
					continue;

				var d = (yard.Location - target).LengthSquared;
				if (d < best)
				{
					best = d;
					nearest = yard;
				}
			}

			if (nearest == null || initialBaseCenter == default || !ExpansionSafetyCA.IsExpansionYard((nearest.Location - initialBaseCenter).LengthSquared, 28))
				return true;

			return ExpansionSafetyCA.Safe(world.WorldTick, yardThreatTick.TryGetValue(nearest.ActorID, out var t) ? t : -1, Info.ExpansionSafetyQuietTicks);
		}

		public bool SustainedCashArmed => Info.SustainedCashProduction && switchesActive;
		public readonly SustainedCashClock SustainedCash = new();
		public bool CycleProductionArmed => Info.CycleProductionAboveLine && switchesActive;
		public bool EssentialsLowCashArmed => Info.EssentialsOnlyBelowTierLine && switchesActive;
		public bool UnlistedOnceArmed => Info.UnlistedBuildingsOnce && switchesActive;
		public bool EssentialPassArmed => Info.EssentialPassFirstCopies && switchesActive;
		public bool OpeningStepArmed => Info.OpeningStandardOrder && switchesActive;
		public bool SustainedKeepsEssentialsArmed => Info.SustainedKeepsEssentials && switchesActive;
		public bool PrefilterArmed => Info.PrefilterBuildingPicks && switchesActive;
		public bool DefenceNeedArmed => Info.DefenceNeedGate && switchesActive;
		public bool PowerMarginCapArmed => Info.PowerMarginCapEnabled && switchesActive;
		public bool DefenceFirstCopyArmed => Info.DefenceFirstCopyCounts && switchesActive;
		public bool AntiRushBaseArmed => Info.AntiRushBase && switchesActive;
		public bool TeamTurretSupportArmed => Info.TeamTurretSupport && switchesActive;
		public bool TurretNoHoldArmed => Info.TurretNoHold && switchesActive;
		public bool FogObservedDefenceTargetArmed => Info.FogObservedDefenceTarget && switchesActive;
		AblationLatch ablateFogDefenceCentre; // ABLATE-01 hook fog_defence_centre
		AblationLatch ablateFogResourceSites; // ABLATE-01 hook fog_resource_sites
		bool FogResourceSitesOn => Info.FogResourceSites && switchesActive && !ablateFogResourceSites.Off(player, AblationIds.FogResourceSites);
		bool FogDefenceCentreOn => Info.FogHonestDefenceCentre && switchesActive && !ablateFogDefenceCentre.Off(player, AblationIds.FogDefenceCentre);

		AblationLatch ablateRefYardFix; // REF-YARD-01
		public bool RefYardFixArmed => Info.RefYardMainOnly && switchesActive && !ablateRefYardFix.Off(player, AblationIds.RefYardFix);
		public bool FloorEssentialsExemptArmed => Info.FloorEssentialsExempt && switchesActive;
		public bool ReadyWatchdogArmed => Info.ReadyWatchdogAll && switchesActive;
		public bool DefenceReadyHoldArmed => Info.DefenceReadyHold && switchesActive;
		AblationLatch ablateRecountInFlight; // CONSOLIDATE-01 c1
		public bool RecountInFlightArmed => Info.RecountInFlightAlways && switchesActive && !ablateRecountInFlight.Off(player, AblationIds.RecountInFlight);
		AblationLatch ablateCostCacheVisit;
		public bool CostCacheOn => switchesActive && Info.CostCacheVisit && !ablateCostCacheVisit.Off(player, AblationIds.CostCacheVisit);
		AblationLatch ablatePipeline01; // CONSOLIDATE-01 c2
		public bool Pipeline01Armed => Info.BbPipeline01 && switchesActive && !ablatePipeline01.Off(player, AblationIds.BbPipeline01);
		AblationLatch ablateEconLowCashFirstRefinery;
		public bool EconLowCashFirstRefineryArmed => Info.EconLowCashFirstRefinery && switchesActive
			&& !ablateEconLowCashFirstRefinery.Off(player, AblationIds.EconLowCashFirstRefinery);
		// CONSOLIDATE-01 c3: the tech depth of every building type (prerequisite-graph distance from the construction yard), built once on the first S5
		// sweep by the queue manager and shared by this player's producers (BaseBuilderQueueManagerCA.CoreDepths). Null until then.
		public IReadOnlyDictionary<string, int> CoreTechDepth;
		BaseBuilderRuleMetadataCA ruleMetadata;
		internal BaseBuilderRuleMetadataCA RuleMetadata => ruleMetadata ??= BaseBuilderRuleMetadataCA.Capture(world.Map.Rules);
		AblationLatch ablatePassiveIncome; // CONSOLIDATE-01 c4
		public bool PassiveIncomeArmed => Info.BbPassiveIncome && switchesActive && !ablatePassiveIncome.Off(player, AblationIds.BbPassiveIncome);
		AblationLatch ablateAntiRushSet; // CONSOLIDATE-01 c5
		AblationLatch ablateEarlyDefLearn; // CONSOLIDATE-03 P1 (b)
		public bool EarlyDefLearnArmed => Info.EarlyDefLearn && AntiRushSetArmed && !ablateEarlyDefLearn.Off(player, AblationIds.EarlyDefLearn);
		AblationLatch ablateExtraDefence;
		AblationLatch ablateDefenceCap;
		AblationLatch ablateCaptureUnlock; // CAPTURE-TECH-01
		AblationLatch ablateS5CaptureReason; // CONSOLIDATE-03 P1 (b)
		AblationLatch ablateSemanticTechTiers;
		AblationLatch ablateCashOneReserve; // CONSOLIDATE-03 P2 (b)
		public bool CashOneReserveArmed => Info.CashOneReserve && switchesActive && !ablateCashOneReserve.Off(player, AblationIds.ClOneReserve);
		IBotPersonalityLeadProvider[] reserveLeadProviders;

		// The lean the unit reserve reads (UnitBuilderBotModuleCA.ReserveAdmits): the lowest steamroller lead lean of this player's providers, 1.0 when none answer.
		public double ReserveLean() =>
			BotPersonalityLeads.Lean(reserveLeadProviders ??= player.PlayerActor.TraitsImplementing<IBotPersonalityLeadProvider>().ToArray(), "steamroller");
		public bool S5CaptureReasonArmed => Info.BbS5CaptureReason && CaptureUnlockArmed && BuildAllListedArmed && !ablateS5CaptureReason.Off(player, AblationIds.BbS5CaptureReason);
		public bool CaptureUnlockArmed => Info.CsCaptureUnlock && switchesActive && !ablateCaptureUnlock.Off(player, AblationIds.CsCaptureUnlock);
		public bool SemanticTechTiersArmed => Info.SemanticTechTiers && switchesActive && !ablateSemanticTechTiers.Off(player, AblationIds.SemanticTechTiers);
		AblationLatch ablateTechChainPaygo; // TECHCHAIN-PAYGO-01
		public bool TechChainPaygoArmed => Info.BbTechChainPaygo && switchesActive && !ablateTechChainPaygo.Off(player, AblationIds.BbTechChainPaygo);
		AblationLatch ablateBuildAllListed; // BUILD-ALL-B
		public bool BuildAllListedArmed => Info.BbBuildAllListed && switchesActive && !ablateBuildAllListed.Off(player, AblationIds.BbBuildAllListed);
#if CAMEO_DEV_LOGGING
		AblationLatch ablateSiteReleaseReceipt;
		internal bool SiteReleaseReceiptArmed => Info.SiteReleaseReceipt && switchesActive
			&& !ablateSiteReleaseReceipt.Off(player, "site_release_receipt_01");
#endif
		AblationLatch ablateNoCancel; // NO-CANCEL-01
		public bool NoCancelArmed => Info.BbNoCancel && switchesActive && !ablateNoCancel.Off(player, AblationIds.BbNoCancel);
		AblationLatch ablateS8RejectedFallthrough; // S8-STARVE-01
		public bool S8RejectedFallthroughArmed => Info.BbS8RejectedFallthrough && switchesActive && !ablateS8RejectedFallthrough.Off(player, AblationIds.BbS8RejectedFallthrough);
		AblationLatch ablateS8CashHold; // S8-CASH-HOLD
		AblationLatch ablateCashReserveRemoval;
		internal bool CashReserveRemovalOn => Info.RemoveSavingCashHolds && !ablateCashReserveRemoval.Off(player, AblationIds.CashReserveRemoval);

		public bool S8CashHoldArmed => Info.BbS8CashHold && S8RejectedFallthroughArmed && !ablateS8CashHold.Off(player, AblationIds.BbS8CashHold);

		/// <summary>B6 (M8 addendum 06/07/09): the unit-pass cash gates and the S9 reserve gate read this. Off when switches are inactive (classic) or the flag is off.</summary>
		public bool UnitAdmissionB6On => switchesActive && Info.UnitAdmissionB6;

		/// <summary>M8 B1: the S2 and S7 starts skip the A6 test. Off when switches are inactive (classic) or the flag is off.</summary>
		public bool StageAdmissionB1On => switchesActive && Info.StageAdmissionB1;

		/// <summary>M8 B7: the S4 anti-rush starts skip the bank filter and the A6 test. Off when switches are inactive (classic) or the flag is off.</summary>
		public bool StageAdmissionB7On => switchesActive && Info.StageAdmissionB7;

		/// <summary>M8 B5: the six stages S1, S3, S5, S6, S8, S10 skip the A6 test. Off when switches are inactive (classic) or the flag is off.</summary>
		public bool StageAdmissionB5On => switchesActive && Info.StageAdmissionB5;

		/// <summary>The armed admission set the sweep carries on its snapshot (B6 S9, B1 S2 and S7, B7 S4, B5 S1 S3 S5 S6 S8 S10). None = today.</summary>
		public CashLedger.PaygoStages PaygoArmed => CashLedger.PaygoFor(UnitAdmissionB6On, StageAdmissionB1On, StageAdmissionB7On, StageAdmissionB5On);
		AblationLatch ablateCapSpend; // CASH-LIVENESS-01
		public bool CapSpendArmed => Info.CashLivenessCapSpend && switchesActive && !ablateCapSpend.Off(player, AblationIds.ClCapSpend);
		IBotRequestPauseUnitProduction[] unitCapVotes;
		int capSpareTick = -1;
		bool capSpare;

		// B6 (Orchestrator 12-12, Fable note (b)): the spend trigger CapSpareCash is a registered learnable. The learned value is a permille
		// multiplier on the code prior (Info.CapSpareCash, 1000 = today's value). No provider or no learned value = the prior. Its own learnable: not gated by the B6 switch (Fable F3).
		public const string CapSpareKnob = "cash.cap_spare_cash";
		IBotLearnedKnobs capSpareKnobs;
		bool capSpareKnobsLooked;

		int CapSpareCashNow()
		{
			if (!capSpareKnobsLooked)
			{
				capSpareKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				capSpareKnobsLooked = true;
			}

			var permille = capSpareKnobs != null && capSpareKnobs.TryResolvePermille(CapSpareKnob, out var learned) ? learned : 1000;
			return CashLiveness.CapSpareLine(Info.CapSpareCash, permille);
		}

		/// <summary>CASH-LIVENESS-01 (cl_cap_spend): this bot is at its unit-count cap with spare cash. Once per tick; false with the row off.</summary>
		public bool UnitCapSpare()
		{
			if (!CapSpendArmed)
				return false;

			var now = world.WorldTick;
			if (now == capSpareTick)
				return capSpare;

			capSpareTick = now;
			unitCapVotes ??= player.PlayerActor.TraitsImplementing<IBotRequestPauseUnitProduction>().Where(v => v is IBotItemAwareUnitCap).ToArray();
			var holds = false;
			foreach (var v in unitCapVotes)
				if (v.IsTraitEnabled() && v.PauseUnitProduction)
				{
					holds = true;
					break;
				}

			return capSpare = CashLiveness.CapSpare(holds, CashLedger.Bank(playerResources), CapSpareCashNow());
		}

		AblationLatch ablatePwInflightEmergency, ablatePwInflightAdmit; // CONSOLIDATE-03 P4
		public bool PwInflightEmergencyArmed => Info.PwInflightEmergency && switchesActive && !ablatePwInflightEmergency.Off(player, AblationIds.PwInflightEmergency);
		public bool PwInflightAdmitArmed => Info.PwInflightAdmit && switchesActive && !ablatePwInflightAdmit.Off(player, AblationIds.PwInflightAdmit);
		AblationLatch ablatePowerTarget;
		public bool PowerTargetArmed => Info.PowerTargetGuard && switchesActive && !ablatePowerTarget.Off(player, AblationIds.PowerTargetGuard);
		AblationLatch ablatePowerQueuedSvc;
		public bool PowerQueuedServiceOn => Info.PowerQueuedService && switchesActive && !ablatePowerQueuedSvc.Off(player, AblationIds.PowerQueuedSvc);
		public int ProjectedPowerTarget => PowerAssessment.TargetSupply;
		PowerArbiter.Assessment powerAssessment;
		public PowerArbiter.Assessment PowerAssessment
		{
			get
			{
				if (!HardFloorActive)
					return powerAssessment;

				RefreshHardFloorCensus();
				var demand = hardFloorReservedDrain <= long.MaxValue - hardFloorDemand
					? hardFloorDemand + hardFloorReservedDrain : long.MaxValue;
				return powerAssessment with
				{
					ProjectedSupply = (int)Math.Min(int.MaxValue, hardFloorSupply),
					ProjectedDemand = (int)Math.Min(int.MaxValue, demand),
					TargetSupply = (int)Math.Min(int.MaxValue, OpeningPowerMargin01Target(demand))
				};
			}

			private set => powerAssessment = value;
		}
		bool powerTargetPlantIssuedThisBotTick;
		const int PowerRescueReadyGraceTicks = 30;
		readonly Dictionary<PowerArbiter.ReadyQueueClockKey, int> readyPowerQueueSinceTicks = new();
		readonly Dictionary<PowerArbiter.ReadyQueueClockKey, ProductionItem> readyPowerQueueItems = new();
		readonly Dictionary<ProductionItem, int> readyPowerPlantSinceTicks = new();
		readonly HashSet<PowerArbiter.ReadyQueueClockKey> observedReadyPowerQueues = new();
		readonly List<PowerArbiter.ReadyQueueClockKey> staleReadyPowerQueues = new();
		readonly HashSet<ProductionItem> observedReadyPowerPlants = new();
		readonly List<ProductionItem> staleReadyPowerPlants = new();
		int eligiblePowerRescueCoverage;

		static int QueueIndexOnActor(ProductionQueue queue)
		{
			var index = 0;
			foreach (var candidate in queue.Actor.TraitsImplementing<ProductionQueue>())
			{
				if (ReferenceEquals(candidate, queue))
					return index;

				index++;
			}

			return -1;
		}

		Dictionary<PowerArbiter.ReadyQueueClockKey, int> ReadyPowerQueueClocksForSave()
		{
			var refreshedClocks = new Dictionary<PowerArbiter.ReadyQueueClockKey, int>();
			if (!PowerTargetArmed)
				return refreshedClocks;

			foreach (var category in Info.BuildingQueues.Concat(Info.DefenseQueues).Distinct())
				foreach (var queue in AIUtils.FindQueues(player, category).Distinct())
				{
					var queueIndex = QueueIndexOnActor(queue);
					if (queueIndex < 0)
						continue;

					var itemIndex = 0;
					foreach (var item in queue.AllQueued())
					{
						long netPower = 0;
						foreach (var power in item.ActorInfo.TraitInfos<PowerInfo>())
							if (power.EnabledByDefault)
								netPower += power.Amount;

						if (netPower > 0 && item.Done)
						{
							var key = new PowerArbiter.ReadyQueueClockKey(queue.Actor.ActorID, queueIndex, itemIndex, item.Item);
							int sinceTick;
							if (readyPowerPlantSinceTicks.TryGetValue(item, out var runtimeSinceTick))
								sinceTick = runtimeSinceTick;
							else if (readyPowerQueueItems.TryGetValue(key, out var previousItem) && !ReferenceEquals(previousItem, item))
								sinceTick = world.WorldTick;
							else if (!readyPowerQueueSinceTicks.TryGetValue(key, out sinceTick))
								sinceTick = world.WorldTick;

							refreshedClocks[key] = sinceTick;
						}

						itemIndex++;
					}
				}

			return refreshedClocks;
		}

		/// <summary>Whether a positive-output plant may start under the target, or rescue an immediate shortage when the caller can admit it now.</summary>
		public bool PowerPlantFitsTarget(ActorInfo plant, bool immediateShortageRescue = false)
		{
			if (plant == null)
				return false;

			// Without a power manager there is no supply target to enforce; preserve the legacy pick.
			if (PlayerPower == null)
				return true;
			if (PowerTargetArmed && powerTargetPlantIssuedThisBotTick)
				return false;
			if (HardFloorActive)
			{
				var power = PowerArbiter.PowerChange(plant);
				if (OpeningPowerMargin01MayBypassFirstPlant(OpeningPowerMargin01FirstPlant && Info.PowerTypes.Contains(plant.Name), hardFloorPlantIssued))
					return true;
				return HardFloorWantsPlant && !hardFloorPlantIssued && power.Supply > power.Demand
				&& HardFloorImproves(power, plant.Name);
			}

			long amount = 0;
			foreach (var power in plant.TraitInfos<PowerInfo>())
				if (power.EnabledByDefault)
					amount += power.Amount;

			return amount <= int.MaxValue && amount >= int.MinValue
				&& PowerAssessment.AdmitsPlant((int)amount, immediateShortageRescue, eligiblePowerRescueCoverage);
		}
		AblationLatch ablateRefPrefetchFresh; // REF-PREFETCH-FRESH
		public bool RefPrefetchFreshArmed => Info.RefPrefetchFresh && switchesActive && !ablateRefPrefetchFresh.Off(player, AblationIds.RefPrefetchFresh);
		AblationLatch ablateRefineryIntervalLadder; // REF-INTERVAL-LADDER
		public bool RefineryIntervalLadderArmed => Info.RefineryIntervalLadder && Info.RefineryEconomyGate && switchesActive && !ablateRefineryIntervalLadder.Off(player, AblationIds.RefineryIntervalLadder);

		/// <summary>The refinery interval this owner uses: the ladder value (2100 - 150 r) when the row is armed, else the flat Info value.</summary>
		public int RefineryMinIntervalEffective => RefineryIntervalLadderArmed
			? BotDifficultyLadder.Scale(Info.RefineryMinIntervalEasiest, Info.RefineryMinIntervalHardest, player, Info.RefineryMinIntervalUnranked)
			: Info.RefineryMinIntervalTicks;

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		public void TraceNoCancel(bool rowOn, string tag, int site, string item, Actor producer)
		{
#if CAMEO_DEV_LOGGING
			if (rowOn)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): {tag} site={site} item={item} producer={producer.ActorID} tick={world.WorldTick}");
#endif
		}
		AblationLatch ablateNoFoundation; // BUILD-ALL-B
		public bool NoFoundationArmed => Info.BbNoFoundation && switchesActive && !ablateNoFoundation.Off(player, AblationIds.BbNoFoundation);
		AblationLatch ablateQueueSplit; // QUEUE-SPLIT-01
		public bool QueueSplitArmed => Info.BbQueueSplit && switchesActive && !ablateQueueSplit.Off(player, AblationIds.BbQueueSplit);
		AblationLatch ablateRefineryAtS2; // REF-S2-01
		public bool RefineryAtS2Armed => Info.BbRefineryAtS2 && switchesActive && !ablateRefineryAtS2.Off(player, AblationIds.BbRefineryAtS2);
		// REF2-FIRST-01: one switch (Info.Ref2First), four rows. State shared by every queue manager of this module: the tick ref2 first became due (-1 = never) and whether the gate
		// has finished for good (ref2 reached, the stall release fired, or the bound ran out); Ref2StartableSince is the stall clock (-1 = ref2 not startable).
		AblationLatch ablateRef2Radar;
		AblationLatch ablateRef2Prod2;
		AblationLatch ablateRef2Floor;
		public bool Ref2RadarArmed => Info.Ref2First && switchesActive && !ablateRef2Radar.Off(player, AblationIds.Ref2BeforeRadar);
		public bool Ref2Prod2Armed => Info.Ref2First && switchesActive && !ablateRef2Prod2.Off(player, AblationIds.Ref2BeforeProd2);
		public bool Ref2FloorArmed => Info.Ref2First && switchesActive && !ablateRef2Floor.Off(player, AblationIds.Ref2Floor);
		AblationLatch ablateRef2Stall; // ref2_stall_release: the hold ends when ref2 is startable but no refinery starts within Ref2StallTicks
		public bool Ref2StallArmed => Info.Ref2First && switchesActive && !ablateRef2Stall.Off(player, AblationIds.Ref2StallRelease);
		public int Ref2DueSince = -1;
		public int Ref2StartableSince = -1;
		BaseBuilderQueueManagerCA ref2Sampler; // the one building manager that evaluates the stall clock (the clock has this single writer)
		bool ref2SamplerResolved;
		public bool Ref2Finished;
		AblationLatch ablateRef2StandClock; // ref2_stand_clock: off = the consecutive startable clock decides the stall release, as before
		public bool Ref2StandClockArmed => Info.Ref2StandClock && Ref2StallArmed && !ablateRef2StandClock.Off(player, AblationIds.Ref2StandClock);
		public bool Ref2StandSeen; // refinery 1 has stood once: DueSince restarted once (ref2_stand_clock)
		public int Ref2StallCounted; // counted stall ticks (ref2_stand_clock): never reset, paused while a sample does not count
		public int Ref2StallLastTick = -1;
		public bool Ref2StallLastCounting;
		public string Ref2StallVerdict = "";

		// REF-TIER-01: one switch (Info.RefTierFloor), two rows. The target is recomputed every RefTier.RecomputeTicks ticks from the COMPLETED own radar providers and tech-centre buildings (the two indexes exist
		// only while the switch is on in the yaml), so a lost tier drops it within that many ticks. Nothing here sells or cancels anything.
		AblationLatch ablateRefTier;
		AblationLatch ablateRefTierPersonality;
		public bool RefTierArmed => Info.RefTierFloor && switchesActive && !ablateRefTier.Off(player, AblationIds.RefTierFloor);
		bool RefTierPersonalityArmed => RefTierArmed && !ablateRefTierPersonality.Off(player, AblationIds.RefTierPersonality);
		int refTierTick = -1;
		int refTierValue;
		IBotCurrentPersonality refTierPersonality;
		bool refTierPersonalityResolved;
		BaseBuilderQueueManagerCA refTierObserver; // DEV only: the one building manager that writes the ref_tier record
		bool refTierObserverResolved;

		public bool RefTierRadarStanding => radarBuildings != null && AIUtils.CountActorByCommonName(radarBuildings) > 0;
		public bool RefTierTechStanding => techChainBuildings != null && AIUtils.CountActorByCommonName(techChainBuildings) > 0;

		/// <summary>The personality percent of the tier target: the prior table of the Info (the one seam the learned value replaces later).</summary>
		public int RefTierPersonalityPct(bool radarStanding)
		{
			if (!refTierPersonalityResolved)
			{
				refTierPersonality = player.PlayerActor.TraitsImplementing<IBotCurrentPersonality>().FirstOrDefault();
				refTierPersonalityResolved = true;
			}

			return RefTier.PersonalityPct(RefTierPersonalityArmed, refTierPersonality?.CurrentPersonality, radarStanding, Info.RefTierExpansionPct, Info.RefTierRushPreRadarPct);
		}

		// DEF-RATIO-PERS-01: the RATIO-2X factor of this bot's personality, in permille. The yaml values are the priors; the learned defence.ratio replaces
		// them once LA02 lands (hasLearned false until then). Switch off or ablated = 2000 for every personality.
		AblationLatch ablateDefRatioPersonality;
		IBotCurrentPersonality defRatioPersonality;
		bool defRatioPersonalityResolved;
		IBotDefenceLaneBudget[] defLaneBudgets;

		// DEF-RATIO-PERS-01 / audit A4: the world tick the first production building stood (-1 = none yet). The early-defence waiver's tick leg reads it.
		public int EarlyFirstProductionTick = -1;

		public int DefRatioPermille()
		{
			if (!defRatioPersonalityResolved)
			{
				defRatioPersonality = player.PlayerActor.TraitsImplementing<IBotCurrentPersonality>().FirstOrDefault();
				defRatioPersonalityResolved = true;
			}

			var armed = Info.DefRatioPersonality && !ablateDefRatioPersonality.Off(player, AblationIds.DefRatioPersonality);
			var prior = DefenceRatioPersonality.PriorFor(defRatioPersonality?.CurrentPersonality,
				Info.DefRatioRush, Info.DefRatioGuerrilla, Info.DefRatioSteamroller, Info.DefRatioExpansion, Info.DefRatioTech, Info.DefRatioTurtle);
			var factor = DefenceRatioPersonality.Resolve(armed, prior, false, 0);

			// DEF-LANES-01: remembered attack lanes raise the defence budget (a provider that is off returns 0 = the factor unchanged).
			defLaneBudgets ??= player.PlayerActor.TraitsImplementing<IBotDefenceLaneBudget>().ToArray();
			foreach (var b in defLaneBudgets)
				factor = DefenceLaneBudget.Apply(factor, b.ExtraDefencePermille);

			return factor;
		}

		public int RefTierTarget
		{
			get
			{
				// Recomputed every RefTier.RecomputeTicks ticks (the two index counts and the personality read are not free, and a tier changes on building time scales).
				var tick = world.WorldTick;
				if (refTierTick >= 0 && tick - refTierTick < RefTier.RecomputeTicks)
					return refTierValue;

				refTierTick = tick;
				var radar = RefTierRadarStanding;
				var refineryLaw = RefineryLawProvider();

				// REF-LEARN-01: the learned value replaces the BASE tier target only; the personality percent and the clamp stay on top of it.
				var tierBase = refineryLaw != null && refineryLaw.RefineryLearnActive
					? refineryLaw.RefineryLearnTierBase(RefTierTechStanding ? 3 : radar ? 2 : 1)
					: RefTier.BaseTarget(Info.RefTierEarlyTarget, Info.RefTierRadarStep, Info.RefTierTechStep, radar, RefTierTechStanding);
				refTierValue = RefTier.Target(tierBase, RefTierPersonalityPct(radar));
				return refTierValue;
			}
		}

		// DEV only (compiled out of a release build with its call): the first building manager writes the ref_tier record, spaced and deduped by its observer.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefTierObserveDev()
		{
			if (!RefTierArmed)
				return;

			if (!refTierObserverResolved)
			{
				refTierObserverResolved = true;
				foreach (var builder in builders)
					if (builder != null && Info.BuildingQueues.Contains(builder.Category))
					{
						refTierObserver = builder;
						break;
					}
			}

			refTierObserver?.RefTierObserve();
		}
		AblationLatch ablateMbEssentials; // MODE-BIAS-01
		public bool MbEssentialsArmed => Info.MbEssentials && switchesActive && !ablateMbEssentials.Off(player, AblationIds.MbEssentials);
		AblationLatch ablateMbTechChain; // MODE-BIAS-01
		public bool MbTechChainArmed => Info.MbTechChain && switchesActive && !ablateMbTechChain.Off(player, AblationIds.MbTechChain);
		AblationLatch ablateMbAntiRush; // MODE-BIAS-01
		public bool MbAntiRushArmed => Info.MbAntiRush && switchesActive && !ablateMbAntiRush.Off(player, AblationIds.MbAntiRush);
		AblationLatch ablateMbOpening; // MODE-BIAS-01
		public bool MbOpeningArmed => Info.MbOpening && switchesActive && !ablateMbOpening.Off(player, AblationIds.MbOpening);
		// MODE-BIAS-01: the per-player strengths of the profiles (and the cap), read by the planner only through this table. Initialised from the Info on first use.
		ModeBiasParams modeBiasValues;
		public ModeBiasParams ModeBiasValues => modeBiasValues ??= new ModeBiasParams(Info.MbEssentialsStrength, Info.MbTechChainStrength, Info.MbAntiRushStrength, Info.MbOpeningStrength, Info.MbStrengthCap);
		// BUILD-ALL-B: whether a type is a terrain foundation, by name, filled on first sight (the traits never change in a game).
		public readonly Dictionary<string, bool> FoundationTypes = new(StringComparer.Ordinal);
		// CAPTURE-TECH-01: provided tokens and gates of every building type, no faction filter; built once on the first S5 sweep with the switch on. Null until then.
		public CaptureUnlockMapsCA CaptureUnlockMaps;
		public bool AntiRushSetArmed => Info.BbAntiRushSet && switchesActive && !ablateAntiRushSet.Off(player, AblationIds.BbAntiRushSet);
		public bool ExtraDefenceArmed => Info.BbExtraDefence && switchesActive && !ablateExtraDefence.Off(player, AblationIds.BbExtraDefence);
		public bool CoverCapOn => Info.DefenceCoverCap && switchesActive && DefenceCapArmed;
		public bool CreepCrawlOn => Info.ZergCreepCrawl && switchesActive;
		public bool ColonyAirOpen(string candidate) =>
			builders.FirstOrDefault(b => b != null && Info.DefenseQueues.Contains(b.Category))?.ColonyAirOpen(candidate) == true;
		internal ActorInfo WaitingCoverLoad;
		internal uint WaitingCoverAsset;
		internal int WaitingCoverTick;

		public bool DefenceCapArmed => Info.DefenceCapBase >= 0 && switchesActive && !ablateDefenceCap.Off(player, AblationIds.Af2DefenceCap);
		public bool NoSpaceBanArmed => Info.NoSpaceBan && switchesActive;
		public bool LatchScopeArmed => Info.LatchScope && switchesActive;
		internal bool DefencePrereqOn => Info.DefencePrereqFirst && switchesActive;
		public bool PerfBbLaneBArmed => Info.PerfBbLaneB && switchesActive;

		public bool PlaceAnywhereArmed => Info.PlaceAnywhere && switchesActive;
		public bool PlaceGapArmed => Info.PlaceGap && switchesActive;
		public bool PerfSweepMemoArmed => Info.PerfSweepMemo && switchesActive;
		internal bool PlacementScanNarrowArmed => Info.PlacementScanNarrow && switchesActive;
		public bool OneScanPerTickArmed => Info.OneScanPerTick && switchesActive;
		internal bool PaceOn => Info.ReadySearchPace && OneScanPerTickArmed && ReadyWatchdogArmed;
		public bool PlaceAnywhereFullDomainArmed => Info.PlaceAnywhereFullDomain && switchesActive;
		public bool RefineryGapDeadlineArmed => Info.RefineryGapDeadline && switchesActive;

		// Legacy cap. A link identity and an elapsed timeout provide no exclusive reach proof.
		// an episode is the run of calls in which the planner's wanted link stays the same non-null name. Inside an episode at most
		// CrawlPowerExemptCap plants of that name are started (owned plus queued, counted from the episode's first count), and only when none
		// of that name is queued or in production. The episode state is in memory only: a save or load starts a new episode (documented reset).
		const int CrawlPowerExemptCap = 5;
		AblationLatch ablateCrawlPowerExempt;
		string crawlPowerEpisodeLink;
		int crawlPowerEpisodeBase;

		public bool CrawlPowerExemptOn => Info.CrawlPowerExempt && switchesActive && !ablateCrawlPowerExempt.Off(player, AblationIds.CrawlPowerExempt);

		public bool CrawlPowerExemptAdmits(ActorInfo plant)
		{
			if (plant == null || !CrawlPowerExemptOn)
				return false;

			// No current planner receipt proves unique additional reach and refinery priority.
			if (HardFloorActive)
				return false;

			// Same-pass latch: another producer in this tick already issued a plant past the target; one exempt start per pass.
			if (powerTargetPlantIssuedThisBotTick)
				return false;

			// CRAWL-FRONT-01 F1: with crawl_link_need on, a plant is only the link when it fits the power target, so the exemption stands down (mandatory power is another path).
			// Exit: the link the none-bound exit published (no filler for crawl.pause_bound_ticks) is admitted by the exemption below, with its usual cap.
			if (RefineryLawProvider()?.CrawlLinkNeed == true && RefineryLawProvider()?.CrawlLinkNoneBound != true)
				return false;

			var want = RefineryLawProvider()?.WantedLinkBuilding;
			if (want == null)
			{
				crawlPowerEpisodeLink = null;
				return false;
			}

			if (want != plant.Name)
				return false;

			var owned = world.ActorsHavingTrait<Building>().Count(a => a.Owner == player && !a.IsDead && a.Info.Name == plant.Name);
			var queued = world.ActorsWithTrait<ProductionQueue>().Where(q => q.Actor.Owner == player)
				.Sum(q => q.Trait.AllQueued().Count(i => i.Item == plant.Name));
			if (crawlPowerEpisodeLink != want)
			{
				crawlPowerEpisodeLink = want;
				crawlPowerEpisodeBase = owned + queued;
			}

			var admitted = queued == 0 && owned + queued - crawlPowerEpisodeBase < CrawlPowerExemptCap;
#if CAMEO_DEV_LOGGING
			AIUtils.BotDebug($"{player} crawl_power_exempt {plant.Name}: admitted={admitted} started={owned + queued - crawlPowerEpisodeBase}/{CrawlPowerExemptCap} queued={queued} supply={ProjectedPowerSupply} target={ProjectedPowerTarget} hops_left=unknown");
#endif
			return admitted;
		}
		public bool QueueBusyArmed => Info.QueueBusy && switchesActive;
		public bool QueueBusyNeedRankArmed => Info.QueueBusyNeedRank && switchesActive;
		public bool ProdCapArmed => Info.ProdCap && switchesActive;
		public bool RichBankArmed => Info.RichBankProduction && switchesActive;
		internal bool ProducerLostFirstArmed => Info.ProducerLostFirst && switchesActive;
		public bool EconStateArmed => Info.EconState && switchesActive;
		public bool EconHeadroomArmed => Info.EconHeadroom && switchesActive;
		public bool EconGrowthKeepOpenArmed => Info.EconGrowthKeepOpen && switchesActive;
		public bool RichBankBeforeTechArmed => Info.RichBankBeforeTech && switchesActive;
		public bool BqOrderArmed => Info.BqOrder && switchesActive;
		public bool PassiveRankArmed => Info.PassiveRank && switchesActive;
		public bool DepotBehindFrontArmed => Info.DepotBehindFront && switchesActive;
		public bool ClearPlanMoveOffArmed => Info.ClearPlanMoveOff && switchesActive;
		public bool DefenceQueueFirstCopiesArmed => Info.DefenceQueueFirstCopies && switchesActive;
		public bool RollBuildableArmed => Info.RollBuildable && switchesActive;
		public bool AaFirstArmed => Info.AaFirst && switchesActive;
		public bool AaSeenAirArmed => Info.AaSeenAir && AaFirstArmed;
		public bool RefLossCancelArmed => Info.RefLossCancel && switchesActive;

		/// <summary>PROD-FIX-01: the one economy state machine of this bot, shared by its queue managers (BaseBuilderQueueManagerCA.EconState01.cs). Not saved.</summary>
		public readonly EconStateMachine EconMachine = new();

		/// <summary>BQ-ORDER-01: the crawl-link hold of this bot (BaseBuilderQueueManagerCA.BqOrder01.cs). Not saved.</summary>
		public readonly BqOrderMachine BqOrderMachine = new();
		public bool PaygoDefenceQueueArmed => Info.PaygoDefenceQueue && switchesActive;
		public bool McvStartArmed => Info.McvStart && switchesActive;
		public bool McvNeedsEarlyArmed => Info.McvNeedsEarly && switchesActive;
		public bool RefinerySafetyAllClaimsArmed => Info.RefinerySafetyAllClaims && switchesActive;
		public bool RefineryEconomyGateArmed => Info.RefineryEconomyGate && switchesActive;

		// REF-FIELD-02 (row rf_economy_gate): shared by every queue manager of this module. The tick the refinery count (owned + in production)
		// last rose, the count it rose to, and the tick a pending first copy first made the refinery pick yield (-1 = none).
		public int RefineryGateLastRiseTick = -1;
		public int RefineryGateLastCount;
		public int RefineryGateYieldSince = -1;

		// REF-FIELD-02 c2: the tick the first own refinery stood (-1 = not yet), and whether a vehicle factory type used up its placement budget.
		public int RefineryGateFirstStoodTick = -1;
		public bool RefineryGateFactoryPlacementFailed;

		/// <summary>REF-FIELD-02: own refineries standing plus in production.</summary>
		public int RefineryCountWithQueued()
		{
			var n = AIUtils.CountActorByCommonName(RefineryBuildings);
			if (BuildingsBeingProduced != null)
				foreach (var r in Info.RefineryTypes)
					if (BuildingsBeingProduced.TryGetValue(r, out var q))
						n += q;

			return n;
		}

		// ECON-LOWCASH-01: this temporary price floor belongs only to the configured building queues.
		public bool EconLowCashFirstRefineryApplies(ProductionQueue queue) =>
			queue != null && EconLowCashFirstRefineryArmed && Info.BuildingQueues.Contains(queue.Info.Type);

		public int? FirstRefineryReserveCost()
		{
			if (!EconLowCashFirstRefineryArmed || Info.RefineryTypes.Count == 0 || HasQueuedRefinery() || RefineryCountWithQueued() > 0)
				return null;

			var lowestCost = int.MaxValue;
			foreach (var category in Info.BuildingQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					foreach (var refinery in queue.BuildableItems())
						if (Info.RefineryTypes.Contains(refinery.Name))
							lowestCost = Math.Min(lowestCost, Math.Max(0, ProductionCost(queue, refinery)));

			return lowestCost == int.MaxValue ? null : lowestCost;
		}

		public bool FirstRefineryPowerFloorExempt(ProductionQueue queue, ActorInfo item, int bank) =>
			EconLowCashFirstRefineryApplies(queue) && item != null && BaseBuilderQueueEvalCA.FirstRefineryPowerFloorExempt(
				HasQueuedRefinery() || RefineryCountWithQueued() > 0, Info.RefineryTypes.Contains(item.Name), bank, ProductionCost(queue, item));

		public bool FirstRefinerySpendAllowed(ProductionQueue queue, string itemName, int bank, int cost)
		{
			if (!EconLowCashFirstRefineryApplies(queue) || Info.RefineryTypes.Contains(itemName) || HasQueuedRefinery() || RefineryCountWithQueued() > 0)
				return true;

			var reserve = FirstRefineryReserveCost();
			return !reserve.HasValue || BaseBuilderQueueEvalCA.FirstRefinerySpendAllowed(false, false, bank, cost, reserve.Value);
		}

		/// <summary>REF-FIELD-02: an own vehicle factory stands or one is in production.</summary>
		public bool VehicleFactoryOwnedOrQueued()
		{
			if (AIUtils.CountActorByCommonName(factoryBuildings) > 0)
				return true;

			if (BuildingsBeingProduced != null)
				foreach (var f in Info.VehiclesFactoryTypes)
					if (BuildingsBeingProduced.TryGetValue(f, out var q) && q > 0)
						return true;

			return false;
		}

		readonly List<RefineryFieldGateCA.YardState> yardStates = [];
		long mainYardId = -1; // REF-YARD-01: the first live yard ever seen, remembered so it stays the main yard after it is lost

		// REF-FIELD-02 / REF-YARD-01: every live own construction yard with whether an own refinery stands within RefineryYardRadiusCells of it (reused list, no allocation per call).
		List<RefineryFieldGateCA.YardState> YardStates()
		{
			var r2 = (long)Info.RefineryYardRadiusCells * Info.RefineryYardRadiusCells;
			yardStates.Clear();
			foreach (var yard in ConstructionYardBuildings.Actors)
			{
				if (yard.IsDead || !yard.IsInWorld)
					continue;

				var served = false;
				foreach (var refinery in RefineryBuildings.Actors)
				{
					if (!refinery.IsDead && refinery.IsInWorld && (refinery.Location - yard.Location).LengthSquared <= r2)
					{
						served = true;
						break;
					}
				}

				yardStates.Add(new RefineryFieldGateCA.YardState(yard.ActorID, served));
			}

			mainYardId = RefineryFieldGateCA.MainYardId(yardStates, mainYardId);
			return yardStates;
		}

		/// <summary>REF-FIELD-02 / REF-YARD-01 (the economy rung): a yard stands with no own refinery within RefineryYardRadiusCells and its refinery is next, skipping the gate. Row ref_yard_fix on = an EXPANSION yard only; off = any yard (the old rule).</summary>
		public bool YardBypassesEconomyGate() => RefYardFixArmed ? RefineryFieldGateCA.ExpansionYardUnserved(YardStates(), mainYardId) : RefineryFieldGateCA.AnyYardUnserved(YardStates());

		/// <summary>REF-FIELD-02 / REF-YARD-01 (S2): a yard wants its refinery now. Row on = any unserved yard while no own refinery stands, afterwards only an expansion yard; off = any unserved yard (the old rule).</summary>
		public bool YardWantsFirstRefinery() => RefYardFixArmed ? RefineryFieldGateCA.YardWantsFirstRefinery(YardStates(), mainYardId, AIUtils.CountActorByCommonName(RefineryBuildings)) : RefineryFieldGateCA.AnyYardUnserved(YardStates());

		// E1 observational slice (lead-accepted, observational ONLY): the switch-gated commitment
		// ledger. Never read by any admission decision — recording and verdict logging only.
		// Null until the first pass while observing; the lazy holder keeps off-state allocation-free.
		StorageAdmissionObservation storageObservation;
		internal bool StorageAdmissionObserving => Info.StorageAdmissionObservational && switchesActive;
		internal StorageAdmissionObservation StorageObservation => storageObservation ??= new StorageAdmissionObservation(player);

		// Per-sweep reconcile — flag-gated on the module so the call site stays unconditional-cheap.
		internal void StorageObservationReconcile()
		{
			if (StorageAdmissionObserving)
				storageObservation?.ReconcilePass();
		}

		public int ScalingCashBar => BotDifficultyLadder.Scale(Info.ProductionScalingCashEasy, Info.ProductionScalingCashHard, player, Info.ProductionScalingCashHard);
		public int ScalingPersistBar => BotDifficultyLadder.Scale(Info.ProductionScalingPersistEasy, Info.ProductionScalingPersistHard, player, Info.ProductionScalingPersistHard);
		public int ScalingSpareBar => BotDifficultyLadder.Scale(Info.ProductionScalingSpareEasy, Info.ProductionScalingSpareHard, player, Info.ProductionScalingSpareHard);

		// BZ: ticks the bank has held above ScalingCashBar — fed by UpdateProductionScaling (BotTick).
		int scalingCashHeldTicks;
		public int ScalingCashHeldTicks => scalingCashHeldTicks;

		// BZ: net income per tick (earned minus spent over the same window as projectedIncomePerTick).
		public long ScalingNetIncomePerTick => projectedIncomePerTick - projectedSpentPerTick;

		// EXP-FOLLOWUP-01 (c): the measured gross income per tick (0 = not measured yet), for the P1 refinery's low-cash ETA.
		public int ProjectedIncomePerTick => projectedIncomePerTick;

		// BZ: the unit-production queue types this module's ProductionTypes buildings provide
		// (derived from the ruleset, sorted for a deterministic starved pick).
		string[] productionQueueTypes;
		public IReadOnlyList<string> ProductionQueueTypes => productionQueueTypes ??= Info.ProductionTypes
			.SelectMany(n => world.Map.Rules.Actors.TryGetValue(n, out var ai)
				? ai.TraitInfos<ProductionQueueInfo>().Select(q => q.Type)
				: Enumerable.Empty<string>())
			.Where(t => t != null)
			.Distinct()
			.OrderBy(t => t, StringComparer.Ordinal)
			.ToArray();

		// ECON-A-FIX (R5): ticks an issued production order may take to land in the producer's queue —
		// the same grace VerifyDemandBinding gives a bound item before it counts as never-queued.
		const int OrderGraceTicks = 30;

		// ECON-A-FIX (R4): cells of slack around the committed deploy cell that still count as "aiming
		// there" — Move re-maps a blocked target cell by up to its ~10-cell nearest-moveable search, so
		// the committed destination can legitimately drift a little from the posted ConyardLoc.
		const int ExpansionJourneySlackCells = 12;

		// ECON-A-FIX (R5): every StartProduction order this module's queues issued, keyed by producer —
		// an order lands in the queue a tick or two after issue, and the (producer, item-name)
		// exclusivity contract must see it while it is still in flight. Entries age out after
		// OrderGraceTicks (VerifyDemandBinding's window).
		readonly Dictionary<uint, List<(string Item, int Tick)>> producerOrdersInFlight = new();

		/// <summary>Record a just-issued StartProduction order so later picks see it before it lands.</summary>
		public void RecordProducerOrder(Actor producer, string item)
		{
			if (PowerTargetArmed && Info.PowerTypes.Contains(item))
				powerTargetPlantIssuedThisBotTick = true;

			var now = world.WorldTick;
			if (!producerOrdersInFlight.TryGetValue(producer.ActorID, out var log))
				producerOrdersInFlight[producer.ActorID] = log = new List<(string Item, int Tick)>(2);

			log.RemoveAll(e => now - e.Tick > OrderGraceTicks);
			log.Add((item, now));
		}

		/// <summary>
		/// ECON-A-FIX (R5): the producer holds this item name — already queued on any of its queues, or
		/// ordered by us within the order-latency grace window (still in flight). CancelProduction
		/// resolves the LAST same-name item on a queue, so a demand binding is exclusive to exactly
		/// this absence: a same-name duplicate would refund or free the wrong item.
		/// </summary>
		public bool ProducerHoldsItem(Actor producer, string item, int now)
		{
			if (producer == null || producer.Disposed || producer.IsDead)
				return false;

			if (producer.TraitsImplementing<ProductionQueue>().Any(q => q.AllQueued().Any(i => i.Item == item)))
				return true;

			return HasPendingProducerOrder(producer, now, name => name == item);
		}

		public bool HasPendingProducerOrder(Actor producer, int now, Func<string, bool> matches)
		{
			return producerOrdersInFlight.TryGetValue(producer.ActorID, out var log)
				&& log.Any(e => now - e.Tick <= OrderGraceTicks && matches(e.Item));
		}

		// A negative result is only valid after inspecting the whole existing log.
		// Exhaustion is conservative for optional spending; never an admission receipt.
		public bool HasPendingProducerOrderOrCensusDeferred(Actor producer, int now, Func<string, bool> matches, Func<bool> takeWork)
		{
			if (!producerOrdersInFlight.TryGetValue(producer.ActorID, out var log))
				return false;

			// Orders are appended in world-tick order. Once the newest remaining
			// record is expired, older records cannot protect an obligation.
			for (var i = log.Count - 1; i >= 0; i--)
			{
				if (!takeWork())
					return true;

				var entry = log[i];
				if ((long)now - entry.Tick > OrderGraceTicks)
					break;

				if (matches(entry.Item))
					return true;
			}

			return false;
		}

		/// <summary>
		/// ECON-A-FIX (R6): the anchor this demand's refinery would claim — evaluated as if the committed
		/// yard's footprint already stood, so an outpost beyond today's frontier can still reserve (the
		/// reach-only quota must not gate the field its own yard will open). Cached per tick: every
		/// queue manager asks the same question of the same demand.
		/// </summary>
		public RefineryAnchorClaim? DemandClaimFor(ExpansionDemand demand)
		{
			var law = RefineryLawProvider();
			if (law == null || demand == null)
				return null;

			var now = world.WorldTick;
			if (demand.ClaimCacheTick == now)
				return demand.CachedClaim;

			demand.ClaimCacheTick = now;
			return demand.CachedClaim = law.DemandRefineryClaim(demand.ConyardLoc, demand.YardFootprint);
		}

		/// <summary>
		/// ECON-A-FIX (R6): the footprint the traveller leaves behind when it deploys — the committed
		/// yard's BuildingInfo tiles around the deploy cell. An MCV's yard type resolves through its
		/// Transforms trait (the same enabled-transform resolver the MCV manager uses); a relocating
		/// conyard contributes its own.
		/// </summary>
		IReadOnlyCollection<CPos> DeployFootprint(Actor expandActor, CPos loc)
		{
			var info = expandActor.Info;
			if (info.TraitInfoOrDefault<BuildingInfo>() == null)
			{
				var transform = expandActor.TraitsImplementing<Transforms>()
					.FirstOrDefault(t => !t.IsTraitDisabled && !t.IsTraitPaused);
				if (transform == null || !world.Map.Rules.Actors.TryGetValue(transform.Info.IntoActor, out var yard))
					return new[] { loc };

				return ProjectedYardTiles(yard.TraitInfoOrDefault<BuildingInfo>(), loc, transform.Info.Offset);
			}

			return ProjectedYardTiles(info.TraitInfoOrDefault<BuildingInfo>(), loc);
		}

		internal static IReadOnlyCollection<CPos> ProjectedYardTiles(BuildingInfo building, CPos moveCell, CVec offset = default)
		{
			return building != null ? building.Tiles(moveCell + offset).ToList() : (IReadOnlyCollection<CPos>)new[] { moveCell };
		}

		// ECON-A: projected income — the sliding window over Earned (deliveries only; integers).
		int incomeWindowStartTick = -1;
		int incomeWindowStartEarned;
		int projectedIncomePerTick;

		// BZ_production_scaling: the matching spend window for the net-surplus signal.
		int incomeWindowStartSpent;
		int projectedSpentPerTick;

		readonly Stack<TraitPair<RallyPoint>> rallyPoints = [];
		BotPeriod assignRallyPoints; // STAGGER-06 B001 F1 K=max(2,Interval)
		BotPeriod checkBestResourceLocation; // STAGGER-06 B003 F1

		BotPeriod sellRefinery; // STAGGER-06 B007 F1
		bool firstTick = true;
		bool openingBarracksPriorityCompleted;
		bool openingStartingCashCaptured;
		bool openingBarracksCostCommitted;
		bool openingRefineryCostCommitted;
		int openingStartingCash;
		int openingPowerCommittedCost;
		int openingBarracksCommittedCost;
		int openingRefineryCommittedCost;
		int openingDefenseCommittedCost;

		readonly BaseBuilderQueueManagerCA[] builders;

		/// <summary>MCV-DELAY-01: the BuildingDelays test of one name, the queue's own test. Every queue manager shares Info and the modifier, so the first one answers. A paygo MCV request reads it.</summary>
		public bool BuildingDelayRunning(string name)
		{
			var manager = builders?.FirstOrDefault(m => m != null);
			return manager != null && manager.BuildingDelayRunning(name);
		}
#if CAMEO_DEV_LOGGING
		internal int BuildingDelayDeadlineForLog(string name) =>
			builders?.FirstOrDefault(m => m != null)?.BuildingDelayDeadlineForLog(name) ?? -1;
#endif

		// REFSCAN D-5: the site-first refinery search (TREATMENT); inert while the law provider does not enable it.
		RefinerySiteSearch refinerySearch;
		int currentBuilderIndex = 0;

		public readonly ActorIndex.OwnerAndNamesAndTrait<RefineryInfo> RefineryBuildings;
		readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> powerBuildings;
		public readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> ConstructionYardBuildings;
		readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> barracksBuildings;
		readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> factoryBuildings;
		public readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> ProductionBuildings;
		readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> radarBuildings; // REF-TIER-01: null unless Info.RefTierFloor
		readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> techChainBuildings; // REF-TIER-01: null unless Info.RefTierFloor

		// RATIO-2X-01: the per-player 2x tracker (the 3-tick start record and the first-copy ledger), shared by every queue manager so a
		// sibling queue cannot pass the same old measure. Pure state, no world access (MobileStaticRatioCA).
		public readonly MobileStaticRatioCA StaticRatio = new();

		BotLimits botLimits;
		int queueSweepDisabledFromTick = -1;
		int lastBotTick = -1;
		int refineryLimit;
		IBotScaleTargets[] scaleTargets;
		IBotBuildOrderKnobs[] buildOrderKnobs;

		public PowerManager PlayerPower { get; private set; }
		public int ExcessPower { get; private set; }
		/// <summary>POWER-OVERBUILD-01: live supply plus every own queued building's enabled PowerInfo amount, independent of start caller.</summary>
		public int ProjectedPowerSupply { get; private set; }
		/// <summary>POWER-OVERBUILD-01: live drain plus every own queued building's enabled negative PowerInfo amount.</summary>
		public int ProjectedPowerDemand { get; private set; }
		/// <summary>POWER-OVERBUILD-01: projected supply less projected demand. Crawl links are included as ordinary queued buildings.</summary>
		public int ProjectedExcessPower => ProjectedPowerSupply - ProjectedPowerDemand;

		// CONSOLIDATE-03 P4: the power of the plants in production (the part of ExcessPower added by the queue loop), read by PowerArbiter.Effective when the rows are armed.
		public int InFlightPower { get; private set; }
		int powerTargetFactorPermille;
		int powerTargetMargin;
		IBotLearnedKnobs powerTargetKnobs;
		bool powerTargetKnobsResolved;
		readonly HashSet<ProductionQueue> projectedPowerQueues = new();

		// BOT-DECISION-LOG-01 WP2: the crawl as a decision-log source. Observation only; every hook returns at once while the sink is off.
		public CrawlDecisionLog CrawlLog { get; }

#if CAMEO_DEV_LOGGING
		/// <summary>CRAWL-FIX-E X5 (crawl_refinery_follow, DEV only): the stage and tick of the last pipeline start of a building queue of this module (-1 = none yet). Log data, read by the planner's follow row.</summary>
		public BaseBuildStage LastBuildingPickStage { get; internal set; }
		public int LastBuildingPickTick { get; internal set; } = -1;
#endif

		public BaseBuilderBotModuleCA(Actor self, BaseBuilderBotModuleCAInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			repairDepots = RepairDepotsAtLoad(world.Map.Rules);
			TechBuildings = TechBuildIndex.AtLoad(world.Map.Rules);
			if (info.PowerBeforeDrain01A)
				PowerBeforeRank = PowerBeforeDrain01ARank.AtLoad(world.Map.Rules);
			HardFloorPowerTypes = info.PowerTargetGuard ? PowerSourcesAtLoad(world.Map.Rules) : FrozenSet<string>.Empty;
#if CAMEO_DEV_LOGGING
			if (info.PowerBeforeDrain01A)
				PowerBeforeDrain01ARank.LogLimits(world, world.Map.Rules);
			if (Info.BbSpikeProbe && Game.IsHost && world.Type == WorldType.Regular)
				bbSpikeProbe = new BbSpikeVisitProbe(world.LobbyInfo.GlobalSettings.GameUid, player.ClientIndex, self.ActorID);
#endif
			CrawlLog = new CrawlDecisionLog(this, world, player, world.WorldActor.TraitOrDefault<CameoLogHub>());
			builders = new BaseBuilderQueueManagerCA[info.BuildingQueues.Count + info.DefenseQueues.Count];
			RefineryBuildings = new ActorIndex.OwnerAndNamesAndTrait<RefineryInfo>(world, info.RefineryTypes, player);
			powerBuildings = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(world, info.PowerTypes, player);
			ConstructionYardBuildings = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(world, info.ConstructionYardTypes, player);
			barracksBuildings = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(world, info.BarracksTypes, player);
			factoryBuildings = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(world, info.VehiclesFactoryTypes, player);
			ProductionBuildings = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(world, info.ProductionTypes, player);
			if (info.RefTierFloor)
			{
				// REF-TIER-01: the radar providers of the ruleset (the same trait test as the opening order's radar role) and the tech-centre types, as indexes of the own completed buildings.
				radarBuildings = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(world,
					world.Map.Rules.Actors.Values.Where(a => a.HasTraitInfo<BuildingInfo>() && BaseBuilderQueueManagerCA.IsRadarProvider(a)).Select(a => a.Name).ToFrozenSet(), player);
				techChainBuildings = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(world, info.TechChainTypes, player);
			}
			switchesActive = info.SwitchCondition == null;
		}

		public override IEnumerable<VariableObserver> GetVariableObservers()
		{
			foreach (var observer in base.GetVariableObservers())
				yield return observer;

			if (Info.SwitchCondition != null)
				yield return new VariableObserver(SwitchConditionChanged, Info.SwitchCondition.Variables);
		}

		void SwitchConditionChanged(Actor self, IReadOnlyDictionary<string, int> conditions)
		{
			var active = Info.SwitchCondition.Evaluate(conditions);
			if (active != switchesActive)
			{
				hardFloorCensusTick = -1;
				hardFloorRefineryToken = -1;
			}

			switchesActive = active;
		}

		// Use for proactive targeting.
		public bool IsEnemyGroundUnit(Actor a)
		{
			if (a == null || a.IsDead || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || a.Info.HasTraitInfo<HuskInfo>() || a.Info.HasTraitInfo<AircraftInfo>() || a.Info.HasTraitInfo<CarrierSlaveInfo>())
				return false;

			if (SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
				return false;

			var targetTypes = a.GetEnabledTargetTypes();
			return !targetTypes.IsEmpty && !targetTypes.Overlaps(Info.IgnoredUnitTargetTypes);
		}

		public bool IsAllyGroundUnit(Actor a)
		{
			if (a == null || a.IsDead || player.RelationshipWith(a.Owner) != PlayerRelationship.Ally || a.Info.HasTraitInfo<HuskInfo>() || a.Info.HasTraitInfo<AircraftInfo>() || a.Info.HasTraitInfo<CarrierSlaveInfo>())
				return false;

			var targetTypes = a.GetEnabledTargetTypes();
			return !targetTypes.IsEmpty && !targetTypes.Overlaps(Info.IgnoredUnitTargetTypes);
		}

		/// <summary>FRAGILE-TEMPLATE-01: the one fragile test the bot asks (BotFragile marker OR the transitional hand list), and DOCTRINE-FINISH-01's only tier producer.</summary>
		public bool IsFragileType(string actorName) =>
			!ManagedBunkerType(actorName) && (FragileNames.Contains(actorName) || IsTierProducerRear(actorName));

		/// <summary>FRAGILE-TEMPLATE-01: the fragile name set (marker OR hand list) for the front/back planner.</summary>
		public IReadOnlySet<string> FragileNames => BunkerCrewProvider?.OwnsBunkers == true ? FragileWithoutBunkers() : fragileNames;

		// Keyed by the paid item across lanes, changing offers and domain rebuilds.
		sealed class CrawlReadyStamp
		{
			public int Tick;
			public bool Restarted;
		}

		readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProductionItem, CrawlReadyStamp> crawlReady = new();

		internal int CrawlReadyAt(ProductionItem item)
		{
			if (!crawlReady.TryGetValue(item, out var stamp))
			{
				stamp = new CrawlReadyStamp { Tick = world.WorldTick };
				crawlReady.Add(item, stamp);
			}

			return stamp.Tick;
		}

		// One timestamp per own destroyed origin, bounded by the map. A sale or capture is not a death.
		readonly Dictionary<CPos, int> crawlLossAt = [];
		internal CPos CrawlHome => initialBaseCenter;

		internal bool RecentCrawlLoss(CPos cell, int memory) =>
			crawlLossAt.TryGetValue(cell, out var tick) && (long)world.WorldTick - tick <= memory;

		void ObserveCrawlRemoval(Actor actor)
		{
#if CAMEO_DEV_LOGGING
			if (learnPower?.Active == true && actor.Owner == player && actor.Info.HasTraitInfo<BuildingInfo>())
				learnPower.Cancel(world.WorldTick);
#endif
			if (actor.Owner == player && actor.IsDead && actor.Info.HasTraitInfo<BuildingInfo>())
				crawlLossAt[actor.Location] = world.WorldTick;
		}

		protected override void Created(Actor self)
		{
			self.World.ActorRemoved += ObserveCrawlRemoval;
			PlayerPower = self.Owner.PlayerActor.TraitOrDefault<PowerManager>();
			powerTargetFactorPermille = Math.Clamp(Info.PowerTargetFactorPermille, PowerArbiter.MinFactorPermille, int.MaxValue);
			powerTargetMargin = Math.Max(0, Info.PowerTargetMargin);
			ProjectedPowerSupply = PlayerPower?.PowerProvided ?? 0;
			ProjectedPowerDemand = PlayerPower?.PowerDrained ?? 0;
			PowerAssessment = PowerArbiter.Assess(ProjectedPowerSupply, ProjectedPowerDemand, powerTargetFactorPermille, powerTargetMargin,
				ProjectedPowerSupply, ProjectedPowerDemand);
			playerResources = self.Owner.PlayerActor.Trait<PlayerResources>();
			resourceLayer = self.World.WorldActor.TraitOrDefault<IResourceLayer>();
			_ = ablateFogResourceSites.Off(player, AblationIds.FogResourceSites); // LATCH-LOAD-01
			if (Info.FogResourceSites && resourceLayer != null)
				resourceLayer = new FogResourceLayer(resourceLayer, player, () => FogResourceSitesOn); // 8b: every reader of this field sees the team's ore view while the row is armed
			pathFinder = self.World.WorldActor.TraitOrDefault<IPathFinder>();
			positionsUpdatedModules = self.Owner.PlayerActor.TraitsImplementing<IBotPositionsUpdated>().ToArray();
			BaseExpansionModules = self.Owner.PlayerActor.TraitsImplementing<IBotBaseExpansion>().ToArray();

			// FRAGILE-TEMPLATE-01: fragile = the BotFragile marker set (templates and special cases), read once from the ruleset.
			var rulesActors = self.World.Map.Rules.Actors;
			var markedFragile = rulesActors.Where(a => BotFragileRule.IsFragile(a.Value)).Select(a => a.Key).ToFrozenSet();
			fragileNames = markedFragile;
			TierDoctrineCreated(self);
			TechManagers = self.Owner.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().ToArray();
#if CAMEO_DEV_LOGGING
			if (player.IsBot && CameoTelemetry.Enabled(world))
				Log.Write("debug", TechBuildings.LoadRow(player, world.Map.Rules));

			// FRAGILE-TEMPLATE-01: DEV dump of the marker list (the fragile set itself).
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({self.Owner.ClientIndex}): FRAGILE-MARKER-LIST count={markedFragile.Count} [{string.Join(",", markedFragile.OrderBy(n => n, StringComparer.Ordinal))}]");
#endif

			var i = 0;

			// S2 F3: a category listed in both BuildingQueues and DefenseQueues (BuildingAddons) gets two
			// managers over one queue. The first-created one owns the observation state and the later
			// one borrows it, so each queue item is observed and emitted once. Observation only: both
			// still tick and decide exactly as before.
			var slotCategories = new List<string>(builders.Length);
			BaseBuilderQueueManagerCA CreateManager(string category)
			{
				var ownerSlot = BaseBuilderQueueEvalCA.ObservationOwnerSlot(slotCategories, category);
				slotCategories.Add(category);
				return new BaseBuilderQueueManagerCA(this, category, player, PlayerPower, playerResources, resourceLayer,
					ownerSlot >= 0 ? builders[ownerSlot] : null);
			}

			foreach (var building in Info.BuildingQueues)
				builders[i++] = CreateManager(building);

			foreach (var defense in Info.DefenseQueues)
				builders[i++] = CreateManager(defense);

			refinerySearch = new RefinerySiteSearch(this, world, player, resourceLayer);
		}

		/// <summary>REFSCAN: true iff a site-search episode owns this queue item (the queue sweep must not place it).</summary>
		public bool RefinerySearchOwns(ProductionItem item) => refinerySearch != null && refinerySearch.Owns(item);
		internal bool RefinerySearchReleased(ProductionItem item) => refinerySearch?.WasReleased(item) == true;

		/// <summary>REFSCAN F2: the reservation mask at the queue's emission point (non-episode placements).</summary>
		public bool PlacementMasked(string item, CPos topLeft) =>
			PlacementMaskedOffPath(item, topLeft)
			|| (world.Map.Rules.Actors.TryGetValue(item, out var building) && CrawlPath5Masked(building, topLeft));

		// Everything but the bot's own crawl plan (CRAWL-PATH5-01): the plan itself asks this one.
		internal bool PlacementMaskedOffPath(string item, CPos topLeft) =>
			(CreepCrawlOn && world.Map.Rules.Actors.TryGetValue(item, out var nonLink)
				&& CreepLinkCA.NeedsCreep(nonLink) && !CreepLinkCA.Extends(nonLink, true)
				&& CrawlFootprintBlocked(RefineryLawProvider()?.CrawlPlannedFootprintCells,
					nonLink.TraitInfoOrDefault<BuildingInfo>(), topLeft))
			|| refinerySearch != null && world.Map.Rules.Actors.TryGetValue(item, out var ai)
				&& (refinerySearch.Masked(ai, topLeft) || RefSiteProtected(ai, topLeft));

		// Defence only. No synthetic refinery episode, and no dependency on an active refinery search.
		internal bool PlacementMasked(string item, CPos topLeft, BuildingInfo footprint,
			IBotExpansionTargetProvider provider, out bool crawlOnly)
		{
			crawlOnly = false;
			if (PlacementMasked(item, topLeft))
				return true;

			crawlOnly = CrawlFootprintBlocked(provider?.CrawlPlannedFootprintCells, footprint, topLeft);
			return crawlOnly;
		}

		// BuildingInfo.Tiles(origin) includes every non-empty cell, including passable
		// ones. Walk the same frozen offsets directly to avoid four LINQ iterators per cell.
		internal static bool CrawlFootprintBlocked(IReadOnlySet<CPos> plan, BuildingInfo footprint, CPos origin) =>
			plan is { Count: > 0 } && footprint != null && OverlapsCrawlPlan(plan, footprint.Footprint, origin);

		internal static bool OverlapsCrawlPlan(IReadOnlySet<CPos> plan, FrozenDictionary<CVec, FootprintCellType> shape, CPos origin)
		{
			foreach (var tile in shape)
				if (tile.Value != FootprintCellType.Empty && plan.Contains(origin + tile.Key))
					return true;

			return false;
		}

		/// <summary>REFSCAN: the queue manager that owns emission for a queue category (the observation owner first).</summary>
		internal BaseBuilderQueueManagerCA ManagerFor(string category)
		{
			foreach (var b in builders)
				if (b != null && b.Category == category)
					return b;

			return null;
		}

		public bool ObjectiveDefenceTypeHeld(string item) =>
			RefineryLawProvider() is IBotFrontDefenseObjectiveProvider cover && cover.HeldReleasedFrontDefenses(item) > 0;

		public bool ObjectiveDefenceTypeBanned(string item)
		{
			if (ObjectiveDefenceTypeHeld(item))
				return true;

			foreach (var manager in builders)
				if (manager != null && manager.ObjectiveTypeBanActive(item))
					return true;

			return false;
		}

		// REFSCAN D-6 (a), engine 234178b0: the MCV deploy cell choice consults the same mask (own player only).
		bool IBotPlacementVeto.VetoesPlacement(Player p, CPos topLeft, ActorInfo building) =>
			p == player && refinerySearch != null && refinerySearch.Masked(building, topLeft);

		protected override void TraitEnabled(Actor self)
		{
			foreach (var builder in builders)
				if (builder != null)
					BaseBuilderQueueEvalCA.ResumeQueueSweepCooldown(ref builder.WaitCooldown,
						builder.WaitCooldownStarted, world.WorldTick, queueSweepDisabledFromTick);

			queueSweepDisabledFromTick = -1;
			RefreshBotLimits();

			// Avoid all AIs reevaluating assignments on the same tick, randomize their initial evaluation delay.
			assignRallyPoints = BotPeriod.F1(world.WorldTick, BotRng.For(player, nameof(BaseBuilderBotModuleCA)).Next(0, Info.AssignRallyPointsInterval), Math.Max(2, Info.AssignRallyPointsInterval));
			checkBestResourceLocation = BotPeriod.F1(world.WorldTick, BotRng.For(player, nameof(BaseBuilderBotModuleCA)).Next(0, Info.CheckBestResourceLocationInterval), Info.CheckBestResourceLocationInterval);
			sellRefinery = BotPeriod.F1(world.WorldTick, Info.SellRefineryInterval < 0 ? 0 : BotRng.For(player, nameof(BaseBuilderBotModuleCA)).Next(0, Info.SellRefineryInterval), Info.SellRefineryInterval);
		}

		protected override void TraitDisabled(Actor self)
		{
			queueSweepDisabledFromTick = BaseBuilderQueueEvalCA.QueueSweepPauseFromTick(world.WorldTick, lastBotTick);
		}

		void IBotPositionsUpdated.UpdatedBaseCenter(CPos newLocation)
		{
			initialBaseCenter = newLocation;
		}

		void IBotPositionsUpdated.UpdatedDefenseCenter(CPos newLocation)
		{
			DefenseCenter = newLocation;
		}

		bool IBotRequestPauseUnitProduction.PauseUnitProduction => !IsTraitDisabled && !HasMinimalRefineryCount() && !RefineryPauseLapsed();

		// C9 (ub_refinery_pause_opening): latched the first time the minimal refinery count is seen standing; a pure function of synced world state.
		bool refineryEverOwned;
		AblationLatch ablateRefineryPause;

		bool RefineryPauseLapsed()
		{
			if (!Info.RefineryPauseOpeningOnly || !switchesActive || ablateRefineryPause.Off(player, AblationIds.UnitRefineryPauseOpening))
				return false;

			return refineryEverOwned;
		}

		// M8-0 (BOT_ECONOMY_SPEND_PRIORITY_DESIGN_01 section 6): income meter, shadow only. Nothing reads it yet. Window = the 250-tick log budget (section 8).
		const int SpendIncomeWindowTicks = 250;
		readonly SpendIncomeMeter spendIncomeMeter = new(SpendIncomeWindowTicks);

		void SampleSpendIncome()
		{
			if (playerResources == null)
				return;
			if (spendIncomeMeter.Sample(world.WorldTick, CashLedger.Earned(playerResources), out var income))
				TraceSpendIncome(income);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TraceSpendIncome(long income)
		{
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): eco_income window_end={world.WorldTick} income={income} window={SpendIncomeWindowTicks}");
			SpendShadow.For(player)?.NoteIncome(world.WorldTick, income);
#endif
		}

#if CAMEO_DEV_LOGGING
		// M8-0b G3 (addendum 04): payment stall per production item. DEV rows only; the tracker never influences a decision.
		readonly PayStallTracker payStall = new();

		string[] payStallCategories;

		// N2: one queue walk per tick, shared by the payment-stall and paid-cash samplers. The list is reused and queues are de-duplicated by
		// reference (a category listed twice). The per-category FindQueues iterator is the only allocation left, and it is DEV-only.
		readonly List<ProductionQueue> payStallQueues = new();
		readonly Dictionary<ProductionQueue, Production[]> payStallProducerTraits = new(ReferenceEqualityComparer.Instance);
		PowerManager payStallPower;
		bool payStallPowerResolved;
		SpendShadow spendShadow;

		void CollectTrackedQueues()
		{
			payStallQueues.Clear();
			payStallCategories ??= Info.BuildingQueues.Concat(Info.DefenseQueues).Distinct().ToArray();
			if (!payStallPowerResolved)
			{
				payStallPower = player.PlayerActor.TraitOrDefault<PowerManager>();
				payStallPowerResolved = true;
			}

			foreach (var category in payStallCategories)
				foreach (var queue in AIUtils.FindQueues(player, category))
					if (!payStallQueues.Contains(queue))
						payStallQueues.Add(queue);

			spendShadow ??= SpendShadow.For(player);
			spendShadow?.IncludeOrderedQueues(payStallQueues, payStallProducerTraits, world.WorldTick);
		}

		// N3: every production trait of the queue paused (the engine's allProductionPaused, ProductionQueue.cs Tick). Looked up once per queue.
		bool ProducerPaused(ProductionQueue queue)
		{
			if (!payStallProducerTraits.TryGetValue(queue, out var traits))
			{
				traits = queue.Actor.TraitsImplementing<Production>().Where(p => p.Info.Produces.Contains(queue.Info.Type)).ToArray();
				payStallProducerTraits[queue] = traits;
			}

			foreach (var p in traits)
				if (!p.IsTraitPaused)
					return false;

			return true;
		}

		void SamplePayStall()
		{
			payStall.BeginTick(world.WorldTick);
			var powerNormal = payStallPower == null || payStallPower.PowerState == OpenRA.PowerState.Normal;
			foreach (var queue in payStallQueues)
			{
				var head = queue.CurrentItem();
				var queueId = QueueIndexOnActor(queue);
				var producerPaused = ProducerPaused(queue);
				queueId = spendShadow?.LegacyQueueId(queue, queueId) ?? queueId;
				foreach (var item in queue.AllQueued())
				{
					payStall.Observe(item, queueId, item.Item, item == head, item.Started, item.Done, item.Paused, powerNormal, item.RemainingTime, producerPaused);
					if (payStall.StalledOnObservation)
						spendShadow?.SampleStall(item);
				}
			}

			payStall.EndTick();
			foreach (var r in payStall.Drain())
				if (r.Queue >= 0 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): eco_pay_stall queue={r.Queue} item={r.Item} head_ticks={r.HeadTicks} pay_stall_ticks={r.StallTicks} paused_ticks={r.PausedTicks} lowpower_ticks={r.LowPowerTicks} paused_producer_ticks={r.PausedProducerTicks} done={(r.Done ? 1 : 0)} tick={world.WorldTick}");
		}
#endif

#if CAMEO_DEV_LOGGING
		// M8-0b G2 (addendum 03 section 5): paid cash per queue per window, as eco_income rows. DEV rows only; nothing reads it.
		readonly PaidCashPerQueue paidCash = new(SpendIncomeWindowTicks);

		void SamplePaidCash()
		{
			paidCash.BeginTick(world.WorldTick);
			if (spendShadow != null)
				paidCash.ItemDeparted ??= spendShadow.ItemDeparted;
			foreach (var queue in payStallQueues)
			{
				var queueId = QueueIndexOnActor(queue);
				queueId = spendShadow?.LegacyQueueId(queue, queueId) ?? queueId;
				foreach (var item in queue.AllQueued())
				{
					paidCash.Observe(item, queueId, item.TotalCost - item.RemainingCost, item.Done);
					spendShadow?.SamplePayment(item, paidCash.PaymentOnObservation, paidCash.PaymentBaselineUnknown, paidCash.FirstPaymentObservation);
				}
			}

			// paid = cash AND stored ore: RemainingCost falls with every successful payment, whatever funded it. A departure that cannot be
			// attributed to a tick marks its window incomplete (left_unfinished counts them); the meter never guesses.
			var closed = paidCash.Close(world.WorldTick);
			if (closed != null)
				foreach (var kv in closed)
					if (kv.Key >= 0 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): eco_income window_end={world.WorldTick} queue={kv.Key} paid={kv.Value.Paid} left_unfinished={kv.Value.LeftUnfinished} incomplete={(kv.Value.Incomplete ? 1 : 0)} window={SpendIncomeWindowTicks}");

			spendShadow?.Close(world.WorldTick);
		}
#endif

		void IBotTick.BotTick(IBot bot)
		{
			SampleSpendIncome();
			BbPerfBegin(); // BB-PERF-01: the call is timed from here (the spend meter sample before it is a few counters)
			if (SellBeforeLossOn)
				SellLossPulse(true);
#if CAMEO_DEV_LOGGING
			CollectTrackedQueues();
			SamplePayStall();
			SamplePaidCash();
			if (learnPower?.Active == true)
			{
				if (PlayerPower == null)
					learnPower.Cancel(world.WorldTick);
				else
					learnPower.Sample(world.WorldTick, PlayerPower.PowerProvided, PlayerPower.PowerDrained, PlayerPower.PowerOutageRemainingTicks != 0);
			}
#endif
			BbPerfMark(BbPerfPre);
			BotTickBody(bot);
			BbPerfEnd();
		}

		void BotTickBody(IBot bot)
		{
			costCache.BeginVisit(CostCacheOn);
			try
			{
				BotTickVisit(bot);
			}
			finally
			{
				costCache.EndVisit();
			}
		}

		// F4 OPENING-01 (log-only): the opening topic's first-combat-unit row. With the decision log off it writes nothing and keeps no sample state.
		readonly BaseBuilderOpeningFirstCombatLog openingFirstCombatLog = new();

		void BotTickVisit(IBot bot)
		{
			lastBotTick = world.WorldTick;
			_ = TierFinishHolds(); // DOCTRINE-FINISH-01: read on every visit, so a short moment without cash is seen
			DefenceSightLook(); // DEFENCE-ON-SIGHT-01: before the queues plan, so this visit reads the new answer
			// Orders are not supply until ProductionQueue accepts them. This visit latch only prevents
			// another producer in this pass from issuing a duplicate against the unchanged snapshot.
			powerTargetPlantIssuedThisBotTick = false;
			// CRAWL-POWER-01: an episode ends when the planner's want leaves its link, even when no plant was vetoed (Admits is not reached then).
			if (RefineryLawProvider()?.WantedLinkBuilding != crawlPowerEpisodeLink)
				crawlPowerEpisodeLink = null;
			if (!powerTargetKnobsResolved)
			{
				// Resolve on the first bot visit, after player-trait Created callbacks have loaded any accepted snapshot.
				powerTargetKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				powerTargetFactorPermille = RefineryLearn.Resolve(powerTargetKnobs, PowerArbiter.FactorKnob, Info.PowerTargetFactorPermille, PowerArbiter.MinFactorPermille, int.MaxValue);
				powerTargetMargin = RefineryLearn.Resolve(powerTargetKnobs, PowerArbiter.MarginKnob, Info.PowerTargetMargin, 0, int.MaxValue);
				powerTargetKnobsResolved = true;
			}
			openingFirstCombatLog.Note(world, player);

			if (ExpansionSafetyArmed)
				RecordYardThreats(lastBotTick);

			// SUSTAINED-CASH-01: one observation per bot visit, so a dip below the line resets the run at once.
			if (SustainedCashArmed)
			{
				var sustainedLine = botLimits != null && botLimits.Info.MaximiseProductionCashRequirement >= 0 ? botLimits.Info.MaximiseProductionCashRequirement : 0;
				SustainedCash.Observe(lastBotTick, sustainedLine > 0 && CashLedger.Bank(playerResources) > sustainedLine);
			}

			if (firstTick)
			{
				// Conditional traits are initialized after INotifyCreated, so resolve difficulty limits again here.
				RefreshBotLimits();
				if (!openingStartingCashCaptured)
				{
					openingStartingCash = CashLedger.Bank(playerResources);
					openingStartingCashCaptured = true;
				}

				ResourceMapModule = bot.Player.PlayerActor.TraitsImplementing<ResourceMapBotModule>().FirstOrDefault(t => t.IsTraitEnabled());
				expansionTargetProviders = bot.Player.PlayerActor.TraitsImplementing<IBotExpansionTargetProvider>().ToArray();
				firstTick = false;
			}

			if (!openingBarracksPriorityCompleted && AIUtils.CountActorByCommonName(barracksBuildings) > 0)
				openingBarracksPriorityCompleted = true;

			if (RelocationHoldConyard != null &&
				(!RelocationHoldConyard.IsInWorld || RelocationHoldConyard.IsDead ||
				!BaseExpansionModules.Any(be => be.IsConyardRelocationPending(RelocationHoldConyard))))
				RelocationHoldConyard = null;

			if (assignRallyPoints.TryFire(BotVisitClock.Of(bot)))
			{
				foreach (var rp in world.ActorsWithTrait<RallyPoint>().Where(rp => rp.Actor.Owner == player))
					rallyPoints.Push(rp);
			}
			else
			{
				// PERF: Spread out rally point assignments updates across multiple ticks.
				var updateCount = Exts.IntegerDivisionRoundingAwayFromZero(rallyPoints.Count, assignRallyPoints.Remaining(BotVisitClock.Of(bot).VisitTick));
				for (var i = 0; i < updateCount; i++)
				{
					var rp = rallyPoints.Pop();
					if (rp.Actor.Owner == player && !rp.Actor.Disposed)
						SetRallyPoint(bot, rp);
				}
			}

			if (checkBestResourceLocation.TryFire(BotVisitClock.Of(bot)) && resourceLayer != null)
			{

				// Clear outdated refinery requests that add too many refinery to a map indice
				if (ResourceMapModule != null)
				{
					foreach (var mcv in RequestedRefineries.Keys.ToList())
					{
						if (ResourceMapModule.FindClosestIndiceFromCPos(
							RequestedRefineries[mcv].ResourceLoc).PlayerRefineryCount >= Info.MaxRefineryPerIndice)
							RequestedRefineries.Remove(mcv);
					}
				}

				Actor bestconyard = null;
				var best = int.MinValue;

				foreach (var conyard in ConstructionYardBuildings.Actors.OrderBy(a => a.ActorID))
				{
					if (conyard.IsDead)
						continue;

					if (!world.Map.FindTilesInAnnulus(conyard.Location, Info.MinBaseRadius, Info.MaxBaseRadius)
						.Any(c => ResourceMapModule != null
						? ResourceMapModule.Info.ValuableResourceTypes.Contains(resourceLayer.GetResource(c).Type)
						: resourceLayer.GetResource(c).Type != null))
						continue;

					var refs = world.FindActorsInCircle(conyard.CenterPosition, WDist.FromCells(Info.MaxBaseRadius))
							.Count(a => a.Owner == player && Info.RefineryTypes.Contains(a.Info.Name));

					// FOG-BB-01: with FogSeenOnly (genericbot, row fog_bb_seen_only) only enemies this player can see now (the enemy-yard scan uses the same test); unseen enemies do not steer the yard choice.
					var suitable = -world.FindActorsInCircle(conyard.CenterPosition, WDist.FromCells(Info.MaxBaseRadius))
							.Count(a => a.Owner.RelationshipWith(player) == PlayerRelationship.Enemy && (!FogSeenOnly || a.CanBeViewedByPlayer(player))) - refs;

					if (suitable > best)
					{
						best = suitable;
						bestconyard = conyard;
					}
				}

				ResourceConyardCenter = bestconyard?.Location;
			}

			BbPerfMark(BbPerfHead);
			BuildingsBeingProduced.Clear();

			// PERF: We tick only one type of valid queue at a time
			// if AI gets enough cash, it can fill all of its queues with enough ticks
			var findQueue = false;
			var readyWakeIndex = -1;
			ExcessPower = PlayerPower != null ? PlayerPower.ExcessPower : 0;
			InFlightPower = 0;
			long projectedSupply = PlayerPower?.PowerProvided ?? 0;
			long projectedDemand = PlayerPower?.PowerDrained ?? 0;
			long immediateSupply = projectedSupply;
			long immediateDemand = projectedDemand;
			var powerTargetOn = PowerTargetArmed;
			var observeDefenseReady = ActiveLocalAdvisor() != null;
			eligiblePowerRescueCoverage = 0;
			if (powerTargetOn)
			{
				projectedPowerQueues.Clear();
				observedReadyPowerQueues.Clear();
				staleReadyPowerQueues.Clear();
				observedReadyPowerPlants.Clear();
				staleReadyPowerPlants.Clear();
			}
			else
			{
				readyPowerQueueSinceTicks.Clear();
				readyPowerQueueItems.Clear();
				readyPowerPlantSinceTicks.Clear();
				observedReadyPowerQueues.Clear();
				staleReadyPowerQueues.Clear();
				observedReadyPowerPlants.Clear();
				staleReadyPowerPlants.Clear();
			}
			for (int i = 0, builderIndex = currentBuilderIndex; i < builders.Length; i++)
			{
				if (++builderIndex >= builders.Length)
					builderIndex = 0;

				var queues = AIUtils.FindQueues(player, builders[builderIndex].Category).ToArray();
				if (queues.Length != 0)
				{
					if (!findQueue)
					{
						currentBuilderIndex = builderIndex;
						findQueue = true;
					}

					var recountInFlight = InFlightRecountCA.Recounts(RecountInFlightArmed, CashLedger.Bank(playerResources), Info.BuildingProductionMinCashRequirement);
					foreach (var queue in queues)
					{
						if (queue.CurrentItem() is { Done: true } readyHead)
						{
							CrawlReadyAt(readyHead);
							if (readyWakeIndex < 0 && ReadyWakeWanted(readyHead))
								readyWakeIndex = builderIndex;
						}

						if (observeDefenseReady && queue.CurrentItem() is ProductionItem head)
							ObserveDefenseHead(head);

						// Every queued building contributes to projection, independent of start caller or the cash-gated legacy recount.
						if (powerTargetOn && projectedPowerQueues.Add(queue))
						{
							var current = queue.CurrentItem();
							var currentCanProgress = PowerArbiter.QueueHeadCanProgress(queue, current, playerResources);
							var queueIndex = QueueIndexOnActor(queue);
							// POWER-QUEUED-SVC-01: a queued plant adds supply only while its queue can progress (row power_queued_svc_01; Off = every queued plant counts).
							var queueCountsSupply = !PowerQueuedServiceOn || PowerArbiter.QueuedPlantCountsTowardProjection(queue.Enabled, queue.Actor != null && !queue.Actor.IsDead, current != null && current.Paused);
							var queuedIndex = 0;

							foreach (var queued in queue.AllQueued())
							{
								var queueKey = new PowerArbiter.ReadyQueueClockKey(queue.Actor.ActorID, queueIndex, queuedIndex, queued.Item);
								long queuedNetPower = 0;
								// A READY item still occupies the queue until placement; PowerManager only sees it after the actor is created.
								foreach (var power in queued.ActorInfo.TraitInfos<PowerInfo>())
									if (power.EnabledByDefault)
									{
										queuedNetPower += power.Amount;

										if (power.Amount < 0)
											projectedDemand -= (long)power.Amount;
										else if (power.Amount > 0 && queueCountsSupply)
											projectedSupply += power.Amount;

										// A queued item only affects the immediate shortage while the current queue head can
										// actually progress. Later plants still reserve the projected target, but cannot rescue a
										// paused or unaffordable head.
										if (queued == current && currentCanProgress)
										{
											if (power.Amount > 0)
												immediateSupply += power.Amount;
											else if (power.Amount < 0)
												immediateDemand -= (long)power.Amount;
										}
									}

								var netPower = (int)Math.Clamp(queuedNetPower, int.MinValue, int.MaxValue);
								if (netPower > 0 && queued.Done && queueIndex >= 0)
								{
									observedReadyPowerQueues.Add(queueKey);
									observedReadyPowerPlants.Add(queued);
									int readySinceTick;
									if (readyPowerPlantSinceTicks.TryGetValue(queued, out var existingReadySinceTick))
										readySinceTick = existingReadySinceTick;
									else if (readyPowerQueueItems.TryGetValue(queueKey, out var previousReadyItem) && !ReferenceEquals(previousReadyItem, queued))
										readySinceTick = world.WorldTick;
									else if (!readyPowerQueueSinceTicks.TryGetValue(queueKey, out readySinceTick))
										readySinceTick = world.WorldTick;

									readyPowerPlantSinceTicks[queued] = readySinceTick;
									readyPowerQueueItems[queueKey] = queued;
									readyPowerQueueSinceTicks[queueKey] = readySinceTick;
									var readyAge = world.WorldTick - readySinceTick;
									eligiblePowerRescueCoverage = (int)Math.Min(int.MaxValue, (long)eligiblePowerRescueCoverage
										+ PowerArbiter.EligibleRescueCoverage(netPower, true, readyAge, false, PowerRescueReadyGraceTicks));
								}
								else if (netPower > 0 && queued == current && !queued.Started
									&& PowerArbiter.QueueHeadCanStart(queue, queued, playerResources))
									eligiblePowerRescueCoverage = (int)Math.Min(int.MaxValue, (long)eligiblePowerRescueCoverage
										+ PowerArbiter.EligibleRescueCoverage(netPower, false, 0, true, PowerRescueReadyGraceTicks));

								queuedIndex++;
							}
						}

						if (!recountInFlight)
							continue;

						// Record the number of the buildings.
						var producing = queue.AllQueued().FirstOrDefault();
						if (producing == null)
							continue;

						InFlightRecountCA.Record(BuildingsBeingProduced, producing.Item);

						// Record the power of the building.
						var producingPower = producing.ActorInfo.TraitInfos<PowerInfo>().Where(p => p.EnabledByDefault).Sum(pi => pi.Amount);
						ExcessPower += producingPower;
						InFlightPower += producingPower;
					}
				}
			}

			if (powerTargetOn)
			{
				foreach (var readyQueue in readyPowerQueueSinceTicks.Keys)
					if (!observedReadyPowerQueues.Contains(readyQueue))
						staleReadyPowerQueues.Add(readyQueue);

				foreach (var staleQueue in staleReadyPowerQueues)
				{
					readyPowerQueueSinceTicks.Remove(staleQueue);
					readyPowerQueueItems.Remove(staleQueue);
				}

				foreach (var readyPlant in readyPowerPlantSinceTicks.Keys)
					if (!observedReadyPowerPlants.Contains(readyPlant))
						staleReadyPowerPlants.Add(readyPlant);

				foreach (var stalePlant in staleReadyPowerPlants)
					readyPowerPlantSinceTicks.Remove(stalePlant);
			}

			ProjectedPowerSupply = (int)Math.Clamp(projectedSupply, 0L, int.MaxValue);
			ProjectedPowerDemand = (int)Math.Clamp(projectedDemand, 0L, int.MaxValue);
			PowerAssessment = PowerArbiter.Assess(ProjectedPowerSupply, ProjectedPowerDemand, powerTargetFactorPermille, powerTargetMargin,
				(int)Math.Clamp(immediateSupply, 0L, int.MaxValue), (int)Math.Clamp(immediateDemand, 0L, int.MaxValue));

			BbPerfMark(BbPerfPower);
			if (ExpansionPrebuildEnabled)
			{
				// ECON-A: refresh the income window and sweep demand liveness/ETAs before the queue tick
				// so a freshly-deployed yard releases its held items on the same tick.
				SampleExpansionIncome();
				SweepExpansionDemands(bot);
			}

			BbPerfEconMark(0);
			if (ProductionScalingEnabled)
			{
				// BZ_production_scaling: the income window is shared with ECON-A — sample it even
				// when only the scaling arm is on, then feed the banked-cash persist counter.
				if (!ExpansionPrebuildEnabled)
					SampleExpansionIncome();

				UpdateProductionScaling();
			}

			BbPerfEconMark(1);

			// REFSCAN D-5 (sec 2): the search pump and the READY handoff run here, every bot visit, ahead of the
			// queue managers' rotation and queue-sweep cooldown — the placement path never waits on the queue sweep.
			refinerySearch?.Pump(bot, RefineryLawProvider());
			BbPerfEconMark(2);

			// REF2-FIRST-01, row ref2_stall_release (Haiku FIX, Opus ruling): the stall clock is sampled once per bot visit, unconditionally while armed and not finished, independent of the pick-time
			// callers (a not-startable spell can then never go unseen). Two flag reads on most visits; the sampler itself spaces its evaluations (Ref2First.SampleTicks) and reuses cached values.
			if (Ref2StallArmed && !Ref2Finished)
			{
				if (!ref2SamplerResolved)
				{
					ref2SamplerResolved = true;
					foreach (var builder in builders)
						if (builder != null && Info.BuildingQueues.Contains(builder.Category))
						{
							ref2Sampler = builder;
							break;
						}
				}

				ref2Sampler?.Ref2StallSample();
			}

			BbPerfEconMark(3);

			// REF-TIER-01 (DEV only): one record per change of the tier state.
			RefTierObserveDev();

			// READY-PLACE-TIME-01: a ready building takes this visit for its own manager; the sweep runs now instead of when its cooldown ends.
			if (readyWakeIndex >= 0)
			{
				currentBuilderIndex = readyWakeIndex;
				BaseBuilderQueueEvalCA.MakeQueueSweepDue(ref builders[readyWakeIndex].WaitCooldown, world.WorldTick);
			}

			if (PaceOn)
				ResumeOldest(bot);
			BbPerfMark(BbPerfEcon);
			builders[currentBuilderIndex].Tick(bot);
			CrawlPath5Tick(); // CRAWL-PATH5-01: one bounded step of the plan, after the finished buildings of this visit
#if CAMEO_DEV_LOGGING
			BbSpikeActive?.AfterManager();
#endif

			if (Info.SellRefineryInterval >= 0 && sellRefinery.TryFire(BotVisitClock.Of(bot)))
			{
				SellUselessRefinery(bot);
			}
		}

		/// <summary>
		/// The first enabled build-order knobs provider (AI_ARCHITECTURE 12.25), or null: classic and the switch-off state have none,
		/// and every knob consumer then keeps the unscaled number, bit-identical.
		/// </summary>
		public IBotBuildOrderKnobs BuildOrderKnobs
		{
			get
			{
				buildOrderKnobs ??= player.PlayerActor.TraitsImplementing<IBotBuildOrderKnobs>().ToArray();
				return buildOrderKnobs.FirstEnabled();
			}
		}

		/// <summary>An enabled scale-targets provider's target for the category (DESIGN 19.10); false = keep the BotLimits number.</summary>
		public bool TryGetScaleTarget(string category, out int target)
		{
			scaleTargets ??= player.PlayerActor.TraitsImplementing<IBotScaleTargets>().ToArray();
			return scaleTargets.TryTarget(category, out target);
		}

		/// <summary>
		/// The BuildingLimits entry of a building, with the scale targets applied: a building the provider tags `tech` or
		/// `superweapon` takes its category target in place of its per-actor number; every other entry keeps its value.
		/// False when the building has no entry (no limit).
		/// </summary>
		public bool TryGetBuildingLimit(string actorName, out int limit)
		{
			if (Info.BuildingLimits == null)
			{
				limit = 0;
				return false;
			}

			if (!Info.BuildingLimits.TryGetValue(actorName, out limit))
				return false;

			scaleTargets ??= player.PlayerActor.TraitsImplementing<IBotScaleTargets>().ToArray();
			if (scaleTargets.TryBuilding(actorName, out var scaled))
				limit = scaled;

			return true;
		}

		void RefreshBotLimits()
		{
			botLimits = player.PlayerActor.TraitsImplementing<BotLimits>().FirstEnabledTraitOrDefault();
			refineryLimit = botLimits?.Info.RefineryLimit ?? 0;

			// PUSH-1: the overflow policy carrier is resolved once like BotLimits; the rung re-checks
			// IsTraitEnabled() each evaluation so a mid-game condition flip disarms correctly.
			var overflowPolicy = player.PlayerActor.TraitsImplementing<BotOverflowPolicy>().FirstOrDefault();

			foreach (var builder in builders)
			{
				builder.SetBotLimits(botLimits);
				builder.SetOverflowPolicy(overflowPolicy);
			}
		}

		void IBotRespondToAttack.RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			if (e.Attacker == null || e.Attacker.Disposed)
				return;

			if (e.Attacker.Owner.RelationshipWith(self.Owner) != PlayerRelationship.Enemy)
				return;

			// pb_expansion_refinery_safety: record only; an enemy hit on an own yard marks it unsafe.
			if (ExpansionSafetyArmed && Info.ConstructionYardTypes.Contains(self.Info.Name))
				yardThreatTick[self.ActorID] = world.WorldTick;

			if (!e.Attacker.Info.HasTraitInfo<ITargetableInfo>())
				return;

			if (!self.Info.HasTraitInfo<BuildingInfo>())
				return;

			DefenceSightHit(self); // DEFENCE-ON-SIGHT-01

			if ((SellBeforeLossOn ? SellLossShouldSell(self, e) : ShouldSell(self, e)) &&
				(!SellBeforeLossOn || SellLossReserve(self, false)))
			{
				bot.QueueOrder(new Order("Sell", self, Target.FromActor(self), false)
				{
					SuppressVisualFeedback = true
				});
#if CAMEO_DEV_LOGGING
				if (SellBeforeLossOn)
					SellLossOrderEmitted(self, false);
#endif
				AIUtils.BotDebug("AI ({0}): Decided to sell {1}", player.ClientIndex, self);
				return;
			}

			// Protect buildings not suitable for selling
			// S6-4 (row fog_defence_centre): the hit building's position unless the attacker is visible now; off = the attacker's position.
			if (DefenceCentreCA.CentreFor(FogDefenceCentreOn, self, e.Attacker, player) is { } centre)
				foreach (var n in positionsUpdatedModules)
					n.UpdatedDefenseCenter(centre);
		}

		bool ShouldSell(Actor self, AttackInfo e)
		{
			if (!self.Info.HasTraitInfo<SellableInfo>())
				return false;

			if (Info.DefenseTypes.Contains(self.Info.Name))
				return false;

			if (e.DamageState == DamageState.Dead || e.DamageState < DamageState.Medium || e.DamageState == e.PreviousDamageState)
				return false;

			var inMainBase = (self.CenterPosition - self.World.Map.CenterOfCell(initialBaseCenter)).Length < WDist.FromCells(28).Length;
			var chanceThreshold = inMainBase ? 95 : 70;

			if (BotRng.For(player, nameof(BaseBuilderBotModuleCA)).Next(100) < chanceThreshold)
				return false;

			if (Info.ConstructionYardTypes.Contains(self.Info.Name) && AIUtils.CountActorByCommonName(ConstructionYardBuildings) <= 1)
				return false;

			if (Info.BarracksTypes.Contains(self.Info.Name) && AIUtils.CountActorByCommonName(barracksBuildings) <= 1)
				return false;

			if (Info.VehiclesFactoryTypes.Contains(self.Info.Name) && AIUtils.CountActorByCommonName(factoryBuildings) <= 1)
				return false;

			// FOG-BB-01: with FogSeenOnly (genericbot, row fog_bb_seen_only) only enemy units this player can see now; unseen enemies do not drive the sell decision.
			var enemyUnits = self.World.FindActorsInCircle(self.CenterPosition, WDist.FromCells(Info.SellScanRadius)).Where(a => IsEnemyGroundUnit(a) && (!FogSeenOnly || a.CanBeViewedByPlayer(player))).ToList();

			if (enemyUnits.Count > 5)
			{
				var allyUnits = self.World.FindActorsInCircle(self.CenterPosition, WDist.FromCells(Info.SellScanRadius)).Where(IsAllyGroundUnit).ToList();

				if (enemyUnits.Count >= allyUnits.Count * 2)
					return true;
			}

			return false;
		}

		void SetRallyPoint(IBot bot, TraitPair<RallyPoint> rp)
		{
			var needsRallyPoint = rp.Trait.Path.Count == 0;

			if (!needsRallyPoint)
			{
				var locomotors = LocomotorsForProducibles(rp.Actor);
				needsRallyPoint = !IsRallyPointValid(rp.Actor.Location, rp.Trait.Path[0], locomotors, rp.Actor.Info.TraitInfoOrDefault<BuildingInfo>());
			}

			if (needsRallyPoint)
			{
				bot.QueueOrder(new Order("SetRallyPoint", rp.Actor, Target.FromCell(world, ChooseRallyLocationNear(rp.Actor)), false)
				{
					SuppressVisualFeedback = true
				});
			}
		}

		// Won't work for shipyards...
		CPos ChooseRallyLocationNear(Actor producer)
		{
			var locomotors = LocomotorsForProducibles(producer);

			// DESIGN 19.12: with a staging provider new ground units wait at the front with the defences (the biggest group's
			// point), not at a random cell beside the factory. A producer whose units cannot walk there (shipyard, helipad)
			// keeps the old choice. No provider = the random cell below, bit for bit.
			var staging = player.PlayerActor.TraitsImplementing<IBotArmyStaging>().FirstEnabledTraitOrDefault()?.PrimaryStagingCell;
			if (staging != null && locomotors.Length > 0
				&& (pathFinder == null || locomotors.All(l => pathFinder.PathMightExistForLocomotorBlockedByImmovable(l, producer.Location, staging.Value))))
				return staging.Value;

			var possibleRallyPoints = world.Map.FindTilesInCircle(producer.Location, Info.RallyPointScanRadius)
				.Where(c => IsRallyPointValid(producer.Location, c, locomotors, producer.Info.TraitInfoOrDefault<BuildingInfo>()))
				.ToList();

			if (possibleRallyPoints.Count == 0)
			{
				AIUtils.BotDebug("{0} has no possible rallypoint near {1}", producer.Owner, producer.Location);
				return producer.Location;
			}

			return possibleRallyPoints.Random(BotRng.For(player, nameof(BaseBuilderBotModuleCA)));
		}

		Locomotor[] LocomotorsForProducibles(Actor producer)
		{
			// Per-actor production
			var productions = producer.TraitsImplementing<Production>();

			// Player-wide production
			if (!productions.Any())
				productions = producer.World.ActorsWithTrait<Production>().Where(x => x.Actor.Owner != producer.Owner).Select(x => x.Trait);

			var produces = productions.SelectMany(p => p.Info.Produces).ToHashSet();
			var locomotors = Array.Empty<Locomotor>();
			if (produces.Count > 0)
			{
				// Per-actor production
				var productionQueues = producer.TraitsImplementing<ProductionQueue>();

				// Player-wide production
				if (!productionQueues.Any())
					productionQueues = producer.Owner.PlayerActor.TraitsImplementing<ProductionQueue>();

				productionQueues = productionQueues.Where(pq => produces.Contains(pq.Info.Type));

				var producibles = productionQueues.SelectMany(pq => pq.BuildableItems());
				var locomotorNames = producibles
					.Select(p => p.TraitInfoOrDefault<MobileInfo>())
					.Where(mi => mi != null)
					.Select(mi => mi.Locomotor)
					.ToHashSet();

				if (locomotorNames.Count != 0)
					locomotors = world.WorldActor.TraitsImplementing<Locomotor>()
						.Where(l => locomotorNames.Contains(l.Info.Name))
						.ToArray();
			}

			return locomotors;
		}

		bool IsRallyPointValid(CPos producerLocation, CPos rallyPointLocation, Locomotor[] locomotors, BuildingInfo buildingInfo)
		{
			return
				(pathFinder == null ||
					locomotors.All(l => pathFinder.PathMightExistForLocomotorBlockedByImmovable(l, producerLocation, rallyPointLocation)))
				&&
				(buildingInfo == null ||
					world.IsCellBuildable(rallyPointLocation, rallyPointLocation, null, buildingInfo));
		}

		// RefineryLimit (via BotLimits) is a single difficulty-scaled cap shared across every
		// construction yard the player owns, regardless of faction. Without the candidate
		// override below, a stray/secondary construction yard of a different faction than the
		// player's main base could never get its own first refinery once the main base alone
		// had already reached the global cap - starving that base's economy (and everything
		// that depends on it) indefinitely. Passing the specific refinery actor being
		// considered lets us always allow a faction's first refinery through.
		public bool HasMaxRefineries => HasMaxRefineriesFor(null);

		public bool HasMaxRefineriesFor(ActorInfo candidate, [System.Runtime.CompilerServices.CallerMemberName] string caller = null)
		{
			if (candidate != null)
			{
				var conyardType = GetRequiredConstructionYardType(candidate);
				if (conyardType != null)
				{
					var factionHasRefinery = RefineryBuildings.Actors.Any(a => !a.IsDead
						&& GetRequiredConstructionYardType(a.Info) == conyardType);

					if (!factionHasRefinery)
					{
						// G-REF-0 (DEV only, compiled out with its arguments): how often this bypass answers before the law.
						RefOwnerShadowDev("faction_first_bypass", candidate, -1, false, caller);
						return false;
					}
				}
			}

			var currentRefineryCount = AIUtils.CountActorByCommonName(RefineryBuildings);

			// REF-1 (§12.24 v2, DESIGN §19.1b): one refinery per anchor, bound 1:1 — a refinery is allowed only while
			// more anchors are claimable (unserved, not parked, not pending) than refineries already in flight. Never
			// compare global totals: duplicate refineries stacked at home must not eat a forward anchor's quota. The
			// yard-based ceiling (RefineriesPerBase x yards + MaxExtraRefineries), BotLimits.RefineryLimit and the
			// §19.10 scale-target cap are all bypassed — coverage is the cap.
			var law = RefineryLawProvider();
			if (law != null)
			{
				var inProduction = 0;
				foreach (var r in Info.RefineryTypes)
					if (BuildingsBeingProduced != null && BuildingsBeingProduced.TryGetValue(r, out var n))
						inProduction += n;

				// G-REF-1: both sides of the law switch together. The shadow row still logs today's verdict next to the unbound counts.
				if (Info.RefInFlightUnbound)
				{
					var liveVerdict = law.UnclaimedAnchorsInReachLive <= RefineryUnboundInFlight();
					RefOwnerShadowDev("law", candidate, inProduction, law.UnclaimedAnchorsInReach <= inProduction, caller);
					return liveVerdict;
				}

				// G-REF-0 (DEV only, compiled out with its arguments): the law's inputs next to the all / bound / unbound queue counts. Nothing is read back.
				RefOwnerShadowDev("law", candidate, inProduction, law.UnclaimedAnchorsInReach <= inProduction, caller);
				return law.UnclaimedAnchorsInReach <= inProduction;
			}

			// Scale targets (DESIGN 19.10): an enabled provider's refinery target replaces BotLimits.RefineryLimit.
			var limit = TryGetScaleTarget("refinery", out var scaledRefineries) ? scaledRefineries : refineryLimit;
			if (limit != 0 && currentRefineryCount >= limit)
				return true;

			foreach (var r in Info.RefineryTypes)
			{
				if (BuildingsBeingProduced != null && BuildingsBeingProduced.ContainsKey(r))
					currentRefineryCount += BuildingsBeingProduced[r];
			}

			return currentRefineryCount >= AIUtils.CountActorByCommonName(ConstructionYardBuildings) * Info.RefineriesPerBase + Info.MaxExtraRefineries;
		}

		// G-REF-1 (CONSOLIDATE_FINISH_ROW_G_BRIEF_01_G_REF_1), release code. The unbound refinery count under RefInFlightUnbound: every refinery entry of every base-builder queue
		// (each queue once, every position) whose OWN entry does not yet hold an anchor. Nothing here runs with the flag off except the two marker writes below (a few dictionary writes).
		readonly List<List<(string Item, bool Bound)>> refFlightQueues = [];
		readonly HashSet<ProductionQueue> refFlightSeen = [];
		readonly HashSet<ExpansionDemand> refFlightUsed = [];
		readonly Dictionary<ProductionItem, int> refPlacementMarks = [];
		readonly List<ProductionItem> refMarkScratch = [];
		int refFlightWalkTick = -1;
		(int All, int Bound, int Unbound, int HeadOnly) refFlightCount;
		int refSweepStartTick = -1;
		int refSweepStarts;

		/// <summary>
		/// The release-safe "placement order sent" marker of a refinery item: written where the queue manager sends the PlaceBuilding order (the sweep path and the episode path).
		/// It never depends on a queue-transition observer. It lapses after <see cref="BotQueuePendingTerminal.MaxInFlightTicks"/> (a rejected or lost order whose item is still
		/// queued stops counting as bound) and is dropped with the item when it leaves its queue (the item reference is never read again; entries are pruned on every write).
		/// </summary>
		public void NoteRefineryPlacementOrder(ProductionItem item)
		{
			if (item == null || !Info.RefineryTypes.Contains(item.Item))
				return;

			refinerySearch?.ClearFieldReach();
			var now = world.WorldTick;
			if (refPlacementMarks.Count > 0)
			{
				refMarkScratch.Clear();
				// REFINERY-FIRST-01 (row ref_one_order_01): never the item being marked now (its cell was just written), and never a mark whose order still holds. Row off = the 24 ticks.
				BaseBuilderBotModuleCA.RefOrderStale(refPlacementMarks, item, now, RefOneOrderHolds, refMarkScratch);

				foreach (var stale in refMarkScratch)
				{
					refPlacementMarks.Remove(stale);
					refOrderCells.Remove(stale);
				}
			}

			refPlacementMarks[item] = now;
		}

		public bool RefPlacementMarkLive(ProductionItem item) =>
			item != null && refPlacementMarks.TryGetValue(item, out var tick)
				&& (world.WorldTick - tick <= BotQueuePendingTerminal.MaxInFlightTicks || RefOneOrderHolds(item, tick));

		/// <summary>
		/// A refinery start counted as in flight at once by the all-producers sweep (the item is not in its queue yet: the StartProduction order executes on the next world tick).
		/// The unbound count adds the starts of THIS world tick only, so a sibling producer of the same sweep cannot start a second refinery for the same anchor.
		/// </summary>
		public void NoteRefineryStart(string item)
		{
			if (!Info.RefineryTypes.Contains(item))
				return;

			var now = world.WorldTick;
			if (refSweepStartTick != now)
			{
				refSweepStartTick = now;
				refSweepStarts = 0;
			}

			refSweepStarts++;
		}

		// A demand binds at most ONE queued refinery: the first entry with its item name on its producer. ReservedClaim != null is the builder's side of the binding; it does not
		// prove the planner still holds the reservation (accepted: one start may be refused until the demand re-binds or expires).
		bool RefDemandBinds(Actor producer, string item)
		{
			foreach (var demand in ExpansionDemands.Values)
				if (demand.ReservedClaim != null && demand.RefineryProducer == producer && demand.RefineryItem == item && refFlightUsed.Add(demand))
					return true;

			return false;
		}

		/// <summary>
		/// The refineries in the base-builder queues that do not yet hold an anchor, plus this world tick's all-producers starts. The queue walk runs at most once per world tick.
		/// Bound per item: a demand's reserved binding, or a READY item whose PlaceBuilding order is pending (<see cref="RefPlacementMarkLive"/>).
		/// </summary>
		public int RefineryUnboundInFlight()
		{
			var now = world.WorldTick;
			if (refFlightWalkTick != now)
			{
				refFlightWalkTick = now;
				refFlightSeen.Clear();
				refFlightUsed.Clear();
				var used = 0;
				foreach (var builder in builders)
				{
					if (builder == null)
						continue;

					foreach (var queue in AIUtils.FindQueues(player, builder.Category))
					{
						// Two managers can share a category (BuildingAddons): each queue is walked once.
						if (!refFlightSeen.Add(queue))
							continue;

						if (used == refFlightQueues.Count)
							refFlightQueues.Add([]);

						var entries = refFlightQueues[used++];
						entries.Clear();
						foreach (var item in queue.AllQueued())
						{
							var isBound = Info.RefineryTypes.Contains(item.Item)
								&& (RefDemandBinds(queue.Actor, item.Item) || (item.Done && RefPlacementMarkLive(item)));
							entries.Add((item.Item, isBound));
						}
					}
				}

				for (var i = used; i < refFlightQueues.Count; i++)
					refFlightQueues[i].Clear();

				refFlightCount = RefineryInFlightCA.Count(refFlightQueues, Info.RefineryTypes);
			}

			return refFlightCount.Unbound + (refSweepStartTick == now ? refSweepStarts : 0);
		}

#if CAMEO_DEV_LOGGING
		// G-REF-0 (CONSOLIDATE_FINISH_ROW_G_DESIGN_02 section 4), DEV only: state of the row ref_owner_shadow. The last values written per (gate, candidate), and scratch for the queue walk.
		IBotBuildingPickObserver[] refShadowObservers;
		readonly Dictionary<(string Gate, string Candidate, string Caller), (int Unclaimed, int HeadOnlyUsed, int HeadOnly, int All, int Bound, int Unbound, int DoneItems, bool OrderMarker, bool VerdictNow, bool PlannerWants)> refShadowLast = [];
		readonly List<List<(string Item, bool Bound)>> refShadowQueues = [];
		readonly HashSet<ProductionQueue> refShadowSeen = [];
		readonly HashSet<ExpansionDemand> refShadowUsed = [];

		// The queue walk's result, kept for the rest of the world tick (one walk per tick per player).
		int refShadowWalkTick = -1;
		(int All, int Bound, int Unbound, int HeadOnly) refShadowCount;
		int refShadowDoneItems;
		bool refShadowOrderMarker;

		// A demand binds at most ONE queued refinery: the first entry with its item name on its producer (review condition C1: bound is a property of each queued item).
		// ReservedClaim != null is the builder's side of the binding; it does not prove the planner still holds the reservation.
		bool RefShadowDemandBinds(Actor producer, string item)
		{
			foreach (var demand in ExpansionDemands.Values)
				if (demand.ReservedClaim != null && demand.RefineryProducer == producer && demand.RefineryItem == item && refShadowUsed.Add(demand))
					return true;

			return false;
		}
#endif

		/// <summary>
		/// G-REF-0 (row ref_owner_shadow), DEV only: compiled out of a release build together with its arguments, and nothing is read back. One row per change of the values per
		/// (gate, candidate): the law's unclaimed anchors and in-flight count next to RefineryInFlightCA's counts over every base-builder queue (each queue once, every position).
		/// <paramref name="headOnlyUsed"/> below 0 = the caller is a bypass: the count the law would use is read here.
		/// Bound per item: a demand's reserved binding (RefShadowDemandBinds), or a READY item whose placement order is pending (the queue manager's per-item marker; under the law every
		/// placement order follows a claim or site commit). That marker exists only while a queue-transition observer is registered: order_marker = false in the row means READY items
		/// were counted unbound, and done_items shows how many could be affected.
		/// </summary>
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		public void RefOwnerShadowDev(string gate, ActorInfo candidate, int headOnlyUsed, bool verdictNow, string caller)
		{
#if CAMEO_DEV_LOGGING
			if (candidate == null)
				return;

			refShadowObservers ??= world.WorldActor.TraitsImplementing<IBotBuildingPickObserver>().ToArray();
			if (refShadowObservers.Length == 0)
				return;

			var law = RefineryLawProvider();
			var unclaimed = law != null ? law.UnclaimedAnchorsInReach : -1;
			if (headOnlyUsed < 0)
			{
				headOnlyUsed = 0;
				foreach (var r in Info.RefineryTypes)
					if (BuildingsBeingProduced != null && BuildingsBeingProduced.TryGetValue(r, out var n))
						headOnlyUsed += n;
			}

			// PERF: this function is asked several times per bot tick and FindQueues walks the player's queues, so the queue walk runs at most once per world tick;
			// later calls in the same tick reuse its counts (a refinery queued later in that tick shows in the next tick's row).
			if (refShadowWalkTick != world.WorldTick)
			{
				refShadowWalkTick = world.WorldTick;
				refShadowSeen.Clear();
				refShadowUsed.Clear();
				var used = 0;
				refShadowDoneItems = 0;
				refShadowOrderMarker = true;
				foreach (var builder in builders)
				{
					if (builder == null)
						continue;

					foreach (var queue in AIUtils.FindQueues(player, builder.Category))
					{
						// Two managers can share a category (BuildingAddons): each queue is walked once.
						if (!refShadowSeen.Add(queue))
							continue;

						if (!builder.PlacementOrderMarkerLiveDev)
							refShadowOrderMarker = false;

						if (used == refShadowQueues.Count)
							refShadowQueues.Add([]);

						var entries = refShadowQueues[used++];
						entries.Clear();
						foreach (var item in queue.AllQueued())
						{
							var isBound = false;
							if (Info.RefineryTypes.Contains(item.Item))
							{
								if (item.Done)
									refShadowDoneItems++;

								isBound = RefShadowDemandBinds(queue.Actor, item.Item) || (item.Done && builder.PlacementOrderPendingDev(queue, item));
							}

							entries.Add((item.Item, isBound));
						}
					}
				}

				for (var i = used; i < refShadowQueues.Count; i++)
					refShadowQueues[i].Clear();

				refShadowCount = RefineryInFlightCA.Count(refShadowQueues, Info.RefineryTypes);
			}

			var count = refShadowCount;
			var doneItems = refShadowDoneItems;
			var orderMarker = refShadowOrderMarker;
			// caller = the method that asked (the roll paths are ChooseBuildingToBuildCore and ChooseOpeningBuilding); plannerWants = the planner's last wantsRefinery (set at its replan).
			var plannerWants = law != null && law.WantsRefineryAtExpansionTarget;
			var key = (gate, candidate.Name, caller ?? "?");
			var now = (unclaimed, headOnlyUsed, count.HeadOnly, count.All, count.Bound, count.Unbound, doneItems, orderMarker, verdictNow, plannerWants);
			if (refShadowLast.TryGetValue(key, out var last) && last == now)
				return;

			refShadowLast[key] = now;
			foreach (var o in refShadowObservers)
				o.RefOwnerShadow(player, world.WorldTick, gate, candidate.Name, caller ?? "?", plannerWants, unclaimed, headOnlyUsed, count.HeadOnly, count.All, count.Bound, count.Unbound, doneItems,
					orderMarker, verdictNow, law != null && unclaimed <= count.Unbound);
#endif
		}

		// Require at least one refinery, unless we can't build it. REF-1 (§12.24 v2): under the refinery law the
		// count is irrelevant — adequate iff no anchor is claimable (unclaimed <= in-flight ends the want).
		public bool HasAdequateRefineryCount() => AdequateReason() != RefineryAdequacy.Inadequate;

		// CONSOLIDATE-03 P3: the first true sub-condition of the old HasAdequateRefineryCount, evaluated in the same short-circuit order (the law provider and ExpansionWantsRefinery are read in the same order).
		public RefineryAdequacy AdequateReason()
		{
			if (Info.RefineryTypes.Count == 0)
				return RefineryAdequacy.NoTypes;

			if (RefineryLawProvider() != null
				? ExpansionWantsRefinery() == null
				: AIUtils.CountActorByCommonName(RefineryBuildings) >= OptimalRefineryCount()
					&& ExpansionWantsRefinery() == null)
				return RefineryAdequacy.Met;

			if (!PowerPlantConditionMet())
				return RefineryAdequacy.NoPowerPlant;

			return AIUtils.CountActorByCommonName(ConstructionYardBuildings) == 0 ? RefineryAdequacy.NoYard : RefineryAdequacy.Inadequate;
		}

		/// <summary>HARV-VALUE-02: the refinery count the base plan wants (the optimal count), the base of the spawner miner edge.</summary>
		public int PlannedRefineryCount() => OptimalRefineryCount();

		int OptimalRefineryCount() =>
			AIUtils.CountActorByCommonName(ProductionBuildings) > 0
			? Info.InititalMinimumRefineryCount + Info.AdditionalMinimumRefineryCount + (AIUtils.CountActorByCommonName(ConstructionYardBuildings) - 1) * Info.RefineriesPerBase
			: Info.InititalMinimumRefineryCount;

		bool HasMinimalRefineryCount()
		{
			var has = AIUtils.CountActorByCommonName(RefineryBuildings) >= Info.InititalMinimumRefineryCount;
			if (has)
				refineryEverOwned = true;

			return has;
		}

		public bool HasAdequateProductionCount() =>
			Info.ProductionTypes.Count == 0 ||
			AIUtils.CountActorByCommonName(ProductionBuildings) > 0;

		public bool HasCompletedPowerPlant() => AIUtils.CountActorByCommonName(powerBuildings) > 0;

		public bool OpeningBarracksPriorityCompleted => openingBarracksPriorityCompleted;

		public bool HasBuiltOrQueuedBarracks() =>
			AIUtils.CountActorByCommonName(barracksBuildings) > 0 || CountQueuedBuildings(Info.BarracksTypes) > 0;

		public bool HasQueuedBarracks() => CountQueuedBuildings(Info.BarracksTypes) > 0;

		public bool HasQueuedPowerPlant() => CountQueuedBuildings(Info.PowerTypes) > 0;

		public bool CanTrainOpeningDefense =>
			UsesBarracksFirstOpening && openingRefineryCostCommitted && !HasMinimalRefineryCount() && HasQueuedRefinery();

		bool UsesBarracksFirstOpening => botLimits != null && botLimits.Info.PrioritizeBarracksBeforeRefinery
			&& BarracksFirstFaction;

		bool HasQueuedRefinery() => CountQueuedBuildings(Info.RefineryTypes) > 0;

		public void RecordOpeningStructureQueued(ProductionQueue queue, ActorInfo actorInfo)
		{
			NoteOpeningBanStart(actorInfo.Name);
			NoteRef2Hold02Start();

			if (!UsesBarracksFirstOpening || openingRefineryCostCommitted)
				return;

			var cost = ProductionCost(queue, actorInfo);
			if (Info.PowerTypes.Contains(actorInfo.Name))
				openingPowerCommittedCost += cost;
			else if (Info.BarracksTypes.Contains(actorInfo.Name) && !openingBarracksCostCommitted)
			{
				openingBarracksCommittedCost = cost;
				openingBarracksCostCommitted = true;
			}
			else if (Info.RefineryTypes.Contains(actorInfo.Name) && openingBarracksPriorityCompleted)
			{
				// Custom maps may start with opening structures already present instead of producing them.
				if (openingPowerCommittedCost == 0)
					openingPowerCommittedCost = powerBuildings.Actors.Where(a => !a.IsDead)
						.Sum(a => ProductionCost(queue, a.Info));

				if (!openingBarracksCostCommitted)
				{
					var barracks = barracksBuildings.Actors.OrderBy(a => a.ActorID).FirstOrDefault(a => !a.IsDead);
					if (barracks != null)
					{
						openingBarracksCommittedCost = ProductionCost(queue, barracks.Info);
						openingBarracksCostCommitted = true;
					}
				}

				openingRefineryCommittedCost = cost;
				openingRefineryCostCommitted = true;
				AIUtils.BotDebug("AI: {0} reserved {1} of {2} starting credits for the opening economy; {3} remain for early defense.",
					player, OpeningStructureCommittedCost, openingStartingCash, OpeningDefenseBudget);
			}
		}

		public bool TryCommitOpeningDefenseCost(int cost)
		{
			if (!CanTrainOpeningDefense || cost <= 0 || openingDefenseCommittedCost + cost > OpeningDefenseBudget)
				return false;

			openingDefenseCommittedCost += cost;
			return true;
		}

		int OpeningStructureCommittedCost =>
			openingPowerCommittedCost + openingBarracksCommittedCost + openingRefineryCommittedCost;

		int OpeningDefenseBudget => Math.Max(0, openingStartingCash - OpeningStructureCommittedCost);

		int CountQueuedBuildings(IReadOnlySet<string> buildingTypes) =>
			Info.BuildingQueues.Concat(Info.DefenseQueues)
				.Distinct()
				.SelectMany(category => AIUtils.FindQueues(player, category))
				.Distinct()
				.SelectMany(queue => queue.AllQueued())
				.Count(item => buildingTypes.Contains(item.Item));

		void SellUselessRefinery(IBot bot)
		{
			// Sell one refinery each time. Perserve at least one refinery
			var refineries = world.ActorsHavingTrait<Refinery>().Where(a => a.Owner == player).ToArray();

			if (refineries.Length <= Info.InititalMinimumRefineryCount + Info.AdditionalMinimumRefineryCount)
				return;

			for (var i = 0; i < refineries.Length; i++)
			{
				// StarCraft and Warcraft headquarters also accept resources. Keep them
				// in the refinery count, but never sell them as redundant drop-off sites.
				if (Info.ConstructionYardTypes.Contains(refineries[i].Info.Name))
				{
					AIUtils.BotDebug("AI ({0}): Preserving headquarters during refinery cleanup: {1}", player.ClientIndex, refineries[i]);
					continue;
				}

				for (var j = i + 1; j < refineries.Length; j++)
				{
					if ((refineries[i].Location - refineries[j].Location).LengthSquared <= Info.SellRefineryTooCloseCellDistance * Info.SellRefineryTooCloseCellDistance)
					{
						if (SellBeforeLossOn && !SellLossReserve(refineries[i], true))
							return;
						bot.QueueOrder(new Order("Sell", refineries[i], Target.FromActor(refineries[i]), false));
#if CAMEO_DEV_LOGGING
						if (SellBeforeLossOn)
							SellLossOrderEmitted(refineries[i], true);
#endif
						return;
					}
				}

				if (ResourceMapModule != null &&
					!world.Map.FindTilesInAnnulus(refineries[i].Location, 0, Info.SellRefineryNoResourceDistance)
					.Any(c => ResourceMapModule.Info.ValuableResourceTypes.Contains(resourceLayer.GetResource(c).Type))
					&& !world.FindActorsInCircle(refineries[i].CenterPosition, WDist.FromCells(Info.SellRefineryNoResourceDistance))
					.Any(a => ResourceMapModule.Info.ResourceCreatorTypes.Contains(a.Info.Name)))
				{
					if (SellBeforeLossOn && !SellLossReserve(refineries[i], true))
						return;
					bot.QueueOrder(new Order("Sell", refineries[i], Target.FromActor(refineries[i]), false));
#if CAMEO_DEV_LOGGING
					if (SellBeforeLossOn)
						SellLossOrderEmitted(refineries[i], true);
#endif
					return;
				}
			}
		}

		/// <summary>
		/// ECON-A (§2/§6): per-tick demand lifecycle — expire dead/stuck/claimed-away MCVs, follow a
		/// Transform's ReplacedByActor (deploy = conyard lands; relocate = the journey continues on the
		/// new actor), refresh the liveness window while it is en route, recompute ETAs on cadence, and
		/// verify queue bindings once the order-latency grace has passed. Deterministic: iterates in
		/// ActorID order, never on dictionary enumeration order.
		/// </summary>
		void SweepExpansionDemands(IBot bot)
		{
			if (ExpansionDemands.Count == 0)
				return;

			var now = world.WorldTick;
			var leases = BotUnitLeases.Of(player);
			foreach (var demand in ExpansionDemands.Values.OrderBy(d => d.Mcv.ActorID).ToList())
			{
				var mcv = demand.Mcv;

				// ECON-A-FIX (R3): the transform edge fires exactly once — ReplacedByActor stays readable
				// on the disposed MCV forever, so it is gated on Deployed (the consumed marker). A yard
				// replacement deploys; a live own non-yard relocates the demand onto it; an unusable or
				// foreign-owned replacement (disposed, dead, lost, captured) ends the journey — the
				// demand expires instead of latching onto a corpse or an enemy's yard.
				if (!demand.Deployed && mcv != null && mcv.ReplacedByActor != null)
				{
					var next = mcv.ReplacedByActor;
					var usable = !next.Disposed && !next.IsDead && next.IsInWorld && next.Owner == player;
					var transition = BaseBuilderQueueEvalCA.ExpansionTransform(
						alreadyDeployed: false, hasReplacement: true,
						replacementUsable: usable, replacementYard: usable && Info.ConstructionYardTypes.Contains(next.Info.Name));

					if (transition == BaseBuilderQueueEvalCA.ExpansionTransformTransition.Deploy)
					{
						// Deployed: the conyard exists — the Done items release through the normal
						// placement path this tick (the queue managers see Deployed and stop holding).
						// The window is set once here — every later sweep skips this branch (the
						// transform edge is consumed) — and the builder nudge fires exactly once.
						demand.Deployed = true;
						demand.DeployedYard = next;
						demand.DeployedYardLoc = next.Location;
						demand.ExpiresTick = now + Info.ExpansionDemandIdleTicks;
						ExpansionMcvLease.Release(leases, mcv, demand.LeaseToken);
						demand.LeaseToken = 0;
						foreach (var builder in builders)
							BaseBuilderQueueEvalCA.MakeQueueSweepDue(ref builder.WaitCooldown, now);
					}
					else if (transition == BaseBuilderQueueEvalCA.ExpansionTransformTransition.Relocate)
					{
						// Relocation (conyard→MCV) or another non-yard transform: the journey continues
						// on the replacement actor — re-key both records and the lease so the demand
						// follows it.
						RequestedRefineries.Remove(mcv);
						RequestedRefineries[next] = (demand.ConyardLoc, demand.ResourceLoc);
						ExpansionDemands.Remove(mcv);
						ExpansionMcvLease.Release(leases, mcv, demand.LeaseToken);
						demand.Mcv = next;
						ExpansionDemands[next] = demand;
						var relocated = ExpansionMcvLease.Acquire(leases, next, Info.ExpansionDemandIdleTicks, out var relocatedToken);
						demand.LeaseToken = relocatedToken;
						if (!relocated)
						{
							ExpireExpansionDemand(bot, demand);
							continue;
						}
						demand.ExpiresTick = now + Info.ExpansionDemandIdleTicks;
						continue;
					}
					else
					{
						ExpireExpansionDemand(bot, demand);
						continue;
					}
				}
				else if (!demand.Deployed &&
					(mcv == null || mcv.Disposed || mcv.IsDead || !mcv.IsInWorld || mcv.Owner != player
						|| !RequestedRefineries.ContainsKey(mcv)))
				{
					// ECON-A-FIX (R4): death, disposal, capture and a consumed request all lapse the
					// demand — none of them waits for the idle window.
					ExpireExpansionDemand(bot, demand);
					continue;
				}
				else if (!demand.Deployed)
				{
					// ECON-A-FIX (R4): the expansion order issuer holds the MCV's lease while the journey is
					// ours — the spec's "active while the MCV holds the expansion lease" contract, claimed
					// at posting and re-claimed every sweep as the heartbeat. A foreign owner's lease
					// (takeover, emergency preempt) makes the claim fail; so does losing the unit.
					var heartbeat = ExpansionMcvLease.Acquire(leases, mcv, Info.ExpansionDemandIdleTicks, demand.LeaseToken, out var heartbeatToken);
					demand.LeaseToken = heartbeatToken;
					if (!heartbeat)
					{
						ExpireExpansionDemand(bot, demand);
						continue;
					}

					// ECON-A-FIX2 (R4): the chain's last positional target must still aim at the deploy
					// neighbourhood — a redirected MCV (DeployMcvs reposts only idle ones, so a
					// mid-flight redirect otherwise kept the stale demand forever) lapses here.
					var journey = JourneyState(mcv, demand);
					if (journey == BaseBuilderQueueEvalCA.ExpansionJourneyState.Redirected)
					{
						ExpireExpansionDemand(bot, demand);
						continue;
					}

					// ECON-A-FIX2 (R4): renewal requires a provably ongoing journey — a committed
					// chain on a non-idle traveller, or a unit-less actor (a conyard waiting to
					// undeploy) whose continued existence IS the in-flight relocation. An
					// indeterminate, targetless chain — a WaitFor with a false predicate, a stalled
					// Turn — no longer renews: the outstanding ExpiresTick is the bounded silence
					// grace, so silence cannot keep a demand alive forever.
					if (BaseBuilderQueueEvalCA.JourneyRenewsDemand(journey, mcv.IsIdle, mcv.TraitOrDefault<Mobile>() != null))
						demand.ExpiresTick = now + Info.ExpansionDemandIdleTicks;

					if (now >= demand.ExpiresTick)
					{
						ExpireExpansionDemand(bot, demand);
						continue;
					}

					if (demand.NextEtaCooldown.Ready(now))
						RefreshExpansionEta(demand);
				}
				else if (demand.DeployedYard == null || demand.DeployedYard.Disposed || demand.DeployedYard.IsDead
					|| !demand.DeployedYard.IsInWorld || demand.DeployedYard.Owner != player)
				{
					// ECON-A-FIX (R3): the committed actor after deploy is the yard — the outpost died,
					// was captured, or undeployed away. The demand ends with it (bound items unwind for
					// their refund) instead of leaking bindings onto a corpse.
					ExpireExpansionDemand(bot, demand);
					continue;
				}

				VerifyDemandBinding(demand, isRefinery: true, now);
				VerifyDemandBinding(demand, isRefinery: false, now);

				// ECON-A-FIX (R6): the bound refinery's anchor reservation renews with the demand — a
				// lost hold (the anchor got served, parked or committed elsewhere) just falls back to a
				// fresh claim at placement; the law's one-refinery-per-anchor rule stands either way.
				// REPAIR-B3: the renewal refreshes the whole covered set under the current model
				// version — holds on members that drifted out of coverage lapse at their own expiry.
				if (demand.ReservedClaim is { })
					BaseBuilderQueueEvalCA.RenewRefineryReservation(
						RefineryLawProvider(), demand, now + Info.ExpansionDemandIdleTicks);

				// Deployed and fully placed/cleared — done.
				if (demand.Deployed && demand.Unbound && now >= demand.ExpiresTick)
				{
					RequestedRefineries.Remove(demand.Mcv);
					ExpansionDemands.Remove(demand.Mcv);
				}
			}
		}

		/// <summary>
		/// ECON-A-FIX2 (R4): where the traveller's activity chain leaves the journey — Move reports its
		/// destination (or remaining path) through the public GetTargets seam; TransformsIntoMobile
		/// persists the redeploy destination into the emergent MCV's own chain. The last positional
		/// target decides: Committed while it aims inside the deploy slack, Redirected once it aims
		/// elsewhere, Indeterminate while the chain reports no positional target at all.
		/// </summary>
		BaseBuilderQueueEvalCA.ExpansionJourneyState JourneyState(Actor mcv, ExpansionDemand demand)
		{
			var sawTarget = false;
			var lastNear = false;
			foreach (var t in ActivityTargets(mcv, mcv.CurrentActivity))
			{
				if (t.Type == TargetType.Invalid)
					continue;

				sawTarget = true;
				lastNear = (world.Map.CellContaining(t.CenterPosition) - demand.ConyardLoc).Length <= ExpansionJourneySlackCells;
			}

			return BaseBuilderQueueEvalCA.ExpansionJourney(sawTarget, lastNear);
		}

		/// <summary>Every target a chain reports — each activity's own, then its child's, then its next's.</summary>
		static IEnumerable<Target> ActivityTargets(Actor self, Activity activity)
		{
			for (var a = activity; a != null; a = a.NextActivity)
			{
				var targets = a.GetTargets(self);
				if (targets != null)
					foreach (var t in targets)
						yield return t;

				if (a.ChildActivity != null)
					foreach (var t in ActivityTargets(self, a.ChildActivity))
						yield return t;
			}
		}

		/// <summary>
		/// ECON-A (§6): expiry unwinds the demand — a still-building or held item is cancelled for its
		/// normal refund (a Done item refunds the full paid amount), except a held Ready refinery that
		/// the law can re-adopt on another anchor: it converts to a normal queued refinery instead.
		/// </summary>
		void ExpireExpansionDemand(IBot bot, ExpansionDemand demand)
		{
			var law = RefineryLawProvider();

			// ECON-A-FIX (R6): the demand's anchor hold ends with it — released before the re-adopt check
			// so a still-Ready refinery may legally re-claim that very anchor as an ordinary item.
			// REPAIR-B3: owner-keyed release — the admission-time covered set may have drifted since
			// (members taken/covered/re-modelled); a recomputed set could leak a live hold.
			if (demand.ReservedClaim != null)
				BaseBuilderQueueEvalCA.ReleaseRefineryReservations(law, demand);

			// ECON-A-FIX (R4): the traveller's expansion-issuer lease is released on every
			// lapse path (the registry prunes a dead unit's lease on its own cadence regardless).
			ExpansionMcvLease.Release(BotUnitLeases.Of(player), demand.Mcv, demand.LeaseToken);

			if (demand.RefineryItem != null)
			{
				// REF-2 P1a (retained-refinery): a completed law-path refinery is never cancelled on
				// expiry — it converts to a normal queued refinery outright, and its own placement
				// sweeps retry preferred claims then the widened fallback forever. The old extra
				// clause `law.NextRefineryClaim(null) != null` gated retention on a claim existing
				// this instant AND silently spent that anchor's offer streak — both dropped.
				var readopted = law != null
					&& ItemDone(demand.RefineryProducer, demand.RefineryItem);
				if (!readopted)
				{
					// F2: held is not settled. A held cancel leaves the entry queued — the
					// demand retires and the queue layer's sweeps own the retained item's
					// placement retry (its protection gate keeps it queued; the placement
					// sweeps place it) — the same re-adoption route a readopted refinery
					// takes. Only Issued/Absent means the queue entry is gone.
					var disposition = CancelDemandItem(bot, demand.RefineryProducer, demand.RefineryItem);
					if (disposition is DemandCancelDisposition.AmbiguousHold or DemandCancelDisposition.ProtectionHold)
						AIUtils.BotDebug("AI ({0}): demand-unwind cancel of {1} on {2} held ({3}); the item stays queued and is re-adopted by the queue layer's placement sweep.",
							player.ClientIndex, demand.RefineryItem, demand.RefineryProducer, disposition);
				}

				demand.UnbindRefinery();
			}

			if (demand.DefenceItem != null)
			{
				var disposition = CancelDemandItem(bot, demand.DefenceProducer, demand.DefenceItem);
				if (disposition is DemandCancelDisposition.AmbiguousHold or DemandCancelDisposition.ProtectionHold)
					AIUtils.BotDebug("AI ({0}): demand-unwind cancel of {1} on {2} held ({3}); the item stays queued and is re-adopted by the queue layer's placement sweep.",
						player.ClientIndex, demand.DefenceItem, demand.DefenceProducer, disposition);

				demand.UnbindDefence();
			}

			RequestedRefineries.Remove(demand.Mcv);
			ExpansionDemands.Remove(demand.Mcv);
		}

		static bool ItemDone(Actor producer, string item)
		{
			if (producer == null || producer.Disposed || producer.IsDead)
				return false;

			return producer.TraitsImplementing<ProductionQueue>()
				.Any(q => q.AllQueued().Any(i => i.Item == item && i.Done));
		}

		/// <summary>
		/// F2 (Sol adjudication of 9d997eb58): the demand-unwind cancel is name-bound — the
		/// intended ProductionItem is provable ONLY when exactly one same-name entry exists
		/// across the producer's queues on an enabled queue (engine CancelProduction runs on
		/// every enabled ProductionQueue trait and removes the last same-name entry on each,
		/// so anything beyond unique either settles a sibling or removes several entries).
		/// A certificate alone never establishes request identity. Held ≠ settled: a held
		/// item stays queued and the queue layer's sweeps own its placement retry — the
		/// same re-adoption route a retained refinery takes when the demand retires.
		/// </summary>
		DemandCancelDisposition CancelDemandItem(IBot bot, Actor producer, string item)
		{
			if (producer == null || producer.Disposed || producer.IsDead)
				return DemandCancelDisposition.Absent;

			var sameName = 0;
			var onEnabledQueue = 0;
			foreach (var q in producer.TraitsImplementing<ProductionQueue>())
			{
				var n = q.AllQueued().Count(i => i.Item == item);
				sameName += n;
				if (q.Enabled)
					onEnabledQueue += n;
			}

			world.Map.Rules.Actors.TryGetValue(item, out var cancelInfo);
			var disposition = BaseBuilderQueueEvalCA.DemandCancelVerdict(sameName, onEnabledQueue,
				BaseBuilderQueueEvalCA.EvaluatePlacementCancelProtection(cancelInfo,
					Info.RefineryTypes.Contains(item),
					Info.PowerTypes.Contains(item) || Info.BarracksTypes.Contains(item),
					null, null, null, null),
				RefineryLawProvider()?.RefineryFallbackCertificateCurrent(producer, item) ?? false);
			if (disposition != DemandCancelDisposition.Issued)
				return disposition;

			// NO-CANCEL-01 (row bb_no_cancel, site 1, designs _17/_17B): the certificate proves "no legal cell" only for a READY entry, and it is keyed by
			// item name, so it can still be current while the single same-name entry is a new one in progress. Row on: only a Done entry (the instance
			// Order.CancelProduction would remove) may be cancelled; an in-progress one becomes a ProtectionHold (the item stays queued, the demand retires,
			// the queue layer's placement sweep owns it) before any record or order. Row off = the code below byte for byte.
			var noCancelOn = NoCancelArmed;
			var entryDone = false;
			if (noCancelOn)
			{
				foreach (var q in producer.TraitsImplementing<ProductionQueue>())
				{
					if (!q.Enabled)
						continue;

					var bound = BaseBuilderQueueEvalCA.CancelBindTarget(q.AllQueued(), i => i.Item, item, null);
					if (bound != null)
					{
						entryDone = bound.Done;
						break;
					}
				}
			}

			var gated = NoCancelGatesCA.DemandCancelGate(disposition, noCancelOn, entryDone);
			if (gated != DemandCancelDisposition.Issued)
			{
				TraceNoCancel(noCancelOn, "CANCEL-SUPPRESSED", 1, item, producer);
				return gated;
			}

			// REPLAY-HEALTH-LOGGER (F4): register the demand cancel so the owning manager's
			// probe resolves it as Cancelled/DemandCancel instead of an UNKNOWN removal.
			if (builders != null)
				foreach (var b in builders)
					b?.NoteExternalCancel(producer, item);

			TraceNoCancel(noCancelOn, "CANCEL-UNPLACEABLE", 1, item, producer);
			bot.QueueOrder(Order.CancelProduction(producer, item, 1));
			return DemandCancelDisposition.Issued;
		}

		/// <summary>
		/// The bound item left its queue (placed or cancelled elsewhere) — release the binding. Inside
		/// the order-latency grace window an absent item is still the queued order in flight, so the
		/// binding survives until the grace expires.
		/// </summary>
		void VerifyDemandBinding(ExpansionDemand demand, bool isRefinery, int now)
		{
			var item = isRefinery ? demand.RefineryItem : demand.DefenceItem;
			if (item == null)
				return;

			var producer = isRefinery ? demand.RefineryProducer : demand.DefenceProducer;
			var queuedTick = isRefinery ? demand.RefineryQueuedTick : demand.DefenceQueuedTick;

			if (producer != null && !producer.Disposed
				&& producer.TraitsImplementing<ProductionQueue>().Any(q => q.AllQueued().Any(i => i.Item == item)))
				return;

			if (now - queuedTick < OrderGraceTicks)
				return;

			// ECON-A-FIX (R6): an unwound refinery binding releases its anchor hold — the anchor goes
			// back on the market before the demand could re-bind or expire around it.
			if (isRefinery)
			{
				// REPAIR-B3: owner-keyed release frees the whole (possibly drifted) reserved set.
				if (demand.ReservedClaim != null)
					BaseBuilderQueueEvalCA.ReleaseRefineryReservations(RefineryLawProvider(), demand);

				demand.UnbindRefinery();
			}
			else
			{
				demand.UnbindDefence();
			}
		}

		/// <summary>
		/// ECON-A (§2): etaTick = now + travelEstimate + deployDuration — PathFinder distance for the
		/// MCV's locomotor over its nominal speed, recomputed on cadence (the MCV may detour). An
		/// unreachable path lands the ETA at far-future so the demand idles out through ExpiresTick.
		/// The defence pick is (re)taken here too: null means nothing was affordable — retried on every
		/// recompute; a chosen type is sticky so the queue never thrashes between candidates.
		/// </summary>
		void RefreshExpansionEta(ExpansionDemand demand)
		{
			var now = world.WorldTick;
			var travel = EstimateTravelTicks(demand.Mcv, demand.ConyardLoc);
			demand.EtaTick = travel == int.MaxValue ? int.MaxValue : now + travel + Info.ExpansionDeployTicks;
			demand.NextEtaCooldown.Start(now, Info.ExpansionEtaIntervalTicks);
			if (demand.DefenceType == null)
				demand.DefenceType = ChooseDemandDefence(demand.EtaTick);
		}

		/// <summary>
		/// ECON-A-FIX (R1): the honest-travel estimate — a terrain-only search (BlockedByActor.None) plus
		/// a custom cell cost that blocks exactly the obstacles we KNOW: own units, occupants of
		/// currently visible cells, and remembered frozen-under-fog footprints. The live Immovable
		/// graph is never consulted, so an unseen enemy building can neither block nor unblock the
		/// estimate — the production schedule provably does not depend on fog-hidden state.
		/// ECON-A-FIX (R2): the result path runs target-to-source; its length is the sum of its own
		/// consecutive segments only — no source-to-first-cell chord.
		/// </summary>
		int EstimateTravelTicks(Actor mcv, CPos target)
		{
			var mobile = mcv.TraitOrDefault<Mobile>();
			if (mobile == null || pathFinder == null)
				return 0;

			var remembered = FrozenBlockedCells(mcv, mobile);
			OpenRA.Mods.CA.Traits.SafeRouteCA.CountPlain(mcv.Owner);
#if CAMEO_DEV_LOGGING
			var routeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var path = pathFinder.FindPathToTargetCell(mcv, new[] { mcv.Location }, target,
				BlockedByActor.None, EtaCellCost(mcv, mobile, remembered), ignoreActor: mcv);
#if CAMEO_DEV_LOGGING
			OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(mcv.Owner, "base_mcv_eta", routeStart);
#endif
			if (path.Count == 0)
				return int.MaxValue;

			return BaseBuilderQueueEvalCA.ExpansionTravelTicks(
				BaseBuilderQueueEvalCA.ExpansionPathLength(path, c => world.Map.CenterOfCell(c)),
				mobile.MovementSpeedForCell(mcv.Location));
		}

		/// <summary>
		/// ECON-A-FIX (R1): the per-cell cost of the honest search — PathCostForInvalidPath only where a
		/// KNOWN immovable obstacle stands (Locomotor.IsBlockedBy's Immovable predicate re-evaluated
		/// over remembered/visible/own occupants instead of the full ActorMap), else 0.
		/// ECON-A-FIX2 (R1): KNOWN is per-actor legality — CanBeViewedByPlayer, not the cell: a revealed
		/// cell does not reveal a cloaked or otherwise hidden actor standing on it.
		/// </summary>
		Func<CPos, int> EtaCellCost(Actor mcv, Mobile mobile, IReadOnlySet<CPos> remembered)
		{
			var crushes = mobile.Locomotor.Info.Crushes;
			return cell =>
			{
				if (remembered != null && remembered.Contains(cell))
					return PathGraph.PathCostForInvalidPath;

				foreach (var other in world.ActorMap.GetActorsAt(cell))
				{
					if (other == mcv)
						continue;

					var otherMobile = other.OccupiesSpace as Mobile;
					var movable = otherMobile != null && !otherMobile.IsTraitDisabled && !otherMobile.IsTraitPaused && !otherMobile.IsImmovable;
					var moving = movable && otherMobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal);
					var allied = movable && player.RelationshipWith(other.Owner) == PlayerRelationship.Ally;
					var removable = other.TraitOrDefault<ITemporaryBlocker>() is { } tb && tb.CanRemoveBlockage(other, mcv);
					var transit = other.OccupiesSpace is Building building && building.TransitOnlyCells().Contains(cell);
					var crushable = false;
					foreach (var c in other.Crushables)
						if (c.CrushableBy(other, mcv, crushes))
						{
							crushable = true;
							break;
						}

					if (BaseBuilderQueueEvalCA.EtaOccupantBlocks(
						known: other.Owner == player || other.CanBeViewedByPlayer(player), movable, allied, moving, removable, transit, crushable))
						return PathGraph.PathCostForInvalidPath;
				}

				return 0;
			};
		}

		/// <summary>
		/// ECON-A-FIX2 (R1): the cells remembered frozen-under-fog footprints still block for the MCV —
		/// the frozen layer is the legal record of what we last saw, and ONLY that record is read.
		/// fa.Actor is deliberately never dereferenced: the layer hands out the live backing while it
		/// lives, so reading its traits would leak current hidden state — Sol's probe killed the
		/// backing under fog and watched the blocker set change. Hidden records (the occupant was
		/// masked at last sight) contribute nothing. Removable mirrors the live check on remembered
		/// facts: a temporary blocker (gate, energy wall) lifts for a remembered-friendly owner; a
		/// DoesNotBlock lifts when our MCV's own target types overlap its remembered admission set —
		/// both sides of that comparison are legal knowledge.
		/// </summary>
		HashSet<CPos> FrozenBlockedCells(Actor mcv, Mobile mobile)
		{
			var layer = player.PlayerActor.TraitOrDefault<FrozenActorLayer>();
			if (layer == null)
				return null;

			var crushes = mobile.Locomotor.Info.Crushes;
			var mcvTargetTypes = mcv.GetEnabledTargetTypes();
			var mcvMineImmune = mcv.Info.HasTraitInfo<MineImmuneInfo>();
			HashSet<CPos> blocked = null;
			foreach (var fa in layer.FrozenActorsInRegion(world.Map.AllCells))
			{
				if (!fa.IsValid || fa.Hidden || fa.Info.HasTraitInfo<MobileInfo>())
					continue;

				var info = fa.Info;
				var rememberedAllied = fa.Owner != null && player.RelationshipWith(fa.Owner) == PlayerRelationship.Ally;

				var removable = false;
				var crushable = false;
				foreach (var ti in info.TraitsInConstructOrder())
				{
					if (ti is DoesNotBlockInfo dnb)
						removable |= dnb.TargetTypes.IsEmpty || dnb.TargetTypes.Overlaps(mcvTargetTypes);
					else if (ti is ITemporaryBlockerInfo)
						// Gates and energy walls lift for friendly passers — the remembered owner is the fact.
						removable |= rememberedAllied;
					else if (ti is CrateInfo crate)
						crushable |= crushes.Contains(crate.CrushClass);
					else if (ti is MineInfo mine)
						crushable |= mine.CrushClasses.Overlaps(crushes) && !(mine.BlockFriendly && !mcvMineImmune && rememberedAllied);
					else if (ti.GetType().Name.EndsWith("CrushableInfo", StringComparison.Ordinal))
					{
						// CrushableInfo itself is internal to Common — the remembered record is read
						// off its static fields so it and any custom ICrushable info join the same rule.
						var type = ti.GetType();
						var classesOverlap = type.GetField("CrushClasses")?.GetValue(ti) is BitSet<CrushClass> classes && classes.Overlaps(crushes);
						var friendliesCrush = type.GetField("CrushedByFriendlies")?.GetValue(ti) is true;
						crushable |= BaseBuilderQueueEvalCA.RememberedCrushable(classesOverlap, friendliesCrush, rememberedAllied);
					}
				}

				// Transit-only is per-cell — only these footprint cells let the MCV through. The
				// building anchor is its footprint's top-left cell.
				var topLeft = new CPos(fa.Footprint.Min(p => p.U), fa.Footprint.Min(p => p.V));
				var transit = info.TraitInfoOrDefault<BuildingInfo>() is { } bi
					? new HashSet<CPos>(bi.TransitOnlyTiles(topLeft))
					: null;
				foreach (var puv in fa.Footprint)
				{
					var cell = ((MPos)puv).ToCPos(world.Map);
					if (BaseBuilderQueueEvalCA.FrozenOccupantBlocks(transit != null && transit.Contains(cell), removable, crushable))
						(blocked ??= new HashSet<CPos>()).Add(cell);
				}
			}

			return blocked;
		}

		/// <summary>Own cash + resources plus the measured income rate out to the ETA — integers only.</summary>
		int ProjectedCash(int atTick)
		{
			var projected = CashLedger.Bank(playerResources) + (long)projectedIncomePerTick * (atTick - world.WorldTick);
			return (int)Math.Min(int.MaxValue, Math.Max(0, projected));
		}

		void SampleExpansionIncome()
		{
			var now = world.WorldTick;
			if (incomeWindowStartTick < 0)
			{
				incomeWindowStartTick = now;
				incomeWindowStartEarned = CashLedger.Earned(playerResources);
				incomeWindowStartSpent = CashLedger.Spent(playerResources);
				return;
			}

			var elapsed = now - incomeWindowStartTick;
			if (elapsed < Info.ExpansionIncomeWindowTicks)
				return;

			projectedIncomePerTick = Math.Max(0, (CashLedger.Earned(playerResources) - incomeWindowStartEarned) / elapsed);
			projectedSpentPerTick = Math.Max(0, (CashLedger.Spent(playerResources) - incomeWindowStartSpent) / elapsed);
			incomeWindowStartTick = now;
			incomeWindowStartEarned = CashLedger.Earned(playerResources);
			incomeWindowStartSpent = CashLedger.Spent(playerResources);
		}

		/// <summary>BZ_production_scaling: the banked-cash persistence counter — an uninterrupted
		/// run above the difficulty-line bar; any dip below resets it. Ticks only under the arm.</summary>
		void UpdateProductionScaling()
		{
			if (CashLedger.Bank(playerResources) > ScalingCashBar)
				scalingCashHeldTicks++;
			else
				scalingCashHeldTicks = 0;
		}

		// S2 (FINDINGS_2026-10-12 §4): dedicated anti-air defences only after the bot has
		// fog-honestly observed an enemy air capability — a remembered aircraft or a
		// remembered aircraft-producing structure. No air-intel provider (classic) or a
		// provider not observing through fog keeps the pre-gate behaviour. Cached per tick:
		// one build evaluation may check several fraction entries.
		int airIntelTick = -1;
		bool airIntelOpen = true;
		HashSet<string> gatedAirDefences;

		internal bool DedicatedAntiAirAllowed
		{
			get
			{
				if (AaNeedSeenArmed)
					return AaNeedSeenGetAir(out var producer) > 0 || producer;

				if (airIntelTick != world.WorldTick)
				{
					airIntelTick = world.WorldTick;
					var provider = player.PlayerActor.TraitsImplementing<IBotEnemyAirIntelProvider>().FirstEnabledTraitOrDefault();
					airIntelOpen = provider == null || !provider.TryGetEnemyAirIntel(out var observed) || observed;
				}

				return airIntelOpen;
			}
		}

		/// <summary>The dedicated-AA members of <see cref="BaseBuilderBotModuleCAInfo.AntiAirTypes"/> — every
		/// armament air-only. Dual-role air/ground defences stay ungated (FINDINGS S2: the FutureTech
		/// multiturret is the ground defence too). Ruleset-derived once.</summary>
		internal bool IsGatedAirDefence(string name)
		{
			if (gatedAirDefences == null)
			{
				gatedAirDefences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (var n in Info.AntiAirTypes)
					if (world.Map.Rules.Actors.TryGetValue(n, out var ai) && BaseBuilderQueueEvalCA.IsDedicatedAntiAir(ai))
						gatedAirDefences.Add(n);
			}

			return gatedAirDefences.Contains(name);
		}

		/// <summary>
		/// ECON-A (§1): the strongest affordable defence for the demand — AttackBase buildings from
		/// Info.DefenseTypes that a defence queue can actually produce, affordable at the ETA against
		/// projected income; the eval's DefenceStrength ordering decides, ties on cost then name.
		/// </summary>
		string ChooseDemandDefence(int etaTick)
		{
			if (etaTick == int.MaxValue)
				return null;

			var projected = ProjectedCash(etaTick);
			var candidates = new List<(ActorInfo Info, int Strength, int Cost)>();
			foreach (var name in Info.DefenseTypes)
			{
				// S2: dedicated anti-air waits for fog-fair enemy air intel — the demand's
				// defence slot then takes the strongest anti-ground pick instead.
				if (!BaseBuilderQueueEvalCA.AirDefenceAdmits(IsGatedAirDefence(name), DedicatedAntiAirAllowed))
					continue;

				if (!world.Map.Rules.Actors.TryGetValue(name, out var info) || !info.HasTraitInfo<AttackBaseInfo>() || !AaNeedSeenCanStart(info))
					continue;

				int? cost = null;
				foreach (var category in Info.DefenseQueues)
				{
					foreach (var queue in AIUtils.FindQueues(player, category))
					{
						if (!queue.BuildableItems().Any(b => b.Name == name))
							continue;

						var itemCost = ProductionCost(queue, info);
						cost = cost == null ? itemCost : Math.Min(cost.Value, itemCost);
					}
				}

				if (cost == null)
					continue;

				candidates.Add((info, BaseBuilderQueueEvalCA.DefenceStrength(info), cost.Value));
			}

			return BaseBuilderQueueEvalCA.ChooseExpansionDefence(candidates, projected)?.Name;
		}

		/// <summary>The demand whose binding matches this queued item on this producer, or null.</summary>
		public ExpansionDemand DemandForQueuedItem(string item, Actor producer)
		{
			if (ExpansionDemands.Count == 0)
				return null;

			foreach (var demand in ExpansionDemands.Values)
			{
				if ((demand.RefineryProducer == producer && demand.RefineryItem == item)
					|| (demand.DefenceProducer == producer && demand.DefenceItem == item))
					return demand;
			}

			return null;
		}

		/// <summary>
		/// ECON-A (§4): the defence pre-build may hold its Ready item on any queue — except when that
		/// queue is the bot's only building producer, where the hold is allowed only within HoldSlack
		/// of the deploy ETA (a lone queue's blocked head would starve every building behind it).
		/// </summary>
		public bool DefenceHoldPermitted(ProductionQueue queue, ExpansionDemand demand, int now)
		{
			return BaseBuilderQueueEvalCA.DefenceHoldPermitted(BuildingProducerCount() <= 1,
				demand.EtaTick - now, Info.ExpansionHoldSlack);
		}

		int buildingProducerCountCached = -1;
		int buildingProducerCountTick = -1;
		int BuildingProducerCount()
		{
			var now = world.WorldTick;
			if (buildingProducerCountTick != now)
			{
				buildingProducerCountTick = now;
				buildingProducerCountCached = Info.BuildingQueues.Concat(Info.DefenseQueues).Distinct()
					.SelectMany(category => AIUtils.FindQueues(player, category))
					.Distinct()
					.Count();
			}

			return buildingProducerCountCached;
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			if (IsTraitDisabled)
				return null;

			var data = new List<MiniYamlNode>()
			{
				new("InitialBaseCenter", FieldSaver.FormatValue(initialBaseCenter)),
				new("DefenseCenter", FieldSaver.FormatValue(DefenseCenter)),
				new("OpeningBarracksPriorityCompleted", FieldSaver.FormatValue(openingBarracksPriorityCompleted)),
				new("OpeningStartingCashCaptured", FieldSaver.FormatValue(openingStartingCashCaptured)),
				new("OpeningStartingCash", FieldSaver.FormatValue(openingStartingCash)),
				new("OpeningPowerCommittedCost", FieldSaver.FormatValue(openingPowerCommittedCost)),
				new("OpeningBarracksCommittedCost", FieldSaver.FormatValue(openingBarracksCommittedCost)),
				new("OpeningBarracksCostCommitted", FieldSaver.FormatValue(openingBarracksCostCommitted)),
				new("OpeningRefineryCommittedCost", FieldSaver.FormatValue(openingRefineryCommittedCost)),
				new("OpeningRefineryCostCommitted", FieldSaver.FormatValue(openingRefineryCostCommitted)),
				new("OpeningDefenseCommittedCost", FieldSaver.FormatValue(openingDefenseCommittedCost))
			};

			var starvationManagers = builders.Select((builder, index) => (builder, index))
				.Where(entry => entry.builder.TrackedCashStarvationRuns > 0)
				.Select(entry => new MiniYamlNode("Manager", "", new List<MiniYamlNode>
				{
					new("Index", FieldSaver.FormatValue(entry.index)),
					new("Category", FieldSaver.FormatValue(entry.builder.Category)),
					new("Runs", "", entry.builder.SaveCashStarvationRuns())
				})).ToList();
			if (starvationManagers.Count > 0)
				data.Add(new MiniYamlNode("CashStarvationClocks", "", starvationManagers));

			var readyPowerQueues = PowerArbiter.SaveReadyQueueClocks(ReadyPowerQueueClocksForSave());
			if (readyPowerQueues != null)
				data.Add(readyPowerQueues);

			if (AaNeedSeenArmed && (aaStartupPlaced || aaAircraftConfirmed || aaProducerSeen))
			{
				data.Add(new MiniYamlNode("AaStartupPlaced", FieldSaver.FormatValue(aaStartupPlaced)));
				data.Add(new MiniYamlNode("AaAircraftConfirmed", FieldSaver.FormatValue(aaAircraftConfirmed)));
				data.Add(new MiniYamlNode("AaProducerSeen", FieldSaver.FormatValue(aaProducerSeen)));
			}

			return data;
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			if (self.World.IsReplay)
				return;
			if (Info.SellBeforeLoss)
				SellLossAfterLoad();

			if (AaNeedSeenArmed)
			{
				var receipt = data.NodeWithKeyOrDefault("AaStartupPlaced");
				var confirmed = data.NodeWithKeyOrDefault("AaAircraftConfirmed");
				var producer = data.NodeWithKeyOrDefault("AaProducerSeen");
				aaStartupPlaced = receipt != null && FieldLoader.GetValue<bool>(receipt.Key, receipt.Value.Value);
				aaAircraftConfirmed = confirmed != null && FieldLoader.GetValue<bool>(confirmed.Key, confirmed.Value.Value);
				aaProducerSeen = producer != null && FieldLoader.GetValue<bool>(producer.Key, producer.Value.Value);
			}

			var starvationClocksNode = data.NodeWithKeyOrDefault("CashStarvationClocks");
			if (starvationClocksNode != null)
			{
				foreach (var builder in builders)
					builder.RestoreCashStarvationRuns(Enumerable.Empty<MiniYamlNode>());

				var restoredManagers = new HashSet<int>();
				foreach (var managerNode in starvationClocksNode.Value.Nodes)
				{
					var fields = managerNode.Value.ToDictionary();
					var index = FieldLoader.GetValue<int>("Index", fields["Index"].Value);
					var category = FieldLoader.GetValue<string>("Category", fields["Category"].Value);
					if (index < 0 || index >= builders.Length || builders[index].Category != category || !restoredManagers.Add(index))
						throw new InvalidDataException("Invalid or duplicate cash-starvation manager save state.");

					var runsNode = managerNode.Value.NodeWithKeyOrDefault("Runs");
					if (runsNode != null)
						builders[index].RestoreCashStarvationRuns(runsNode.Value.Nodes);
				}
			}

			PowerArbiter.RestoreReadyQueueClocks(data.NodeWithKeyOrDefault("PowerReadyQueueClocks"), readyPowerQueueSinceTicks);
			readyPowerQueueItems.Clear();
			readyPowerPlantSinceTicks.Clear();

			var initialBaseCenterNode = data.NodeWithKeyOrDefault("InitialBaseCenter");
			if (initialBaseCenterNode != null)
				initialBaseCenter = FieldLoader.GetValue<CPos>("InitialBaseCenter", initialBaseCenterNode.Value.Value);

			var defenseCenterNode = data.NodeWithKeyOrDefault("DefenseCenter");
			if (defenseCenterNode != null)
				DefenseCenter = FieldLoader.GetValue<CPos?>("DefenseCenter", defenseCenterNode.Value.Value);

			var openingBarracksPriorityCompletedNode = data.NodeWithKeyOrDefault("OpeningBarracksPriorityCompleted");
			if (openingBarracksPriorityCompletedNode != null)
				openingBarracksPriorityCompleted = FieldLoader.GetValue<bool>("OpeningBarracksPriorityCompleted",
					openingBarracksPriorityCompletedNode.Value.Value);

			var openingStartingCashCapturedNode = data.NodeWithKeyOrDefault("OpeningStartingCashCaptured");
			if (openingStartingCashCapturedNode != null)
				openingStartingCashCaptured = FieldLoader.GetValue<bool>("OpeningStartingCashCaptured",
					openingStartingCashCapturedNode.Value.Value);

			var openingStartingCashNode = data.NodeWithKeyOrDefault("OpeningStartingCash");
			if (openingStartingCashNode != null)
				openingStartingCash = FieldLoader.GetValue<int>("OpeningStartingCash", openingStartingCashNode.Value.Value);

			var openingPowerCommittedCostNode = data.NodeWithKeyOrDefault("OpeningPowerCommittedCost");
			if (openingPowerCommittedCostNode != null)
				openingPowerCommittedCost = FieldLoader.GetValue<int>("OpeningPowerCommittedCost", openingPowerCommittedCostNode.Value.Value);

			var openingBarracksCommittedCostNode = data.NodeWithKeyOrDefault("OpeningBarracksCommittedCost");
			if (openingBarracksCommittedCostNode != null)
				openingBarracksCommittedCost = FieldLoader.GetValue<int>("OpeningBarracksCommittedCost",
					openingBarracksCommittedCostNode.Value.Value);

			var openingBarracksCostCommittedNode = data.NodeWithKeyOrDefault("OpeningBarracksCostCommitted");
			if (openingBarracksCostCommittedNode != null)
				openingBarracksCostCommitted = FieldLoader.GetValue<bool>("OpeningBarracksCostCommitted",
					openingBarracksCostCommittedNode.Value.Value);

			var openingRefineryCommittedCostNode = data.NodeWithKeyOrDefault("OpeningRefineryCommittedCost");
			if (openingRefineryCommittedCostNode != null)
				openingRefineryCommittedCost = FieldLoader.GetValue<int>("OpeningRefineryCommittedCost",
					openingRefineryCommittedCostNode.Value.Value);

			var openingRefineryCostCommittedNode = data.NodeWithKeyOrDefault("OpeningRefineryCostCommitted");
			if (openingRefineryCostCommittedNode != null)
				openingRefineryCostCommitted = FieldLoader.GetValue<bool>("OpeningRefineryCostCommitted",
					openingRefineryCostCommittedNode.Value.Value);

			var openingDefenseCommittedCostNode = data.NodeWithKeyOrDefault("OpeningDefenseCommittedCost");
			if (openingDefenseCommittedCostNode != null)
				openingDefenseCommittedCost = FieldLoader.GetValue<int>("OpeningDefenseCommittedCost",
					openingDefenseCommittedCostNode.Value.Value);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
#if CAMEO_DEV_LOGGING
			bbSpikeProbe?.Close(world.WorldTick);
#endif
			refinerySearch?.Dispose();
			RefineryBuildings.Dispose();
			powerBuildings.Dispose();
			ConstructionYardBuildings.Dispose();
			barracksBuildings.Dispose();
		}

		internal static bool DeploysAsRefinery(ActorInfo source, IReadOnlyDictionary<string, ActorInfo> actors)
		{
			if (source.HasTraitInfo<BuildingInfo>())
				return false;

			// A site request does not identify which transform is active. Preserve
			// normal demand unless every possible destination is a refinery.
			var transforms = source.TraitInfos<TransformsInfo>();
			foreach (var transform in transforms)
				if (transform.IntoActor == null || !actors.TryGetValue(transform.IntoActor, out var destination)
					|| !destination.HasTraitInfo<RefineryInfo>())
					return false;

			return transforms.Count != 0;
		}

		void IBotSuggestRefineryProduction.RequestLocation(CPos refineryLocation, CPos conyardLocation, Actor expandActor)
		{
			// Mobile refineries (including Yuri's Slave Miner) share the expansion
			// manager with construction vehicles. Their deployment supplies the refinery.
			if (DeploysAsRefinery(expandActor.Info, world.Map.Rules.Actors))
				return;

			if (ResourceMapModule == null)
			{
				RequestedRefineries[expandActor] = (conyardLocation, refineryLocation);
				PostExpansionDemand(expandActor);
				return;
			}

			// Cameo (§12.13, EX-2): with an expansion planner, pending requests to the same field count toward its
			// cap as well — otherwise several queued requests can stack on one index before PlayerRefineryCount has
			// seen a built refinery. Classic mounts no provider and keeps the old check, request for request.
			var indice = ResourceMapModule.FindClosestIndiceFromCPos(refineryLocation);
			var held = indice.PlayerRefineryCount;
			if (HasExpansionGuidance)
				held += RequestedRefineries.Count(r =>
					r.Key != expandActor && ResourceMapModule.FindClosestIndiceFromCPos(r.Value.ResourceLoc) == indice);

			if (held < Info.MaxRefineryPerIndice)
				RequestedRefineries[expandActor] = (conyardLocation, refineryLocation);

			PostExpansionDemand(expandActor);
		}

		/// <summary>
		/// ECON-A (SPEC_2026-10-05_econ_logistics Part A §1): the MCV owner's RequestLocation call IS the
		/// demand post — the module enriches the retained RequestedRefineries record with the ETA, the
		/// defence pick and the expiry window. A re-post (redirect) refreshes the locations and forces
		/// the next ETA recompute. No-op while the switch is off, the request was rejected, or the
		/// actor is a building whose journey has not started (a conyard mid-relocation still deploys).
		/// </summary>
		void PostExpansionDemand(Actor expandActor)
		{
			if (!ExpansionPrebuildEnabled || expandActor == null || !RequestedRefineries.ContainsKey(expandActor))
				return;

			var isNew = !ExpansionDemands.TryGetValue(expandActor, out var demand);
			if (isNew)
			{
				demand = new ExpansionDemand(expandActor);
				ExpansionDemands[expandActor] = demand;
			}

			var request = RequestedRefineries[expandActor];

			// UBA-LEASE-MIGRATE (row lease_mission_callers): a re-post that moves the target is a NEW mission under the same expansion lease.
			// A refused new mission releases the old lease and clears the token, so the Acquire below is a fresh lease (new token) and the old site's orders are stale.
			if (!isNew && demand.ConyardLoc != request.ConyardLoc)
				ExpansionMcvLease.Retarget(BotUnitLeases.Of(player), expandActor, ref demand.LeaseToken, Info.ExpansionDemandIdleTicks);

			demand.ConyardLoc = request.ConyardLoc;
			demand.ResourceLoc = request.ResourceLoc;
			demand.YardFootprint = DeployFootprint(expandActor, request.ConyardLoc);
			demand.ExpiresTick = world.WorldTick + Info.ExpansionDemandIdleTicks;
			demand.NextEtaCooldown.Start(world.WorldTick, 0);

			// ECON-A-FIX (R4): the demand publishes only while the expansion order issuer's lease holds on the
			// traveller — a first claim refused by a foreign owner's lease means this journey is not ours
			// to schedule, so the demand never posts (the plain request record still stands). On an
			// existing demand a failed re-claim is left to the sweep, which expires it the same tick.
			var posted = ExpansionMcvLease.Acquire(BotUnitLeases.Of(player), expandActor, Info.ExpansionDemandIdleTicks, demand.LeaseToken, out var postedToken);
			demand.LeaseToken = postedToken;
			if (!posted && isNew)
				ExpansionDemands.Remove(expandActor);
		}
	}
}
