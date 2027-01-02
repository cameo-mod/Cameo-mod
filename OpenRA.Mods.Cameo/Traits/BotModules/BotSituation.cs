#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using AheadEnemyFacts = OpenRA.Mods.CA.Traits.BotModules.AheadEnemyFacts;
using IBotAheadFactsProvider = OpenRA.Mods.CA.Traits.BotModules.IBotAheadFactsProvider;
using IBotStalemateUrgencyProvider = OpenRA.Mods.CA.Traits.BotModules.IBotStalemateUrgencyProvider;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// Record-only lifecycle of this provider's published defence request. An observed
	// false -> true admission mints once; pulses never renew identity. No target/tick input.
	internal sealed class BotDefenceClaimEpisodes
	{
		readonly BotClaimEpisodeCounter counter;
		bool active;
		BotClaimEpisode episode;

		public BotDefenceClaimEpisodes(string participantId, int providerInstance)
		{
			counter = new BotClaimEpisodeCounter(participantId, nameof(MasterAiBotModule), providerInstance);
		}

		public BotClaimEpisode Observe(bool requestsDefence)
		{
			if (!requestsDefence)
			{
				active = false;
				episode = default;
			}
			else if (!active)
			{
				active = true;
				episode = counter.Admit();
			}

			return episode;
		}

		public void Invalidate()
		{
			counter.Invalidate();
			active = false;
			episode = default;
		}
	}

	public enum BotUrgency { Normal, Pressured, Emergency }

	public sealed class EnemyProfile
	{
		public OpenRA.Player Player;
		public string Name;
		public string FactionName;
		public bool Alive;
		public int ArmyValue;

		// §12.14 PL: net seen army growth since the previous snapshot (can go negative; 0 on the first).
		public int ArmyValueDelta;
		public int InfantryValue, VehicleValue, AirValue, NavalValue;
		public int DefenceCount, DefenceValue;
		public int TechBuildings;
		public int ProductionBuildings;
		public int BuildingCount;
		public int ExpansionClusters;
		public int Harvesters, Refineries;

		// ENEMY-HARVESTER-VALUE-01: the worth of those harvesters in thousandths of a standard one (HarvesterWorthCA); -1 = the row is off, the number serves.
		public int HarvesterWorth = -1;

		// ALLIN-TRIGGER-01: construction yards (base-building structures) and MCV-like deployers the bot sees or remembers of this enemy (observed profile only).
		public int BaseBuildings, Mcvs;
		public int HarvesterCount;
		public int KnownRegions;
		public int PressureValue;
		public int StealthShare;
		public int NearestCells;
		public int LastSeenTick;
		public int Score;
	}

	public sealed class CounterDemand
	{
		public int AntiAir, AntiArmour, AntiInfantry, Detector, Artillery;
	}

	public sealed class BotSituation
	{
		public int Tick;
		public OpenRA.Player MainTarget;
		public string Personality = "";
		public BotUrgency Urgency;
		public IReadOnlyDictionary<OpenRA.Player, EnemyProfile> Enemies;
		public CounterDemand Demand;
		public BotMission Mission;
		public BotMissionAssignment MissionAssignment;
		public int DefenceFractionHint, ExpansionAppetiteHint;

		// ZG-c: spatial value memory. Index space is either the fixed square grid or — when this
		// bot has an enabled, built TacticalMapBotModule and UseZoneTopology is on — that zone
		// topology's region ids (check Regions.ZoneBacked/Generation before assuming geometry).
		public RegionMemory Regions;

		// IM-1 (AI_DEEP_RESEARCH §3.3): the per-region influence layers — threat_ground/threat_air
		// (remembered enemy value decaying toward a per-zone average), interest, own strength and
		// staleness — published in Regions' index space. Live handle like FogMemory: republished in
		// place every snapshot. Null when UseInfluenceLayers is off.
		public IBotInfluenceMap Influence;
		internal int OwnArmyValue, OwnDefenceValue, OwnBuildings, OwnHarvesters;
		internal int OwnHarvesterWorth = -1; // ENEMY-HARVESTER-VALUE-01: as EnemyProfile.HarvesterWorth, for the own harvesters
		internal Actor[] OwnBuildingSnapshot;
		// ALLOC-GC-01 batch 1: the log keeps a snapshot for the whole game; an Actor reference would keep a dead building and all its traits alive. Every
		// other field is a value, a name or a table the snapshot already shares with the live one. Only the copy loses the actor array.
		internal BotSituation CopyWithoutActorRefs()
		{
			var copy = (BotSituation)MemberwiseClone();
			copy.OwnBuildingSnapshot = null;
			return copy;
		}
		internal int OwnKillsCostWindow, OwnDeathsCostWindow;
		internal int SquadCount, SquadUnitCount;

		// Record-only combat prediction (AI_DEEP_RESEARCH.md §2.3, phase CP): the square-law ratio x100 of the own
		// army against the enemy army this bot REMEMBERS, and against that army plus remembered defences.
		// Above 100 the own side is predicted to win. No decision reads these yet.
		internal int CombatRatioPct, CombatRatioDefendedPct;

		// CRAWL-FIX-E X1 (ablation row crawl_parity_team): the crawl gate (e)'s TEAM ratio, own plus allied combat units against the same remembered enemy army, with the credits the row shows.
		// Built only while the row is on for this bot (N1); off, it is the legacy CombatRatioPct and the credits are 0.
		internal int TeamCombatRatioPct;
		internal CrawlParityTeam.Parity TeamParity;

		// ZG-b (zone territory/ownership): the fog-memory tables this snapshot's profiles were built
		// from. Live handle, not a copy — but the tables only change inside MasterAiBotModule.Rebuild
		// (Observe runs there), so a read between snapshots sees exactly what the last snapshot saw.
		// Null before the first snapshot; stays empty when UseFoggedObservation is off, which is the
		// honest answer there ("we have seen nothing"), not an error.
		internal BotFogMemory FogMemory;

		/// <summary>
		/// This bot's remembered actors of one enemy — BELIEF under fog, possibly stale, empty when
		/// nothing of theirs was ever seen. The fog-honest replacement for enumerating their actors
		/// live (the donor's omniscient `world.Actors` scans).
		/// </summary>
		internal IReadOnlyCollection<ObservedActor> Remembered(OpenRA.Player enemy) =>
			FogMemory == null ? [] : FogMemory.Remembered(enemy);

		// §12.14 personality-lead telemetry (record-only): Steamroller's out-produce side is the
		// arsenal ledger's created-cost delta per game minute; Rush's pressure side is the
		// cumulative offensive-squad launches, their per-minute rate and first launch tick, plus
		// the seen-cost of enemy economy types (harvester/refinery) this bot's units destroyed.
		internal long ProductionValueWindow, ProductionPerGameMin;
		internal long EnemyEconValueDestroyedWindow, EnemyEconValueDestroyedTotal, AttacksPerGameMin;
		internal int AttacksLaunched, FirstAttackTick = -1;

		// §12.14 PL-1 leads, computed on every snapshot (UsePersonalityLeads gates only the
		// consumers): the remembered enemy production estimate behind Steamroller (cost per
		// game minute — positive army growth plus the per-seen-production-building proxy),
		// Steamroller's out-produce ratio own/enemy (1 when nothing of the enemy is
		// remembered — no denominator means at-target, not infinite or zero), and Rush's
		// pressure score (min of the launch-rate and first-attack-timing scores; 0 until
		// the first launch).
		internal long EnemyProductionPerGameMin;
		internal double SteamrollerLead = 1, RushLead;
		// §12.14 Guerrilla map-control lead (record-only): regions where this bot holds fresh
		// intel (seen within ScoutBotModule's StaleAfterTicks horizon — empty-but-visible counts,
		// a region we look at and find empty IS fresh information), the total region count, and
		// the union across enemies of regions with remembered enemy presence. GuerrillaLead is
		// the lead ratio own-fresh/enemy-presence — 1 (at-target) while no enemy region is
		// remembered, matching Steamroller's unseen-enemy convention.
		internal int RegionsFresh, RegionsTotal, RegionsEnemyPresence;
		internal double GuerrillaLead = 1;
		// §13.1 discipline telemetry (record-only): the "never do" failures a top-tier bot
		// drives to zero — banked cash (Cash+Resources at snapshot), brownout ticks
		// (ExcessPower < 0), and idle-production ticks (per enabled queue sitting with no
		// current item and nothing queued — each idle factory counts separately).
		// Own-side scalars only; a disabled master never accumulates and publishes zeros.
		internal long BankedCash, BrownoutTicks, IdleProductionTicks;
		internal int ProductionQueues;

		// RV1 (AI_MASTER_PLAN §3, DESIGN §19.3), cumulative: repair orders the one repair owner sent on a hit and
		// from its sweep, and the hits where master's second repair module would have toggled a repair back OFF.
		internal int RepairOrders, RepairSweepOrders, RepairTogglesAvoided;

		// Phase DF step 1 (AI_DEEP_RESEARCH.md §14), record-only: the enemy groups seen this snapshot, heaviest
		// first, with their tracked velocity and, when moving, the own asset they head for and when.
		internal List<(BotThreatTracker.Group Group, BotThreatTracker.Prediction? Prediction)> Threats = new();

		// Cumulative unit losses by the role the unit held (squad type or "idle"), and the part lost
		// away from the base; summed over every squad manager, disabled personalities included.
		internal SortedDictionary<string, int> LossesByRole = new(StringComparer.Ordinal), AwayLossesByRole = new(StringComparer.Ordinal);
		internal string OwnPersonality = "";

		// UT-1 (AI_DEEP_RESEARCH.md §5.1), record-only: the bipolar posture axes as of this
		// snapshot, each [0,100] with 100 the SECOND-named pole. Consumers read them through
		// IBotUtilityAxes on the master module, not from here.
		internal int UtilityTurtleRush = IBotUtilityAxes.Neutral;
		internal int UtilityTechRushExpansion = IBotUtilityAxes.Neutral;
		internal int UtilitySteamrollerGuerrilla = IBotUtilityAxes.Neutral;
		// DI-1 (AI_ARCHITECTURE §12.16), record-only: the pacing Director's tension [0,100]
		// and wave phase as of this snapshot. Nothing consumes them; DI-2 adds the
		// attack-timing consumer (pacing and aggression only — DESIGN §19.2).
		internal int DirectorTension;
		internal DirectorPhase DirectorPhase;

		// ST (DESIGN 19.10, AI_ARCHITECTURE 12.22), record-only: the scale-targets inputs and targets of the provider's
		// last recompute. Null (and omitted from the log) while no ScaleTargetsBotModule is enabled.
		internal ScaleTargetsSnapshot ScaleTargets;

		// BO-1 (AI_ARCHITECTURE 12.25), record-only: the build-order knob vector, opening and react events of the provider's last update.
		// Null (and omitted from the log) while no BuildOrderKnobsBotModule is enabled.
		internal BuildOrderSnapshot BuildOrder;

		// Tier-3 (fleet orders 2026-10-03), record-only: the frozen personality/plan bandit arms drawn at match start.
		// Null (and omitted from the log) while no PlanBanditBotModule is enabled.
		internal PlanBanditSnapshot Bandit;

		// RADAR-A, record-only: the live ranged-GPS contact picture as of this snapshot — what the
		// bot's own/allied radar discs show. Null (and omitted from the log) while no
		// RadarContactsBotModule is enabled.
		internal RadarContactsSnapshot Contacts;
		// FE-0 (AI_ARCHITECTURE 12.24), record-only: the field-economy picture as of this snapshot (the `expansion` object).
		internal ExpansionSnapshot Expansion;

		// BP-2 (DESIGN §19.15), record-only: the front/back advisor's own diagnostics as of this
		// snapshot — fronts, fronts still missing their radar, and the union/approach coverage the
		// existing providers already give. All zeros while no advisor is active — the honest answer.
		internal int FrontBackFronts, FrontBackFrontsWithoutRadar, FrontBackRadarUnionCells, FrontBackRadarApproachCells;

		// TC-1 (AI_ARCHITECTURE §12.17), record-only: the allied team blackboard as of
		// this snapshot — the caller's own broadcast is never folded in, so these read
		// the allies' half only; all zeros in 1v1 or without an allied bot.
		internal int TeamAlliedBots, TeamArmyValue, TeamMaxTension, TeamDefendRequests, TeamSharedTarget, TeamAnyClimax;

		// TC-3 (AI_ARCHITECTURE §12.18), record-only: the folded coalition directive as of
		// this snapshot — the team phase ordinal (0 BuildUp, 1 Push, 2 Defend) and the
		// shared MainTarget's name. BuildUp/"" while UseCoalitionPlan is off, which is the
		// Empty directive's honest answer.
		internal int CoalitionPhase;
		internal string CoalitionMainTarget = "";
	}

	internal sealed class MasterAiBotSavedState
	{
		public bool CostCountersInitialized;
		public int PreviousDeathsCost;
		public int PreviousKillsCost;
		public BotUrgency CurrentUrgency;
		public int LastPersonalitySwitchTick;
		public int PersonalityCandidateSince;
		public string PersonalityCandidate = "";
		public bool EmergencyPersonalityHandled;
		public Dictionary<string, int> CounterDemandCandidateSince = new(StringComparer.Ordinal);
		public string[] LastIssuedCounterDemands = Array.Empty<string>();
		public (int Tick, int Delta)[] LossSamples = Array.Empty<(int, int)>();
		public (int Tick, int Delta)[] KillSamples = Array.Empty<(int, int)>();
		public int[] ProductionLossTicks = Array.Empty<int>();
		public uint[] ProductionBuildings = Array.Empty<uint>();
	}

	public class MasterAiBotModuleInfo : ConditionalTraitInfo
	{
		public readonly BitSet<TargetableType> InfantryTargetTypes = new("Infantry");
		public readonly BitSet<TargetableType> VehicleTargetTypes = new("Vehicle");
		public readonly BitSet<TargetableType> NavalTargetTypes = new("Water", "Ship");
		public readonly BitSet<TargetableType> DefenceTargetTypes = new("Defense");

		// S2 (FINDINGS_2026-10-12): production-queue names that yield aircraft in this
		// ruleset — every Buildable queue an AircraftInfo actor declares. Derived at
		// RulesetLoaded, never yaml, and read by BotFogMemory.Classify for the
		// ProducesAircraft flag behind IBotEnemyAirIntelProvider.
		internal readonly HashSet<string> AircraftQueueNames = new(StringComparer.OrdinalIgnoreCase);

		[Desc("Value per unit of garrison weight of an enemy-held garrisonable building that has no Valued cost",
			"(the civilian houses), so fog memory prices the garrison, not the house (AI_ARCHITECTURE §12.12).",
			"0 keeps the house's own cost, which is none.")]
		public readonly int GarrisonOccupantValue = 0;

		[Desc("PERF-F2a: BotFogMemory.Observe reads the ActorInfo-static part of a remembered actor (value, building/combat/tech/production flags, aircraft, anti-air, detector) from a per-type cache instead of recomputing it for every sighting. Same record, field for field. False = the old per-sighting Classify.")]
		public readonly bool UseFogClassifyCache = true;

		[Desc("PERF-F2b: BotSituation.Rebuild reads the frozen-actor layer once per rebuild and hands each enemy its own owner-filtered list (same actors, same order) instead of one full-map FrozenActorsInRegion walk per enemy. False = the old walk per enemy.")]
		public readonly bool UseSharedFrozenSnapshot = true;

		[Desc("BOT-WORLD-MODEL-01 step 4 (row team_visible_situation_scan): in fogged observation the snapshot hands BotFogMemory.Observe the enemies the team's one scan lists for this bot (the same actors BotFogMemory would accept, in the same order) instead of every actor of each enemy. Needs the team visible-enemy set (BotTeamObservation, armed); without it, or with fogged observation off, the old per-owner lists are used.")]
		public readonly bool UseTeamVisibleSituationScan = false;

		[Desc("MASTERAI-COST-01 (row masterai_cost_01): the fogged enemy profile reads the remembered table without sorting it by actor id (every figure is a sum, a count, ",
			"a maximum or a minimum) and tests the pressure distance with PressureZone. Same profile, less work. Off = the old sort and square-root scan.")]
		public readonly bool FastEnemyProfile = false;

		[Desc("MASTERAI-COST-02 (row masterai_cost_02, neutral): the snapshot rebuild runs over up to three bot visits (own figures; enemy pass, threats and urgency; decision and publish) instead of one.",
			"Same code and order; the snapshot is published at most SplitRebuildMaxDelayTicks later than in one piece. False = one visit, as before.")]
		public readonly bool SplitRebuild = false;

		[Desc("MASTERAI-COST-02: the most ticks the split may delay a publish. With a long visit interval the rebuild is cut in two or not at all.")]
		public readonly int SplitRebuildMaxDelayTicks = 25;

		[Desc("BOT-WORLD-MODEL-01 step 4 DEV check (compiled into DEV logging builds only): each rebuild compares the team list with the old list, per enemy, and logs a TEAM-VISIBLE MISMATCH line on a difference. Costs the old scan.")]
		public readonly bool VerifyTeamVisibleSituationScan = false;

		[Desc("BOT-WORLD-MODEL-01 step 5 slice 1 (row bwm_team_memory): the enemy memory of this bot is the one table its shared-vision team keeps (BotTeamMemory.cs), written once per team and tick from the team's visible set and each member's frozen layer, instead of one table per bot. " +
			"The per-bot Observe walk is skipped for the enemies the board covers; Situation.Remembered and every reader behind it read the team table. A declined tick (work budget, a member not on the step 4 board) or an uncovered enemy keeps the old per-bot path. " +
			"Needs the team visible-enemy set (BotTeamObservation, armed) and fogged observation. False = every bot keeps its own table.")]
		public readonly bool TeamMemory01 = false;

		[Desc("BOT-WORLD-MODEL-01 step 5 DEV check (compiled into DEV logging builds only): with TeamMemory01 on, the old per-bot walk also runs and its record ids are compared with the team table, per enemy; a TEAM-MEMORY MISMATCH line per unexplained difference and one summary per 250 ticks. Never used for a decision.")]
		public readonly bool VerifyTeamMemory = false;

		[Desc("BOT-WORLD-MODEL-01 step 5 slice 2 (row bwm_team_regions): the per-region roll-up of an enemy's remembered values (RegionMemory) comes from the team board instead of being rebuilt from the bot's own table, where the board serves the enemy (needs TeamMemory01). " +
			"A region counts as seen now when any living team member sees its centre. The bot keeps its own failed-siege stamps on a copy. False = every bot rolls up its own table.")]
		public readonly bool TeamRegions01 = false;

		[Desc("BOT-WORLD-MODEL-01 step 5 slice 3 (row bwm_team_log_memory): the world match-log writer (the seen memory behind the context feature provider) reads this bot's own enemy memory (the team table where the board serves) instead of keeping a second memory and a 25-tick world walk for it. " +
			"Needs fogged observation. Telemetry only: no decision reads it. False = the writer keeps its own memory for this bot.")]
		public readonly bool TeamLogMemory01 = false;

		[Desc("BOT-WORLD-MODEL-01 step 5 slice 5 (row bwm_harvester_counts): the harvester's enemy counts per resource-map indice (own indice, the eight neighbours, the route-cell test and the avoidance bins) come from remembered enemy records, the team table where the board serves, else the bot's own table, instead of the engine's live fog-blind counts. " +
			"The engine's friendly counts are still subtracted (own and allied actors are always known). Decision input changes: an enemy nobody on the team has seen no longer counts, and a remembered one counts until the fog memory forgets it. With TeamMemory01 the team table serves; without it the bot's own table does. False = the harvester reads the engine counts as before.")]
		public readonly bool HarvesterTeamCounts01 = false;

		[Desc("BWM step 5 slice 8a (row fog_resource_view, capability; needs bwm_team_memory): the ore a bot plans on (expansion fields, harvester targets) is the team's remembered ore view: a cell counts only once any living member of the shared-vision team has seen it, with its last seen amount and age; the authored start ore of the map is known from tick 0. Off = the planner and the harvester read the live resource layer as before. Written once per team and tick, bounded, from the live layer only for cells a team member sees now.")]
		public readonly bool FogResourceView01 = false;

		[Desc("FOG-FROZEN-01: BotFogMemory remembers a frozen actor only if it is not Hidden (a visibility modifier hides the backing actor) and not Shrouded (no footprint cell explored yet). Both the per-owner walk and the shared snapshot apply it. False = the old walk, which also remembers those actors.")]
		public readonly bool SkipHiddenShroudedFrozen = true;

		[Desc("BOT_ARMY_ESTIMATE E0 (design 02, shadow): BotFogMemory runs one enemy-army estimate core per enemy beside Observe (Unlocated units, the latent unseen-production pool, death evidence from a removal hook) and writes the DEV enemy_estimate row. Nothing reads it: Remembered(), every table and every reader behave exactly as with the switch off. False = no estimate code runs.")]
		public readonly bool EnemyEstimate = false;

		[Desc("ENEMY-HARVESTER-VALUE-01 (row enemy_harvester_value_01, USER 12-23: by value, never by number): the harvesters in the enemy army estimate, the target score and the",
			"out-earned reaction are weighed by price against the standard harvester of the loaded rules, on both sides. A standard-price harvester counts 1 as before. False = by number.")]
		public readonly bool EnemyHarvesterValue01 = false;

		[Desc("Estimate: ticks an Unlocated unit keeps its full value after the last sighting (est.hold_ticks).")]
		public readonly int EstHoldTicks = 3000;

		[Desc("Estimate: ticks after which an Unlocated unit is dropped, the value falling linearly from the hold time (est.memory_ticks).")]
		public readonly int EstMemoryTicks = 12000;

		[Desc("Estimate: the unseen-production pool never exceeds its per-tick rate times this many ticks (est.unseen_cap_ticks).")]
		public readonly int EstUnseenCapTicks = 4500;

		[Desc("Estimate: the enemy base core counts as stale when no cell of a remembered construction yard was in view within this many ticks (est.base_stale_ticks).")]
		public readonly int EstBaseStaleTicks = 4500;

		[Desc("Estimate: how much more or less than the bot's own production the unseen enemy is assumed to make, per mille, 400-3000 (est.enemy_prod_mirror_permille).")]
		public readonly int EstEnemyProdMirrorPermille = 1000;

		[Desc("Estimate: the army share of the bot's own spend never falls below this per mille when the economy term is computed, 300-900 (est.army_spend_share_floor_permille; N7).")]
		public readonly int EstArmySpendShareFloorPermille = 500;

		[Desc("Estimate E0 prior: income of one refinery per tick times 1000. E1 replaces it with a figure derived from the public rules (N7).")]
		public readonly int EstIncomePerRefineryMilli = 1200;

		[Desc("Estimate E0 prior: income of one harvester per tick times 1000. E1 replaces it with a figure derived from the public rules (N7).")]
		public readonly int EstIncomePerHarvesterMilli = 600;

		[Desc("Estimate: window in ticks of the bot's own production figures the unseen pool mirrors.")]
		public readonly int EstOwnWindowTicks = 3000;

		[Desc("Estimate: the share per mille of a unit's value that leaves the estimate when the bot's own unit killed it and no team member saw the cell, 0-1000 (est.kill_blind_trust_permille). 1000 = the plain rule.")]
		public readonly int EstKillBlindTrustPermille = 1000;

		[Desc("Estimate: how much of the place term of UnlocatedAt counts, per mille, 0-1000 (est.unlocated_place_permille). 1000 = the plain distance share.")]
		public readonly int EstUnlocatedPlacePermille = 1000;

		public readonly int ClusterRadius = 12;
		public readonly int PressureRadius = 15;
		public readonly int LossWindowTicks = 750;
		public readonly int EmergencyLossThreshold = 600;

		[Desc("Loss-window value below which an active emergency de-escalates. Kept below " +
			"EmergencyLossThreshold so the urgency state has on/off hysteresis — a window " +
			"bouncing across a single threshold flickered Emergency on and off every check " +
			"interval, which starved the sustained-candidate timer and latched the " +
			"personality (observed: turtle held ~38k ticks while the candidate stayed rush).")]
		public readonly int EmergencyLossClearThreshold = 300;

		[Desc("Emergency means LOSING (maintainer ruling 2026-10-03, AI_ARCHITECTURE open question 10). " +
			"0 keeps the legacy rule: a loss window above EmergencyLossThreshold alone is an emergency. " +
			"Above 0 the loss branch also needs losses > this percentage of (current own army + losses in the " +
			"window), so a wiped army reads 100%, AND a net loss (deaths > kills in the same window). " +
			"EmergencyLossThreshold stays as an absolute floor; a lost production building still triggers. " +
			"An active emergency clears at half this percentage (or once the window is no longer a net loss).")]
		public readonly int EmergencyLossArmyPct = 0;

		[Desc("When true an emergency changes urgency (and what keys off it) but never the personality: " +
			"no forced turtle at the transition and no turtle candidate just because urgency is Emergency; " +
			"candidates proceed as under Pressured. False keeps the legacy emergency-turtle override.")]
		public readonly bool EmergencyKeepsPersonality = false;

		[Desc("Default-off terminal turtle fallback hold: outside visible base danger, keep a legal " +
			"offensive incumbent for twice the tier personality reaction delay. Pressure cannot renew expiry.")]
		public readonly bool UseTurtleFallbackExpiry = false;

		[Desc("BOTPASSIVE switch CD_stalemate_breaker (design _06 §4-§5.4, _07 L2, _08 M3/N4/N5): own team versus the summed ",
			"enemy for the army ratio, and Emergency/Pressured scoped to home (CYs and production, else the start cell). ",
			"Default off: the legacy urgency, allocations and save bytes are unchanged. Classic never sets it.")]
		public readonly bool StalemateUrgencyEnabled = false;

		public readonly int PressuredArmyRatio = 60;
		public readonly int EmergencyCheckInterval = 25;
		[Desc("Report observed enemy concentrations and allied contact without issuing orders.")]
		public readonly bool ArmyBusyFact01 = false;

		public readonly int SnapshotInterval = 150;
		public readonly int DecisionInterval = 1500;
		public readonly int WeightReach = 250;
		public readonly int WeightWeak = 200;
		public readonly int WeightEcon = 150;
		public readonly int WeightKill = 100;
		public readonly int WeightDefence = 150;
		public readonly int WeightAlly = 100;

		[Desc("CA-6 (§12.9): remembered static defences join the enemy force the own",
			"army must outmass for a target to be 'beatable' — weak measures",
			"ownArmy vs ArmyValue + DefenceValue instead of ArmyValue alone.",
			"False = pre-CA-6 scoring, bit-identical.")]
		public readonly bool WeakIncludesDefence = false;

		[Desc("CA-2c (§12.6 rule 5): world ticks a failed-siege memory stays fresh.",
			"Older entries contribute no avoidance weight. ~30 game-minutes at",
			"standard speed.")]
		public readonly int SiegeFailureMemoryTicks = 45000;

		[Desc("CA-2c: remembered-obstacle weight added per failed siege against the",
			"region, percent — the wall reads 25% heavier per failed attempt.")]
		public readonly int SiegeFailureWeightPercent = 25;

		[Desc("w_hurt weight: an enemy winning the exchange against us loses target score (§4.3).",
			"hurt = taken/(taken+dealt) — the bounded share form of the spec's dealt/taken",
			"ratio, so 'damage dealt to us' only penalises once we have fought back some too.")]
		public readonly int WeightHurt = 150;

		[Desc("CA-6 (§12.9): intel-freshness weight — the score penalty grows toward the",
			"never-seen maximum as a sighting ages past IntelStaleTicks. Freshly-scouted",
			"enemies win over forgotten ones, so scouting and target choice close the loop.",
			"0 = pre-CA-6 scoring, bit-identical.")]
		public readonly int WeightIntelAge = 0;

		[Desc("World ticks until a sighting counts as fully stale for WeightIntelAge.")]
		public readonly int IntelStaleTicks = 4500;

		[Desc("Nemesis score that counts as 'actively killing our base' — mandatory re-target,",
			"bypassing the decision interval and the incumbent hold (§4.3 override).")]
		public readonly int NemesisOverrideWeight = 60;
		public readonly int IncumbentMomentum = 75;
		public readonly int MinimumHoldTicks = 3000;
		public readonly int FortifiedDefenceCount = 6;
		public readonly int SteamrollerMinArmyValue = 3000;
		public readonly int GuerrillaMinClusters = 3;
		public readonly int TechEnemyTechBuildings = 4;
		public readonly int RushMaxEnemyArmyValue = 1500;
		public readonly int RushMaxEnemyDefenceCount = 2;
		public readonly int EliminationBuildingSaturation = 8;
		public readonly int PersonalityHoldTicks = 3000;
		[Desc("Fallback reaction delay in ticks when the bot player has no enabled BotLimits. Negative disables personality switching and counter demand.")]
		public readonly int DefaultPersonalityReactionDelay = 7500;
		[Desc("Signal threshold to enable anti-air counter demand.")]
		public readonly int AntiAirDemandOn = 25;
		[Desc("Signal threshold below which held anti-air counter demand is removed.")]
		public readonly int AntiAirDemandOff = 15;
		[Desc("Signal threshold to enable anti-armour counter demand.")]
		public readonly int AntiArmourDemandOn = 40;
		[Desc("Signal threshold below which held anti-armour counter demand is removed.")]
		public readonly int AntiArmourDemandOff = 30;
		[Desc("Signal threshold to enable anti-infantry counter demand.")]
		public readonly int AntiInfantryDemandOn = 40;
		[Desc("Signal threshold below which held anti-infantry counter demand is removed.")]
		public readonly int AntiInfantryDemandOff = 30;
		[Desc("Signal threshold to enable detector counter demand.")]
		public readonly int DetectorDemandOn = 20;
		[Desc("Signal threshold below which held detector counter demand is removed.")]
		public readonly int DetectorDemandOff = 10;
		[Desc("Signal threshold to enable artillery counter demand.")]
		public readonly int ArtilleryDemandOn = 40;
		[Desc("Signal threshold below which held artillery counter demand is removed.")]
		public readonly int ArtilleryDemandOff = 25;
		[Desc("Limit enemy observations to what the bot player can see plus remembered sightings. False reproduces the legacy omniscient scan.")]
		public readonly bool UseFoggedObservation = true;
		[Desc("Cell-edge length of one spatial memory region.")]
		public readonly int RegionCellSize = 8;
		[Desc("ZG-c: index spatial memory and threat routing by the TacticalMapBotModule's zone graph",
			"(one region per chokepoint-bounded pocket of ground) whenever an enabled, built topology",
			"exists; the square RegionCellSize grid stays the fallback. False forces the grid always.")]
		public readonly bool UseZoneTopology = false; // off until the next increment A/B (WORKFLOW §3; group D)
		[Desc("IM-1 (AI_DEEP_RESEARCH §3.3): publish per-region influence layers (threat_ground,",
			"threat_air, interest, own_strength, staleness) on each situation snapshot, so",
			"consumers read one publisher instead of re-deriving RegionMemory. Off until the",
			"next increment A/B (same convention as UseZoneTopology; switch group F).")]
		public readonly bool UseInfluenceLayers = false;

		[Desc("BM_live_combat_model: army/defended combat ratios use the balance pipeline's",
			"effective-damage model instead of the classic main-warhead DPS. False = classic,",
			"bit-identical.")]
		public readonly bool UseEffectiveDamageModel = false;
		[Desc("IM-1: EMA weight percent per snapshot on each zone's remembered-threat history —",
			"the 'where they usually are' average a stale sighting decays toward.")]
		public readonly int InfluenceHistoryAlphaPercent = 20;
		[Desc("IM-1: staleness horizon in ticks at which a published threat is fully the zone",
			"history rather than the last sighting.")]
		public readonly int InfluenceDecayTicks = 7500;
		[Desc("IM-1: staleness a region reports when no enemy memory has ever seen it",
			"(mirrors ScoutBotModule.StaleAfterTicks).")]
		public readonly int InfluenceStaleAfterTicks = 2500;
		[Desc("IM-1: percent of each neighbour region's believed threat that bleeds across the",
			"boundary — a remembered unit's reach covers the ground past the gate it holds.",
			"One adjacency hop only; 0 disables the spread.")]
		public readonly int InfluenceSpreadPercent = 50;
		[Desc("Offer squads coarse waypoints that skirt regions with remembered enemy threat (6e risk routing). Squads fall back to direct routing when this is off.")]
		public readonly bool UseRiskRouting = true;
		[Desc("Remembered enemy value that makes one region cost an extra hop to route through. Lower = squads skirt weaker threats.")]
		public readonly int RiskRoutingThreatWeight = 1000;
		[Desc("Ticks after which a remembered non-building that was never seen again is dropped.")]
		public readonly int ObservationTimeoutTicks = 30000;

		[Desc("DF threat tracking: enemy combat units within this many cells of a group's centre join that group.")]
		public readonly int ThreatGroupRadiusCells = 10;

		[Desc("DF threat tracking: a group keeps its identity (and gets a velocity) if last snapshot's group was this close.")]
		public readonly int ThreatMatchRadiusCells = 30;

		[Desc("DF threat tracking: the predicted target must lie within this cone around the heading (cosine x100).")]
		public readonly int ThreatConeCosPercent = 70;

		[Desc("DF threat tracking: slower than this (cells per 1000 ticks) counts as standing, with no prediction.")]
		public readonly int ThreatMinSpeedCellsPerKiloTick = 10;

		[Desc("DF threat tracking: how many of the heaviest groups the situation log records.")]
		public readonly int ThreatsLogged = 3;
		[Desc("Publish fog-honest Raid and Defend missions from the latest situation snapshot.")]
		public readonly bool PublishMissions = true;
		[Desc("Percentage of remembered enemy army and defence value required before attempting a Raid.")]
		public readonly int RaidForceRatioPercent = 120;
		[Desc("LC8: consecutive failed attempts (units lost) of one mission id before it goes on the dormant shelf. 0 = off.")]
		public readonly int RaidFailuresBeforeDormant = 0;
		[Desc("LC8: ticks a dormant mission stays off the shelf of published missions before it is reopened.")]
		public readonly int RaidDormantTicks = 4500;
		[Desc("Minimum Raid priority required before publishing a mission.")]
		public readonly int RaidPriorityThreshold = 40;
		[Desc("Minimum Defend priority required before publishing a mission.")]
		public readonly int DefendPriorityThreshold = 25;
		[Desc("Ticks for which a taken mission pair remains reserved from other consumers.")]
		public readonly int MissionReservationTicks = 1500;

		[Desc("PL-1 (§12.14): while this bot's personality lead trails its target, lean that",
			"personality's budget knobs toward the lead's driver — Steamroller relaxes the",
			"unit builder's cash floors, Rush shortens the squad attack-force delay.",
			"The leads themselves are computed on every snapshot either way.")]
		public readonly bool UsePersonalityLeads = false; // off until the next increment A/B (WORKFLOW §3; group G)

		[Desc("PL-1: assumed enemy output per seen production building, cost per game",
			"minute, inside the Steamroller lead's enemy-side estimate.")]
		public readonly int PersonalityLeadEnemyProductionPerBuildingPerMin = 200;

		[Desc("PL-1: Rush lead target — offensive-squad launches per game minute that read as at-target pressure.")]
		public readonly double PersonalityLeadRushAttacksPerGameMinTarget = 2;

		[Desc("PL-1: Rush lead target — a first attack at or before this tick reads as on time.")]
		public readonly int PersonalityLeadRushFirstAttackTargetTick = 4500;

		[Desc("PL-1: cap, percent, on how far a trailing lead may move a consumer knob.")]
		public readonly int PersonalityLeadMaxLeanPercent = 50;

		[Desc("UT-1 (AI_DEEP_RESEARCH.md §5.1): per-personality resting point of the",
			"Turtle<->Rush utility axis on [0,100] — 100 = Rush. Keyed by personality name",
			"(rush, turtle, ...); a personality missing here rests at the 50 neutral point.")]
		public readonly Dictionary<string, int> UtilityTurtleRushRest = new(StringComparer.Ordinal);

		[Desc("UT-1: per-personality resting point of the TechRush<->Expansion axis,",
			"100 = Expansion. Same keying and neutral default as UtilityTurtleRushRest.")]
		public readonly Dictionary<string, int> UtilityTechRushExpansionRest = new(StringComparer.Ordinal);

		[Desc("UT-1: per-personality resting point of the Steamroller<->Guerrilla axis,",
			"100 = Guerrilla. Same keying and neutral default as UtilityTurtleRushRest.")]
		public readonly Dictionary<string, int> UtilitySteamrollerGuerrillaRest = new(StringComparer.Ordinal);

		[Desc("UT-1: percent of the distance to each axis target (rest + inputs) the published",
			"axis travels per snapshot — the EMA that decays an axis back to rest once its",
			"inputs go quiet. 0 freezes the axes at their starting point, 100 tracks instantly.")]
		public readonly int UtilityAxisDecayPercent = 5;

		[Desc("UT-1: percent scaling on each axis's summed input terms before they move the",
			"target off its rest. 0 pins every axis at rest (pure personality), 100 = the",
			"documented term caps.")]
		public readonly int UtilityInputWeightPercent = 100;

		[Desc("TC-2d (AI_ARCHITECTURE §12.17): role split — allied bots spread their TechRush<->Expansion",
			"rest by ClientIndex rank (lowest takes the Expansion pole, highest TechRush), so a mirrored",
			"team covers the arsenal instead of mirroring. Static per team — cannot oscillate.",
			"Inert in 1v1.")]
		public readonly bool UseTeamRoleSplit = false;

		[Desc("TC-2d: axis points the team-endpoint rests spread apart (a 2-bot team gets -/+ this).")]
		public readonly int TeamRoleSplitShift = 20;

		[Desc("TC-3 (AI_ARCHITECTURE §12.18): fold own + allied team-blackboard broadcasts into",
			"the coalition directive — the shared MainTarget vote, rescue elections and sector",
			"anchors — and publish the three broadcast fields it consumes (army centroid,",
			"expansion assist, spawn anchor). Inert in 1v1.")]
		public readonly bool UseCoalitionPlan = false;

		[Desc("TC-3 (AI_ARCHITECTURE §12.18): master-side target bias — adopt the folded",
			"coalition MainTarget when it is still one of this bot's own attackable",
			"candidates. The nemesis override still trumps it; inert without UseCoalitionPlan.")]
		public readonly bool UseCoalitionTargetBias = false;

		[Desc("DI-1 Director (AI_ARCHITECTURE §12.16): own army value that counts as massed —",
			"tension only builds while there is an army to send.")]
		public readonly int DirectorArmyMassValue = 2500;
		[Desc("DI-1: tension added per snapshot while the own army is massed.")]
		public readonly int DirectorTensionRisePerSnapshot = 3;
		[Desc("DI-1: tension shed per snapshot while the own army is below DirectorArmyMassValue.")]
		public readonly int DirectorTensionDecayPerSnapshot = 2;
		[Desc("DI-1: while massed, one extra tension per this many ticks since the last",
			"delivered attack (since game start when none was launched), added per snapshot.")]
		public readonly int DirectorImpatienceTicksPerPoint = 1500;
		[Desc("DI-1: cap on the impatience tension added in one snapshot.")]
		public readonly int DirectorImpatienceMaxPerSnapshot = 10;
		[Desc("DI-1: tension at which BuildUp promotes to Pressure — the attack is overdue.")]
		public readonly int DirectorPressureThreshold = 60;
		[Desc("DI-1: tension at which the wave crests into Climax — or a launch while already Pressure.")]
		public readonly int DirectorClimaxThreshold = 85;
		[Desc("DI-1: Pressure only relaxes back to BuildUp this far below",
			"DirectorPressureThreshold — hysteresis so the phase cannot flutter on the boundary.")]
		public readonly int DirectorHysteresis = 10;
		[Desc("DI-1: tension the wave resets to when it breaks into Relief.")]
		public readonly int DirectorReliefTension = 20;
		[Desc("DI-1: tension at which Relief re-arms to BuildUp.")]
		public readonly int DirectorReliefExitThreshold = 45;
		[Desc("DI-1: ticks without a launched attack or a fresh kill delta before",
			"Climax relaxes into Relief.")]
		public readonly int DirectorReliefQuietTicks = 750;
		[Desc("DI-1: own-loss value accrued since the previous snapshot that breaks",
			"a Pressure or Climax wave straight into Relief.")]
		public readonly int DirectorLossSpikeValue = 600;

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);
			AircraftQueueNames.Clear();
			if (rules != null)
				foreach (var actor in rules.Actors.Values)
					if (actor.HasTraitInfo<AircraftInfo>())
						foreach (var queue in actor.TraitInfos<BuildableInfo>().SelectMany(b => b.Queue))
							AircraftQueueNames.Add(queue);

			ValidateDemandThreshold("AntiAir", AntiAirDemandOn, AntiAirDemandOff);
			ValidateDemandThreshold("AntiArmour", AntiArmourDemandOn, AntiArmourDemandOff);
			ValidateDemandThreshold("AntiInfantry", AntiInfantryDemandOn, AntiInfantryDemandOff);
			ValidateDemandThreshold("Detector", DetectorDemandOn, DetectorDemandOff);
			ValidateDemandThreshold("Artillery", ArtilleryDemandOn, ArtilleryDemandOff);
			ValidateUtilityRest(nameof(UtilityTurtleRushRest), UtilityTurtleRushRest);
			ValidateUtilityRest(nameof(UtilityTechRushExpansionRest), UtilityTechRushExpansionRest);
			ValidateUtilityRest(nameof(UtilitySteamrollerGuerrillaRest), UtilitySteamrollerGuerrillaRest);
			if (UtilityAxisDecayPercent < 0 || UtilityAxisDecayPercent > 100)
				throw new YamlException("UtilityAxisDecayPercent must be within [0,100].");
			if (UtilityInputWeightPercent < 0 || UtilityInputWeightPercent > 100)
				throw new YamlException("UtilityInputWeightPercent must be within [0,100].");
			ValidateDirectorThresholds();
		}

		public override object Create(ActorInitializer init) { return new MasterAiBotModule(init.Self, this); }

		static void ValidateDemandThreshold(string name, int on, int off)
		{
			if (off > on)
				throw new YamlException($"{name}DemandOff must be less than or equal to {name}DemandOn.");
		}

		static void ValidateUtilityRest(string name, IReadOnlyDictionary<string, int> rests)
		{
			if (rests == null)
				return;
			foreach (var kv in rests)
				if (kv.Value < 0 || kv.Value > 100)
					throw new YamlException($"{name}[{kv.Key}] must be within [0,100].");
		}
		void ValidateDirectorThresholds()
		{
			if (DirectorPressureThreshold < 0 || DirectorPressureThreshold > 100 ||
				DirectorClimaxThreshold < 0 || DirectorClimaxThreshold > 100 ||
				DirectorReliefTension < 0 || DirectorReliefTension > 100 ||
				DirectorReliefExitThreshold < 0 || DirectorReliefExitThreshold > 100)
				throw new YamlException("Director tension thresholds must be within [0,100].");
			if (DirectorPressureThreshold > DirectorClimaxThreshold)
				throw new YamlException("DirectorPressureThreshold must not exceed DirectorClimaxThreshold.");
			if (DirectorReliefTension > DirectorReliefExitThreshold)
				throw new YamlException("DirectorReliefTension must not exceed DirectorReliefExitThreshold.");
			if (DirectorHysteresis < 0 || DirectorHysteresis >= DirectorPressureThreshold)
				throw new YamlException("DirectorHysteresis must be within [0, DirectorPressureThreshold).");
			if (DirectorTensionRisePerSnapshot < 0 || DirectorTensionDecayPerSnapshot < 0 ||
				DirectorImpatienceTicksPerPoint < 0 || DirectorImpatienceMaxPerSnapshot < 0 ||
				DirectorReliefQuietTicks < 0 || DirectorArmyMassValue < 0)
				throw new YamlException("Director rates, windows and the army-mass value must be non-negative.");
			if (DirectorLossSpikeValue <= 0)
				throw new YamlException("DirectorLossSpikeValue must be positive (0 would relieve every armed wave).");
		}
	}

	public class MasterAiBotModule : ConditionalTrait<MasterAiBotModuleInfo>, IBotEnemyKillNote, IBotEnemyStrengthEstimate, IBotTick, IGameSaveTraitData, IBotMainTargetProvider, IBotRegionThreatProvider, IBotFoggedEnemyProvider, IBotRouteThreatRouter, IBotMissionProvider, IBotMissionOutcomeSink, IBotEnemyCompositionProvider, IBotEnemyAirIntelProvider, IBotThreatPredictionProvider, IBotRememberedDefenceProvider, IBotObservedEnemyProvider, IBotSiegeFailureMemory, IBotPersonalityLeadProvider, IBotUtilityAxes, IBotDirector, IBotTeamMember, IBotCoalition, IBotStalemateUrgencyProvider, IBotMobileStaticValues, IBotAheadFactsProvider, IBotDecisionFinalRows, IBotTeamMemory, IWorldLoaded, IBotArmyBusyProvider, INotifyActorDisposing, IBotSeenAirValueProvider, IBotFirstSightProvider
#if CAMEO_DEV_LOGGING
		, IBotDevSpans
#endif
	{
		static readonly string[] DefaultPersonalities = { "rush", "turtle", "tech", "expansion", "steamroller", "guerrilla" };
		internal static readonly string[] DemandNames = { "antiair", "antiarmour", "antiinfantry", "detector", "artillery" };
		readonly OpenRA.Player player;
		AblationLatch ablateLean; // ABLATE-01 hook pi_lean (DEV provider only; release = on)
		AblationLatch ablateTeamLogMemory; // ABLATE-01 hook bwm_team_log_memory
		readonly BotFogMemory fogMemory;
		TeamMemoryBoard.Member teamMember; // BWM step 5 slice 1: this bot's handle on its team's memory board; null = switch off, human, or disabled at load

		// E1 F2: a kill by this bot's own unit, from the bot's own damage callback (CombatAnalysisBotModule), goes to the estimate. A disabled module notes nothing.
		void IBotEnemyKillNote.NoteEnemyKill(Actor victim)
		{
			if (!IsTraitDisabled)
				fogMemory?.NoteKill(victim);
		}

		// E1-b seam begin. IBotEnemyStrengthEstimate: every getter is a thin read of the published frame (one reference, one slot lookup; nothing walks a table
		// or the Unlocated set). UnlocatedAt is bounded by enemies x map spawn points. A disabled module is not armed and readers keep their own value.
		bool IBotEnemyStrengthEstimate.Armed => !IsTraitDisabled && fogMemory.EstimateArmed;
		int IBotEnemyStrengthEstimate.Tick => fogMemory.EstimateCurrent?.Tick ?? 0;
		EnemyEstimateFrame IBotEnemyStrengthEstimate.Current => IsTraitDisabled ? null : fogMemory.EstimateCurrent;
		int IBotEnemyStrengthEstimate.Slot(OpenRA.Player other) => fogMemory.EstimateSlot(other);
		long IBotEnemyStrengthEstimate.EnemyArmy(OpenRA.Player enemy) => fogMemory.EstimateCurrent?.Army(fogMemory.EstimateSlot(enemy)) ?? 0;
		long IBotEnemyStrengthEstimate.EnemyArmyTotal => fogMemory.EstimateCurrent?.Total ?? 0;
		long IBotEnemyStrengthEstimate.UnlocatedArmy(OpenRA.Player enemy) => fogMemory.EstimateCurrent?.Unlocated(fogMemory.EstimateSlot(enemy)) ?? 0;
		long IBotEnemyStrengthEstimate.UnlocatedAt(CPos cell) => fogMemory.EstimateUnlocatedAt(player.World.Map.Clamp(cell));
		long IBotEnemyStrengthEstimate.SeenNow(OpenRA.Player enemy) => fogMemory.EstimateCurrent?.SeenNow(fogMemory.EstimateSlot(enemy)) ?? 0;
		int IBotEnemyStrengthEstimate.AgeTicks(OpenRA.Player enemy) => fogMemory.EstimateCurrent?.AgeTicks(fogMemory.EstimateSlot(enemy)) ?? int.MaxValue;
		long IBotEnemyStrengthEstimate.ProductionRateMilli(OpenRA.Player enemy) => fogMemory.EstimateCurrent?.RateMilli(fogMemory.EstimateSlot(enemy)) ?? 0;
#if CAMEO_DEV_LOGGING
		bool IBotEnemyStrengthEstimate.TryEstimateRow(int tick, bool regular, ref bool held, out int capped) =>
			fogMemory.TryEstimateRow(tick, regular, ref held, out capped);
#endif
		// E1-b seam end.

		// E1-c2c: the estimate's whole-game counters, once more at the end of the log (DEV builds only; nothing is written otherwise).
		void IBotDecisionFinalRows.WriteFinalRows(IBotDecisionSink sink, int tick)
		{
#if CAMEO_DEV_LOGGING
			fogMemory?.WriteEstimateFinalRow(sink, tick);
#endif
		}

#if CAMEO_DEV_LOGGING
		// E1-c (DEV row estimate_compare): every region threat provider of this bot, as the place readers merge them (MergedThreatAt). The list is every implementer,
		// taken once; MergedThreatAt skips a disabled provider at each read, exactly as it does for the planner's own list.
		IBotRegionThreatProvider[] estimateCompareProviders;

		// E1-c (DEV row estimate_compare): the prior of the crawl parity floor, as the planner scales it by difficulty (a yaml read, cached; no planner state).
		int estimateCompareFloorPrior = -1;
		int EstimateCompareFloorPrior()
		{
			if (estimateCompareFloorPrior < 0)
			{
				var planner = player.PlayerActor.Info.TraitInfos<ExpansionPlannerBotModuleInfo>().FirstOrDefault();
				estimateCompareFloorPrior = planner == null ? 0
					: Math.Max(0, BotDifficultyLadder.Scale(planner.ArmyParityPctEasy, planner.ArmyParityPctHard, player, planner.ArmyParityPctHard));
			}

			return estimateCompareFloorPrior;
		}

#endif

		// E1 (lead ruling 2026-10-12): the sticky air-intel latch — enemy InternalNames whose
		// air capability was fog-fairly seen this match. Deliberately not in MasterAiBotSavedState:
		// only a world load resets it, and a save/load re-derives it from fog memory on first query.
		readonly HashSet<string> airIntelLatchedEnemies = new(StringComparer.Ordinal);

		// IM-1: the persistent layers object — its EMA history lives across snapshots, so it is
		// constructed once and republished in place (Situation.Influence hands out the live read).
		readonly BotInfluenceLayers influenceLayers;
		// §13.1 discipline telemetry: cached own-Player trait refs (filled lazily on the
		// first tick — PlayerActor traits don't change) plus the per-tick counters the
		// snapshot publishes. Record-only: deliberately not in MasterAiBotSavedState —
		// a save/load restarts the counters at 0, the honest reset for telemetry.
		PlayerResources cachedResources;
		PowerManager cachedPower;
		ProductionQueue[] cachedQueues;
		long brownoutTicks, idleProductionTicks;
		int productionQueueCount;
		// ALLOC-GC-01 batch 1: DEV-only. Release keeps nothing (the only reader is the DEV log writer); DEV keeps copies without Actor references.
		readonly List<BotSituation> pendingSituations = [];
		readonly BotActorBuckets actorBuckets = new();
		readonly Queue<(int Tick, int Delta)> lossSamples = new();
		readonly Queue<(int Tick, int Delta)> killSamples = new();
		readonly Queue<int> productionLossTicks = new();
		readonly HashSet<uint> productionBuildings = [];
		readonly Dictionary<(BotMissionType Type, int RegionIndex), int> missionReservations = [];
		List<BotMission> missions = [];
		readonly Dictionary<string, int> missionFailStreak = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> dormantUntil = new(StringComparer.Ordinal);
		int missionTick;
		int nextSnapshotTick;
		int nextEmergencyTick;
		bool phaseSeeded;
		int lastDecisionTick;
		OpenRA.Player incumbentTarget;
		string incumbentPersonality = "";
		int incumbentSince;
		int previousDeathsCost;
		int previousKillsCost;
		bool costCountersInitialized;
		BotUrgency currentUrgency;
		int lastPersonalitySwitchTick;
		readonly TurtleFallbackPolicy turtleFallback = new();
		TurtleFallbackDecision lastTurtleFallbackDecision;
		int lastBanditPinOrderTick = -25;
		int personalityCandidateSince;
		string sustainedCandidate = "";
		bool emergencyPersonalityHandled;
		// Own combat-army value from the latest snapshot (the emergency check runs more often than Rebuild).
		// Not persisted: -1 after a load means "unknown", which blocks the relative loss test until the next snapshot.
		int emergencyOwnArmy = -1;

		// BOTPASSIVE F3/F4 (switch ON only). Null while off, so the legacy path allocates and saves nothing new.
		readonly StalemateUrgencyState stalemate;
		readonly Dictionary<string, int> counterDemandCandidateSince = new(StringComparer.Ordinal);
		string[] lastIssuedCounterDemands = Array.Empty<string>();

		// UT-1 (AI_DEEP_RESEARCH.md §5.1): the EMA-smoothed posture axes, refreshed
		// every snapshot in Rebuild and published through IBotUtilityAxes.
		readonly BotUtilityAxes utilityAxes = new();
		// DI-1 (AI_ARCHITECTURE §12.16): the pacing wave — tension and phase, refreshed
		// every snapshot in Rebuild and published through IBotDirector and the situation log.
		readonly BotDirector director = new();

		// TC-1 (AI_ARCHITECTURE §12.17): the team blackboard broadcast — refreshed at the
		// same per-snapshot point as the Director fold and published through
		// IBotTeamMember; a disabled or never-snapshotted master reads Empty instead.
		TeamBroadcast broadcast = TeamBroadcast.Empty;
		readonly BotDefenceClaimEpisodes defenceClaimEpisodes;

		// TC-3 (AI_ARCHITECTURE §12.18): the coalition directive folded from own +
		// allied broadcasts at the same snapshot cadence and published through
		// IBotCoalition — Empty while UseCoalitionPlan is off, so every consumer
		// degrades to today's behaviour.
		CoalitionDirective coalition = CoalitionDirective.Empty;

		// §12.14 PL telemetry state: last snapshot's cumulative counters and per-type caches.
		long prevLedgerCreatedCost = -1, prevEconDestroyed;
		int prevSnapshotTick = -1, prevAttacksLaunched, firstAttackTick = -1;
		readonly Dictionary<OpenRA.Player, int> prevEnemyArmyValue = new();
		readonly Dictionary<string, int> ledgerTypeCosts = new(StringComparer.Ordinal);
		readonly Dictionary<string, bool> econVictimTypes = new(StringComparer.Ordinal);

		public BotSituation Situation { get; private set; }

		/// <summary>BWM step 5 slice 3 (row bwm_team_log_memory): this bot's enemy memory for the world log writer, or null (row off or ablated, module off, not fogged, no snapshot yet).</summary>
		internal BotFogMemory LogMemory => Info.TeamLogMemory01 && !IsTraitDisabled && Info.UseFoggedObservation && player.Shroud != null
			&& !ablateTeamLogMemory.Off(player, AblationIds.TeamLogMemory) ? Situation?.FogMemory : null;
		internal int DeathsCostWindow { get; private set; }
		internal int KillsCostWindow { get; private set; }
		internal IReadOnlyList<BotSituation> PendingSituations => pendingSituations;

		// FE-0 (12.24), record-only: the field-economy collector the snapshots and the placement log share.
		ExpansionTelemetry expansionTelemetry;
		internal ExpansionTelemetry ExpansionTelemetry => expansionTelemetry ??= new ExpansionTelemetry();
		OpenRA.Player IBotMainTargetProvider.MainTarget => IsTraitDisabled ? null : Situation?.MainTarget;

		// UT-1: the cooked posture axes for consumers; a disabled master reads as neutral.
		int IBotUtilityAxes.UtilityTurtleRush => IsTraitDisabled ? IBotUtilityAxes.Neutral : utilityAxes.TurtleRush;
		int IBotUtilityAxes.UtilityTechRushExpansion => IsTraitDisabled ? IBotUtilityAxes.Neutral : utilityAxes.TechRushExpansion;
		int IBotUtilityAxes.UtilitySteamrollerGuerrilla => IsTraitDisabled ? IBotUtilityAxes.Neutral : utilityAxes.SteamrollerGuerrilla;
		// DI-1: the pacing wave for consumers; a disabled or not-yet-snapshotted master
		// reads as a fresh wave — never a behaviour change.
		int IBotDirector.DirectorTension => IsTraitDisabled ? 0 : director.Tension;
		DirectorPhase IBotDirector.DirectorPhase => IsTraitDisabled ? DirectorPhase.BuildUp : director.Phase;

		// TC-1: what allies read off this bot on the team blackboard; a disabled or
		// not-yet-snapshotted master publishes the empty broadcast — never a
		// behaviour change.
		TeamBroadcast IBotTeamMember.Broadcast => IsTraitDisabled ? TeamBroadcast.Empty : broadcast;

		// TC-3: the folded team directive consumers read as demand bias; a disabled or
		// not-yet-folded master reads Empty — never a behaviour change.
		CoalitionDirective IBotCoalition.Coalition => IsTraitDisabled ? CoalitionDirective.Empty : coalition;
		public IReadOnlyList<BotMission> Missions => IsTraitDisabled || !Info.PublishMissions
			? Array.Empty<BotMission>()
			: missions.Where(m => (!missionReservations.TryGetValue((m.Type, m.RegionIndex), out var reservedTick) ||
				!ReservationActive(reservedTick, missionTick, Info.MissionReservationTicks)) &&
				!IsDormant(dormantUntil, m.EffectiveMissionId, player.World.WorldTick)).ToArray();

		// LC8: the dormant shelf. A mission id whose squads keep dying rests for
		// RaidDormantTicks instead of being re-published into the same grinder.
		internal static bool GoesDormant(int failStreak, int threshold) => threshold > 0 && failStreak >= threshold;

		internal static bool IsDormant(Dictionary<string, int> shelf, string missionId, int tick) =>
			shelf.Count > 0 && missionId != null && shelf.TryGetValue(missionId, out var until) && tick < until;

		// Streak step: Failed adds one, Success clears, anything else (Released...) leaves it.
		internal static int NextFailStreak(int streak, BotMissionAttemptState state) =>
			state == BotMissionAttemptState.Failed ? streak + 1 : state == BotMissionAttemptState.Success ? 0 : streak;

		static string MissionTypeOf(string missionId)
		{
			var i = missionId?.IndexOf(':') ?? -1;
			return i > 0 ? missionId[..i] : "raid";
		}

		void IBotMissionOutcomeSink.Report(string missionId, int attemptId, BotMissionAttemptState state, string reason, int tick)
		{
			if (IsTraitDisabled || missionId == null || Info.RaidFailuresBeforeDormant <= 0)
				return;

			var streak = NextFailStreak(missionFailStreak.GetValueOrDefault(missionId), state);
			if (streak == 0)
				missionFailStreak.Remove(missionId);
			else
				missionFailStreak[missionId] = streak;

			if (!GoesDormant(streak, Info.RaidFailuresBeforeDormant))
				return;

			missionFailStreak.Remove(missionId);
			dormantUntil[missionId] = tick + Info.RaidDormantTicks;
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = player, MissionId = missionId, Event = BotMissionEvent.Dormant, Reason = BotMissionReasons.Outmatched,
				Executor = "Master", MissionType = MissionTypeOf(missionId), Tick = tick
			});
		}

		void ReopenDormant(int tick)
		{
			if (dormantUntil.Count == 0)
				return;

			List<string> expired = null;
			foreach (var kv in dormantUntil)
				if (tick >= kv.Value)
					(expired ??= []).Add(kv.Key);

			if (expired == null)
				return;

			foreach (var id in expired)
			{
				dormantUntil.Remove(id);
				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player, MissionId = id, Event = BotMissionEvent.Reopened, Reason = BotMissionReasons.Timeout,
					Executor = "Master", MissionType = MissionTypeOf(id), Tick = tick
				});
			}
		}

		public void MissionTaken(BotMission mission)
		{
			if (mission == null || mission.Type != BotMissionType.Raid)
				return;

			// Reservations are advisory unsynchronized state. They intentionally do
			// not survive save/load because a fresh snapshot republishes intent.
			missionReservations[(mission.Type, mission.RegionIndex)] = missionTick;
		}

		int IBotRegionThreatProvider.VisibleTargetMapValue(Actor target)
		{
			if (IsTraitDisabled || target == null || !target.CanBeViewedByPlayer(player))
				return 0;

			var ai = target.Info;
			var armed = ai.HasTraitInfo<AttackBaseInfo>();
			var building = ai.HasTraitInfo<BuildingInfo>();
			if (building ? !IsDefence(target) : !armed || ai.HasTraitInfo<HarvesterInfo>())
				return 0;

			return BotFogMemory.ObservedValue(ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0, building && armed,
				ai.TraitInfoOrDefault<OpenRA.Mods.AS.Traits.GarrisonableInfo>()?.MaxWeight ?? 0, Info.GarrisonOccupantValue);
		}

		// The 6c risk gate's fog-honest read: remembered enemy combat value in the
		// region containing the cell. AntiAir is deliberately excluded (a ground
		// squad's pre-commit check); air squads do not consult this gate yet.
		int IBotRegionThreatProvider.RememberedAntiAir(CPos cell)
		{
			var regions = Situation?.Regions;
			if (IsTraitDisabled || regions == null)
				return -1;
			var index = regions.IndexOf(cell);
			return RememberedThreatAtRegion(regions, index, true);
		}

		int IBotRegionThreatProvider.RememberedEnemyThreatAt(CPos cell)
		{
			var regions = Situation?.Regions;
			if (IsTraitDisabled || regions == null)
				return 0;

			var index = regions.IndexOf(cell);
			return RememberedThreatAtRegion(regions, index, false);
		}

		// E4 addendum 03: the army-only read for the fight quote's mobile term. The region's ArmyValue summed over the enemies; the defence value is
		// left out (the quote counts defences on their own), so a defence is never in both.
		int IBotRegionThreatProvider.RememberedArmyThreatAt(CPos cell)
		{
			var regions = Situation?.Regions;
			if (IsTraitDisabled || regions == null)
				return 0;

			var index = regions.IndexOf(cell);
			return RememberedArmyAtRegion(regions, index);
		}

		// CRAWL FULL COMMIT S3 (ruling B1 b): the same read, counting only regions whose newest sighting is at most maxAgeTicks old. The age is per region (RegionMemory keeps
		// one LastSeenTick per enemy and region), so a fresh sighting in a region counts everything remembered there; a region nobody looked at for longer counts as unknown.
		int IBotRegionThreatProvider.RememberedEnemyThreatAt(CPos cell, int maxAgeTicks)
		{
			var regions = Situation?.Regions;
			if (IsTraitDisabled || regions == null)
				return 0;

			var index = regions.IndexOf(cell);
			if (index < 0)
				return 0;

			var tick = player.World.WorldTick;
			var threat = 0;
			foreach (var enemyRegions in regions.ByEnemy.Values)
				if (index < enemyRegions.Length && RecentRegion(enemyRegions[index], tick, maxAgeTicks))
					threat += RememberedThreatAtRegion(enemyRegions[index], false);

			return threat;
		}

		internal static bool RecentRegion(RegionMemory.Region region, int tick, int maxAgeTicks) =>
			region != null && (long)tick - region.LastSeenTick <= maxAgeTicks;

		// CA-2c (§12.6 rule 5): durable per-(enemy, region) failed-siege memory.
		// RegionMemory is rebuilt every Rebuild, so the counts live here and are
		// stamped onto the snapshot each pass. Reads apply a staleness window —
		// a wall that beat us an hour ago no longer steers the plan.
		readonly Dictionary<OpenRA.Player, Dictionary<int, (int Count, int Tick)>> failedSieges = new();

		// ZG-c: the index space the durable tables (failedSieges, missionReservations) were
		// last keyed under. A zone re-cut or a grid<->zone backing switch re-shuffles every
		// region id, so both drop on the change rather than alias onto different ground.
		bool lastRegionsZoned;
		int lastRegionsGeneration = -1;

		void IBotSiegeFailureMemory.RecordFailedSiege(OpenRA.Player enemy, CPos cell, int tick)
		{
			var regions = Situation?.Regions;
			if (IsTraitDisabled || enemy == null || regions == null)
				return;

			// Zone-backed IndexOf answers -1 for cells beyond every zone: a siege failing
			// there has no region to hang the memory on.
			var index = regions.IndexOf(cell);
			if (index < 0)
				return;

			if (!failedSieges.TryGetValue(enemy, out var table))
				failedSieges[enemy] = table = new Dictionary<int, (int, int)>();

			if (table.TryGetValue(index, out var e) && tick - e.Tick <= Info.SiegeFailureMemoryTicks)
				table[index] = (e.Count + 1, tick);
			else
				table[index] = (1, tick);
		}

		int IBotSiegeFailureMemory.FailedSiegeWeightPercentAt(CPos cell, int tick)
		{
			var regions = Situation?.Regions;
			if (IsTraitDisabled || regions == null || failedSieges.Count == 0)
				return 100;

			var index = regions.IndexOf(cell);
			if (index < 0)
				return 100;

			var extra = 0;
			foreach (var table in failedSieges.Values)
				if (table.TryGetValue(index, out var e) && tick - e.Tick <= Info.SiegeFailureMemoryTicks)
					extra += e.Count * Info.SiegeFailureWeightPercent;
			return 100 + extra;
		}

		// The per-region threat read, split by the leader's domain: ground squads
		// pay remembered Army+Defence; air squads (CA-5, §12.8) pay remembered
		// AntiAir — the "things that can hurt aircraft" layer RegionMemory keeps.
		internal static int RememberedThreatAtRegion(RegionMemory.Region region, bool airborne)
		{
			return region == null ? 0 : airborne ? region.AntiAirValue : region.ArmyValue + region.DefenceValue;
		}

		// Summed remembered threat across every enemy's region table — the
		// shared read for the 6c gate (ground) and the 6e router (per-domain).
		// index can be -1 under a zone backing (cell beyond every zone): no region, no threat.
		static int RememberedThreatAtRegion(RegionMemory regions, int index, bool airborne)
		{
			if (index < 0)
				return 0;

			var threat = 0;
			foreach (var enemyRegions in regions.ByEnemy.Values)
				if (index < enemyRegions.Length)
					threat += RememberedThreatAtRegion(enemyRegions[index], airborne);

			return threat;
		}

		// E4 addendum 03: the region's remembered ARMY value summed over the enemies; defences are not in it. index -1 (beyond every zone) is no region.
		static int RememberedArmyAtRegion(RegionMemory regions, int index)
		{
			if (index < 0)
				return 0;

			var army = 0;
			foreach (var enemyRegions in regions.ByEnemy.Values)
				if (index < enemyRegions.Length && enemyRegions[index] != null)
					army += enemyRegions[index].ArmyValue;

			return army;
		}

		// 6e risk routing: coarse waypoints around remembered threat. The squad's
		// locomotor filters out waypoints it cannot reach (region centers can land
		// on water or cliffs); aircraft overfly every cell, so they skip the
		// reachability filter and pay remembered anti-air coverage instead
		// (CA-5 air-threat routing, AI_ARCHITECTURE §12.8).
		List<CPos> IBotRouteThreatRouter.RouteAroundThreat(Actor leader, CPos to, int maxWaypoints, CPos? from)
		{
			var regions = Situation?.Regions;
			if (IsTraitDisabled || !Info.UseRiskRouting || regions == null || leader == null || leader.IsDead || !leader.IsInWorld)
				return null;

			var airborne = leader.Info.HasTraitInfo<AircraftInfo>();
			Func<CPos, CPos, bool> reachable = null;
			if (!airborne)
			{
				var mobile = leader.TraitOrDefault<Mobile>();
				if (mobile != null)
					reachable = (a, b) => mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, a, b);
			}

			// IM-2: prefer the published influence layers (EMA-blended and spread over the
			// boundary) as the risk map; the raw per-region remembered threat stays the
			// fallback whenever the layers are off or answer in a different index space.
			var influence = Situation?.Influence;
			var layered = influence != null && influence.MatchesIndexSpace(regions);

			return RegionRouter.Route(regions, from ?? leader.Location, to,
				i =>
				{
					return layered ? (airborne ? influence.ThreatAir[i] : influence.ThreatGround[i]) : RememberedThreatAtRegion(regions, i, airborne);
				},
				Info.RiskRoutingThreatWeight, maxWaypoints, reachable);
		}

		// TACTICS-01 T5: the remembered anti-air cost of an air route through these cells, each region counted once (the air read of RouteAroundThreat).
		int IBotRouteThreatRouter.RememberedAirCost(IReadOnlyList<CPos> cells)
		{
			var regions = Situation?.Regions;
			if (IsTraitDisabled || regions == null || cells == null)
				return 0;

			var seen = new HashSet<int>();
			var cost = 0;
			foreach (var cell in cells)
			{
				var index = regions.IndexOf(cell);
				if (index >= 0 && seen.Add(index))
					cost += RememberedThreatAtRegion(regions, index, true);
			}

			return cost;
		}

		// The 6d fogged-scan switch: squads observe fog only when the master AI is
		// configured to (UseFoggedObservation) and the map actually has shroud —
		// the same condition Rebuild uses to fog its own snapshot.
		bool IBotFoggedEnemyProvider.FoggedObservation =>
			!IsTraitDisabled && Info.UseFoggedObservation && player.Shroud != null;

		// CA-2 stand-off input (AI_ARCHITECTURE §12.6): the static defences this
		// bot has actually seen, each projected with its observed type's longest
		// weapon range. Range comes from public ruleset data for a seen type —
		// fog-honest. Empty when nothing has been observed, never a claim that
		// no defences exist.
		IEnumerable<BotRememberedDefence> IBotRememberedDefenceProvider.RememberedDefences()
		{
			if (IsTraitDisabled)
				yield break;

			foreach (var enemy in player.World.Players)
			{
				if (enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
					continue;

				foreach (var seen in fogMemory.Remembered(enemy))
				{
					if (!seen.Defence || seen.Info == null)
						continue;

					var maxRange = 0;
					foreach (var armament in seen.Info.TraitInfos<ArmamentInfo>())
						if (armament.WeaponInfo != null && armament.WeaponInfo.Range.Length > maxRange)
							maxRange = armament.WeaponInfo.Range.Length;

					// Frozen actors without resolvable cost report Value 0; the
					// observed type's ruleset Valued cost is fog-honest (the type
					// itself was seen) and keeps siege scoring non-degenerate.
					var value = seen.Value > 0 ? seen.Value : seen.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

					yield return new BotRememberedDefence(seen.Location, value, (maxRange + 1023) / 1024, seen.LastSeenTick, enemy, seen.Info);
				}
			}
		}

		// RAID-HARV-01 design 02 R1: the enemy economy as this bot has OBSERVED it, for the squad manager's harvester raid (the assemblies stay apart, so a read-only seam like the defences above). Harvesters are visible-only sightings
		// (the table records a unit only while the viewer can see it) with their last cell and tick; a refinery counts only from a valid frozen snapshot that is neither Hidden nor Shrouded (the skip is applied here on every read, whatever the
		// master module's SkipHiddenShroudedFrozen switch says), or while the building itself is in view. Empty when nothing was observed, never a claim that no economy exists.
		IEnumerable<BotObservedEnemy> IBotObservedEnemyProvider.ObservedEnemyEconomy()
		{
			if (IsTraitDisabled || fogMemory == null)
				yield break;

			var layer = player.FrozenActorLayer;
			foreach (var enemy in player.World.Players)
			{
				if (enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
					continue;

				foreach (var seen in fogMemory.Remembered(enemy))
				{
					if (seen.Harvester && !seen.Building)
					{
						// HARV-VALUE-02: the harvester's observed value (as the defences above: the observed type's cost when the record has none).
						var harvValue = seen.Value > 0 ? seen.Value : seen.Info?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
						yield return new BotObservedEnemy(seen.ActorID, seen.Location, seen.LastSeenTick, true, false, enemy, harvValue, firstSeenTick: seen.FirstSeenTick);
						continue;
					}

					if (!seen.Refinery || !seen.Building)
						continue;

					var frozen = layer?.FromID(seen.ActorID);
					var snapshotValid = frozen != null && frozen.IsValid && !BotFogMemory.FrozenUnrememberable(frozen.Hidden, frozen.Shrouded, true);
					var live = player.World.GetActorById(seen.ActorID);
					var inView = live != null && live.CanBeViewedByPlayer(player) && live.IsInWorld && !live.IsDead;
					if (snapshotValid || inView)
						yield return new BotObservedEnemy(seen.ActorID, seen.Location, seen.LastSeenTick, false, true, enemy, firstSeenTick: seen.FirstSeenTick);
				}
			}
		}

		// CN3 detector seam (AI_MASTER_PLAN §3): the remembered DetectCloaked carriers,
		// read by StealthDoctrineBotModule (the IBotStealthDoctrine provider the
		// `cn3_stealth_squads` condition arms). The fog tables are only fed while
		// fogged observation runs, so with the memory off this is empty - "none
		// observed", never "no detectors exist".
		internal IEnumerable<BotKnownDetector> KnownDetectors(int maxAgeTicks)
		{
			return fogMemory?.KnownDetectors(maxAgeTicks) ?? Enumerable.Empty<BotKnownDetector>();
		}

		// The enemy army as this bot has SEEN it, for adaptive counter-production (DESIGN §19.1). Only when it
		// observes through fog; otherwise false, and the unit builder falls back to its omniscient sample.
		bool IBotEnemyCompositionProvider.TryGetEnemyComposition(out IReadOnlyDictionary<string, int> valueByActorType) =>
			ReadEnemyComposition(false, out valueByActorType, out _, out _);

		bool IBotEnemyCompositionProvider.TryGetEnemyComposition(out IReadOnlyDictionary<string, int> valueByActorType,
			out int oldestSeenTick, out int newestSeenTick, out int memoryTicks)
		{
			memoryTicks = Info.ObservationTimeoutTicks;
			return ReadEnemyComposition(true, out valueByActorType, out oldestSeenTick, out newestSeenTick);
		}

		bool IBotEnemyCompositionProvider.TryGetCounterMixObservation(int memoryTicks, out IReadOnlyDictionary<string, int> legacy,
			out CounterMixObservation observation)
		{
			observation = null;
			legacy = null;
			if (!((IBotFoggedEnemyProvider)this).FoggedObservation)
				return false;

			observation = fogMemory.BeginCounterMixObservation(memoryTicks);
			return ReadEnemyComposition(false, out legacy, out _, out _, observation);
		}

		void INotifyActorDisposing.Disposing(Actor self) => fogMemory.StopCounterMixObservation();

		bool ReadEnemyComposition(bool includeAge, out IReadOnlyDictionary<string, int> valueByActorType,
			out int oldestSeenTick, out int newestSeenTick, CounterMixObservation counterMix = null)
		{
			oldestSeenTick = newestSeenTick = -1;
			valueByActorType = null;
			if (!((IBotFoggedEnemyProvider)this).FoggedObservation)
				return false;

			var composition = new Dictionary<string, int>();
			foreach (var enemy in player.World.Players)
			{
				if (enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
					continue;

				foreach (var seen in fogMemory.Remembered(enemy))
				{
					if (!seen.Combat || seen.Building || seen.Info == null)
						continue;

					var value = Math.Max(1, seen.Value);
					composition[seen.Info.Name] = composition.GetValueOrDefault(seen.Info.Name) + value;
					if (counterMix != null && !fogMemory.CounterMixDeathKnown(seen.ActorID))
						counterMix.Observe(seen.ActorID, seen.Info.Name, value, seen.LastSeenTick);

					if (includeAge)
					{
						oldestSeenTick = oldestSeenTick < 0 ? seen.LastSeenTick : Math.Min(oldestSeenTick, seen.LastSeenTick);
						newestSeenTick = Math.Max(newestSeenTick, seen.LastSeenTick);
					}
				}
			}

			valueByActorType = composition;
			return true;
		}

		// S2 (FINDINGS_2026-10-12): the enemy air capability as SEEN — a remembered enemy
		// aircraft or a remembered enemy aircraft-producing structure. Same fog contract as
		// the composition feed: false means "not observing through fog" and keeps the
		// caller's ungated behaviour (what classic runs).
		//
		// E1 (lead ruling 2026-10-12): the observation LATCHES per enemy player — once seen,
		// the gate stays open against that enemy for the rest of the match even after the
		// sighting expires; only a world load resets. The fog scan stays lazy: it is skipped
		// for an already-latched enemy.
		public static bool NoteEnemyAirSighting(HashSet<string> latchedEnemies, string enemyInternalName, Func<bool> airSighted) =>
			latchedEnemies.Contains(enemyInternalName) || (airSighted() && latchedEnemies.Add(enemyInternalName));

		// DEFENCE-ON-FIRST-SIGHT-01: any enemy unit or building in this bot's fog memory. False = this bot does not observe through fog and cannot tell.
		bool IBotFirstSightProvider.TryGetEnemySeen(out bool seen)
		{
			seen = false;
			if (!((IBotFoggedEnemyProvider)this).FoggedObservation)
				return false;

			foreach (var enemy in player.World.Players)
			{
				if (enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
					continue;

				if (fogMemory.Remembered(enemy).Count > 0)
				{
					seen = true;
					break;
				}
			}

			return true;
		}

		long IBotSeenAirValueProvider.SeenAirValue(out bool producerSeen, out int memoryTicks)
		{
			producerSeen = false;
			memoryTicks = Info.ObservationTimeoutTicks;
			return ((IBotFoggedEnemyProvider)this).FoggedObservation ? fogMemory.AaNeedSeenValue(out producerSeen) : 0;
		}

		bool FogShowsEnemyAir(OpenRA.Player enemy)
		{
			foreach (var seen in fogMemory.Remembered(enemy))
			{
				if (seen.Aircraft || seen.ProducesAircraft)
				{
					NoteAirIntelLatch(enemy, seen);
					return true;
				}
			}

			return false;
		}

		// CRAWL FULL COMMIT S1 (design 02 section 7, D8), DEV log only: the row air_intel_latch names the remembered actor that opens the latch. The scan above runs only for an enemy that is
		// not latched yet and a hit latches it, so this is one row per enemy per match. A release build compiles the call away (Conditional) and the body out (#if).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void NoteAirIntelLatch(OpenRA.Player enemy, ObservedActor seen)
		{
#if CAMEO_DEV_LOGGING
			var hub = player.World.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub == null || !hub.Decisions.Enabled)
				return;

			hub.Decisions.Commit(AirIntelLatchLog.Line(Array.IndexOf(player.World.Players, player), player.World.WorldTick, enemy.InternalName, seen.Info?.Name, seen.Aircraft,
				seen.Location, seen.LastSeenTick));
#endif
		}

		bool IBotEnemyAirIntelProvider.TryGetEnemyAirIntel(out bool airThreatObserved)
		{
			airThreatObserved = false;
			if (!((IBotFoggedEnemyProvider)this).FoggedObservation)
				return false;

			foreach (var enemy in player.World.Players)
			{
				if (enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
					continue;

				if (NoteEnemyAirSighting(airIntelLatchedEnemies, enemy.InternalName, () => FogShowsEnemyAir(enemy)))
				{
					airThreatObserved = true;
					return true;
				}
			}

			return true;
		}

		bool IBotEnemyAirIntelProvider.TryGetEnemyAirIntel(OpenRA.Player enemy, out bool airThreatObserved)
		{
			airThreatObserved = false;
			if (!((IBotFoggedEnemyProvider)this).FoggedObservation)
				return false;
			if (enemy == null || enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
				return true;

			airThreatObserved = NoteEnemyAirSighting(airIntelLatchedEnemies, enemy.InternalName, () => FogShowsEnemyAir(enemy));
			return true;
		}

		public MasterAiBotModule(Actor self, MasterAiBotModuleInfo info)
			: base(info)
		{
			player = self.Owner;
			defenceClaimEpisodes = new BotDefenceClaimEpisodes(player.InternalName,
				self.Info.TraitInfos<MasterAiBotModuleInfo>().ToList().IndexOf(info));
			fogMemory = new BotFogMemory(player, info);
			if (info.EnemyHarvesterValue01 && player.IsBot)
				fogMemory.HarvesterStandardPrice = HarvesterWorthCA.StandardPrice(player.World.Map.Rules); // once, at load

			_ = ablateTeamLogMemory.Off(player, AblationIds.TeamLogMemory); // LATCH-LOAD-01: resolved at creation, never first from the logging path
			_ = ablateFogResourceView.Off(player, AblationIds.FogResourceView); // LATCH-LOAD-01
			influenceLayers = new BotInfluenceLayers(info);
			costCountersInitialized = !player.World.IsLoadingGameSave;
			lastDecisionTick = -Math.Max(1, info.DecisionInterval);
			lastPersonalitySwitchTick = -Math.Max(1, info.PersonalityHoldTicks);
			nextSnapshotTick = Math.Abs(player.ClientIndex * 37) % Math.Max(1, info.SnapshotInterval);
			nextEmergencyTick = nextSnapshotTick;
			if (info.StalemateUrgencyEnabled)
				stalemate = new StalemateUrgencyState();
		}

		// BOT-WORLD-MODEL-01 step 5 slice 1 (row bwm_team_memory): join the team's memory board at load, like the step 4 board. A human player, a bot whose condition leaves the module
		// disabled at load (the classic bot) or a switch left off never joins; the fog memory then keeps its own table.
		void IWorldLoaded.WorldLoaded(World w, OpenRA.Graphics.WorldRenderer wr)
		{
			if (!Info.TeamMemory01 || !player.IsBot || IsTraitDisabled)
				return;

			var brain = TeamBrain.For(w, player);
			teamMember = brain.Board<TeamMemoryBoard>().Join(player, fogMemory);
			fogMemory.AttachTeam(teamMember);

			// BWM step 5 slice 8a (row fog_resource_view; needs bwm_team_memory, so only a bot that joined the memory board): the team's ore table. The first join seeds the table (load time); the sweep runs at the first read of each tick.
			if (Info.FogResourceView01 && teamMember != null)
			{
				teamResource = brain.Board<TeamResourceView>();
				teamResource.Join(player);
			}
		}

		TeamResourceView teamResource; // BWM step 5 slice 8a: null = row off, human, disabled, or the team memory not joined
		AblationLatch ablateFogResourceView; // ABLATE-01 hook fog_resource_view

		bool FogResourceViewOn => teamResource != null && !IsTraitDisabled && !ablateFogResourceView.Off(player, AblationIds.FogResourceView);

		// Armed is also "served the last observation": a tick the board declined leaves this bot on its own table (the door follows fogMemory.TeamServing).
		bool IBotTeamMemory.Armed => teamMember != null && !IsTraitDisabled && fogMemory.TeamServing;

		int IBotTeamMemory.Generation => teamMember?.Generation ?? 0;

		bool IBotTeamMemory.TryEnemyIndiceView(ResourceMapBotModule map, out IndiceEnemyView view)
		{
			view = IsTraitDisabled || fogMemory == null ? null : fogMemory.HarvesterView(map, player.World.WorldTick);
			return view != null;
		}

		bool IBotTeamMemory.TryResourceIndiceView(ResourceMapBotModule map, int index, out IndiceResourceView view)
		{
			view = default;
			return FogResourceViewOn && teamResource.TryIndiceView(map, index, player.World.WorldTick, out view);
		}

		IKnownHarvesterOre IBotTeamMemory.HarvesterOre() =>
			FogResourceViewOn ? teamResource.HarvesterOre(player.World.WorldTick) : null;

		bool IBotTeamMemory.TryResourceAt(CPos cell, out string type, out int amount, out int ageTicks)
		{
			type = null;
			amount = 0;
			ageTicks = 0;
			return FogResourceViewOn && teamResource.TryAt(cell, player.World.WorldTick, out type, out amount, out ageTicks);
		}

		bool IBotTeamMemory.TryResourceTypeNow(CPos cell, out string type, out int amount)
		{
			type = null;
			amount = 0;
			return FogResourceViewOn && teamResource.TryNow(cell, player.World.WorldTick, out type, out amount);
		}

		event System.Action<CPos> IBotTeamMemory.ResourceBeliefChanged
		{
			// No joined view (row off, human, disabled, board declined) = no belief to follow: a subscriber is simply never called (its wrapper answers live).
			add
			{
				if (teamResource != null)
					teamResource.BeliefChanged += value;
			}
			remove
			{
				if (teamResource != null)
					teamResource.BeliefChanged -= value;
			}
		}

		bool IBotTeamMemory.TryKnownSiteCounts(ResourceMapBotModule map, int index, out int ownUnit, out int ownBase, out int neighbourCount, out int nearbyUnit, out int nearbyBase)
		{
			ownUnit = ownBase = neighbourCount = nearbyUnit = nearbyBase = 0;
			var view = IsTraitDisabled || fogMemory == null ? null : fogMemory.HarvesterView(map, player.World.WorldTick);
			if (view == null || index < 0 || index >= view.Length)
				return false;

			view.Site(index, out ownUnit, out ownBase, out neighbourCount, out nearbyUnit, out nearbyBase);
			return true;
		}

#if CAMEO_DEV_LOGGING
		// M6_TIME_SPANS_01 (DEV only, record only): see BotDevSpans.
		readonly BotDevSpans devSpans = new();
		BotDevSpans IBotDevSpans.DevSpans => devSpans;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void SpanBegin()
		{
#if CAMEO_DEV_LOGGING
			devSpans.Begin();
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void SpanEnd(string key)
		{
#if CAMEO_DEV_LOGGING
			devSpans.End(key);
#endif
		}

		void IBotTick.BotTick(IBot bot)
		{
			SpanBegin();
			if (IsTraitDisabled || bot.Player != player)
				return;

			// §13.1: per-tick discipline counters — brownout (ExcessPower < 0) and
			// fully-idle enabled production queues (each idle factory counts).
			if (cachedPower == null)
			{
				cachedResources = player.PlayerActor.TraitOrDefault<PlayerResources>();
				cachedPower = player.PlayerActor.TraitOrDefault<PowerManager>();
				cachedQueues = player.PlayerActor.TraitsImplementing<ProductionQueue>().ToArray();
				productionQueueCount = cachedQueues.Length;
			}

			// STAGGER-06 D012 / D013 (class B, telemetry only): each counter is published as a number of TICKS
			// (BrownoutTicks, IdleProductionTicks), so a gated visit adds the ticks since the previous visit, taking the
			// CURRENT observation as true over that gap. Elapsed is 1 at N = 1 and for an ungated bot: identical there.
			var visitElapsed = Math.Max(1, BotVisitClock.Of(bot).Elapsed);
			if (cachedPower != null && cachedPower.ExcessPower < 0)
				brownoutTicks += visitElapsed;
			foreach (var queue in cachedQueues)
				if (queue.Enabled && queue.CurrentItem() == null && !queue.AllQueued().Any())
					idleProductionTicks += visitElapsed;

			// QW-B: with phase-offset timers the first emergency check and the first snapshot wait for the bot's phase of
			// their own interval, instead of the ClientIndex offset (which map-side bots share). Not saved: a loaded game
			// is past both ticks either way.
			if (!phaseSeeded)
			{
				phaseSeeded = true;
				if (BotSlotPhases.TryResolve(bot, Math.Max(1, Info.SnapshotInterval), out var snapshotPhase))
					nextSnapshotTick = snapshotPhase <= player.World.WorldTick ? 0 : snapshotPhase; // 0 = unarmed: fire at the first visit, reload v + K (the old `tick >= next`)
				if (BotSlotPhases.TryResolve(bot, Math.Max(1, Info.EmergencyCheckInterval), out var emergencyPhase))
					nextEmergencyTick = emergencyPhase <= player.World.WorldTick ? 0 : emergencyPhase;

				// R-QWB Haiku FIX: with no resolved phase (N = 1 roster, flag off, a bot activated mid-game) the constructor seed is
				// a plain tick; one already past at the first visit must reload v + K, as the old `tick >= next` form does, not
				// s + m K (CarryDue would give 187 for s 37, K 150, v 100; master gives 250). Zero = unarmed. A seed still in
				// the future is kept (both forms wait for it); a resolved phase is already normalised, so this is idempotent.
				nextSnapshotTick = BotPeriod.SeedDue(nextSnapshotTick, player.World.WorldTick);
				nextEmergencyTick = BotPeriod.SeedDue(nextEmergencyTick, player.World.WorldTick);
			}

			var tick = player.World.WorldTick;
			ReopenDormant(tick);
			SpanEnd("span_prior_us");
			if (BotPeriod.CarryDue(ref nextEmergencyTick, tick, Info.EmergencyCheckInterval))
			{
				CheckEmergency(tick);
			}
			SpanEnd("span_emergency_us");

			// MASTERAI-COST-02: a rebuild under way takes its next part in this visit; no new one starts before it has published.
			// One older than the allowed delay (module off and on again, slower visits) is dropped and taken again in one visit.
			var redo = false;
			if (rebuildParts != null)
			{
				if (!RebuildExpired(tick, rebuildStartTick, Info.SplitRebuildMaxDelayTicks))
				{
					StepRebuild();
					return;
				}

				DropRebuild();
				redo = true;
			}

			if (!BotPeriod.CarryDue(ref nextSnapshotTick, tick, Info.SnapshotInterval) && !redo)
				return;

			Rebuild(tick, bot, redo ? 1 : RebuildVisits(Info.SplitRebuild, Info.SplitRebuildMaxDelayTicks, BotVisitClock.Of(bot).Elapsed));
		}

		IBotTeamObservation teamObservation;
		bool teamObservationLooked;
		IEnumerator<bool> rebuildParts; // MASTERAI-COST-02: the rebuild under way, null between rebuilds
		int rebuildStartTick;

		// BOT-WORLD-MODEL-01 step 4: the enemies this bot views, per owner, from the team's one scan (actor-id order kept). Null = the old per-owner lists.
		Dictionary<OpenRA.Player, List<Actor>> TeamVisibleByOwner()
		{
			if (!Info.UseTeamVisibleSituationScan)
				return null;

			if (!teamObservationLooked)
			{
				teamObservation = player.PlayerActor.TraitsImplementing<IBotTeamObservation>().FirstOrDefault();
				teamObservationLooked = true;
			}

			if (teamObservation == null || !teamObservation.Armed)
				return null;

			var byOwner = new Dictionary<OpenRA.Player, List<Actor>>();
			foreach (var a in teamObservation.VisibleEnemies)
			{
				if (!TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) || !teamObservation.IsVisibleTo(a, player))
					continue;

				if (!byOwner.TryGetValue(a.Owner, out var list))
					byOwner[a.Owner] = list = new List<Actor>();

				list.Add(a);
			}

			return byOwner;
		}

		// REBUILD DECISION TREE (hotspot #1 audit): gathering + publishing stay
		// here; every branch below names the pure eval that now owns it
		// (MasterAiEval — plain values in, decision out, bit-identical).
		//   inputs : actor scan (manifested world read, fog-gated via
		//            UseFoggedObservation), profiles, regions, threats, ledger,
		//            trait lookups, previous-snapshot fields (incumbent*, prev*).
		//   urgency    := Emergency latch else Pressured else Normal
		//                 → MasterAiEval.ClassifyUrgency
		//   target     := interval-gated ChooseTarget over alive+reached
		//                 profiles; coalition bias adopts the shared MainTarget
		//                 iff still a candidate → ChooseTarget /
		//                 MasterAiEval.CoalitionBiasTarget
		//   nemesis    := score ≥ NemesisOverrideWeight bypasses interval+hold
		//                 iff alive+reached → MasterAiEval.NemesisOverrideTarget
		//   personality:= unfiltered (log) + filtered candidate;
		//                 ShouldSwitchPersonality queues SetBotPersonality;
		//                 once-per-emergency transition → MasterAiEval.
		//                 EmergencyTransition
		//   demands    := BuildDemand → ResolveDemands over HeldDemands;
		//                 SetBotCounterDemand iff controller + set differs
		//                 → MasterAiEval.HeldDemands/ShouldIssueDemandOrder
		//   intel      := fresh/presence region counts over enemy-table union
		//                 → MasterAiEval.CountRegionIntel
		//   windows    := ledger/econ/attack deltas + per-game-min rates
		//                 → MasterAiEval.LedgerWindowDelta/WindowDelta/PerGameMin
		//   hints      := defence fraction / expansion appetite / defence request
		//                 → MasterAiEval.DefenceFractionHint/
		//                 ExpansionAppetiteHint/RequestsDefence
		//   outputs : Situation snapshot, broadcast, coalition directive, orders
		//             (SetBotPersonality, SetBotCounterDemand), durable fields.
		//   dead/contradictory branches: none — the Emergency latch, the
		//             decision-interval gate and the nemesis bypass are all
		//             reachable; coalition bias is unreachable only while
		//             UseCoalitionTargetBias is off in yaml.
		//   omniscient reads: the actor scan at the top is the manifested site;
		//             fogged mode routes enemy intel through fogMemory instead.
		void Rebuild(int tick, IBot bot, int visits)
		{
			rebuildStartTick = tick;
			rebuildParts = RebuildParts(tick, bot, visits);
			StepRebuild();
		}

		void StepRebuild()
		{
			if (rebuildParts.MoveNext())
				return;

			rebuildParts.Dispose();
			rebuildParts = null;
		}

		// MASTERAI-COST-02: a rebuild under way is not resumed and nothing of it is published; no actor stays referenced.
		void DropRebuild()
		{
			if (rebuildParts == null)
				return;

			rebuildParts.Dispose();
			rebuildParts = null;
			actorBuckets.Release();
		}

		protected override void TraitDisabled(Actor self)
		{
			DropRebuild();
		}

		// MASTERAI-COST-02 (pure): a rebuild is too old to be resumed.
		internal static bool RebuildExpired(int tick, int startTick, int maxDelayTicks) => tick - startTick > maxDelayTicks;

		// MASTERAI-COST-02 (pure): how many visits a rebuild may take; the publish is (visits - 1) * visitTicks late.
		internal static int RebuildVisits(bool split, int maxDelayTicks, int visitTicks) =>
			split ? Math.Clamp(1 + maxDelayTicks / Math.Max(1, visitTicks), 1, 3) : 1;

		// MASTERAI-COST-02: after a cut, no actor that died, left the world or changed hands may be read.
		Actor[] DropGone(Actor[] ownBuildings)
		{
			actorBuckets.DropGone();
			return ownBuildings.Where(a => !a.IsDead && a.IsInWorld && a.Owner == player).ToArray();
		}

		IEnumerator<bool> RebuildParts(int tick, IBot bot, int visits)
		{
			// ALLOC-GC-01 batch 1: the same live list and owner lists, refilled in place (same order); released at the end of this method.
			if (Info.ArmyBusyFact01 && Info.UseFoggedObservation && player.Shroud != null && !ablateArmyBusy.Off(player, AblationIds.ArmyBusyFact))
			{
				armyBusy ??= new ArmyBusySnapshot(player);
				armyBusy.Begin();
			}
			else
				armyBusy = null;

			actorBuckets.Busy = armyBusy;
			actorBuckets.Rebuild(player.World.Actors);
			actorBuckets.Busy = null;
			var actors = actorBuckets.Live;
			var actorsByOwner = actorBuckets.ByOwner;
			var ownActors = actorsByOwner.TryGetValue(player, out var ownedActors) ? ownedActors : BotActorBuckets.None;
			var ownBuildings = ownActors.Where(IsBuilding).ToArray();
#if CAMEO_DEV_LOGGING
			var smartFilter = OpenRA.Mods.CA.Traits.SmartCost.Span("drop_filter");
#endif
			var drops = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstOrDefault(m => !m.IsTraitDisabled && m.DropEnabled);
			var ownCombat = drops == null ? ownActors : ownActors.Where(a => !drops.DropReserved(a)).ToList();
#if CAMEO_DEV_LOGGING
			smartFilter.Dispose();
#endif
			var ownArmy = ownCombat.Where(IsCombatUnit).Sum(Value);
			emergencyOwnArmy = ownArmy;
#if CAMEO_DEV_LOGGING
			var ratioCost = OpenRA.Mods.CA.Traits.SmartCost.Span("combat_ratios");
#endif
			var combatRatios = CombatRatios(ownCombat, out var ownCombatProfiles, out var enemyArmyProfiles, out var enemyArmyCounts);

			// CRAWL-FIX-E X1 (N1): the team pass (allied actors, one Predict) runs only while row crawl_parity_team is on for this bot; off = the legacy ratio, nothing extra is read.
			var teamParity = CrawlParityTeam.OrLegacy(CrawlParityTeamWanted(), combatRatios.Army,
				() => TeamCombatParity(ownCombat, actorsByOwner, ownCombatProfiles, enemyArmyProfiles, enemyArmyCounts));
#if CAMEO_DEV_LOGGING
			ratioCost.Dispose();
#endif
			var ownDefence = ownBuildings.Where(IsDefence).Sum(Value);
			var ownHarvesters = ownActors.Count(a => a.Info.HasTraitInfo<HarvesterInfo>());
			var ownHarvesterWorth = HarvesterWorthOf(ownActors);
			var ownRefineries = ownBuildings.Count(b => b.Info.HasTraitInfo<RefineryInfo>());
			SpanEnd("span_own_us");

			// MASTERAI-COST-02, first cut: the own figures are taken. The enemy pass takes the tick of its own visit (the team memory and roll-ups answer for this tick only).
			if (visits >= 3)
			{
				yield return true;
				tick = player.World.WorldTick;
				ownBuildings = DropGone(ownBuildings);
			}

			var enemies = player.World.Players.Where(IsEligible)
				.Where(p => p != player && player.RelationshipWith(p) == PlayerRelationship.Enemy)
				.ToArray();
			var fogged = Info.UseFoggedObservation && player.Shroud != null;

			// ZG-c: run the spatial memory on the zone topology when this bot has an enabled,
			// built TacticalMapBotModule (genericbot only — classic never attaches one); the
			// square RegionCellSize grid stays the fallback for a missing, disabled or
			// still-unbuilt topology, and when the yaml lever is off.
			var zoneTopology = Info.UseZoneTopology
				? player.PlayerActor.TraitOrDefault<TacticalMapBotModule>()
				: null;
			var regions = zoneTopology != null && !zoneTopology.IsTraitDisabled && zoneTopology.TopologyReady
				? new RegionMemory(player.World.Map, Info.RegionCellSize, zoneTopology)
				: new RegionMemory(player.World.Map, Info.RegionCellSize);

			// Region-index-keyed durable state belongs to the index space it was recorded in:
			// a zone re-cut or a backing switch re-shuffles every id, so these tables drop on
			// the change rather than alias onto different ground. BotMission.EffectiveMissionId
			// embeds the region index too, so the dormant shelf and fail streaks are the same
			// kind of state — they go with it.
			if (regions.ZoneBacked != lastRegionsZoned || regions.Generation != lastRegionsGeneration)
			{
				lastRegionsZoned = regions.ZoneBacked;
				lastRegionsGeneration = regions.Generation;
				failedSieges.Clear();
				missionReservations.Clear();
				missionFailStreak.Clear();
				dormantUntil.Clear();
			}

			var profiles = new Dictionary<OpenRA.Player, EnemyProfile>();
			SpanEnd("span_en_setup_us");
			var frozenSnapshot = fogged ? fogMemory.SnapshotFrozen(enemies) : null;
			var teamVisible = fogged ? TeamVisibleByOwner() : null;
			SpanEnd("span_en_teamvis_us");

			// BOT_ARMY_ESTIMATE E0 (shadow): the bot's own production figures, once per rebuild; nothing runs with EnemyEstimate off.
			var estimateOwn = fogged && fogMemory.EstimateOn ? BuildEstimateOwn(tick, ownBuildings, ownHarvesterWorth >= 0 ? ownHarvesterWorth : ownHarvesters, ownRefineries) : default;

			// E1-b: one estimate pass = this rebuild. The candidate start cells are written from the relations of this moment; the frame is published whole after the loop.
			if (fogged)
				fogMemory.EstimateFrameBegin(tick);

			foreach (var enemy in enemies)
			{
				var enemyActors = actorsByOwner.TryGetValue(enemy, out var ownedEnemyActors) ? ownedEnemyActors : BotActorBuckets.None;
				EnemyProfile profile;
				var sharedRegions = false;
				if (fogged)
				{
					// BOT-WORLD-MODEL-01 step 4: Observe keeps only the actors this bot views that occupy space, so the team list (already narrowed to what this bot views) gives it the same input.
					IEnumerable<Actor> observed = enemyActors;
					if (teamVisible != null)
					{
						observed = teamVisible.TryGetValue(enemy, out var seenByTeam) ? seenByTeam : Array.Empty<Actor>();
#if CAMEO_DEV_LOGGING
						if (Info.VerifyTeamVisibleSituationScan)
						{
							var served = observed.Where(a => a.Info.HasTraitInfo<IOccupySpaceInfo>() && a.CanBeViewedByPlayer(player)).Select(a => a.ActorID);
							var fresh = enemyActors.Where(a => a.Info.HasTraitInfo<IOccupySpaceInfo>() && a.CanBeViewedByPlayer(player)).Select(a => a.ActorID);
							if (!served.SequenceEqual(fresh))
								if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(player.World))
									Log.Write("bot-situation", $"TEAM-VISIBLE MISMATCH (known class: overlay as of the pass) seat={player.InternalName} enemy={enemy.InternalName} tick={tick}: team list {served.Count()} actors, the old list {fresh.Count()}");
						}
#endif
					}

					var visibleHarvesters = fogMemory.Observe(enemy, observed, tick, frozenSnapshot);
					SpanEnd(enemy == enemies[0] ? "span_en_pass_us" : "span_en_observe_us"); // the first enemy takes the team memory pass
					if (fogMemory.EstimateOn)
						fogMemory.AdvanceEstimate(enemy, tick, estimateOwn);
					SpanEnd("span_en_estimate_us");
#if CAMEO_DEV_LOGGING
					var profileCost = OpenRA.Mods.CA.Traits.SmartCost.Span("enemy_profile");
#endif
					profile = BuildObservedProfile(enemy, fogMemory.Remembered(enemy), ownBuildings, tick);
#if CAMEO_DEV_LOGGING
					profileCost.Dispose();
#endif
					profile.HarvesterCount = visibleHarvesters;
					SpanEnd("span_en_profile_us");
					// BWM step 5 slice 2: the team's one roll-up (a shallow copy: the bot stamps its failed sieges on copies of the regions it changes).
					var teamRegions = fogMemory.TeamRegions(enemy, regions, tick);
					sharedRegions = teamRegions != null;
					regions.SetRegions(enemy, sharedRegions ? (RegionMemory.Region[])teamRegions.Clone() : BuildRegions(regions, fogMemory.Remembered(enemy)));
					SpanEnd("span_en_regions_us");
#if CAMEO_DEV_LOGGING
					if (sharedRegions && Info.VerifyTeamMemory)
						VerifyTeamRegions(enemy, regions, teamRegions);
#endif
				}
				else
				{
					profile = BuildProfile(enemy, enemyActors, ownBuildings, tick);
					profile.HarvesterCount = profile.Harvesters;
					regions.SetRegions(enemy, BuildRegions(regions,
						enemyActors.Where(a => a.Info.HasTraitInfo<IOccupySpaceInfo>())
							.Select(a => BotFogMemory.Classify(a.Info, a.ActorID, a.Location, a.GetEnabledTargetTypes(), tick, Info))));
				}

				// CA-2c: stamp the durable failed-siege counts onto the fresh
				// snapshot (the published Region fields are read-only memory).
				if (failedSieges.TryGetValue(enemy, out var sieges) && sieges.Count > 0 &&
					regions.ByEnemy.TryGetValue(enemy, out var stampedRegions))
					foreach (var kv in sieges)
						if (kv.Key < stampedRegions.Length && stampedRegions[kv.Key] != null)
						{
							if (sharedRegions)
								stampedRegions[kv.Key] = RegionRollup.Clone(stampedRegions[kv.Key]);

							stampedRegions[kv.Key].FailedSiegeCount = kv.Value.Count;
							stampedRegions[kv.Key].LastFailedSiegeTick = kv.Value.Tick;
						}

				profile.KnownRegions = regions.KnownRegionCount(enemy);
				profiles.Add(enemy, profile);
			}

			SpanEnd("span_enemies_us");
			// E1-b: the pass is complete; the new frame replaces the old one in one reference swap (nothing happens when no pass was opened).
			fogMemory.EstimateFrameEnd();

			// §12.14: seen army growth per enemy since the last snapshot; players that left the
			// enemy list drop out of the remembered table with the rebuild below.
			foreach (var profile in profiles.Values)
				profile.ArmyValueDelta = prevEnemyArmyValue.TryGetValue(profile.Player, out var prevArmy)
					? profile.ArmyValue - prevArmy : 0;
			prevEnemyArmyValue.Clear();
			foreach (var profile in profiles.Values)
				prevEnemyArmyValue[profile.Player] = profile.ArmyValue;

			// §12.14 Guerrilla map-control inputs: fresh = our intel on the region is no older than
			// the scout staleness horizon (currently visible counts as fresh — an empty look is still
			// information); presence = any enemy's remembered army/defence/economy sits there. Both
			// are unions over the per-enemy region tables, so one enemy's stale sightings don't hide
			// behind another's fresh look and two enemies in one region still count once.
			var staleAfterTicks = player.PlayerActor.TraitsImplementing<ScoutBotModule>()
				.FirstEnabledTraitOrDefault()?.Info.StaleAfterTicks ?? 2500;
			var (regionsFresh, regionsEnemyPresence) = MasterAiEval.CountRegionIntel(
				regions.ByEnemy, regions.CellCount, tick, staleAfterTicks);

			var threats = TrackThreats(tick, enemies, actorsByOwner, ownBuildings, fogged);
			SpanEnd("span_intel_us");
			armyBusy?.Publish(tick, profiles);
			var enemyArmy = profiles.Values.Sum(p => p.ArmyValue);
			var urgency = stalemate == null
				? MasterAiEval.ClassifyUrgency(currentUrgency,
					profiles.Values.Any(p => p.PressureValue > 0), enemyArmy, ownArmy,
					Info.PressuredArmyRatio)
				: StalemateUrgency(tick, enemies, actorsByOwner, ownBuildings, fogged, profiles, enemyArmy, ownArmy);
			currentUrgency = urgency;
			SpanEnd("span_urgency_us");

			// MASTERAI-COST-02, second cut: the threats and the urgency, which read what this enemy pass saw (LastSeenTick == tick), are done. The publish keeps the tick of the enemy pass.
			if (visits >= 2)
			{
				yield return true;
				ownBuildings = DropGone(ownBuildings);
			}

			if (urgency != BotUrgency.Emergency)
				emergencyPersonalityHandled = false;

			var threatAnalysis = player.PlayerActor.TraitsImplementing<IBotThreatAnalysis>()
				.FirstEnabledTraitOrDefault();

			var econTotal = profiles.Values.Where(p => p.Alive).Sum(EconProxy);
			foreach (var profile in profiles.Values.Where(p => p.Alive))
				profile.Score = TargetScore(profile, ownArmy, AlliedCommitments(profile.Player), econTotal,
					threatAnalysis == null ? 0 : HurtShare((int)threatAnalysis.GetNemesisScore(profile.Player),
						(int)threatAnalysis.GetDealtScore(profile.Player)), tick, Info);

			var targetProfile = profiles.Values.FirstOrDefault(p => p.Player == incumbentTarget);
			var decision = ShouldEvaluateTargetDecision(
				incumbentTarget != null, targetProfile != null,
				lastDecisionTick, tick, Info.DecisionInterval);
			OpenRA.Player target = incumbentTarget;
			if (decision)
			{
				var candidates = profiles.Values.Where(p => p.Alive && p.NearestCells >= 0).ToArray();
				var chosen = ChooseTarget(candidates, targetProfile, incumbentSince, tick, Info);
				target = chosen?.Player;
				targetProfile = chosen;
				if (target != incumbentTarget)
					incumbentSince = tick;
				incumbentTarget = target;

				// TC-3 BE (§12.18): the directive folded last snapshot is a demand bias —
				// adopt the coalition MainTarget when it is still one of this bot's own
				// attackable candidates (an alive, reached enemy per this snapshot's
				// profiles); otherwise keep the chosen target. The nemesis override
				// below and the next decision interval still trump it.
				var coalitionProfile = MasterAiEval.CoalitionBiasTarget(
					Info.UseCoalitionTargetBias, coalition.MainTarget, candidates);
				if (coalitionProfile != null)
				{
					if (coalitionProfile.Player != incumbentTarget)
						incumbentSince = tick;
					target = incumbentTarget = coalitionProfile.Player;
					targetProfile = coalitionProfile;
				}
			}

			// §4.3 override: a player actively killing our base is the mandatory target,
			// bypassing both the decision interval and MinimumHoldTicks.
			var nemesis = threatAnalysis?.GetNemesis();
			var nemesisProfile = MasterAiEval.NemesisOverrideTarget(nemesis,
				nemesis == null ? 0 : threatAnalysis.GetNemesisScore(nemesis),
				Info.NemesisOverrideWeight, incumbentTarget, profiles.Values);
			if (nemesisProfile != null)
			{
				incumbentTarget = nemesis;
				incumbentSince = tick;
				target = nemesis;
				targetProfile = nemesisProfile;
			}

			var currentPersonality = CurrentPersonality();
			var personalityCandidate = UnfilteredCandidatePersonality(urgency, targetProfile, ownArmy,
				profiles.Values, currentPersonality, Info);
			var availablePersonalities = AvailablePersonalities();
			var candidatePersonality = CandidatePersonality(urgency, targetProfile, ownArmy,
				profiles.Values, currentPersonality, availablePersonalities, Info);
			if (Info.UseTurtleFallbackExpiry)
			{
				var choice = CandidatePersonalityChoice(urgency, targetProfile, ownArmy,
					profiles.Values, currentPersonality, availablePersonalities, Info);
				var bases = ownBuildings.Where(a => a.OccupiesSpace != null
					&& a.Info.HasTraitInfo<BaseBuildingInfo>()).ToArray();
				// Visibility precedes enemy location access. Remote losses and remembered
				// pressure do not establish a current breach of the construction-yard base.
				var danger = bases.Length == 0 || actors.Any(a => a.Owner != player
					&& player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
					&& !SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor)
					&& a.OccupiesSpace != null && a.CanBeViewedByPlayer(player) && IsCombatUnit(a)
					&& bases.Any(b => (a.Location - b.Location).Length <= Info.PressureRadius));
				var offensive = currentPersonality == "rush" || currentPersonality == "steamroller"
					|| currentPersonality == "guerrilla";
				var legal = offensive && ownArmy > 0 && targetProfile != null
					&& targetProfile.Alive && targetProfile.NearestCells >= 0
					&& availablePersonalities.Contains(currentPersonality);
				var delay = player.PlayerActor.TraitsImplementing<BotLimits>()
					.FirstEnabledTraitOrDefault()?.Info.PersonalityReactionDelay ?? Info.DefaultPersonalityReactionDelay;
				var holdTicks = delay <= 0 ? 0 : (int)Math.Min(int.MaxValue, 2L * delay);
				var selected = turtleFallback.Select(tick, true, choice, currentPersonality, legal, danger, holdTicks);
				candidatePersonality = selected.Personality;
				if (selected != lastTurtleFallbackDecision)
				{
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(player.World))
#endif
						Log.Write("bot-situation", $"TURTLE_FALLBACK seat={player.InternalName} tick={tick} " +
							$"reason={selected.Reason} candidate={choice.Personality} selected={selected.Personality} expiry={selected.ExpiresTick}");
					lastTurtleFallbackDecision = selected;
				}
			}
			incumbentPersonality = candidatePersonality;
			personalityCandidateSince = SustainedCandidateSince(candidatePersonality, sustainedCandidate,
				personalityCandidateSince, tick);
			sustainedCandidate = candidatePersonality;

			var emergencyTransition = MasterAiEval.EmergencyTransition(urgency,
				emergencyPersonalityHandled, Info.EmergencyKeepsPersonality);
			var botLimits = player.PlayerActor.TraitsImplementing<BotLimits>().FirstEnabledTraitOrDefault();
			var reactionDelay = botLimits?.Info.PersonalityReactionDelay ?? Info.DefaultPersonalityReactionDelay;
			// AR-2 (fleet orders 2026-10-04b): the bandit's personality pin is host-side state — it
			// reaches the world only as a synced SetBotPersonality order, never read in TraitEnabled.
			// While pinned the pin IS the personality: candidate switching stays silent, exactly as
			// the old ResolveOrder pin suppression behaved, now provably sync-safe.
			var banditArm = player.PlayerActor.TraitsImplementing<PlanBanditBotModule>()
				.FirstEnabledTraitOrDefault()?.PinnedPersonalityArm;
			var pinOrder = BanditPinOrder(banditArm, currentPersonality, tick, lastBanditPinOrderTick);
			if (pinOrder != null)
			{
				bot.QueueOrder(new Order("SetBotPersonality", player.PlayerActor, false)
				{
					TargetString = pinOrder,
					SuppressVisualFeedback = true
				});
				lastBanditPinOrderTick = tick;
			}
			else if (banditArm == null
				&& ShouldSwitchPersonality(currentPersonality, candidatePersonality, lastPersonalitySwitchTick, tick,
					emergencyTransition, reactionDelay, personalityCandidateSince, Info)
				&& (stalemate == null || OpenRA.Mods.CA.Traits.BotModules.Squads.StalemateBreakerPolicyCA.MaySwitchPersonality(
					true, urgency == BotUrgency.Emergency, tick, stalemate.LastAppliedSwitchTick)))
			{
				// BOTPASSIVE dwell (switch ON, design _03 §1): >= 3000 ticks since the last applied switch, bypassed only
				// by the home-scoped Emergency'. The candidate stays pending and is re-evaluated at the next decision.
				bot.QueueOrder(new Order("SetBotPersonality", player.PlayerActor, false)
				{
					TargetString = candidatePersonality,
					SuppressVisualFeedback = true
				});
				lastPersonalitySwitchTick = tick;
				if (stalemate != null)
					stalemate.LastAppliedSwitchTick = tick;
			}

			if (emergencyTransition)
				emergencyPersonalityHandled = true;

			if (decision)
				lastDecisionTick = tick;

			SpanEnd("span_decide_us");
			var demand = BuildDemand(profiles.Values, targetProfile, enemyArmy);
			var demandController = player.PlayerActor.TraitOrDefault<BotCounterDemandController>();
			var activeDemands = demandController?.ActiveDemands.ToHashSet(StringComparer.Ordinal) ??
				new HashSet<string>(StringComparer.Ordinal);
			var heldDemands = MasterAiEval.HeldDemands(activeDemands, lastIssuedCounterDemands);
			var resolvedDemands = ResolveDemands(demand, heldDemands, tick, reactionDelay,
				counterDemandCandidateSince, Info);
			if (MasterAiEval.ShouldIssueDemandOrder(demandController != null, activeDemands, resolvedDemands))
			{
				bot.QueueOrder(new Order("SetBotCounterDemand", player.PlayerActor, false)
				{
					TargetString = string.Join(",", resolvedDemands),
					SuppressVisualFeedback = true
				});
				lastIssuedCounterDemands = resolvedDemands;
			}

			SpanEnd("span_demand_us");
			var ownLiveActors = ownActors.Where(a => a.IsInWorld && !a.IsDead && a.OccupiesSpace != null).ToArray();
			var ownLiveBuildings = ownBuildings.Where(a => a.IsInWorld && !a.IsDead && a.OccupiesSpace != null).ToArray();
			var ownBase = ownLiveBuildings.FirstOrDefault(a => a.Info.HasTraitInfo<BaseBuildingInfo>())
				?? ownLiveBuildings.FirstOrDefault()
				?? ownLiveActors.FirstOrDefault();
			var ownBaseRegionIndex = ownBase == null ? 0 : regions.IndexOf(ownBase.Location);
			var ownNearBaseValue = ownLiveActors
				.Where(a => IsNearRegion(regions, ownBaseRegionIndex, a.Location))
				.Sum(Value);
			missions = Info.PublishMissions
				? DeriveMissions(regions, enemies, ownBaseRegionIndex, ownNearBaseValue, Info)
				: [];
			missionTick = tick;

			var squadCount = 0;
			var squadUnitCount = 0;
			// AR-7 (ai_arch_audit R7): first non-null assignment across ENABLED providers —
			// a disabled personality manager's stale LastMissionAssignment must not
			// shadow the live one's (the auto-property outlives the disable).
			var missionAssignment = player.PlayerActor.TraitsImplementing<IBotMissionAssignmentProvider>()
				.Where(p => p.IsTraitEnabled())
				.Select(p => p.LastMissionAssignment)
				.FirstOrDefault(a => a != null);
			foreach (var sm in player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>())
			{
				if (!sm.IsTraitEnabled())
					continue;

				squadCount += sm.Squads.Count;
				squadUnitCount += sm.Squads.Sum(q => q.Units.Count);
			}

			var lossesByRole = new SortedDictionary<string, int>(StringComparer.Ordinal);
			var awayLossesByRole = new SortedDictionary<string, int>(StringComparer.Ordinal);
			var attacksLaunched = 0;
			foreach (var sm in player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>())
			{
				foreach (var (role, cost) in sm.LossesByRole)
					lossesByRole[role] = lossesByRole.GetValueOrDefault(role) + cost;
				foreach (var (role, cost) in sm.AwayLossesByRole)
					awayLossesByRole[role] = awayLossesByRole.GetValueOrDefault(role) + cost;
				attacksLaunched += sm.OffensiveSquadsLaunched;
			}

			int repairOrders = 0, repairSweepOrders = 0, repairTogglesAvoided = 0;
			foreach (var rm in player.PlayerActor.TraitsImplementing<BaseRepairBotModule>())
			{
				repairOrders += rm.RepairOrders;
				repairSweepOrders += rm.SweepOrders;
				repairTogglesAvoided += rm.TogglesAvoided;
			}

			// §12.14 PL telemetry (record-only): production and enemy-econ-kill windows off the
			// arsenal ledger, plus offensive launches off the squad managers, per game minute.
			var ledger = player.PlayerActor.TraitOrDefault<BotArsenalLedger>();
			var ledgerCreatedCost = LedgerCreatedCost(ledger);
			var econDestroyed = EconValueDestroyed(ledger);
			var productionWindow = MasterAiEval.LedgerWindowDelta(prevLedgerCreatedCost, ledgerCreatedCost);
			var econWindow = MasterAiEval.WindowDelta(prevEconDestroyed, econDestroyed);
			if (ledgerCreatedCost >= 0)
				prevLedgerCreatedCost = ledgerCreatedCost;
			prevEconDestroyed = econDestroyed;
			var attacksDelta = MasterAiEval.WindowDelta(prevAttacksLaunched, attacksLaunched);
			prevAttacksLaunched = attacksLaunched;
			if (firstAttackTick < 0 && attacksLaunched > 0)
				firstAttackTick = tick;

			// DI-1 (AI_ARCHITECTURE §12.16): fold the snapshot into the pacing wave.
			// Fog-honest scalars only — the fresh loss/kill windows are the samples
			// accrued since the previous snapshot (prevSnapshotTick still points at it).
			director.Observe(tick, ownArmy, attacksDelta,
				killSamples.Where(s => s.Tick > prevSnapshotTick && s.Tick <= tick).Sum(s => s.Delta),
				lossSamples.Where(s => s.Tick > prevSnapshotTick && s.Tick <= tick).Sum(s => s.Delta), Info);

			// TC-1 (AI_ARCHITECTURE §12.17): publish this bot's broadcast to the team
			// blackboard at the same snapshot cadence — the scalars this pass already
			// computed (own army, the urgency ordinal, the fresh Director wave, the
			// chosen target), never new enemy data. The defend position is the own
			// base centre while under pressure, Zero when help isn't needed or no
			// base stands.
			var requestsDefence = MasterAiEval.RequestsDefence(urgency);
			var expansionClaim = player.PlayerActor.TraitsImplementing<IBotExpansionTargetProvider>()
				.FirstEnabledTraitOrDefault()?.ExpansionTarget;

			// TC-2e (§12.17): the live capture/contest claims of every enabled claim source,
			// unioned — own-side intent published unconditionally, exactly like ExpansionClaim.
			// Consumers arbitrate on participant key (TeamBlackboard.ClaimsAheadOf); nothing reading
			// it means no behaviour change.
			var captureClaims = player.PlayerActor.TraitsImplementing<IBotCaptureClaimSource>()
				.Where(t => t.IsTraitEnabled())
				.SelectMany(t => t.CaptureClaimPositions ?? Array.Empty<WPos>())
				.ToList();

			// TC-3 (§12.18): the broadcast fields the coalition fold consumes — the own
			// army's mean position for the rescue election, an expansion claim that
			// wants a bodyguard, and the spawn anchor for the sector partition. All
			// own-side or provider-published; Zero while UseCoalitionPlan is off.
			var armyCentroid = WPos.Zero;
			var expansionAssist = WPos.Zero;
			var spawnPoint = WPos.Zero;
			if (Info.UseCoalitionPlan)
			{
				long sx = 0, sy = 0, sz = 0;
				var mobileCount = 0;
				foreach (var mobile in ownLiveActors)
				{
					if (!IsCombatUnit(mobile))
						continue;

					var center = mobile.CenterPosition;
					checked
					{
						sx += center.X;
						sy += center.Y;
						sz += center.Z;
					}

					mobileCount++;
				}

				if (mobileCount > 0)
					armyCentroid = new WPos((int)(sx / mobileCount), (int)(sy / mobileCount), (int)(sz / mobileCount));

				expansionAssist = player.PlayerActor.TraitsImplementing<IBotExpansionAssistProvider>()
					.FirstEnabledTraitOrDefault()?.ExpansionAssistTarget ?? WPos.Zero;
				spawnPoint = player.HomeLocation != CPos.Zero
					? player.World.Map.CenterOfCell(player.HomeLocation)
					: OwnBaseCenter(player.World, ownLiveBuildings);
			}

			// IMPL02-AGG-TEAM (A4): the squad manager's live attack intent; null while the AggTeam flag is off, so an OFF broadcast is unchanged.
			var attackIntent = player.PlayerActor.TraitsImplementing<IBotAttackIntentSource>().FirstEnabledTraitOrDefault()?.AttackIntent;

			broadcast = new TeamBroadcast(tick, ownArmy, (int)urgency, director.Tension, director.Phase,
				target, requestsDefence,
				requestsDefence ? OwnBaseCenter(player.World, ownLiveBuildings) : WPos.Zero,
				player.ClientIndex,
				expansionClaim.HasValue ? player.World.Map.CenterOfCell(expansionClaim.Value) : WPos.Zero,
				armyCentroid: armyCentroid, expansionAssist: expansionAssist, spawnPoint: spawnPoint,
				captureClaims: captureClaims, participantId: player.InternalName,
				defenceEpisode: defenceClaimEpisodes.Observe(requestsDefence), attackIntent: attackIntent);
			// ExpansionAssistTarget has no owner-produced admission episode API. Its
			// metadata remains UNKNOWN; a snapshot/location cannot manufacture one.

			// TC-3 (§12.18): fold own + allied broadcasts into the coalition directive —
			// every member runs the identical function over the identical set, so all
			// members hold the identical directive without an electable command unit.
			// Off flag or a solo board reads Empty; consumers degrade to today's behaviour.
			coalition = Info.UseCoalitionPlan
				? CoalitionFold.Compute(broadcast, TeamBlackboard.CollectBroadcasts(player))
				: CoalitionDirective.Empty;

			// TC-1: and read the allies' half of the board for the situation log —
			// the caller's own broadcast stays out of the summary by design; a 1v1
			// or a team without an allied bot provider reads all zeros.
			var team = TeamBlackboard.Collect(player);

			var actualDeltaTicks = prevSnapshotTick < 0 ? 0 : tick - prevSnapshotTick;
			prevSnapshotTick = tick;
			var ticksPerGameMin = 60000L / Math.Max(1, player.World.Timestep);
			var productionPerGameMin = MasterAiEval.PerGameMin(productionWindow, actualDeltaTicks, ticksPerGameMin);
			var attacksPerGameMin = MasterAiEval.PerGameMin(attacksDelta, actualDeltaTicks, ticksPerGameMin);

			// §12.14 PL-1: the leads over every seen enemy combined, computed always —
			// UsePersonalityLeads only gates the consumers that lean on them.
			var enemyProductionPerGameMin = EnemyProductionPerGameMin(profiles.Values,
				actualDeltaTicks, ticksPerGameMin, Info.PersonalityLeadEnemyProductionPerBuildingPerMin);
			var steamrollerLead = SteamrollerLead(productionPerGameMin, enemyProductionPerGameMin);
			var rushLead = RushLead(attacksPerGameMin, Info.PersonalityLeadRushAttacksPerGameMinTarget,
				firstAttackTick, Info.PersonalityLeadRushFirstAttackTargetTick, econDestroyed);

			// IM-1 (AI_DEEP_RESEARCH §3.3): the one publisher — refresh the influence layers once
			// per snapshot, after ByEnemy is complete. Enemy inputs are the fog-gated region tables;
			// own strength is real data. Zone resource cells come from the topology when the memory
			// is zone-backed, else from the resource map's sites.
#if CAMEO_DEV_LOGGING
			var influenceCost = OpenRA.Mods.CA.Traits.SmartCost.Span("influence_layers");
#endif
			if (Info.UseInfluenceLayers)
				influenceLayers.Refresh(regions, ownActors, zoneTopology,
					player.PlayerActor.TraitsImplementing<ResourceMapBotModule>().FirstEnabledTraitOrDefault(), tick, this);
#if CAMEO_DEV_LOGGING
			influenceCost.Dispose();
#endif

			// UT-1 (AI_DEEP_RESEARCH.md §5.1): fold this snapshot into the bipolar posture
			// axes. Every input is fog-honest — enemy figures are the remembered profile
			// sums, own figures are always visible. Cluster counts use the same ClusterRadius
			// rule on both sides.
			var utilitySample = new UtilityAxisSample
			{
				CombatRatioDefendedPct = combatRatios.Defended,
				EnemyArmyValue = enemyArmy,
				EnemyPressureValue = profiles.Values.Sum(p => p.PressureValue),
				EnemyDefenceValue = profiles.Values.Sum(p => p.DefenceValue),
				EnemyExpansionClusters = profiles.Values.Where(p => p.Alive).Sum(p => p.ExpansionClusters),
				EnemyStealthShare = enemyArmy == 0 ? 0
					: (int)(profiles.Values.Sum(p => (long)p.ArmyValue * p.StealthShare) / enemyArmy),
				OwnEconomy = HarvesterWorthCA.Points(ownHarvesters, ownHarvesterWorth, ownRefineries), // OWN-ECONOMY-VALUE-01
				OwnExpansionClusters = ClusterCount(ownBuildings
					.Where(b => b.Info.HasTraitInfo<BaseBuildingInfo>() || b.Info.HasTraitInfo<RefineryInfo>())
					.Select(b => b.Location)),
				OwnDeathsCostWindow = DeathsCostWindow,
				OwnKillsCostWindow = KillsCostWindow
			};
			// TC-2d (§12.17): role split — spread the TechRush<->Expansion rest by participant rank
			// among allied bots (static per team composition, so it converges by construction;
			// a 1v1 collects no allied broadcasts and passes 0).
			var roleBias = 0;
			if (Info.UseTeamRoleSplit)
			{
				var allyKeys = TeamBlackboard.CollectBroadcasts(player)
					.Where(b => b != null && b.SnapshotTick > 0)
					.Select(CoalitionFold.ParticipantKey)
					.ToList();
				roleBias = RoleSplitBias(TeamRoleRank(player.InternalName, allyKeys),
					allyKeys.Count + 1, Info.TeamRoleSplitShift);
			}

			utilityAxes.Observe(utilitySample, currentPersonality, Info, roleBias);

			// BP-2 (§19.15): the active front/back advisor, if any — its diagnostics are record-only.
			var frontBackAdvisor = player.PlayerActor.TraitsImplementing<IBotFrontBackAdvisor>().FirstOrDefault(a => a.IsActive);

			var situation = new BotSituation
			{
				Tick = tick,
				MainTarget = target,
				Personality = personalityCandidate,
				Urgency = urgency,
				Enemies = profiles,
				Demand = demand,
				Mission = Missions.FirstOrDefault(),
				MissionAssignment = missionAssignment,
				Regions = regions,
				Influence = Info.UseInfluenceLayers ? influenceLayers : null,
				FogMemory = fogMemory,
				DefenceFractionHint = MasterAiEval.DefenceFractionHint(urgency),
				ExpansionAppetiteHint = MasterAiEval.ExpansionAppetiteHint(urgency, ownArmy),
				OwnArmyValue = ownArmy,
				OwnDefenceValue = ownDefence,
				OwnBuildings = ownBuildings.Length,
				OwnBuildingSnapshot = ownBuildings,
				OwnHarvesters = ownHarvesters,
				OwnHarvesterWorth = ownHarvesterWorth,
				OwnKillsCostWindow = KillsCostWindow,
				OwnDeathsCostWindow = DeathsCostWindow,
				SquadCount = squadCount,
				SquadUnitCount = squadUnitCount,
				Threats = threats,
				CombatRatioPct = combatRatios.Army,
				CombatRatioDefendedPct = combatRatios.Defended,
				TeamCombatRatioPct = teamParity.RatioPct,
				TeamParity = teamParity,
				LossesByRole = lossesByRole,
				AwayLossesByRole = awayLossesByRole,
				ProductionValueWindow = productionWindow,
				ProductionPerGameMin = productionPerGameMin,
				EnemyEconValueDestroyedWindow = econWindow,
				EnemyEconValueDestroyedTotal = econDestroyed,
				AttacksLaunched = attacksLaunched,
				FirstAttackTick = firstAttackTick,
				AttacksPerGameMin = attacksPerGameMin,
				EnemyProductionPerGameMin = enemyProductionPerGameMin,
				SteamrollerLead = steamrollerLead,
				RushLead = rushLead,
				RepairOrders = repairOrders,
				RepairSweepOrders = repairSweepOrders,
				RepairTogglesAvoided = repairTogglesAvoided,
				RegionsFresh = regionsFresh,
				RegionsTotal = regions.CellCount,
				RegionsEnemyPresence = regionsEnemyPresence,
				GuerrillaLead = GuerrillaLeadFor(regionsFresh, regionsEnemyPresence),
				OwnPersonality = CurrentPersonality(),
				UtilityTurtleRush = utilityAxes.TurtleRush,
				UtilityTechRushExpansion = utilityAxes.TechRushExpansion,
				UtilitySteamrollerGuerrilla = utilityAxes.SteamrollerGuerrilla,
				DirectorTension = director.Tension,
				DirectorPhase = director.Phase,
				TeamAlliedBots = team.AlliedBots,
				TeamArmyValue = team.TotalArmyValue,
				TeamMaxTension = team.MaxTension,
				TeamDefendRequests = team.DefendRequests,
				TeamSharedTarget = team.SharedTargetCount,
				TeamAnyClimax = team.AnyClimax ? 1 : 0,
				CoalitionPhase = (int)coalition.Phase,
				CoalitionMainTarget = coalition.MainTarget?.InternalName ?? "",
				BankedCash = cachedResources == null ? 0 : CashLedger.Bank(cachedResources),
				BrownoutTicks = brownoutTicks,
				IdleProductionTicks = idleProductionTicks,
				ProductionQueues = productionQueueCount,
				ScaleTargets = player.PlayerActor.TraitsImplementing<ScaleTargetsBotModule>().FirstEnabledTraitOrDefault()?.Snapshot,
				BuildOrder = player.PlayerActor.TraitsImplementing<BuildOrderKnobsBotModule>().FirstEnabledTraitOrDefault()?.Snapshot,
				Bandit = player.PlayerActor.TraitsImplementing<PlanBanditBotModule>().FirstEnabledTraitOrDefault()?.Snapshot,
				Contacts = player.PlayerActor.TraitsImplementing<RadarContactsBotModule>().FirstEnabledTraitOrDefault()?.Snapshot,
				Expansion = ExpansionTelemetry.Capture(player, ownLiveBuildings),
				FrontBackFronts = frontBackAdvisor?.FrontCount ?? 0,
				FrontBackFrontsWithoutRadar = frontBackAdvisor?.FrontsWithoutRadar ?? 0,
				FrontBackRadarUnionCells = frontBackAdvisor?.RadarUnionCells ?? 0,
				FrontBackRadarApproachCells = frontBackAdvisor?.RadarApproachCells ?? 0
			};
			Situation = situation;
#if CAMEO_DEV_LOGGING
			// ALLOC-GC-01 batch 1: the DEV log writer is the only reader; a release build keeps no history. The copy holds no Actor reference.
			pendingSituations.Add(situation.CopyWithoutActorRefs());
			// E1-c (DEV only, values only): what the readers use today beside what they would use with the estimate. After the publish, so the region threat reads this rebuild.
			long estimateCompareBuildings = 0;
			foreach (var estimateProfile in profiles.Values)
				estimateCompareBuildings += Math.Max(0, (long)estimateProfile.ProductionBuildings);

			estimateCompareProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			fogMemory?.EstimateCompare(tick, target, teamParity.RatioPct, enemyArmy, EstimateCompareFloorPrior(), this, estimateCompareProviders,
				estimateCompareBuildings * Info.PersonalityLeadEnemyProductionPerBuildingPerMin, ticksPerGameMin);
			if (pendingSituations.Count > 2000)
				pendingSituations.RemoveRange(1000, pendingSituations.Count - 2000);
#endif
			actorBuckets.Release();
			SpanEnd("span_publish_us");
		}

		string CurrentPersonality()
		{
			return player.PlayerActor.TraitOrDefault<BotPersonalityController>()?.CurrentPersonality
				?? player.PlayerActor.TraitOrDefault<AiMatchLogRecorder>()?.CurrentPersonality
				?? "";
		}

		IEnumerable<string> AvailablePersonalities()
		{
			var controller = player.PlayerActor.TraitOrDefault<BotPersonalityController>();
			return controller == null
				? DefaultPersonalities
				: controller.Info.Conditions.Select(c => BotPersonalityController.PersonalityName(c, controller.Info.PersonalityPrefix));
		}

		// Pure emergency decision. ownArmy < 0 = unknown (relative test cannot pass).
		internal static bool IsLossEmergency(int deaths, int kills, int ownArmy, bool wasEmergency,
			bool productionLost, MasterAiBotModuleInfo info)
		{
			if (productionLost)
				return true;

			if (info.EmergencyLossArmyPct <= 0)
				return deaths > (wasEmergency ? info.EmergencyLossClearThreshold : info.EmergencyLossThreshold);

			if (ownArmy < 0 || deaths <= (wasEmergency ? info.EmergencyLossClearThreshold : info.EmergencyLossThreshold))
				return false;

			var pct = wasEmergency ? info.EmergencyLossArmyPct / 2 : info.EmergencyLossArmyPct;
			var lossPct = (long)deaths * 100 / ((long)ownArmy + deaths);
			return lossPct > pct && deaths > kills;
		}

		void CheckEmergency(int tick)
		{
			var stats = player.PlayerActor.TraitOrDefault<PlayerStatistics>();
			var deaths = stats?.DeathsCost ?? 0;
			var kills = stats?.KillsCost ?? 0;
			var (delta, killDelta) = CostDeltas(deaths, kills,
				ref previousDeathsCost, ref previousKillsCost, ref costCountersInitialized);
			if (delta > 0)
				lossSamples.Enqueue((tick, delta));
			if (killDelta > 0)
				killSamples.Enqueue((tick, killDelta));

			while (lossSamples.Count > 0 && tick - lossSamples.Peek().Tick > Info.LossWindowTicks)
				lossSamples.Dequeue();
			while (killSamples.Count > 0 && tick - killSamples.Peek().Tick > Info.LossWindowTicks)
				killSamples.Dequeue();

			var liveProduction = player.World.ActorsHavingTrait<Production>()
				.Where(a => a.IsInWorld && !a.IsDead && a.Owner == player && a.Info.HasTraitInfo<ProductionInfo>())
				.Select(a => a.ActorID)
				.ToHashSet();
			if (productionBuildings.Count > 0 && productionBuildings.Any(id => !liveProduction.Contains(id)))
				productionLossTicks.Enqueue(tick);
			productionBuildings.Clear();
			foreach (var id in liveProduction)
				productionBuildings.Add(id);
			while (productionLossTicks.Count > 0 && tick - productionLossTicks.Peek() > Info.LossWindowTicks)
				productionLossTicks.Dequeue();

			DeathsCostWindow = lossSamples.Sum(s => s.Delta);
			KillsCostWindow = killSamples.Sum(s => s.Delta);
			if (stalemate == null)
			{
				var emergency = IsLossEmergency(DeathsCostWindow, KillsCostWindow, emergencyOwnArmy,
					currentUrgency == BotUrgency.Emergency, productionLossTicks.Count > 0, Info);
				currentUrgency = emergency ? BotUrgency.Emergency : BotUrgency.Normal;
				return;
			}

			// BOTPASSIVE F4 Emergency' (switch ON). The legacy state runs in parallel for urgency_legacy only.
			stalemate.LegacyEmergency = IsLossEmergency(DeathsCostWindow, KillsCostWindow, emergencyOwnArmy,
				stalemate.LegacyEmergency, productionLossTicks.Count > 0, Info);
			var lossBranch = IsLossEmergency(DeathsCostWindow, KillsCostWindow, emergencyOwnArmy,
				currentUrgency == BotUrgency.Emergency, false, Info);
			var live = new Dictionary<uint, (int X, int Y, bool Cy)>();
			foreach (var a in LiveProductionAndCy())
				live[a.ActorID] = (a.Location.X, a.Location.Y, a.Info.HasTraitInfo<BaseBuildingInfo>());
			var homeLoss = stalemate.StepHomeProductionLoss(tick, live,
				(player.HomeLocation.X, player.HomeLocation.Y), Info.LossWindowTicks, delta > 0);
			currentUrgency = MasterAiEval.StalemateEmergency(homeLoss, lossBranch, stalemate.HomeThreat, stalemate.HomeLatch.Active)
				? BotUrgency.Emergency : BotUrgency.Normal;

			IEnumerable<Actor> LiveProductionAndCy() =>
				player.World.ActorsHavingTrait<Production>()
					.Where(a => a.Info.HasTraitInfo<ProductionInfo>())
					.Concat(player.World.ActorsHavingTrait<BaseBuilding>())
					.Where(a => a.IsInWorld && !a.IsDead && a.Owner == player && HasSpace(a) && a.Info.HasTraitInfo<BuildingInfo>());
		}

		// BOTPASSIVE F3/F4 Urgency' at a snapshot (switch ON). HomeThreat = a combat unit seen this snapshot within its
		// radius (20 cells, or its weapon range + 2) of an anchor (own CYs and production, else the start cell).
		// The latch observes it on the 150-tick snapshot grid. Mutual live allies join the army ratio (design _07 L2).
		BotUrgency StalemateUrgency(int tick, OpenRA.Player[] enemies, Dictionary<OpenRA.Player, List<Actor>> actorsByOwner,
			Actor[] ownBuildings, bool fogged, Dictionary<OpenRA.Player, EnemyProfile> profiles, int enemyArmy, int ownArmy)
		{
			var anchors = StalemateUrgencyState.Anchors(ownBuildings
				.Where(b => HasSpace(b) && (b.Info.HasTraitInfo<ProductionInfo>() || b.Info.HasTraitInfo<BaseBuildingInfo>()))
				.OrderBy(b => b.ActorID).Select(b => (b.Location.X, b.Location.Y)),
				(player.HomeLocation.X, player.HomeLocation.Y));
			var homeThreat = false;
			foreach (var enemy in enemies)
			{
				if (fogged)
					homeThreat = fogMemory.Remembered(enemy).Any(seen => seen.Combat && seen.LastSeenTick == tick
						&& MasterAiEval.WithinAnyAnchor(seen.Location.X, seen.Location.Y, anchors, stalemate.RadiusFor(seen.Info)));
				else if (actorsByOwner.TryGetValue(enemy, out var list))
					homeThreat = list.Any(a => HasSpace(a) && IsCombatUnit(a)
						&& MasterAiEval.WithinAnyAnchor(a.Location.X, a.Location.Y, anchors, stalemate.RadiusFor(a.Info)));
				if (homeThreat)
					break;
			}

			stalemate.HomeThreat = homeThreat;
			stalemate.HomeLatch.Observe(tick, true, homeThreat);

			// DEFENCE-DETACH: the value behind HomeThreat (every enemy combat unit within its radius of an anchor), and the own armed static defences near the anchors.
			long threatValue = 0;
			foreach (var enemy in enemies)
			{
				if (fogged)
				{
					foreach (var seen in fogMemory.Remembered(enemy))
						if (seen.Combat && seen.LastSeenTick == tick
							&& MasterAiEval.WithinAnyAnchor(seen.Location.X, seen.Location.Y, anchors, stalemate.RadiusFor(seen.Info)))
							threatValue += seen.Info?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				}
				else if (actorsByOwner.TryGetValue(enemy, out var seenList))
				{
					foreach (var a in seenList)
						if (HasSpace(a) && IsCombatUnit(a) && MasterAiEval.WithinAnyAnchor(a.Location.X, a.Location.Y, anchors, stalemate.RadiusFor(a.Info)))
							threatValue += Value(a);
				}
			}

			stalemate.HomeThreatValue = threatValue;
			stalemate.HomeDefenceValue = ownBuildings.Where(b => HasSpace(b) && b.Info.HasTraitInfo<AttackBaseInfo>() && !b.Info.HasTraitInfo<LineBuildInfo>()
				&& MasterAiEval.WithinAnyAnchor(b.Location.X, b.Location.Y, anchors, StalemateUrgencyState.HomeRadiusCells)).Sum(b => (long)Value(b));

			long allied = 0;
			FriendlyCombat(actorsByOwner, false, alliedCombatPass);
			foreach (var a in alliedCombatPass)
				allied += Value(a);
			alliedCombatPass.Clear();

			stalemate.OwnArmy = ownArmy;
			stalemate.AlliedArmy = allied;
			stalemate.EnemyArmy = enemyArmy;
			stalemate.LegacyUrgency = MasterAiEval.ClassifyUrgency(
				stalemate.LegacyEmergency ? BotUrgency.Emergency : BotUrgency.Normal,
				profiles.Values.Any(p => p.PressureValue > 0), enemyArmy, ownArmy, Info.PressuredArmyRatio);
			return MasterAiEval.ClassifyUrgencyStalemate(currentUrgency, homeThreat, stalemate.HomeLatch.Active,
				MasterAiEval.TeamRatioPressure(ownArmy, allied, enemyArmy, Info.PressuredArmyRatio));
		}

		bool IBotStalemateUrgencyProvider.StalemateUrgencyEnabled => stalemate != null && !IsTraitDisabled;
		int IBotStalemateUrgencyProvider.StalemateUrgency => stalemate == null ? 0 : (int)currentUrgency;
		int IBotStalemateUrgencyProvider.StalemateUrgencyLegacy => stalemate == null ? 0 : (int)stalemate.LegacyUrgency;
		bool IBotStalemateUrgencyProvider.StalemateHomeEmergency => stalemate != null && currentUrgency == BotUrgency.Emergency;
		bool IBotStalemateUrgencyProvider.StalemateHomeThreat => stalemate != null && stalemate.HomeThreat;
		bool IBotStalemateUrgencyProvider.StalemateHomeLatch => stalemate != null && stalemate.HomeLatch.Active;
		long IBotStalemateUrgencyProvider.StalemateHomeThreatValue => stalemate?.HomeThreatValue ?? 0;
		long IBotStalemateUrgencyProvider.StalemateHomeDefenceValue => stalemate?.HomeDefenceValue ?? 0;
		long IBotStalemateUrgencyProvider.StalemateOwnArmy => stalemate?.OwnArmy ?? 0;
		long IBotStalemateUrgencyProvider.StalemateAlliedArmy => stalemate?.AlliedArmy ?? 0;
		long IBotStalemateUrgencyProvider.StalemateEnemyArmy => stalemate?.EnemyArmy ?? 0;

		// ALLIN-TRIGGER-01: the observed enemy facts of the latest snapshot, for the squad manager's ahead triggers. Only when this bot observes through the fog (the profiles are then built from
		// what it sees or remembers); the omniscient profile fallback is never offered.
		readonly List<AheadEnemyFacts> aheadFacts = new();
		BotSituation aheadFactsFrom;

		bool IBotAheadFactsProvider.AheadFactsEnabled => !IsTraitDisabled && Info.UseFoggedObservation && player.Shroud != null && Situation?.Enemies != null;

		IReadOnlyList<AheadEnemyFacts> IBotAheadFactsProvider.AheadEnemies => BuildAheadFacts();

		// The living enemy seats (the scoreboard has not defeated them), by seat id; rebuilt once per snapshot.
		List<AheadEnemyFacts> BuildAheadFacts()
		{
			var situation = Situation;
			if (situation?.Enemies == null)
				return null;

			if (!ReferenceEquals(aheadFactsFrom, situation))
			{
				aheadFactsFrom = situation;
				aheadFacts.Clear();
				foreach (var profile in situation.Enemies.Values)
					if (profile.Player.WinState == WinState.Undefined)
						aheadFacts.Add(new AheadEnemyFacts((int)profile.Player.PlayerActor.ActorID, profile.ArmyValue, profile.DefenceValue, profile.BuildingCount,
							profile.ProductionBuildings, profile.Refineries, Math.Max(profile.Harvesters, profile.HarvesterCount), profile.BaseBuildings, profile.Mcvs));

				aheadFacts.Sort((a, b) => a.Seat.CompareTo(b.Seat));
			}

			return aheadFacts;
		}

		internal static List<BotMission> DeriveMissions(
			RegionMemory regions,
			OpenRA.Player[] enemies,
			int ownBaseRegionIndex,
			int ownNearBaseValue,
			MasterAiBotModuleInfo info)
		{
			var result = new List<BotMission>();
			foreach (var enemy in enemies ?? Array.Empty<OpenRA.Player>())
			{
				if (!regions.ByEnemy.TryGetValue(enemy, out var enemyRegions))
					continue;

				for (var index = 0; index < enemyRegions.Length; index++)
				{
					var region = enemyRegions[index];
					if (region == null || !region.EverSeen || region.EconomyValue <= 0)
						continue;

					var denominator = (long)region.EconomyValue + region.ArmyValue + region.DefenceValue + 1;
					var priority = (int)Math.Clamp(100L * region.EconomyValue / Math.Max(1, denominator), 0, 100);
					if (priority < info.RaidPriorityThreshold)
						continue;

					result.Add(new BotMission
					{
						Type = BotMissionType.Raid,
						Location = regions.CenterOf(index),
						TargetPlayer = enemy,
						RegionIndex = index,
						RequiredValue = (int)Math.Clamp((long)(region.ArmyValue + region.DefenceValue) *
							info.RaidForceRatioPercent / 100, 0, int.MaxValue),
						Priority = priority
					});
				}
			}

			var threat = 0L;
			if (regions.ZoneBacked)
			{
				// Zone adjacency stands in for the grid's 3x3 ring: remembered value in the
				// base's own zone plus every zone a gate corridor joins it to. Zones are far
				// bigger than grid cells, so the ring itself is the adjacency list.
				var near = new List<int>(regions.NeighborsOf(ownBaseRegionIndex)) { ownBaseRegionIndex };
				foreach (var index in near)
				{
					if (index < 0)
						continue;

					foreach (var enemyRegions in regions.ByEnemy.Values)
						if (index < enemyRegions.Length && enemyRegions[index] != null)
							threat += enemyRegions[index].ArmyValue +
								(index == ownBaseRegionIndex ? enemyRegions[index].DefenceValue : 0);
				}
			}
			else
			{
				var baseRow = ownBaseRegionIndex / regions.Columns;
				var baseColumn = ownBaseRegionIndex - baseRow * regions.Columns;
				for (var row = Math.Max(0, baseRow - 1); row <= Math.Min(regions.Rows - 1, baseRow + 1); row++)
					for (var column = Math.Max(0, baseColumn - 1); column <= Math.Min(regions.Columns - 1, baseColumn + 1); column++)
					{
						var index = row * regions.Columns + column;
						foreach (var enemyRegions in regions.ByEnemy.Values)
							if (index < enemyRegions.Length && enemyRegions[index] != null)
								threat += enemyRegions[index].ArmyValue +
									(index == ownBaseRegionIndex ? enemyRegions[index].DefenceValue : 0);
					}
			}

			var defendPriority = threat <= ownNearBaseValue
				? 0
				: (int)Math.Min(100, 100L * (threat - ownNearBaseValue) / (threat + 1));
			if (defendPriority >= info.DefendPriorityThreshold)
				result.Add(new BotMission
				{
					Type = BotMissionType.Defend,
					Location = regions.CenterOf(ownBaseRegionIndex),
					TargetPlayer = null,
					RegionIndex = ownBaseRegionIndex,
					RequiredValue = 0,
					Priority = defendPriority
				});

			result.Sort(CompareMissions);
			return result;
		}

		static int CompareMissions(BotMission left, BotMission right)
		{
			var comparison = right.Priority.CompareTo(left.Priority);
			if (comparison != 0)
				return comparison;

			comparison = (left.Type == BotMissionType.Defend ? 0 : 1).CompareTo(right.Type == BotMissionType.Defend ? 0 : 1);
			if (comparison != 0)
				return comparison;

			comparison = left.RegionIndex.CompareTo(right.RegionIndex);
			if (comparison != 0)
				return comparison;

			comparison = string.Compare(left.TargetPlayer?.InternalName ?? "", right.TargetPlayer?.InternalName ?? "", StringComparison.Ordinal);
			if (comparison != 0)
				return comparison;

			comparison = left.Location.X.CompareTo(right.Location.X);
			if (comparison != 0)
				return comparison;
			comparison = left.Location.Y.CompareTo(right.Location.Y);
			if (comparison != 0)
				return comparison;
			return left.RequiredValue.CompareTo(right.RequiredValue);
		}

		internal static bool IsNearRegion(RegionMemory regions, int regionIndex, CPos location)
		{
			var locationIndex = regions.IndexOf(location);
			if (regions.ZoneBacked)
			{
				// "Near" under zones is the zone itself or one gated straight onto it —
				// the same one-ring reach the grid's 3x3 window meant.
				return locationIndex >= 0 && regionIndex >= 0 &&
					(locationIndex == regionIndex || regions.NeighborsOf(regionIndex).Contains(locationIndex));
			}

			var row = regionIndex / regions.Columns;
			var column = regionIndex - row * regions.Columns;
			var locationRow = locationIndex / regions.Columns;
			var locationColumn = locationIndex - locationRow * regions.Columns;
			return Math.Abs(row - locationRow) <= 1 && Math.Abs(column - locationColumn) <= 1;
		}

		internal static bool ReservationActive(int reservedTick, int tick, int reservationTicks)
		{
			return tick >= reservedTick && tick - reservedTick <= Math.Max(0, reservationTicks);
		}

		EnemyProfile BuildProfile(OpenRA.Player enemy, List<Actor> enemyActors, Actor[] ownBuildings, int tick)
		{
			var profile = new EnemyProfile
			{
				Player = enemy,
				Name = enemy.InternalName,
				FactionName = BotFactionView.PublicFactionOf(enemy),
				Alive = enemy.WinState == WinState.Undefined && enemyActors.Count > 0,
				NearestCells = -1,
				LastSeenTick = tick,
				BuildingCount = enemyActors.Count(IsBuilding)
			};
			var enemyBuildings = enemyActors.Where(IsBuilding).ToArray();
			var combat = enemyActors.Where(IsCombatUnit).ToArray();
			profile.Harvesters = enemyActors.Count(a => a.Info.HasTraitInfo<HarvesterInfo>());
			profile.HarvesterWorth = HarvesterWorthOf(enemyActors);
			foreach (var actor in combat)
			{
				var value = Value(actor);
				profile.ArmyValue += value;
				if (actor.Info.HasTraitInfo<AircraftInfo>())
					profile.AirValue += value;
				else
				{
					var types = actor.GetEnabledTargetTypes();
					if (types.Overlaps(Info.InfantryTargetTypes))
						profile.InfantryValue += value;
					if (types.Overlaps(Info.VehicleTargetTypes))
						profile.VehicleValue += value;
					if (types.Overlaps(Info.NavalTargetTypes))
						profile.NavalValue += value;
				}
				if (actor.Info.HasTraitInfo<CloakInfo>())
					profile.StealthShare += value;
				if (ownBuildings.Any(b => (actor.Location - b.Location).Length <= Info.PressureRadius))
					profile.PressureValue += value;
			}

			foreach (var building in enemyBuildings)
			{
				var value = Value(building);
				if (IsDefence(building))
				{
					profile.DefenceCount++;
					profile.DefenceValue += value;
				}
				if (building.Info.HasTraitInfo<ProvidesPrerequisiteInfo>())
					profile.TechBuildings++;
				if (building.Info.HasTraitInfo<ProductionInfo>())
					profile.ProductionBuildings++;
				if (building.Info.HasTraitInfo<RefineryInfo>())
					profile.Refineries++;
			}

			profile.StealthShare = profile.ArmyValue == 0 ? 0 : Clamp(profile.StealthShare * 100 / profile.ArmyValue);
			profile.ExpansionClusters = ClusterCount(enemyBuildings
				.Where(a => a.Info.HasTraitInfo<BaseBuildingInfo>() || a.Info.HasTraitInfo<RefineryInfo>())
				.Select(a => a.Location));
			if (enemyBuildings.Length > 0)
			{
				var ownBase = ownBuildings.Where(a => a.Info.HasTraitInfo<BaseBuildingInfo>()).ToArray();
				var baseActors = ownBase.Length > 0 ? ownBase : ownBuildings.Take(1).ToArray();
				if (baseActors.Length > 0)
				{
					var ownCenter = new CPos(baseActors.Sum(a => a.Location.X) / baseActors.Length,
						baseActors.Sum(a => a.Location.Y) / baseActors.Length);
					profile.NearestCells = enemyBuildings.Min(a => (a.Location - ownCenter).Length);
				}
			}
			return profile;
		}

		EnemyProfile BuildObservedProfile(OpenRA.Player enemy, IReadOnlyCollection<ObservedActor> observed,
			Actor[] ownBuildings, int tick)
		{
			var profile = new EnemyProfile
			{
				Player = enemy,
				Name = enemy.InternalName,
				FactionName = BotFactionView.PublicFactionOf(enemy),
				Alive = enemy.WinState == WinState.Undefined && observed.Count > 0,
				NearestCells = -1,
				LastSeenTick = 0
			};
			var buildingLocations = new List<CPos>();
			var harvesterValue = 0L;
			var fast = Info.FastEnemyProfile;
			var zone = fast ? new PressureZone(ownBuildings.Select(b => b.Location).ToArray(), Info.PressureRadius) : default;
			var records = fast ? (IEnumerable<ObservedActor>)observed : observed.OrderBy(a => a.ActorID);
			foreach (var actor in records)
			{
				if (actor.LastSeenTick > profile.LastSeenTick)
					profile.LastSeenTick = actor.LastSeenTick;

				if (actor.Building)
					profile.BuildingCount++;
				if (actor.Harvester)
				{
					profile.Harvesters++;
					harvesterValue += HarvesterValueDemandCA.ValueOf(actor.Value);
				}

				if (actor.Mcv)
					profile.Mcvs++;

				if (actor.Combat)
				{
					var value = actor.Value;
					profile.ArmyValue += value;
					if (actor.Aircraft)
						profile.AirValue += value;
					else
					{
						if (actor.Infantry)
							profile.InfantryValue += value;
						if (actor.Vehicle)
							profile.VehicleValue += value;
						if (actor.Naval)
							profile.NavalValue += value;
					}

					if (actor.Cloaked)
						profile.StealthShare += value;
					if (fast ? zone.Contains(actor.Location) : AnyOwnBuildingNear(ownBuildings, actor.Location))
						profile.PressureValue += value;
				}

				if (actor.Building)
				{
					buildingLocations.Add(actor.Location);
					if (actor.Defence)
					{
						profile.DefenceCount++;
						profile.DefenceValue += actor.Value;
					}
					if (actor.Tech)
						profile.TechBuildings++;
					if (actor.Production)
						profile.ProductionBuildings++;
					if (actor.Refinery)
						profile.Refineries++;
					if (actor.BaseBuilding)
						profile.BaseBuildings++;
				}
			}

			profile.StealthShare = profile.ArmyValue == 0 ? 0 : Clamp(profile.StealthShare * 100 / profile.ArmyValue);
			profile.ExpansionClusters = ClusterCount(observed.Where(a => a.Building && (a.BaseBuilding || a.Refinery)).Select(a => a.Location));
			if (buildingLocations.Count > 0)
			{
				var ownBase = ownBuildings.Where(a => a.Info.HasTraitInfo<BaseBuildingInfo>()).ToArray();
				var baseActors = ownBase.Length > 0 ? ownBase : ownBuildings.Take(1).ToArray();
				if (baseActors.Length > 0)
				{
					var ownCenter = new CPos(baseActors.Sum(a => a.Location.X) / baseActors.Length,
						baseActors.Sum(a => a.Location.Y) / baseActors.Length);
					profile.NearestCells = buildingLocations.Min(l => (l - ownCenter).Length);
				}
			}

			if (fogMemory.HarvesterStandardPrice > 0)
				profile.HarvesterWorth = HarvesterWorthCA.Worth(harvesterValue, fogMemory.HarvesterStandardPrice);

			return profile;
		}

		// The old distance test, in its own method so the loop above allocates no closure per record.
		bool AnyOwnBuildingNear(Actor[] ownBuildings, CPos cell) =>
			ownBuildings.Any(b => (cell - b.Location).Length <= Info.PressureRadius);

#if CAMEO_DEV_LOGGING
		int teamRegionLines;

		// DEV verify (row bwm_team_regions, switch VerifyTeamMemory): the bot's own roll-up of the same table next to the team's. A difference is expected only where a team member sees a region
		// centre this bot does not (that is the team rule); counted and logged at most 20 lines, never a decision.
		void VerifyTeamRegions(OpenRA.Player enemy, RegionMemory space, RegionMemory.Region[] team)
		{
			var own = BuildRegions(space, fogMemory.Remembered(enemy));
			var diff = RegionRollup.Differences(own, team);
			if (diff > 0 && teamRegionLines++ < 20)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(player.World))
					Log.Write("bot-situation", $"TEAM-REGIONS DIFF seat={player.InternalName} enemy={enemy.InternalName} tick={player.World.WorldTick} regions_differing={diff} of {space.CellCount} (an ally sees a centre this bot does not, or the table differs)");
		}
#endif

		RegionMemory.Region[] BuildRegions(RegionMemory regions, IEnumerable<ObservedActor> observed) =>
			RegionRollup.Build(regions, observed, player.Shroud.IsVisible, player.World.WorldTick);

		int ClusterCount(IEnumerable<CPos> buildingLocations)
		{
			var seeds = new List<CPos>();
			foreach (var location in buildingLocations)
				if (!seeds.Any(seed => (location - seed).Length <= Info.ClusterRadius))
					seeds.Add(location);
			return seeds.Count;
		}

		internal static EnemyProfile ChooseTarget(IEnumerable<EnemyProfile> candidates, EnemyProfile incumbent,
			int incumbentSince, int tick, MasterAiBotModuleInfo info)
		{
			var list = candidates.ToList();
			if (incumbent != null && tick - incumbentSince < info.MinimumHoldTicks)
			{
				if (list.Contains(incumbent))
					return incumbent;
			}
			return list.OrderByDescending(p => Momentum(p, p == incumbent ? info.IncumbentMomentum : 0))
				.ThenBy(p => p.Name ?? p.Player?.InternalName ?? "", StringComparer.Ordinal).FirstOrDefault();
		}

		internal static int Momentum(EnemyProfile profile, int bonus)
		{
			return ClampScore(profile.Score + profile.Score * bonus / 1000);
		}

		internal static int SustainedCandidateSince(string candidate, string previousCandidate,
			int previousSince, int tick)
		{
			return string.IsNullOrEmpty(candidate) || candidate != previousCandidate ? tick : previousSince;
		}

		internal static bool ShouldSwitchPersonality(string current, string candidate, int lastSwitchTick, int tick,
			bool emergencyTransition, int reactionDelayTicks, int candidateSince, MasterAiBotModuleInfo info)
		{
			if (string.IsNullOrEmpty(candidate) || candidate == current)
				return false;
			if (emergencyTransition)
				return true;
			if (reactionDelayTicks < 0)
				return false;
			var hold = Math.Min(info.PersonalityHoldTicks, reactionDelayTicks);
			return tick - candidateSince >= reactionDelayTicks &&
				tick - lastSwitchTick >= hold;
		}

		// AR-2 (fleet orders 2026-10-04b): the personality the host must put on the wire, or null.
		// Re-issued while the controller has not reflected it (a lost enable/reset can drop one),
		// throttled to one order per sim second — orders are the only channel that carries
		// host-side bandit state into the synced world.
		internal static string BanditPinOrder(string banditArm, string currentPersonality, int tick, int lastIssuedTick)
		{
			if (banditArm == null || banditArm == currentPersonality || tick - lastIssuedTick < 25)
				return null;
			return banditArm;
		}

		internal static int Saturate(int x, int k)
		{
			if (x <= 0)
				return 0;
			if (k < 0)
				k = 0;
			return ClampSignal((long)100 * x / (x + (long)k));
		}

		/// <summary>
		/// §4.3's w_hurt as the bounded share form of dealt/taken: what fraction of
		/// the exchange's total damage the enemy dealt us. 0-100; 0 until any damage
		/// has flowed either way. Ordered identically to the raw ratio (winning the
		/// exchange lowers hurt, losing raises it) without dividing by a near-zero
		/// taken score.
		/// </summary>
		internal static int HurtShare(int taken, int dealt)
		{
			var total = taken + dealt;
			return total <= 0 ? 0 : (int)((long)100 * taken / total);
		}

		/// <summary>
		/// TC-2d (§12.17): this bot's rank among the allied bots by participant key —
		/// the count of allied keys below mine ordinally. InternalName is the identity:
		/// map-side bots share the host ClientIndex (audit 4.4), which would collapse
		/// every rank to 0 and give the whole team one role. Static per team composition:
		/// the precedence can never oscillate however the axes drift. Pure, for the tests.
		/// </summary>
		internal static int TeamRoleRank(string myParticipantKey, IEnumerable<string> allyParticipantKeys)
		{
			var rank = 0;
			foreach (var key in allyParticipantKeys)
				if (string.Compare(key, myParticipantKey, StringComparison.Ordinal) < 0)
					rank++;

			return rank;
		}

		/// <summary>
		/// TC-2d: the TechRush&lt;-&gt;Expansion rest bias for rank `rank` of `teamSize` allied
		/// bots — endpoints land at ±`shift`, evenly spread between; rank 0 (lowest ClientIndex)
		/// takes the Expansion pole. A lone bot (`teamSize` 1) gets 0 — nothing to split.
		/// </summary>
		internal static int RoleSplitBias(int rank, int teamSize, int shift)
		{
			if (teamSize < 2)
				return 0;

			return shift * (teamSize - 1 - 2 * Math.Clamp(rank, 0, teamSize - 1)) / (teamSize - 1);
		}

		internal static int TargetScore(EnemyProfile profile, int ownArmy, MasterAiBotModuleInfo info)
			=> TargetScore(profile, ownArmy, 0, 0, 0, 0, info);

		internal static int TargetScore(EnemyProfile profile, int ownArmy, int ally, long econTotal, int hurt,
			MasterAiBotModuleInfo info)
			=> TargetScore(profile, ownArmy, ally, econTotal, hurt, 0, info);

		internal static int TargetScore(EnemyProfile profile, int ownArmy, int ally, long econTotal, int hurt,
			int tick, MasterAiBotModuleInfo info)
		{
			var reach = profile.NearestCells < 0 ? 0 : 100 - Saturate(profile.NearestCells, 25);
			var weak = Saturate(ownArmy, profile.ArmyValue + (info.WeakIncludesDefence ? profile.DefenceValue : 0));
			var econProxy = EconProxy(profile);
			var econ = econTotal <= 0 ? 0 : ClampSignal((long)econProxy * 100 / econTotal);
			var kill = 100 - Saturate(profile.BuildingCount, info.EliminationBuildingSaturation);
			var fort = Saturate(profile.DefenceValue, 1500);
			var stale = info.WeightIntelAge <= 0 ? 0 :
				profile.LastSeenTick <= 0 ? 100 : Saturate(tick - profile.LastSeenTick, info.IntelStaleTicks);
			var total = Math.Max(1, info.WeightReach + info.WeightWeak + info.WeightEcon + info.WeightKill + info.WeightDefence + info.WeightAlly + info.WeightHurt + info.WeightIntelAge);
			var score = (long)info.WeightReach * reach + (long)info.WeightWeak * weak + (long)info.WeightEcon * econ +
				(long)info.WeightKill * kill - (long)info.WeightDefence * fort - (long)info.WeightAlly * ally -
				(long)info.WeightHurt * hurt - (long)info.WeightIntelAge * stale;
			return ClampScore(score * 10 / total);
		}

		internal static bool ShouldEvaluateDecision(int lastDecisionTick, int tick, int decisionInterval)
		{
			return tick - lastDecisionTick >= Math.Max(1, decisionInterval);
		}

		internal static bool ShouldEvaluateTargetDecision(bool hasIncumbent, bool incumbentAvailable,
			int lastDecisionTick, int tick, int decisionInterval)
		{
			return !hasIncumbent || !incumbentAvailable ||
				ShouldEvaluateDecision(lastDecisionTick, tick, decisionInterval);
		}

		internal static (int Deaths, int Kills) CostDeltas(int deaths, int kills,
			ref int previousDeaths, ref int previousKills, ref bool initialized)
		{
			if (!initialized)
			{
				previousDeaths = deaths;
				previousKills = kills;
				initialized = true;
				return (0, 0);
			}

			var result = (Math.Max(0, deaths - previousDeaths), Math.Max(0, kills - previousKills));
			previousDeaths = deaths;
			previousKills = kills;
			return result;
		}

		int AlliedCommitments(OpenRA.Player enemy)
		{
			return player.World.Players
				.Where(p => p != player && p.IsBot && IsEligible(p) && BotTeam.SameTeam(player, p))
				.Select(p => p.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation)
				.Count(s => s?.MainTarget == enemy);
		}

		// TC-1: where a defend request should rally — the centroid of the own
		// construction-yard class (BaseBuilding), or the one building left standing;
		// WPos.Zero when nothing stands. The same own-base convention NearestCells
		// scoring uses, read off ownLiveBuildings so only in-world actors count.
		static WPos OwnBaseCenter(World world, Actor[] ownLiveBuildings)
		{
			if (ownLiveBuildings.Length == 0)
				return WPos.Zero;

			var ownBase = ownLiveBuildings.Where(a => a.Info.HasTraitInfo<BaseBuildingInfo>()).ToArray();
			var baseActors = ownBase.Length > 0 ? ownBase : ownLiveBuildings.Take(1).ToArray();
			var center = new CPos(baseActors.Sum(a => a.Location.X) / baseActors.Length,
				baseActors.Sum(a => a.Location.Y) / baseActors.Length);
			return world.Map.CenterOfCell(center);
		}

		internal static string CandidatePersonality(BotUrgency urgency, EnemyProfile target, int ownArmy,
			IEnumerable<EnemyProfile> enemies, string incumbent, IEnumerable<string> availablePersonalities,
			MasterAiBotModuleInfo info)
			=> CandidatePersonalityChoice(urgency, target, ownArmy, enemies, incumbent, availablePersonalities, info).Personality;

		internal static PersonalityChoice CandidatePersonalityChoice(BotUrgency urgency, EnemyProfile target, int ownArmy,
			IEnumerable<EnemyProfile> enemies, string incumbent, IEnumerable<string> availablePersonalities,
			MasterAiBotModuleInfo info)
		{
			var available = availablePersonalities.ToHashSet(StringComparer.Ordinal);
			foreach (var candidate in PersonalityCandidates(urgency, target, ownArmy, enemies, info))
				if (available.Contains(candidate.Personality))
					return candidate;

			return new(incumbent != null && available.Contains(incumbent) ? incumbent : "", PersonalityCandidateReason.Candidate);
		}

		internal static string UnfilteredCandidatePersonality(BotUrgency urgency, EnemyProfile target, int ownArmy,
			IEnumerable<EnemyProfile> enemies, string incumbent, MasterAiBotModuleInfo info)
		{
			return PersonalityCandidates(urgency, target, ownArmy, enemies, info).FirstOrDefault().Personality ?? incumbent ?? "";
		}

		static IEnumerable<PersonalityChoice> PersonalityCandidates(BotUrgency urgency, EnemyProfile target, int ownArmy,
			IEnumerable<EnemyProfile> enemies, MasterAiBotModuleInfo info)
		{
			if (urgency == BotUrgency.Emergency && !info.EmergencyKeepsPersonality)
				yield return new("turtle", PersonalityCandidateReason.LegacyEmergency);
			if (target != null && target.DefenceCount >= info.FortifiedDefenceCount && ownArmy >= info.SteamrollerMinArmyValue)
				yield return new("steamroller", PersonalityCandidateReason.Candidate);
			if (target != null && target.ExpansionClusters >= info.GuerrillaMinClusters)
				yield return new("guerrilla", PersonalityCandidateReason.Candidate);
			if (target != null && target.TechBuildings >= info.TechEnemyTechBuildings &&
				target.ArmyValue < info.RushMaxEnemyArmyValue * 2)
				yield return new("tech", PersonalityCandidateReason.Candidate);
			if (target != null && target.ArmyValue <= info.RushMaxEnemyArmyValue &&
				target.DefenceCount <= info.RushMaxEnemyDefenceCount)
				yield return new("rush", PersonalityCandidateReason.Candidate);
			if (!enemies.Any(e => e.Alive && e.NearestCells >= 0))
				yield return new("expansion", PersonalityCandidateReason.Candidate);

			// Terminal posture so a thin fogged enemy profile cannot latch the
			// incumbent forever: under pressure consolidate defensively, when
			// calm keep spreading out.
			yield return urgency >= BotUrgency.Pressured
				? new("turtle", PersonalityCandidateReason.TerminalPressure)
				: new("expansion", PersonalityCandidateReason.Candidate);
		}

		static CounterDemand BuildDemand(IEnumerable<EnemyProfile> enemies, EnemyProfile target, int totalArmy)
		{
			var values = enemies.ToArray();
			var air = values.Sum(e => e.AirValue);
			var armour = values.Sum(e => e.VehicleValue);
			var infantry = values.Sum(e => e.InfantryValue);
			var stealth = values.Sum(e => e.StealthShare);
			return new CounterDemand
			{
				AntiAir = totalArmy == 0 ? 0 : ClampSignal((long)air * 100 / totalArmy),
				AntiArmour = totalArmy == 0 ? 0 : ClampSignal((long)armour * 100 / totalArmy),
				AntiInfantry = totalArmy == 0 ? 0 : ClampSignal((long)infantry * 100 / totalArmy),
				Detector = totalArmy == 0 ? 0 : ClampSignal(values.Sum(e => (long)e.ArmyValue * e.StealthShare / 100) * 100 / totalArmy),
				Artillery = Saturate(target?.DefenceValue ?? values.Select(e => e.DefenceValue).DefaultIfEmpty().Max(), 1500)
			};
		}

		internal static string[] ResolveDemands(CounterDemand demand, IReadOnlyCollection<string> held,
			int tick, int reactionDelay, IDictionary<string, int> candidateSince, MasterAiBotModuleInfo info)
		{
			if (reactionDelay < 0)
			{
				candidateSince.Clear();
				return Array.Empty<string>();
			}

			var heldSet = held.ToHashSet(StringComparer.Ordinal);
			var resolved = new List<string>();
			foreach (var name in DemandNames)
			{
				var value = DemandValue(demand, name);
				if (heldSet.Contains(name))
				{
					candidateSince.Remove(name);
					if (value >= DemandOff(info, name))
						resolved.Add(name);
					continue;
				}

				if (value < DemandOn(info, name))
				{
					candidateSince.Remove(name);
					continue;
				}

				if (!candidateSince.TryGetValue(name, out var since))
					candidateSince[name] = since = tick;
				if (tick - since >= reactionDelay)
					resolved.Add(name);
			}

			foreach (var name in candidateSince.Keys.Where(name => !DemandNames.Contains(name, StringComparer.Ordinal)).ToArray())
				candidateSince.Remove(name);

			return resolved.ToArray();
		}

		static int DemandValue(CounterDemand demand, string name)
		{
			return name switch
			{
				"antiair" => demand?.AntiAir ?? 0,
				"antiarmour" => demand?.AntiArmour ?? 0,
				"antiinfantry" => demand?.AntiInfantry ?? 0,
				"detector" => demand?.Detector ?? 0,
				"artillery" => demand?.Artillery ?? 0,
				_ => 0
			};
		}

		static int DemandOn(MasterAiBotModuleInfo info, string name)
		{
			return name switch
			{
				"antiair" => info.AntiAirDemandOn,
				"antiarmour" => info.AntiArmourDemandOn,
				"antiinfantry" => info.AntiInfantryDemandOn,
				"detector" => info.DetectorDemandOn,
				"artillery" => info.ArtilleryDemandOn,
				_ => int.MaxValue
			};
		}

		static int DemandOff(MasterAiBotModuleInfo info, string name)
		{
			return name switch
			{
				"antiair" => info.AntiAirDemandOff,
				"antiarmour" => info.AntiArmourDemandOff,
				"antiinfantry" => info.AntiInfantryDemandOff,
				"detector" => info.DetectorDemandOff,
				"artillery" => info.ArtilleryDemandOff,
				_ => int.MaxValue
			};
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			if (IsTraitDisabled)
				return null;

			return SerializeState(new MasterAiBotSavedState
			{
				CostCountersInitialized = costCountersInitialized,
				PreviousDeathsCost = previousDeathsCost,
				PreviousKillsCost = previousKillsCost,
				CurrentUrgency = currentUrgency,
				LastPersonalitySwitchTick = lastPersonalitySwitchTick,
				PersonalityCandidateSince = personalityCandidateSince,
				PersonalityCandidate = sustainedCandidate,
				EmergencyPersonalityHandled = emergencyPersonalityHandled,
				CounterDemandCandidateSince = new Dictionary<string, int>(counterDemandCandidateSince, StringComparer.Ordinal),
				LastIssuedCounterDemands = lastIssuedCounterDemands.ToArray(),
				LossSamples = lossSamples.ToArray(),
				KillSamples = killSamples.ToArray(),
				ProductionLossTicks = productionLossTicks.ToArray(),
				ProductionBuildings = productionBuildings.OrderBy(id => id).ToArray()
			}, stalemate);
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			// Legacy saved state has no defence admission history. Preserve save/gameplay
			// behavior, but never recycle a known identity after restoration.
			defenceClaimEpisodes.Invalidate();
			// This increment does not restore hold provenance; never mint a fresh hold on load.
			if (Info.UseTurtleFallbackExpiry)
				turtleFallback.Invalidate();
			if (self.World.IsReplay)
				return;

			var state = DeserializeState(data);
			costCountersInitialized = state.CostCountersInitialized;
			previousDeathsCost = state.PreviousDeathsCost;
			previousKillsCost = state.PreviousKillsCost;
			currentUrgency = state.CurrentUrgency;
			lastPersonalitySwitchTick = state.LastPersonalitySwitchTick;
			personalityCandidateSince = state.PersonalityCandidateSince;
			sustainedCandidate = state.PersonalityCandidate;
			emergencyPersonalityHandled = state.EmergencyPersonalityHandled;
			counterDemandCandidateSince.Clear();
			foreach (var candidate in state.CounterDemandCandidateSince)
				counterDemandCandidateSince[candidate.Key] = candidate.Value;
			lastIssuedCounterDemands = state.LastIssuedCounterDemands;

			lossSamples.Clear();
			foreach (var sample in state.LossSamples)
				lossSamples.Enqueue(sample);
			killSamples.Clear();
			foreach (var sample in state.KillSamples)
				killSamples.Enqueue(sample);
			DeathsCostWindow = lossSamples.Sum(s => s.Delta);
			KillsCostWindow = killSamples.Sum(s => s.Delta);

			productionLossTicks.Clear();
			foreach (var tick in state.ProductionLossTicks)
				productionLossTicks.Enqueue(tick);

			productionBuildings.Clear();
			foreach (var id in state.ProductionBuildings)
				productionBuildings.Add(id);

			if (stalemate != null)
				stalemate.CopyFrom(StalemateUrgencyState.Load(data.Nodes.FirstOrDefault(n => n.Key == StalemateNodeKey)?.Value));
		}

		const string StalemateNodeKey = "StalemateUrgency";

		/// <summary>The legacy node list, plus one StalemateUrgency node only when the switch-ON state exists.</summary>
		internal static List<MiniYamlNode> SerializeState(MasterAiBotSavedState state, StalemateUrgencyState stalemate = null)
		{
			var nodes = SerializeLegacyState(state);
			if (stalemate != null)
				nodes.Add(new MiniYamlNode(StalemateNodeKey, "", stalemate.Save()));
			return nodes;
		}

		static List<MiniYamlNode> SerializeLegacyState(MasterAiBotSavedState state)
		{
			return new List<MiniYamlNode>
			{
				new("CostCountersInitialized", FieldSaver.FormatValue(state.CostCountersInitialized)),
				new("PreviousDeathsCost", FieldSaver.FormatValue(state.PreviousDeathsCost)),
				new("PreviousKillsCost", FieldSaver.FormatValue(state.PreviousKillsCost)),
				new("CurrentUrgency", FieldSaver.FormatValue(state.CurrentUrgency)),
				new("LastPersonalitySwitchTick", FieldSaver.FormatValue(state.LastPersonalitySwitchTick)),
				new("PersonalityCandidateSince", FieldSaver.FormatValue(state.PersonalityCandidateSince)),
				new("PersonalityCandidate", FieldSaver.FormatValue(state.PersonalityCandidate)),
				new("EmergencyPersonalityHandled", FieldSaver.FormatValue(state.EmergencyPersonalityHandled)),
				new("CounterDemandCandidateSince", "", state.CounterDemandCandidateSince
					.OrderBy(candidate => candidate.Key, StringComparer.Ordinal)
					.Select(candidate => new MiniYamlNode(candidate.Key, FieldSaver.FormatValue(candidate.Value))).ToList()),
				new("LastIssuedCounterDemands", FieldSaver.FormatValue(state.LastIssuedCounterDemands)),
				new("LossSamples", "", state.LossSamples.Select(SampleNode).ToList()),
				new("KillSamples", "", state.KillSamples.Select(SampleNode).ToList()),
				new("ProductionLossTicks", FieldSaver.FormatValue(state.ProductionLossTicks)),
				new("ProductionBuildings", FieldSaver.FormatValue(state.ProductionBuildings))
			};
		}

		internal static MasterAiBotSavedState DeserializeState(MiniYaml data)
		{
			var state = new MasterAiBotSavedState();
			var nodes = data.ToDictionary();
			if (nodes.TryGetValue("CostCountersInitialized", out var initializedNode))
				state.CostCountersInitialized = FieldLoader.GetValue<bool>("CostCountersInitialized", initializedNode.Value);
			if (nodes.TryGetValue("PreviousDeathsCost", out var deathsNode))
				state.PreviousDeathsCost = FieldLoader.GetValue<int>("PreviousDeathsCost", deathsNode.Value);
			if (nodes.TryGetValue("PreviousKillsCost", out var killsNode))
				state.PreviousKillsCost = FieldLoader.GetValue<int>("PreviousKillsCost", killsNode.Value);
			if (nodes.TryGetValue("CurrentUrgency", out var urgencyNode))
				state.CurrentUrgency = FieldLoader.GetValue<BotUrgency>("CurrentUrgency", urgencyNode.Value);
			if (nodes.TryGetValue("LastPersonalitySwitchTick", out var switchNode))
				state.LastPersonalitySwitchTick = FieldLoader.GetValue<int>("LastPersonalitySwitchTick", switchNode.Value);
			if (nodes.TryGetValue("PersonalityCandidateSince", out var candidateSinceNode))
				state.PersonalityCandidateSince = FieldLoader.GetValue<int>("PersonalityCandidateSince", candidateSinceNode.Value);
			if (nodes.TryGetValue("PersonalityCandidate", out var candidateNode))
				state.PersonalityCandidate = FieldLoader.GetValue<string>("PersonalityCandidate", candidateNode.Value);
			if (nodes.TryGetValue("EmergencyPersonalityHandled", out var handledNode))
				state.EmergencyPersonalityHandled = FieldLoader.GetValue<bool>("EmergencyPersonalityHandled", handledNode.Value);
			if (nodes.TryGetValue("CounterDemandCandidateSince", out var demandCandidatesNode))
				foreach (var candidate in demandCandidatesNode.Nodes)
					state.CounterDemandCandidateSince[candidate.Key] = FieldLoader.GetValue<int>(candidate.Key, candidate.Value.Value);
			if (nodes.TryGetValue("LastIssuedCounterDemands", out var issuedDemandsNode))
				state.LastIssuedCounterDemands = FieldLoader.GetValue<string[]>("LastIssuedCounterDemands", issuedDemandsNode.Value);

			state.LossSamples = ReadSamples(nodes, "LossSamples");
			state.KillSamples = ReadSamples(nodes, "KillSamples");
			if (nodes.TryGetValue("ProductionLossTicks", out var productionLossNode))
				state.ProductionLossTicks = FieldLoader.GetValue<int[]>("ProductionLossTicks", productionLossNode.Value);
			if (nodes.TryGetValue("ProductionBuildings", out var productionBuildingsNode))
				state.ProductionBuildings = FieldLoader.GetValue<uint[]>("ProductionBuildings", productionBuildingsNode.Value);
			return state;
		}

		static MiniYamlNode SampleNode((int Tick, int Delta) sample)
		{
			return new MiniYamlNode("Sample", FieldSaver.FormatValue(new[] { sample.Tick, sample.Delta }));
		}

		static (int Tick, int Delta)[] ReadSamples(Dictionary<string, MiniYaml> nodes, string key)
		{
			if (!nodes.TryGetValue(key, out var node))
				return Array.Empty<(int, int)>();

			var samples = new List<(int Tick, int Delta)>();
			foreach (var sampleNode in node.Nodes)
			{
				var values = FieldLoader.GetValue<int[]>("Sample", sampleNode.Value.Value);
				if (values.Length == 2)
					samples.Add((values[0], values[1]));
			}

			return samples.ToArray();
		}

		// A map-side bot (Playable: False + Bot:) is a real opponent too: campaign enemy AIs and the A/B duel
		// harness's two duelists. `Playable` alone made the master AI blind to them: in every Nuclear Winter
		// A/B match (2026-09-28) the fog-honest bot saw NO enemy for the whole game (0 of 253 snapshots; 246 of
		// 246 after). A declared-NonCombatant slot stays out, as in #594's match writer.
		internal static bool IsEligible(OpenRA.Player p) => !p.NonCombatant && !p.PlayerReference.NonCombatant && (p.Playable || p.IsBot);

		// ENEMY-HARVESTER-VALUE-01: thousandths of a point with the row on, points with it off. All profiles of one rebuild are in the same unit, and only their shares are read.
		internal static int EconProxy(EnemyProfile profile) => profile.HarvesterWorth >= 0
			? HarvesterWorthCA.Economy(profile.HarvesterWorth, profile.Refineries) : profile.Harvesters + profile.Refineries * 2;

		// ENEMY-HARVESTER-VALUE-01: the worth of these harvesters at their rules prices; -1 while the row is off.
		int HarvesterWorthOf(IEnumerable<Actor> actors) => fogMemory.HarvesterStandardPrice <= 0 ? -1 :
			HarvesterWorthCA.Worth(actors.Where(a => a.Info.HasTraitInfo<HarvesterInfo>()).Sum(a => (long)HarvesterValueDemandCA.ValueOf(Value(a))), fogMemory.HarvesterStandardPrice);

		// §12.14 PL telemetry reads: cumulative produced cost, and cumulative destroyed value of
		// victim types classified ECON (harvester or refinery). -1 = ledger trait absent.
		long LedgerCreatedCost(BotArsenalLedger ledger)
		{
			if (ledger == null)
				return -1;

			var total = 0L;
			foreach (var (type, entry) in ledger.ByType)
				total += (long)entry.Created * LedgerTypeCost(type);
			return total;
		}

		// BOT_ARMY_ESTIMATE E0: own production over the window from the arsenal ledger (units created x their rules cost). An army type is what IsCombatUnit calls
		// one (armed, not a building, not a harvester); the same Classify flags the enemy side uses decide the remembered enemy counts, so the mirror compares like with like.
		EnemyEstimateOwnWindow estimateWindow;
		readonly Dictionary<string, bool> ledgerTypeArmy = new(StringComparer.Ordinal);

		EstimateOwnInputs BuildEstimateOwn(int tick, Actor[] ownBuildings, int ownHarvesters, int ownRefineries)
		{
			var production = ownBuildings.Count(b => b.Info.HasTraitInfo<ProductionInfo>());
			var ledger = player.PlayerActor.TraitOrDefault<BotArsenalLedger>();
			if (ledger != null)
			{
				long army = 0, total = 0;
				foreach (var (type, entry) in ledger.ByType)
				{
					var produced = (long)entry.Created * LedgerTypeCost(type);
					total += produced;
					if (LedgerTypeIsArmy(type))
						army += produced;
				}

				estimateWindow ??= new EnemyEstimateOwnWindow();
				estimateWindow.Add(tick, army, total, fogMemory.EstimateOwnWindowTicks());
			}

			return new EstimateOwnInputs(production, ownRefineries, ownHarvesters,
				estimateWindow?.RatePerBuildingMilli(production) ?? 0, estimateWindow?.SharePermille() ?? 0);
		}

		bool LedgerTypeIsArmy(string name)
		{
			if (!ledgerTypeArmy.TryGetValue(name, out var army))
			{
				army = player.World.Map.Rules.Actors.TryGetValue(name, out var info)
					&& info.HasTraitInfo<AttackBaseInfo>() && !info.HasTraitInfo<BuildingInfo>() && !info.HasTraitInfo<HarvesterInfo>();
				ledgerTypeArmy[name] = army;
			}

			return army;
		}

		int LedgerTypeCost(string name)
		{
			if (!ledgerTypeCosts.TryGetValue(name, out var cost))
			{
				cost = player.World.Map.Rules.Actors.TryGetValue(name, out var info)
					? info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0
					: 0;
				ledgerTypeCosts[name] = cost;
			}

			return cost;
		}

		long EconValueDestroyed(BotArsenalLedger ledger)
		{
			if (ledger == null)
				return 0;

			var total = 0L;
			foreach (var entry in ledger.ByType.Values)
				foreach (var (victim, value) in entry.KilledValueByVictim)
					if (IsEconVictimType(victim))
						total += value;
			return total;
		}

		bool IsEconVictimType(string name)
		{
			if (!econVictimTypes.TryGetValue(name, out var econ))
			{
				econ = player.World.Map.Rules.Actors.TryGetValue(name, out var info) &&
					(info.HasTraitInfo<HarvesterInfo>() || info.HasTraitInfo<RefineryInfo>());
				econVictimTypes[name] = econ;
			}

			return econ;
		}

		// §12.14 PL-1: the remembered enemy production estimate behind Steamroller's lead,
		// cost per game minute — every enemy's positive seen army growth over the window
		// (a shrinking army is not negative production) plus a flat proxy per remembered
		// production building. No baseline window (first snapshot) reads 0, not a guess.
		internal static long EnemyProductionPerGameMin(IEnumerable<EnemyProfile> enemies,
			int deltaTicks, long ticksPerGameMin, int perBuildingPerMin)
		{
			if (deltaTicks <= 0)
				return 0;

			long growth = 0, buildings = 0;
			if (enemies != null)
				foreach (var profile in enemies)
				{
					growth += Math.Max(0, (long)profile.ArmyValueDelta);
					buildings += Math.Max(0, (long)profile.ProductionBuildings);
				}

			return growth * ticksPerGameMin / deltaTicks + buildings * perBuildingPerMin;
		}

		// Steamroller's out-produce ratio. An empty enemy-side estimate reads as
		// at-target (1), not infinite or zero: until something of the enemy's output
		// is remembered there is nothing to trail.
		internal static double SteamrollerLead(long ownProductionPerGameMin, long enemyProductionPerGameMin)
		{
			return enemyProductionPerGameMin <= 0 ? 1.0 : ownProductionPerGameMin / (double)enemyProductionPerGameMin;
		}

		// Rush's pressure score: the minimum of the launch-rate score and the
		// first-attack-timing score — fast once but silent since reads as trailing, as does
		// steady pressure that started late. No launches yet scores 0. Any remembered
		// enemy-economy kill credits the attack score a flat quarter point (EconLeadBonus):
		// having already bled their economy lightly relieves the launch-rate ask without
		// ever carrying the lead alone.
		internal const double RushEconLeadBonus = 0.25;

		internal static double RushLead(long attacksPerGameMin, double attacksPerGameMinTarget,
			int firstAttackTick, int firstAttackTargetTick, long econValueDestroyed)
		{
			var attackScore = attacksPerGameMin / Math.Max(1e-9, attacksPerGameMinTarget) +
				(econValueDestroyed > 0 ? RushEconLeadBonus : 0);
			var timingScore = firstAttackTick > 0
				? Math.Clamp(firstAttackTargetTick / (double)firstAttackTick, 0.0, 1.0)
				: 0.0;
			return Math.Min(attackScore, timingScore);
		}

		// The shared consumer lean: while a lead trails, its budget knob moves toward the
		// driver by up to maxLeanPercent, linear in the deficit — and never past it.
		// (0,1] always: a lead at/above target leans nothing, so flag-off and at-target
		// consumers keep their unscaled values bit-identically.
		internal static double LeadLeanMultiplier(double lead, int maxLeanPercent)
		{
			return 1.0 - (1.0 - Math.Clamp(lead, 0.0, 1.0)) * Math.Clamp(maxLeanPercent, 0, 100) / 100.0;
		}

		// PL-1 gate, pure for tests: the flag, the running personality matching the asked
		// one, and the snapshot's published lead all decide the multiplier together.
		// Unknown personalities lean nothing.
		internal static double PersonalityLeadLean(bool traitDisabled, bool usePersonalityLeads,
			BotSituation situation, string personality, int maxLeanPercent)
		{
			if (traitDisabled || !usePersonalityLeads || situation == null || personality == null ||
				!string.Equals(situation.OwnPersonality, personality, StringComparison.Ordinal))
				return 1.0;

			var lead = personality == "steamroller" ? situation.SteamrollerLead
				: personality == "rush" ? situation.RushLead
				: personality == "guerrilla" ? situation.GuerrillaLead
				: 1.0;
			return LeadLeanMultiplier(lead, maxLeanPercent);
		}

		double IBotPersonalityLeadProvider.PersonalityLeadLean(string personality)
		{
			return PersonalityLeadLean(IsTraitDisabled, Info.UsePersonalityLeads && !ablateLean.Off(player, AblationIds.Lean), Situation,
				personality, Info.PersonalityLeadMaxLeanPercent);
		}

		static bool IsBuilding(Actor a) => a.Info.HasTraitInfo<BuildingInfo>();

		// IMPL01-HOTFIX01: Actor.Location/CenterPosition dereference OccupiesSpace, which is null for actors without an
		// IOccupySpace trait (the Player actor carries Production). Switch-ON reads skip such actors.
		internal static bool HasSpace(Actor a) => a != null && a.OccupiesSpace != null;
		bool IsDefence(Actor a)
		{
			// Lazy on purpose (Sonnet F1): the target-type read runs only for a building without an attack trait; a unit or an armed building never pays it.
			var building = IsBuilding(a);
			var attack = a.Info.HasTraitInfo<AttackBaseInfo>();
			return BotDefenceTest.IsStaticDefence(building, attack, building && !attack &&
			a.GetEnabledTargetTypes().Overlaps(Info.DefenceTargetTypes));
		}

		// RATIO-2X-01 (IBotMobileStaticValues): the publish end. The value is the latest snapshot's own combat-army value (Rebuild computes it
		// every SnapshotInterval ticks; no new scan). Two forms of one clause on purpose: IsDefence (actor) reads the enabled target types of the seen actor, IsStaticDefence (info) reads the declared ones of a type to be built. The pin holds both texts side by side.
		bool IBotMobileStaticValues.HasSnapshot => !IsTraitDisabled && Situation != null;

		int IBotMobileStaticValues.SnapshotTick => Situation?.Tick ?? 0;

		long IBotMobileStaticValues.MobileValue => Situation?.OwnArmyValue ?? 0;

		bool IBotMobileStaticValues.IsStaticDefence(ActorInfo info) =>
			info != null && info.HasTraitInfo<BuildingInfo>()
			&& (info.HasTraitInfo<AttackBaseInfo>() || info.TraitInfos<ITargetableInfo>().Any(t => t.GetTargetTypes().Overlaps(Info.DefenceTargetTypes)));
		// E4 (addendum 03, Fable point 3): the actor-level defence test, the same clause the fog memory records a Defence with. The fight quote's seen split reads it.
		bool IBotMobileStaticValues.IsSeenDefence(Actor actor) => actor != null && IsDefence(actor);

		AblationLatch ablateArmyBusy;
		ArmyBusySnapshot armyBusy;

		bool IBotArmyBusyProvider.TryArmyBusy(OpenRA.Player enemy, out BotArmyBusyFact fact)
		{
			fact = default;
			return !IsTraitDisabled && enemy != null && armyBusy != null && player.Shroud != null &&
				player.RelationshipWith(enemy) == PlayerRelationship.Enemy && enemy.WinState == WinState.Undefined &&
				armyBusy.TryGet(enemy, player.World.WorldTick, out fact);
		}

		List<BotThreatTracker.Group> previousThreatGroups = new();
		List<BotPredictedThreat> predictedThreats = new();

		IReadOnlyList<BotPredictedThreat> IBotThreatPredictionProvider.PredictedThreats => predictedThreats;

		bool IBotThreatPredictionProvider.PerceivedBaseThreat =>
			Situation != null && (Situation.Urgency != BotUrgency.Normal || (stalemate == null
				? Situation.Enemies.Values.Any(e => e.PressureValue > 0)
				: stalemate.HomeThreat || stalemate.HomeLatch.Active));

		// DF step 1: enemy combat units SEEN this snapshot (fogged: remembered entries refreshed at this tick),
		// grouped, tracked against the previous snapshot, and extrapolated to the own building they head for.
		List<(BotThreatTracker.Group, BotThreatTracker.Prediction?)> TrackThreats(int tick, OpenRA.Player[] enemies,
			Dictionary<OpenRA.Player, List<Actor>> actorsByOwner, Actor[] ownBuildings, bool fogged)
		{
			var seen = new List<BotThreatTracker.Unit>();
			foreach (var enemy in enemies)
			{
				if (fogged && armyBusy != null)
				{
					foreach (var s in fogMemory.Remembered(enemy))
						if (s.Combat && s.LastSeenTick == tick)
							seen.Add(new BotThreatTracker.Unit(s.Location, Math.Max(1, s.Value))
							{
								OwnerId = enemy.PlayerActor.ActorID,
								UnitId = s.ActorID,
								BusyValue = s.Value
							});
				}
				else if (fogged)
					seen.AddRange(fogMemory.Remembered(enemy).Where(s => s.Combat && s.LastSeenTick == tick)
						.Select(s => new BotThreatTracker.Unit(s.Location, Math.Max(1, s.Value))));
				else if (actorsByOwner.TryGetValue(enemy, out var list))
					seen.AddRange(list.Where(IsCombatUnit).Select(a => new BotThreatTracker.Unit(a.Location, Math.Max(1, Value(a)))));
			}

			var groups = BotThreatTracker.Track(previousThreatGroups,
				BotThreatTracker.Cluster(seen, Info.ThreatGroupRadiusCells, tick, armyBusy), Info.ThreatMatchRadiusCells);
			previousThreatGroups = groups;

			var assets = ownBuildings.Select(b => (b.Location, Value(b))).ToList();
			var predicted = groups.OrderByDescending(g => g.Value)
				.Select(g => (g, BotThreatTracker.Predict(g, assets, Info.ThreatConeCosPercent / 100.0,
					Info.ThreatMinSpeedCellsPerKiloTick / 1000.0)))
				.ToList();

			predictedThreats = predicted.Where(t => t.Item2.HasValue)
				.Select(t => new BotPredictedThreat(t.Item2.Value.Target, t.Item2.Value.EtaTicks, t.Item1.Value, tick)).ToList();

			return predicted.Take(Math.Max(0, Info.ThreatsLogged)).ToList();
		}

		// CRAWL-FIX-E X1: the own and the remembered enemy-army lists go out as well, so the team pass reuses them (no second fog-memory walk, no second own pass).
		(int Army, int Defended) CombatRatios(IEnumerable<Actor> ownActors, out List<(BotUnitProfile, int)> ownProfiles,
			out List<(BotUnitProfile, int)> enemyArmyProfiles, out Dictionary<ActorInfo, int> enemyArmyCounts)
		{
			var rules = player.World.Map.Rules;
			var eff = Info.UseEffectiveDamageModel;
			var own = ownActors.Where(IsCombatUnit).GroupBy(a => a.Info)
				.SelectMany(g => eff
					? g.Select(a => (BotUnitProfiles.Get(a, player, true), 1))
					: new[] { (BotUnitProfiles.Get(rules, g.Key, false), g.Count()) })
				.ToList();

			var army = new Dictionary<ActorInfo, int>();
			var defences = new Dictionary<ActorInfo, int>();
			foreach (var enemy in player.World.Players)
			{
				if (enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
					continue;

				// Fog memory marks buildings Combat=false and flags armed ones Defence instead.
				foreach (var seen in fogMemory.Remembered(enemy))
				{
					if (seen.Info == null || !(seen.Combat || seen.Defence))
						continue;

					var bucket = seen.Combat ? army : defences;
					bucket[seen.Info] = bucket.GetValueOrDefault(seen.Info) + 1;
				}
			}

			var enemyArmy = army.Select(kv => (BotUnitProfiles.Get(rules, kv.Key, eff), kv.Value)).ToList();
			// Walls count as defences for targeting but cannot shoot back: only armed defences join the fight.
			var enemyAll = enemyArmy.Concat(defences.Select(kv => (BotUnitProfiles.Get(rules, kv.Key, eff), kv.Value))
				.Where(d => d.Item1.Weapons.Length > 0)).ToList();
			ownProfiles = own;
			enemyArmyProfiles = enemyArmy;
			enemyArmyCounts = army;
			return (RatioPct(BotCombatPredictor.Predict(own, enemyArmy, eff)), RatioPct(BotCombatPredictor.Predict(own, enemyAll, eff)));
		}

		// CRAWL-FIX-E X1 (shared with the stalemate allied sum, design _01 TEAM-WAVE-01 note): the allied combat units of this bot's team, by the one ally rule
		// (CrawlParityTeam.CountsAsTeamAlly: mutual Ally, undecided, eligible). viewableOnly = the crawl's fog-honest filter (allies are visible by engine default, so a mod that
		// changes that cannot leak); the stalemate sum passes false and keeps its exact behaviour. Appends to the caller's pooled list.
		void FriendlyCombat(Dictionary<OpenRA.Player, List<Actor>> actorsByOwner, bool viewableOnly, List<Actor> into)
		{
			foreach (var ally in player.World.Players)
			{
				if (!CrawlParityTeam.CountsAsTeamAlly(ally == player, IsEligible(ally), ally.WinState,
						player.RelationshipWith(ally), ally.RelationshipWith(player))
					|| !actorsByOwner.TryGetValue(ally, out var allyActors))
					continue;

				foreach (var a in allyActors)
					if (CrawlParityTeam.AlliedUnitCounts(IsCombatUnit(a), !viewableOnly || a.CanBeViewedByPlayer(player), viewableOnly))
						into.Add(a);
			}
		}

		readonly List<Actor> alliedCombatPass = new();
		readonly List<Actor> teamCombatPass = new();
		readonly List<(BotUnitProfile, int)> teamFriendly = new();
		readonly Dictionary<ActorInfo, int> teamAllyCounts = new();
		ExpansionPlannerBotModule[] crawlPlanners;

		// N1: whether row crawl_parity_team is on for this bot (any enabled planner arms it).
		bool CrawlParityTeamWanted()
		{
			crawlPlanners ??= player.PlayerActor.TraitsImplementing<ExpansionPlannerBotModule>().ToArray();
			foreach (var planner in crawlPlanners)
				if (planner.CrawlParityTeamOn)
					return true;

			return false;
		}

		// CRAWL-FIX-E X1: own plus allied combat units against exactly the legacy remembered enemy army (fog memory only; a live-only enemy is never counted).
		// One pass over the allied actors and one Predict, pooled lists; the credits are the row's own / ally / enemy.
		CrawlParityTeam.Parity TeamCombatParity(List<Actor> ownActors, Dictionary<OpenRA.Player, List<Actor>> actorsByOwner,
			List<(BotUnitProfile, int)> ownProfiles, List<(BotUnitProfile, int)> enemyArmyProfiles, Dictionary<ActorInfo, int> enemyArmyCounts)
		{
			var rules = player.World.Map.Rules;
			var eff = Info.UseEffectiveDamageModel;
			long ownValue = 0, allyValue = 0, enemyValue = 0;
			foreach (var a in ownActors)
				if (IsCombatUnit(a))
					ownValue += Value(a);

			teamCombatPass.Clear();
			FriendlyCombat(actorsByOwner, true, teamCombatPass);
			teamFriendly.Clear();
			teamFriendly.AddRange(ownProfiles);
			teamAllyCounts.Clear();
			foreach (var a in teamCombatPass)
			{
				allyValue += Value(a);
				if (eff)
					teamFriendly.Add((BotUnitProfiles.Get(a, player, true), 1));
				else
					teamAllyCounts[a.Info] = teamAllyCounts.GetValueOrDefault(a.Info) + 1;
			}

			foreach (var kv in teamAllyCounts)
				teamFriendly.Add((BotUnitProfiles.Get(rules, kv.Key, false), kv.Value));

			foreach (var kv in enemyArmyCounts)
				enemyValue += (long)(kv.Key.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0) * kv.Value;

			var ratio = CrawlParityTeam.TeamRatioPct(teamFriendly, enemyArmyProfiles, eff);
			teamCombatPass.Clear();
			teamFriendly.Clear();
			teamAllyCounts.Clear();
			return new CrawlParityTeam.Parity(ratio, ownValue, allyValue, enemyValue, true);
		}

		static int RatioPct(BotCombatPredictor.Prediction p) => (int)Math.Round(p.Ratio * 100);

		// IM-1: internal so the influence layers classify and price own actors the same way.
		internal static bool IsCombatUnit(Actor a) => a.Info.HasTraitInfo<AttackBaseInfo>() && !IsBuilding(a) && !a.Info.HasTraitInfo<HarvesterInfo>();
		internal static int Value(Actor a) => a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
		/// <summary>§12.14 Guerrilla lead: fresh-intel regions per region with remembered enemy
		/// presence (the share denominators cancel). No remembered presence reads as at-target
		/// (1.0) — an unseen enemy is never a lead reason to scout harder.</summary>
		public static double GuerrillaLeadFor(int regionsFresh, int regionsEnemyPresence) =>
			regionsEnemyPresence <= 0 ? 1.0 : (double)regionsFresh / regionsEnemyPresence;

		static int Clamp(long value) => (int)Math.Max(0, Math.Min(100, value));
		static int ClampSignal(long value) => (int)Math.Max(0, Math.Min(100, value));
		static int ClampScore(long value) => (int)Math.Max(0, Math.Min(1000, value));
	}
}
