#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using BotRng = OpenRA.Mods.CA.BotRng;
using OpenRA.Mods.Common;
using AIUtils = OpenRA.Mods.Common.AIUtils;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// Merged from CA CaptureManagerBotModuleCA (Cameo's copy of CAmod's, itself from OpenRA.Mods.AS) and AS
	// CncEngineerManagerBotModule (engine d5d8b2a685) under DESIGN §19.3 (one module per decision). AI_MASTER_PLAN ENG.
	//   from CA: capture — a priority target by chance (nearest to the base first), otherwise the most valuable
	//            capturable of a random enemy/neutral player, nearest per engineer; SafePath was meant to route the
	//            engineer around enemy fire but never did (its goal predicate matched the start cell and the path was
	//            discarded) — SafeRoute below does it for real when MaxExposedRouteCells >= 0.
	//   from AS: bridge-hut repair and instant building repair (nearest path-reachable target, one engineer per
	//            evaluation, the repair jobs taking turns); the stuck check (moving, not moved since the last sample).
	//            DESIGN §19.5 lets the whole module see through fog (maintainer 2026-09-30); both visibility switches
	//            remain, so a fog-honest engineer owner is one yaml line each.
	//   new:     the ONE owner of every engineer (review P0b, "IsIdle is not ownership"): an LC1 claim before every
	//            order, renewed while the engineer works and released when it is idle again; its own in-flight set,
	//            so the capture and repair passes never order one engineer twice in a tick (the lease lets the same
	//            owner re-claim, so it cannot catch that); a stuck engineer is stopped, released and retried after
	//            StuckRetryTicks (the AS module benched it for the rest of the match); an optional visibility check
	//            for bridge huts (the AS module had none).
	//   sync:    ONE-WAY — upstream CA/AS edits land in the parents via re-vendor/engine-pin bumps and
	//            audit_merged_bot_modules fails until ported here. Fixes made here NEVER go back into the
	//            vendored parents: classic runs the CA copy verbatim, so classic-only capture bugs are
	//            part of the frozen baseline by design.
	[TraitLocation(SystemActors.Player)]
	[Desc("The ONE owner of the bot's engineers (DESIGN §19.3): replaces CaptureManagerBotModuleCA + CncEngineerBotModule,",
		"which ordered the same idle engineers side by side. classic keeps running the CA copy alone.")]
	public partial class EngineerBotModuleInfo : ConditionalTraitInfo
	{
		// The three id lists below: empty = read from CaptureManagerBotModuleCA on the same Player actor (classic's copy,
		// defined whatever its condition), so the ids live in ai.yaml once (audit_central_ids is lower-only).
		[Desc("Actor types that capture (via `Captures`). Empty: CaptureManagerBotModuleCA's list on this actor.")]
		public readonly HashSet<string> CapturingActorTypes = [];

		[Desc("Percentage chance of trying a priority capture.")]
		public readonly int PriorityCaptureChance = 75;

		[Desc("Actor types captured first, nearest to the base first. Empty: CaptureManagerBotModuleCA's list.")]
		public readonly HashSet<string> PriorityCapturableActorTypes = [];

		[Desc("Actor types that may be captured; empty on both modules includes all actors. Empty: CaptureManagerBotModuleCA's list.")]
		public readonly HashSet<string> CapturableActorTypes = [];

		[Desc("Avoid enemy actors this close to the path when routing a capturer. Near the maximum weapon range.")]
		public readonly WDist EnemyAvoidanceRadius = WDist.FromCells(8);

		[Desc("Route engineers for real (maintainer 2026-09-30: if three engineers die at one target, the path was not",
			"safe enough). The parents' SafePath never scored a route: its goal predicate matched the engineer's own cell,",
			"and the order ignored the result, so engineers walked the default shortest path. With this >= 0 the module",
			"searches the least-exposed path (cost: nearness of ARMED enemies within EnemyAvoidanceRadius), skips a target",
			"whose safest path still has more than this many exposed cells outside the final approach, and walks the",
			"engineer along it through waypoints. -1 = the parents' behaviour, the default until its A/B.")]
		public readonly int MaxExposedRouteCells = -1;

		[Desc("Re-check a routed capture while the engineer walks (v2): every this many ticks the REMAINING route cells (ahead",
			"of the engineer, outside ApproachCells) are scored; if more than MaxExposedRouteCells are exposed a fresh safe route",
			"from the engineer's cell is issued, and if none passes the engineer is pulled back to the base and the attempt is",
			"released (outmatched). Needs MaxExposedRouteCells >= 0; runs on its own countdown in BotTick (independent of",
			"MinimumCaptureDelay). 0 = off, the default.")]
		public readonly int RouteRecheckTicks = 0;

		[Desc("C7 slice (b): the first wait, in ticks, after a capture route is refused. It doubles with each refusal up to RouteRetryMaxTicks. Prior only; the learned value is registered as engineer.route_retry_backoff in tools/ai/learnables.yaml.")]
		public readonly int RouteRetryBaseTicks = 200;

		[Desc("C7 slice (b): the cap on the route retry wait, in ticks. A refused site stays eligible at the cap; it is never dropped.")]
		public readonly int RouteRetryMaxTicks = 1600;
		[Desc("C7 slice (b) switch: a refused capture site is route-checked again only when its learned wait ends, one retry per pass. Off = both passes route every candidate as before.")]
		public readonly bool RouteRetryEnabled = false;

		[Desc("ENG-HANDOFF (BOT-WORLD-MODEL-01 step 3, design 05 section 4.6) switch: a capture whose foot route is refused or whose target is on another landmass is offered",
			"to the transport provider as a single-stop run (at most one provider call per bot per tick), and the tech-contest pass honours the route-retry wait.",
			"Off = a refused capture is only skipped, as before.")]
		public readonly bool TransportHandoff = false;

		[Desc("ENG-ROUTE-01 (V08 RCA 8c37f899: one SafeRoute visit cost 2549 ms): bound the safe-route search. Each SafeRoute call may spend at most SafeRouteExpansionBudget distinct cells whose path cost is evaluated",
			"(roughly the map area the search covers); on overrun the search is abandoned and the route counts as unsafe. At most SafeRouteCallsPerTick calls run per world tick across the capture ranking, the",
			"recheck and the route gate (a deferred call is unsafe for this visit; the next visit tries again), and the danger scan is cached for DangerCacheTicks ticks instead of one.",
			"Needs MaxExposedRouteCells >= 0. Gated by ablation row er_route_budget. false = the unbounded search.")]
		public readonly bool SafeRouteBudget = false;

		[Desc("ENG-ROUTE-01: distinct cells whose path cost one SafeRoute call may evaluate (0 = unlimited).")]
		public readonly int SafeRouteExpansionBudget = 2000;

		[Desc("ENG-ROUTE-01: SafeRoute searches per world tick (0 = unlimited).")]
		public readonly int SafeRouteCallsPerTick = 3;

		[Desc("ENGINEER-CAPTURE-02 (USER ruling 12-06): the searches per world tick become a LEARNED count (knob engineer.route_calls, prior SafeRouteCallsPerTick) that can only choose from 1 up to SafeRouteCallsHardCap.",
			"Needs SafeRouteBudget and SafeRouteCallsPerTick > 0. Gated by ablation row er_route_learned_cap. false = the fixed SafeRouteCallsPerTick.")]
		public readonly bool LearnedRouteCalls = false;

		[Desc("ENGINEER-CAPTURE-02: the HARD perf cap on SafeRoute searches per world tick. A learned count never passes it and it does not change SafeRouteExpansionBudget, so a tick costs at most",
			"SafeRouteCallsHardCap x SafeRouteExpansionBudget cell evaluations. Below 1 = the learned count is bounded by SafeRouteCallsPerTick only.")]
		public readonly int SafeRouteCallsHardCap = 3;

		[Desc("ENG-ROUTE-01: ticks a cell's danger value is reused (1 = recomputed every tick).")]
		public readonly int DangerCacheTicks = 8;

		[Desc("ENGINEER-CAPTURE-01 F-1 (ENGINEER_CAPTURE_RCA_01 R1): a safe route found while ranking the capture targets is kept for the rest of the world tick and the route gate of the same visit",
			"reuses it instead of searching again. Without it the ranking spends the whole SafeRouteCallsPerTick cap, every gate is deferred and the generic capture pass never assigns.",
			"Gated by ablation row er_route_reuse. false = the gate searches again.")]
		public readonly bool RouteReuse = false;

		[Desc("ENGINEER-CAPTURE-01 F-2 (ENGINEER_CAPTURE_RCA_01 R2): within ApproachCells of the target the safe-route search charges no danger, the rule the exposure gate already applies",
			"(ExposedCells excludes the final approach). Without it a defended target spends the whole SafeRouteExpansionBudget on cells the gate then forgives and is refused for a while.",
			"Gated by ablation row er_route_approach_free. false = the search charges the approach.")]
		public readonly bool RouteApproachFree = false;

		[Desc("ENG-CAPTURE-PERF-01: the danger value of a cell and the guard count of a target are read from one list of armed, judged actors built once per world tick,",
			"instead of one world scan per cell and per target. Same values. Gated by ablation row er_danger_index. false = the scans as before.")]
		public readonly bool DangerIndex = false;

		[Desc("ENG-CAPTURE-PERF-01: most first-time danger values all safe-route searches of one world tick may pay; a search that would pass it is deferred",
			"(unsafe for this visit, tried again on the next, no overrun memory). 0 = no bound. Needs SafeRouteBudget.")]
		public readonly int SafeRouteVisitBudget = 0;

		[Desc("Stealth means unguarded (v2): a target that is not escort-eligible (an enemy-base building) is skipped when",
			"more than this many armed enemy actors stand within EnemyAvoidanceRadius of it. -1 = off, the default.")]
		public readonly int StealthMaxDefenders = -1;

		[Desc("Rank capture candidates by safety and value (v2) instead of pure distance: score = target value / (1 + distance",
			"in cells + ExposureWeight x exposed route cells); only the nearest CaptureTargetTries x 2 are scored. false = off.")]
		public readonly bool RankTargetsBySafety = false;

		[Desc("Cost of one exposed route cell, in cells of distance, for RankTargetsBySafety.")]
		public readonly int ExposureWeight = 10;

		[Desc("Cells around the target excluded from the exposure count: the final approach to a defended target is the",
			"escort's question (EscortDefendedCaptures), not the route's.")]
		public readonly int ApproachCells = 6;

		[Desc("Cells between the waypoints of a safe route (MaxExposedRouteCells >= 0).")]
		public readonly int RouteWaypointSpacing = 5;

		[Desc("Targets tried per engineer, nearest first, before it waits for the next evaluation. A target that is full",
			"(MaxEngineersPerTarget), dormant or unsafe is passed over so the engineer goes to a DIFFERENT target. 1 = the",
			"parents' single nearest target, the default until its A/B.")]
		public readonly int CaptureTargetTries = 1;

			[Desc("F7 CAPTURE-01 (FIX_PLAN_20261209B): the priority pass tries every candidate in order, not only the first min(capturers, candidates).",
				"The old pass stopped after that many attempts, so a nearer candidate that failed its route or capture check used the only attempt and a",
				"farther one (the far oil derrick) was never tried. Here each capturer may try up to CaptureTargetTries candidates per evaluation; route",
				"searches stay inside the per-tick SafeRoute cap. Off = the old pass. Row eng_prio_all_candidates.")]
			public readonly bool PriorityPassAllCandidates = false;
			[Desc("TECH-CONTEST-01 S4b-1 (DESIGN_03, USER ruling 12-09 via the Leader: placed-capturable basis): the engineer leg of the tech contest. A tech site is any building placed on the map that a player can capture,",
				"not decor and not buildable by anyone, such as oil derricks, communications center, forward command center and hospital.",
				"A neutral site gets an engineer capture; an enemy-held site gets one when a route exists (its attack leg is S4b-2).",
				"Off = the capture pipeline is unchanged.")]
			public readonly bool TechContestRecapture = false;

		[Desc("Ticks between capture evaluations.")]
		public readonly int MinimumCaptureDelay = 375;

		[Desc("Most capture targets considered per evaluation (at least 1).")]
		public readonly int MaximumCaptureTargetOptions = 10;

		[Desc("Consider visibility (shroud, fog, cloak) when choosing capture targets. DESIGN §19.5 allows false for this module.")]
		public readonly bool CheckCaptureTargetsForVisibility = true;

		[Desc("FOG-ENGCRATE-01: generic-bot capture and bridge-hut targets are those seen now or remembered in the frozen layer, whatever the Check*ForVisibility flags say. Row fog_engcrate.")]
		public readonly bool FogEngCrate = false;

		[Desc("Use a spare engineer to scout a public start or observed economy via the tank sneak lanes.")]
		public readonly bool EngSneak = false;

		[Desc("Retry delay multiplier in percent after losing an engineer on reconnaissance.")]
		public readonly int SneakLossBackoffPct = 200;

		[Desc("FOG-REMEMBER-01: with FogEngCrate on, an unseen candidate or defender is judged by its frozen record (owner, validity, capture eligibility) instead of the live actor. Off = the FOG-ENGCRATE scans: only seen or remembered actors are admitted, read live. Row fog_remember.")]
		public readonly bool FogRemember = false;

		[Desc("PERF-EXP-ENG-01: the random-owner capture scan skips actors that carry no CaptureManager before the fog judgment, instead of judging every actor in the world and dropping the non-capturable ones afterwards. Same candidates, same order. Row perf_capture_prefilter.")]
		public readonly bool PerfCapturePrefilter = false;

		[Desc("Player relationships whose actors capturers target.")]
		public readonly PlayerRelationship CapturableRelationships = PlayerRelationship.Enemy | PlayerRelationship.Neutral;

		[Desc("FB2 (Frans SpecOps demand-capturers): with zero live capturers the capture pipeline never",
			"even enumerates targets, so the first specialist only ever appears by unit-mix luck. On each",
			"capture evaluation, count the safe capturable targets (not full, not dormant, not escort-blocked);",
			"while live capturers < min(MaximumDemandCapturers, safe/DemandTargetsPerCapturer), request one",
			"more capturer type from the unit builders. The route/escort checks still gate the dispatch itself.")]
		public readonly bool UseDemandCapturers = false;

		[Desc("FB2 demand-capturers: never keep more live capturers than this.")]
		public readonly int MaximumDemandCapturers = 1;

		[Desc("FB2 demand-capturers: how many safe targets justify one specialist (Frans DemandTargetsPerCapturer).")]
		public readonly int DemandTargetsPerCapturer = 1;

		[Desc("Actor types that repair: bridge huts (via `RepairsBridges`) and buildings (via `InstantlyRepairs`).")]
		public readonly HashSet<string> RepairingActorTypes = [];

		[Desc("Allied building types an engineer repairs instantly (via `InstantlyRepairable`). Empty disables it.")]
		public readonly HashSet<string> RepairableActorTypes = [];

		[Desc("Repair an allied building at this damage state or worse.")]
		public readonly DamageState RepairableDamageState = DamageState.Heavy;

		[Desc("Bridge hut types an engineer repairs once their bridge is down. Empty disables it.")]
		public readonly HashSet<string> RepairableHutActorTypes = [];

		[Desc("Ticks between repair evaluations; also the stuck-check sample interval.")]
		public readonly int AssignRoleDelay = 120;

		[Desc("Only repair bridge huts the player can see. DESIGN §19.5 allows false for this module.")]
		public readonly bool CheckRepairTargetsForVisibility = true;

		[Desc("LC1 lease length in ticks, renewed at every evaluation while the engineer works.")]
		public readonly int LeaseTicks = 3000;

		[Desc("UBA-SPEC-01 L3-E (switch engineer_parting_lease, default off): a parting order (stuck, pullback, superseded) keeps the owner's lease for PartingLeaseTicks instead of releasing it at once. Off = the statements as before.")]
		public readonly bool PartingLease = false;

		[Desc("UBA-SPEC-01 L3-E: the parting lease length in ticks. It must exceed the worst-case order drain (24 ticks: a full MaxQueuedOrders 512 queue drains count - ceil(count / MinOrderQuotientPerTick) per tick at quotient 5, ModularBot.cs:42,56,770), so the parting order lands while the unit is still ours.")]
		public readonly int PartingLeaseTicks = 25;

		[Desc("Ticks after an order before an idle engineer counts as done (orders reach the unit a few ticks late).")]
		public readonly int OrderGraceTicks = 50;

		[Desc("Ticks a stuck engineer is left alone before it may be ordered again.")]
		public readonly int StuckRetryTicks = 1500;

		[Desc("Most engineers sent at one capture target at a time (one mission, one live attempt). 0 = no limit,",
			"the parents' behaviour and the default until its A/B: a smoke match sent three engineers at one oil derrick",
			"within 400 ticks; the candidate sets 1 (AI_MASTER_PLAN §1.2 step 6).")]
		public readonly int MaxEngineersPerTarget = 0;

		[Desc("A capture mission whose attempts fail this many times in a row (the engineer died) goes dormant: its target",
			"is skipped for CaptureDormantTicks (fransotto's dormant shelf; AI_MISSION_CARDS §2.2). 0 disables. A smoke match",
			"lost five engineers one after another at one defended derrick. Off until its A/B; the candidate sets 2.")]
		public readonly int CaptureFailuresBeforeDormant = 0;

		[Desc("Ticks a dormant capture mission rests before its target may be tried again.")]
		public readonly int CaptureDormantTicks = 3000;

		[Desc("S1 (FINDINGS_2026-10-12 §3): how many dormant episodes may stack on one mission — each shelve",
			"costs the next episode one more CaptureDormantTicks (episode N rests N ticks of shelf), so a target",
			"that keeps killing or repelling engineers backs off instead of churning on the flat shelf. 1 = flat;",
			"caps the multiplier, never the date — a far-future shelf still expires.")]
		public readonly int CaptureDormantEscalationMax = 1;

		[Desc("Consecutive released/outmatched retreats on the same capture mission that shelve it for",
			"CaptureDormantTicks. The death streak (CaptureFailuresBeforeDormant) is unchanged — a voluntary",
			"retreat is still not a failure — but a target whose route stays hot through every recheck produces",
			"commit-retreat churn the shelf otherwise never sees (armed 2v2 smoke: one defended airstrip committed",
			"4x by the same bot across ~28k ticks). Higher than the death threshold on purpose. 0 disables.")]
		public readonly int CaptureRetreatsBeforeDormant = 0;

		[Desc("Escort as ONE mission (maintainer 2026-09-30): a TECH building (neutral, or a PriorityCapturableActorTypes",
			"entry) defended by enemy armed units (within EnemyAvoidanceRadius) is not attempted solo; a building in the",
			"enemy base is never escorted — the engineer sneaks in alone (SafePath), an escort would give it away. The mission is PUBLISHED and a protection request is raised at the",
			"target (IBotProtectionRequestProvider, the squad manager's escort seam — it needs UseProtectionRequests); the",
			"engineer goes once our armed value there reaches EscortSuperiority percent of the defenders'. Off until its A/B.")]
		public readonly bool EscortDefendedCaptures = false;

		[Desc("Percent of the defenders' value our armed units near the target must reach before the engineer goes.")]
		public readonly int EscortSuperiority = 100;

		[Desc("The engineer also waits until the defenders' value near the target has fallen to this percent of their value",
			"when the mission was published: the escort must have thinned them out, not merely arrived (#693's first A/B",
			"smoke: the escort arrived, the engineer went into the firefight and died twice). 100 = no thinning required.")]
		public readonly int EscortThinnedPercent = 100;

		[Desc("Ticks an escorted capture waits for its escort before the mission is DENIED (no_units) and goes dormant.")]
		public readonly int EscortWaitTicks = 3000;

		[Desc("Ticks a published protection request stays valid; it is re-published while the mission lives.")]
		public readonly int EscortRequestTicks = 250;

		[Desc("ENG-T (maintainer 2026-09-30): percent of stealth infiltrations (a building in the enemy base) that ask an",
			"IBotCaptureTransportProvider to carry the engineer in (APC, transport helicopter) along a route around the enemy;",
			"the rest go on foot. 0 = never (and no random number is drawn). The A/B candidate sets 25.")]
		public readonly int TransportChance = 0;

		[Desc("ENG-T: most engineers (and buildings) in one infiltration run — one per stop.")]
		public readonly int TransportRunMax = 5;

		[Desc("ENGDROP (ENGDROP_DESIGN_01): drive transport drops from the two-trigger scheduler instead of the per-candidate",
			"TransportChance roll. Trigger A (every 25 ticks) launches at once when a visible, unguarded building, a free crew and",
			"an EXISTING craft are at hand and never queues a transport. Trigger B draws one per-bot number per due visit.",
			"With the ed_engdrop ablation off (DEV only) the legacy TransportChance roll runs instead.")]
		public readonly bool UseDropScheduler = false;

		[Desc("ENGDROP Trigger B: percent chance per due visit, easiest .. hardest tier (50 + 5 r, r = 0 noob .. 10 cameogod).")]
		public readonly int DropChancePctEasy = 55;
		public readonly int DropChancePctHard = 100;

		[Desc("ENGDROP Trigger B: ticks from one due visit to the next, easiest .. hardest tier (525 - 30 r).")]
		public readonly int DropIntervalTicksEasy = 495;
		public readonly int DropIntervalTicksHard = 225;

		[Desc("ENGDROP Trigger B: ticks from match start to the first due visit, easiest .. hardest tier (675 - 60 r).")]
		public readonly int DropInitialDelayTicksEasy = 615;
		public readonly int DropInitialDelayTicksHard = 75;

		[Desc("ENGDROP Trigger A: how old (world ticks) the newest visibility stamp of every sampled cell of the target area, drop route and landing",
			"may be for the area to count as KNOWN. Unknown or stale coverage is never undefended. The same on every tier.")]
		public readonly int DropFreshTicks = 2500;

		[Desc("ENGDROP: ticks between re-checks of an in-flight Trigger A run against the owner's memory (a contradicted run is aborted once).")]
		public readonly int DropRiskRecheckTicks = 125;

		[Desc("ENGDROP: margin in cells added to a remembered threat's reach when it becomes a hard exclusion disc for the run.")]
		public readonly int DropExclusionMarginCells = 2;

		[Desc("ENGDROP Trigger A: most cells sampled, evenly, along the route the provider plans for the craft (the area is unknown when the",
			"target area, route and landing samples do not fit the 256-cell table).")]
		public readonly int DropRouteSamples = 64;

		[Desc("ENGDROP Trigger A: a target whose route was planned (or refused) is not planned again for this many ticks (the plan runs a path finder).")]
		public readonly int DropPlanRetryTicks = 100;

		[Desc("TC-2e (AI_ARCHITECTURE §12.17): yield a capture target an outranking allied bot already claims",
			"(published on the team blackboard — lower ClientIndex wins), and stand an in-flight capture down",
			"when an outranking ally's claim lands on its cell. Inert in 1v1 — no allied broadcasts exist.")]
		public readonly bool UseTeamCaptureClaims = false;

		[Desc("BF-2 (AI_ARCHITECTURE §12.26): prefer capture targets in the caller's deterministic",
			"shard (hash of the target cell mod team size) — two allies picking the same building",
			"inside one snapshot interval can't be arbitrated by an unpublished claim. Orders, never",
			"filters: out-of-shard targets stay eligible once the own tier is exhausted.")]
		public readonly bool PreferShardCaptureTargets = false;

		public override object Create(ActorInitializer init) { return new EngineerBotModule(init.Self, this); }
	}

	public enum EngineerJob { Capture, RepairBridge, RepairBuilding }

	public enum EngineerCheck { Working, Done, Stuck, Gone }

	public partial class EngineerBotModule : ConditionalTrait<EngineerBotModuleInfo>, IBotTick, IBotPositionsUpdated, IGameSaveTraitData,
		IBotProtectionRequestProvider, IBotCaptureClaimSource, IBotCapturerTargetAllowance, IBotKnownLethalRoute
#if CAMEO_DEV_LOGGING
		, IBotGameOverFlush
#endif
	{
		const string LeaseOwner = nameof(EngineerBotModule);

		AblationLatch ablateEngSneak;
		SquadManagerBotModuleCA.EngineerJourney journey;
		SquadManagerBotModuleCA sneakManager;
		Actor sneakMover;
		List<CPos> sneakPath;
		int sneakLeg, sneakOrdered, sneakStarted, sneakLossDelay, sneakRevision;
		long sneakToken, sneakRetry;
		bool sneakStopping, sneakClosed, sneakNoMoreLegs;
		readonly HashSet<OpenRA.Player> sneakBases = new();
		readonly Dictionary<uint, RouteRetryMemo> sneakRouteRetry = new();

		internal static bool IsSneakBase(ActorInfo info) => info.HasTraitInfo<BaseBuildingInfo>() || info.HasTraitInfo<RefineryInfo>();

		bool IBotCapturerTargetAllowance.CapturerScoutOpportunity => SneakOpportunity;

		bool SneakOn => !IsTraitDisabled && Info.EngSneak && journey != null && RememberOn && !ablateEngSneak.Off(player, AblationIds.EngSneak);

		bool SneakOpportunity
		{
			get
			{
				if (!SneakOn || sneakClosed || sneakMover != null || world.WorldTick < sneakRetry || Info.MaximumDemandCapturers <= 0 || BotUnitLeases.Of(player) == null)
					return false;

				if (sneakManager == null || sneakManager.IsTraitDisabled)
					sneakManager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstOrDefault(m => !m.IsTraitDisabled);

				if (sneakManager == null)
					return false;

				// Reuse the allowance scan for visible bases. Attempts alone never count as visits.
				_ = CapturerTargetAllowance;
				var unknown = false;
				foreach (var enemy in world.Players)
					if (!enemy.NonCombatant && !enemy.Spectating && player.RelationshipWith(enemy) == PlayerRelationship.Enemy &&
						!sneakBases.Contains(enemy))
					{
						unknown = true;
						break;
					}

				sneakClosed = !ScoutOpen(unknown, sneakManager.HasSneakStart);
				return !sneakClosed;
			}
		}

		public static bool ScoutOpen(bool unknownBase, bool unexploredStart) => unknownBase && unexploredStart;

		public static int ScoutDelay(int previous, int seed, int percent, bool loss)
		{
			var cap = Math.Max(1, RouteRetryRules.MaxCapTicks);
			var floor = Math.Clamp(seed, 1, cap);
			var delay = (long)Math.Clamp(previous, floor, cap);
			var rate = Math.Clamp(percent, 101, 400);
			return (int)Math.Clamp(loss ? (delay * rate + 99) / 100 : delay * 100 / rate, floor, cap);
		}

		void RecordSneakResult(bool loss)
		{
			var rate = RefineryLearn.Resolve(RouteRetryKnobs(), "eng.sneak_loss_backoff_pct", Info.SneakLossBackoffPct, 101, 400);
			sneakLossDelay = ScoutDelay(sneakLossDelay, Info.StuckRetryTicks, rate, loss);
			var until = (long)world.WorldTick + Math.Max(Info.StuckRetryTicks, sneakLossDelay);
			sneakRetry = loss ? until : Math.Min(sneakRetry, until);
		}

		static bool SneakClaimMatches(BotLease held, long token) =>
			token > 0 && held.Owner == LeaseOwner && held.Purpose == BotLeasePurpose.Capture && held.Token == token;

		public static bool SneakHeld(BotLease? lease, long token, int revision) =>
			lease is BotLease held && SneakClaimMatches(held, token) && held.Revision == revision;

		public static bool SneakHandoffAllowed(bool techContest, bool alliedClaim, int tick, int retryTick) =>
			!techContest && !alliedClaim && tick >= retryTick;

		public static bool SneakBaseTarget(bool baseAnchor, bool building, bool ordinaryEscort) =>
			baseAnchor || (building && !ordinaryEscort);

		HashSet<WPos> CaptureClaimsAhead() =>
			Info.UseTeamCaptureClaims && !ablateTeamCaptureClaims.Off(player, AblationIds.TeamCaptureClaims)
				? TeamBlackboard.ClaimsAheadOf(TeamBlackboard.CollectBroadcasts(player), player.InternalName)
				: null;

		bool ClaimedByOutrankingAlly(Actor target, HashSet<WPos> claimsAhead) =>
			claimsAhead != null && claimsAhead.Contains(world.Map.CenterOfCell(target.Location));

		Actor SightedObjective(TraitPair<CaptureManager> capturer, HashSet<WPos> claimsAhead)
		{
			Actor best = null;
			foreach (var target in world.FindActorsInCircle(capturer.Actor.CenterPosition, Info.EnemyAvoidanceRadius))
			{
				if (!target.CanBeViewedByPlayer(player) || !Judge(target, out var owner) || owner == null ||
					player.RelationshipWith(owner) != PlayerRelationship.Enemy ||
					!Info.CapturableRelationships.HasRelationship(PlayerRelationship.Enemy) ||
					(capturableTypes.Count != 0 && !capturableTypes.Contains(target.Info.Name.ToLowerInvariant())) ||
					target.TraitOrDefault<CaptureManager>() is not CaptureManager cm || !CanCapture(capturer.Trait, target, cm) ||
					TargetFull(target) || Dormant(target))
					continue;

				// Scout handoff is a solo raid on the enemy base. Open-field and tech captures keep their normal dispatch.
				var baseTarget = SneakBaseTarget(IsSneakBase(target.Info), target.Info.HasTraitInfo<BuildingInfo>(), EscortEligible(target, owner));
				var retryTick = sneakRouteRetry.TryGetValue(target.ActorID, out var retry) ? retry.NextTick : int.MinValue;
				if (!baseTarget || !SneakHandoffAllowed(Info.TechContestRecapture && techSiteInfos.Contains(target.Info),
					ClaimedByOutrankingAlly(target, claimsAhead), world.WorldTick, retryTick))
					continue;

				if (best == null || target.ActorID < best.ActorID)
					best = target;
			}

			return best;
		}

		bool LaunchSneak(IBot bot, IBotUnitLeases leases, TraitPair<CaptureManager> candidate)
		{
			var mover = candidate.Actor;
			if (!leases.TryClaim(mover, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks, out var token))
				return false;

			var current = leases.LeaseOf(mover);
			if (current is not BotLease held || !SneakClaimMatches(held, token))
			{
				if (token == 0)
					BotMissionLease.EndHeld(leases, mover, LeaseOwner);
				return false;
			}

			sneakPath = sneakManager.EngineerRoute(mover, journey);
			if (sneakPath == null)
			{
				leases.Release(mover, LeaseOwner, token);
				return false;
			}

			sneakToken = token;
			sneakRevision = held.Revision;
			sneakMover = mover;
			sneakStarted = world.WorldTick;
			sneakLeg = 0;
			sneakStopping = false;
			sneakNoMoreLegs = false;
			RecordSneak(mover, sneakStarted, "launch", "scout", destination: sneakPath[^1]);
			NextSneakLeg(bot, leases);
			return true;
		}

		void NextSneakLeg(IBot bot, IBotUnitLeases leases)
		{
			var mover = sneakMover;
			var mobile = mover.TraitOrDefault<Mobile>();
			if (mobile == null)
			{
				EndSneak(leases, "no_mobility");
				return;
			}

			SkipReachedSneakLegs(mover.Location);
			if (sneakLeg >= sneakPath.Count)
			{
				if (sneakRouteRetry.Count == 0)
				{
					EndSneak(leases, mover.Location == sneakPath[^1] ? "arrived" : "route_exhausted");
					return;
				}

				// A refused handoff at the original destination can scout another leg. With no
				// destination left, retain the mover and retry on the existing visit/lease windows.
				if (!sneakNoMoreLegs)
				{
					var next = sneakManager.EngineerRoute(mover, journey);
					sneakNoMoreLegs = next == null;
					if (next != null)
					{
						sneakPath = next;
						sneakLeg = 0;
						SkipReachedSneakLegs(mover.Location);
					}
				}

				if (sneakLeg >= sneakPath.Count)
				{
					WaitForSneakRetry(bot, leases, mover);
					return;
				}
			}

			// At most one terrain query per visit. Never queue a chain behind an unobserved cell.
			var cell = sneakPath[sneakLeg++];
			if (!world.Map.Contains(cell) || !PathExistsCached(mobile, mover.Location, cell))
			{
				if (sneakLeg == sneakPath.Count && sneakRouteRetry.Count == 0)
					EndSneak(leases, "route_exhausted");
				else
					sneakOrdered = world.WorldTick - Info.OrderGraceTicks;
				return;
			}

			sneakOrdered = world.WorldTick;
			bot.QueueOrder(new Order("Move", mover, Target.FromCell(world, cell), false));
			RecordSneak(mover, sneakStarted, "waypoint", "queued", destination: cell);
		}

		public static bool SneakWaitIsSafe(bool knownLethal, int exposure) => !knownLethal && exposure <= 0;

		void WaitForSneakRetry(IBot bot, IBotUnitLeases leases, Actor mover)
		{
			var cell = mover.Location;
			var lethal = SneakKnownLethal(cell);
			if (SneakWaitIsSafe(lethal == null || lethal(cell), sneakManager.EngineerSneakExposure(cell)))
			{
				sneakOrdered = world.WorldTick;
				return;
			}

			PartCaptureHome(bot, leases, mover);
			RecordSneak(mover, sneakStarted, "terminal", "unsafe_wait_return");
			ClearSneak(); // PartCaptureHome already manages the exact lease through dispatch.
		}

		void SkipReachedSneakLegs(CPos cell)
		{
			while (sneakLeg < sneakPath.Count && sneakPath[sneakLeg] == cell)
				sneakLeg++;
		}

		void ClearSneak()
		{
			sneakMover = null;
			sneakPath = null;
			sneakRouteRetry.Clear();
			sneakRetry = (long)world.WorldTick + Math.Max(Math.Max(1, Info.StuckRetryTicks), sneakLossDelay);
		}

		void EndSneak(IBotUnitLeases leases, string reason)
		{
			// A death can remove the lease before this visit. Count it once before clearing the mover.
			if (sneakMover.Owner == player && sneakMover.IsDead)
			{
				reason = "lost_units";
				RecordSneakResult(true);
			}
			else if (reason == "arrived")
				RecordSneakResult(false);

			RecordSneak(sneakMover, sneakStarted, "terminal", reason);
			if (SneakHeld(leases?.LeaseOf(sneakMover), sneakToken, sneakRevision))
				leases.Release(sneakMover, LeaseOwner, sneakToken);

			ClearSneak();
		}

		void MaintainSneak(IBot bot)
		{
			var leases = BotUnitLeases.Of(player);
			var mover = sneakMover;
			if (!SneakHeld(leases?.LeaseOf(mover), sneakToken, sneakRevision) || IsGone(mover) ||
				!leases.TryRenewExpected(mover, LeaseOwner, sneakToken, BotLeasePurpose.Capture, Info.LeaseTicks))
			{
				EndSneak(leases, IsGone(mover) ? "unit_gone" : "lease_lost");
				return;
			}

			var now = world.WorldTick;
			var elapsed = now - sneakOrdered;
			if (sneakStopping)
			{
				if (elapsed >= Math.Max(Info.PartingLeaseTicks, Info.OrderGraceTicks))
					EndSneak(leases, "scout_stopped");
				return;
			}

			var stop = !SneakOn || sneakManager == null || sneakManager.IsTraitDisabled || now - sneakStarted >= Info.LeaseTicks;
			if (stop)
			{
				sneakStopping = true;
				sneakOrdered = now;
				bot.QueueOrder(new Order("Stop", mover, false));
				return;
			}

			// At most one candidate and one capture route on an idle scout visit. A veto retains the
			// lease and cursor, so the scout can take its next exploration leg immediately.
			if (!mover.IsIdle || elapsed < Info.OrderGraceTicks)
				return;

			var target = SightedObjective(new TraitPair<CaptureManager>(mover, mover.Trait<CaptureManager>()), CaptureClaimsAhead());
			if (target != null && TrySneakHandoff(bot, leases, mover, target))
				return;

			NextSneakLeg(bot, leases);
		}

		bool TrySneakHandoff(IBot bot, IBotUnitLeases leases, Actor mover, Actor target)
		{
			var destination = target.Location;
			RecordSneak(mover, sneakStarted, "seen_target", "eligible", target.ActorID, destination);
			var lane = sneakManager.EngineerRoute(mover, journey, destination);
			var rear = SneakRearAnchor(lane, destination);
			var lethal = rear.HasValue ? SneakKnownLethal(destination) : null;
			var route = lethal != null ? SafeRoute(mover, target, "gate", rear, lethal) : null;
#if CAMEO_DEV_LOGGING
			if (!ObserveSneakGate(mover, target, route, 0, destination, route == null ? -1 : ExposedLimitNow(), lethal, "handoff"))
#else
			if (route == null || !SneakRouteAccepts(route, 0, destination, Info.ApproachCells, ExposedLimitNow(), sneakManager.EngineerSneakExposure, lethal))
#endif
				return RefuseSneakHandoff(mover, target, destination, "route_refused");

			var points = SneakWaypoints(route, Info.RouteWaypointSpacing, Info.ApproachCells, destination);

			if (!Assign(bot, leases, mover, EngineerJob.Capture, new Order("CaptureActor", mover, Target.FromActor(target), points.Count > 0),
				target, points, route, fromSneak: true))
				return RefuseSneakHandoff(mover, target, destination, "assign_refused");

			RecordSneak(mover, sneakStarted, "handoff", "assigned", target.ActorID, destination);
			RecordSneakResult(false);
			ClearSneak();
			return true;
		}

		bool RefuseSneakHandoff(Actor mover, Actor target, CPos destination, string reason)
		{
			RouteRetryRules.Refuse(sneakRouteRetry, target.ActorID, world.WorldTick, RouteRetryBaseTicksNow(), RouteRetryMaxTicksNow());
			RecordSneak(mover, sneakStarted, "handoff", reason, target.ActorID, destination);
			return false;
		}

		public static CPos? SneakRearAnchor(IReadOnlyList<CPos> lane, CPos destination)
		{
			if (lane != null)
				for (var i = lane.Count - 1; i >= 0; i--)
					if (lane[i] != destination)
						return lane[i];

			return null;
		}

		public static bool SneakRearCell(CPos cell, CPos destination, CPos anchor)
		{
			var side = cell - destination;
			var edge = anchor - destination;
			return (long)side.X * edge.X + (long)side.Y * edge.Y > 0;
		}

		// Regional combat value ranks the route. Only the observed ground firing envelope can
		// veto an individual approach cell, so a defended region can still have a safe rear.
		Func<CPos, bool> SneakKnownLethal(CPos target) =>
			KnownLethalRoute(target, Info.ApproachCells);

		Func<CPos, bool> IBotKnownLethalRoute.KnownLethalRoute(CPos? objective, int approachCells) =>
			KnownLethalRoute(objective, approachCells);

		Func<CPos, bool> KnownLethalRoute(CPos? objective, int approachCells) =>
			SafeRouteKnownLethal.Read(AreaThreats().Where(t => t.Defence || t.Army)
				.Select(t => new SafeRouteKnownLethal.Zone(t.Cell, t.RangeCells)), objective, approachCells, MaxDropZones);

		public static bool SneakRouteAccepts(IReadOnlyList<CPos> route, int from, CPos target, int approachCells,
			int exposedLimit, Func<CPos, int> knownThreat, Func<CPos, bool> lethal)
		{
			if (route.Count == 0 || lethal(route[^1]))
				return false;

			var exposed = 0;
			for (var i = from + 1; i < route.Count; i++)
			{
				var cell = route[i];
				if (InApproach(cell, target, approachCells) ? lethal(cell) : knownThreat(cell) > 0 && ++exposed > exposedLimit)
					return false;
			}

			return true;
		}

		public static List<CPos> SneakWaypoints(IReadOnlyList<CPos> route, int spacing, int approachCells, CPos target)
		{
			var points = new List<CPos>();
			spacing = Math.Max(1, spacing);
			for (var i = 1; i < route.Count; i++)
				if (i % spacing == 0 || i == route.Count - 1 || InApproach(route[i], target, approachCells))
					points.Add(route[i]);

			return points;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RecordSneak(Actor mover, int start, string phase, string reason, uint? targetId = null, CPos? destination = null)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var row = BotDecisionLine.Begin("decision", world.WorldTick, "engineer")
				.Int("seat", System.Array.IndexOf(world.Players, player))
				.Str("topic", "eng_sneak").Str("phase", phase).Str("reason", reason)
				.Long("actor_id", mover.ActorID).Int("journey_tick", start);

			if (mover.Owner == player)
				row.Int("x", mover.Location.X).Int("y", mover.Location.Y);
			if (targetId.HasValue)
				row.Long("target_id", targetId.Value);
			if (destination is CPos cell)
				row.Int("dest_x", cell.X).Int("dest_y", cell.Y);
			decisionHub.Decisions.Commit(row);
#endif
		}

		sealed class Assignment
		{
			public EngineerJob Job;
			public string Pass; // C7 slice (c): the capture pass that ordered this attempt (tech_contest, random, priority); null = no receipt rows
			public int OrderedTick;
			public int SampleTick;
			public WPos SamplePos;
			public Actor Target;
			public string MissionId;
			public int Attempt;
			public bool ViaTransport;
			public string RunId; // ENGDROP: the provider's run identity (RequestAbort)
			public bool Opportunity; // ENGDROP: launched by Trigger A
			public IReadOnlyList<CPos> RouteSamples; // ENGDROP: the sampled planned route Trigger A vetted (re-checked against memory)
			public bool AbortRequested;
			public List<CPos> Route;
			public bool FromSneak;
#if CAMEO_DEV_LOGGING
			public int SneakJourneyTick;
			// ENG-FOG-COMPETENCE-01 D0a: the report class of a capture attempt, taken at the order (the target may be gone at the end).
			public bool DevClassed;
			public int DevValue;
			public EngKind DevKind;
			public EngHalf DevHalf;
			public bool DevEnemyOwned;
			public bool DevPriority;
			public int DevFirstTick; // the first order tick of this attempt; reroutes reset OrderedTick, this one is kept
#endif
		}

		readonly World world;
		readonly OpenRA.Player player;
		AblationLatch ablateFogEngCrate; // FOG-ENGCRATE-01 hook fog_engcrate (off = the omniscient scans)
		AblationLatch ablateFogRemember; // FOG-REMEMBER-01 hook fog_remember (off = the FOG-ENGCRATE scans: live owner and dead flag, seen or remembered actors only)
		AblationLatch ablateDemandCapturers; // ABLATE-01 hook pi_demand_capturers (DEV provider only; release = on)
		AblationLatch ablateEngDrop; // ABLATE-01 hook ed_engdrop (DEV provider only; release = on): off = the legacy TransportChance roll
		AblationLatch ablateTeamCaptureClaims; // TEAM-HIVEMIND-01 slice 5 hook bf_team_capture_claims (DEV provider only; release = on): off = no yielding to an ally's claim
		AblationLatch ablateTeamCaptureShard; // TEAM-HIVEMIND-01 slice 5 hook bf_capture_shard (DEV provider only; release = on): off = no in-shard preference
		AblationLatch ablateRouteBudget; // ABLATE-01 hook er_route_budget (ENG-ROUTE-01; DEV provider only; release = on): off = the unbounded SafeRoute search
		AblationLatch ablateRouteReuse; // ABLATE-01 hook er_route_reuse (ENGINEER-CAPTURE-01 F-1; DEV provider only; release = on): off = the route gate searches again
		AblationLatch ablateRouteApproachFree; // ABLATE-01 hook er_route_approach_free (ENGINEER-CAPTURE-01 F-2; DEV provider only; release = on): off = the search charges the approach ring
		AblationLatch ablateRouteLearnedCap; // ABLATE-01 hook er_route_learned_cap (ENGINEER-CAPTURE-02; DEV provider only; release = on): off = the fixed SafeRouteCallsPerTick
		AblationLatch ablatePriorityAll; // F7 CAPTURE-01 hook eng_prio_all_candidates (DEV provider only; release = on): off = the old priority pass
		AblationLatch ablateRouteRetry; // C7 slice (b) hook eng_route_retry (DEV provider only; release = on): off = no route-refusal hold
		readonly CameoLogHub decisionHub; // F7 CAPTURE-01: capture rows (observation only; null sink in release)

		const string CaptureRouteCaller = "capture_route";
		bool RouteBudgetOn => Info.SafeRouteBudget && Info.MaxExposedRouteCells >= 0 && !ablateRouteBudget.Off(player, AblationIds.EngRouteBudget);

		// ENGINEER-CAPTURE-01 F-1: the routes found in this world tick, so the gate of a visit reuses the route its ranking searched (one search per pair and tick).
		bool RouteReuseOn => Info.RouteReuse && !ablateRouteReuse.Off(player, AblationIds.EngRouteReuse);
		// PERF-UB-ENG-02: the terrain-only existence answer per (locomotor, source, target), remembered for the tick.
		readonly EngineerPathExistsMemo<Locomotor> pathExists = new();

		// ENGINEER-CAPTURE-01 F-2: the final approach carries no danger cost in the search, as in ExposedCells.
		bool RouteApproachFreeOn => Info.RouteApproachFree && !ablateRouteApproachFree.Off(player, AblationIds.EngRouteApproachFree);

		// F7 CAPTURE-01: the priority pass considers every candidate (row eng_prio_all_candidates).
		bool PriorityAllOn => Info.PriorityPassAllCandidates && !ablatePriorityAll.Off(player, AblationIds.EngPriorityAllCandidates);
		bool RouteRetryOn => Info.RouteRetryEnabled && !ablateRouteRetry.Off(player, AblationIds.EngRouteRetry);

		// ENGINEER-CAPTURE-02: the per-tick search count is the learned knob engineer.route_calls inside 1..SafeRouteCallsHardCap. The knob is resolved once per RouteCapRefreshTicks (the match-up changes
		// slowly and the table is frozen in play). The shared service remembers the caller's cap for the rest of the tick.
		const int RouteCapRefreshTicks = 250;
		bool RouteLearnedCapOn => Info.LearnedRouteCalls && !ablateRouteLearnedCap.Off(player, AblationIds.EngRouteLearnedCap);
		IBotLearnedKnobs routeKnobs;
		bool routeKnobsResolved;
		int routeCapResolvedAt = int.MinValue;
		int routeCapResolved;

		int RouteCallCap()
		{
			if (!RouteLearnedCapOn)
				return Info.SafeRouteCallsPerTick;

			var tick = world.WorldTick;
			if (routeCapResolvedAt != int.MinValue && tick - routeCapResolvedAt < RouteCapRefreshTicks)
				return routeCapResolved;

			if (!routeKnobsResolved)
			{
				routeKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				routeKnobsResolved = true;
			}

			routeCapResolvedAt = tick;
			return routeCapResolved = EngineerRouteCap.Effective(routeKnobs, Info.SafeRouteCallsPerTick, Info.SafeRouteCallsHardCap);
		}

		/// <summary>ENG-ROUTE-01: the last SafeRoute call returned null because of the budget (call cap, overrun memory or overrun), not because the route is unsafe or missing; callers that would punish a null must not.</summary>
		bool RouteRefused;

		/// <summary>ENG-ROUTE-01: SafeRoute searches abandoned at the expansion budget / refused at the per-tick call cap.</summary>
		public int RouteBudgetOverruns { get; private set; }
		public int RouteCallsDeferred { get; private set; }

		const int RouteOverrunMemoryTicks = 300;
		readonly int maximumCaptureTargetOptions;
		readonly EngineerJob[] repairJobs;
		readonly HashSet<string> capturingTypes;
		readonly HashSet<string> priorityCapturableTypes;
		readonly HashSet<string> capturableTypes;
		readonly Dictionary<Actor, Assignment> assigned = [];

		// C7 slice (b): route-refusal memo per capture target, keyed by ActorID. A replacement actor at the same cell has no memo.
		readonly Dictionary<uint, RouteRetryMemo> routeRetry = [];
		IBotLearnedKnobs routeRetryKnobs;
		bool routeRetryKnobsLooked;

		// ENG-HANDOFF (design 05 section 4.6): the hand-off memo per (target, engineer landmass), the one-provider-call-per-tick slot, and the targets the
		// in-line transport roll already offered in this tick (F5: no second offer for the same target in the same pass).
		readonly Dictionary<ReachKey, ReachMemo> reachMemo = [];
		readonly HashSet<uint> rolledForTransport = [];
		int rolledForTransportTick = -1;
		int handoffCallTick = -1;
		int reachMemoSweepTick;
		bool HandoffOn => Info.TransportHandoff;
		readonly Dictionary<Actor, int> stuckUntil = [];
		readonly IBotRequestUnitProduction[] unitBuilders;
		readonly Dictionary<string, int> missionAttempts = [];
		readonly Dictionary<string, int> missionFailStreak = [];
		readonly Dictionary<string, int> missionRetreatStreak = [];
		readonly Dictionary<string, int> dormantUntil = [];
		readonly Dictionary<string, int> dormantEpisodes = [];

		// The one escorted capture in progress: the mission waits (no attempt) until the escort holds the target area.
		sealed class EscortPlan
		{
			public BotClaimEpisode Episode;
			public Actor Target;
			public string MissionId;
			public int SinceTick;
			public int DefenceValue;
			public int InitialDefenceValue;
			public bool Committed;
		}

		EscortPlan escort;
		readonly BotClaimEpisodeCounter escortEpisodes;

		// The squad manager serves a protection request only at or above its PrepositionMinThreatValue: a request valued at
		// a few riflemen (the first flag-on match published 440-1000) is dropped in silence. Read the bar from the squad
		// managers on this player (Info-level, fixed for the match) instead of copying the number.
		int escortRequestFloor = -1;

		int EscortRequestFloor() =>
			escortRequestFloor >= 0 ? escortRequestFloor
				: escortRequestFloor = player.PlayerActor.Info.TraitInfos<SquadManagerBotModuleCAInfo>()
					.Select(i => i.PrepositionMinThreatValue).DefaultIfEmpty(0).Max();

		/// <summary>The request value, free of world state so it can be tested: the defenders' value, never below the bar
		/// the squad manager serves requests at.</summary>
		public static int EscortRequestValue(int defenceValue, int floor) => Math.Max(Math.Max(1, defenceValue), floor);

		BotPeriod captureTicks; // STAGGER-06 F1

		// ENGDROP: the caller-persisted deadlines (IssueTraitData/ResolveTraitData). Start is match start + the tier's initial delay.
		DropScheduleState dropState;
		bool dropStarted;
		DropScheduler? dropScheduler;

		/// <summary>ENGDROP: runs launched by Trigger A (opportunity) and Trigger B (regular), for the DEV summary and tests.</summary>
		public int OpportunityDrops { get; private set; }
		public int OpportunityAborts { get; private set; }

		// ENGDROP Trigger A's evidence: scouted memory only (visibility stamps + the fogged memory of enemy defences, army and anti-air).
		EngineerAreaIntel areaIntel;
		readonly List<AreaThreat> areaThreats = [];
		int areaThreatTick = -1;
		IBotRememberedDefenceProvider[] defenceProviders;
		BotCooldown dropRecheck;
		public int RegularDrops { get; private set; }

#if CAMEO_DEV_LOGGING
		// ENGDROP-LOG-01 (DEV only; observer: no RNG, no order, no world write). Scans = visits that ran Trigger A's scan, tries = targets
		// Trigger A / B actually tried this game; the summary line is cumulative, so the last one in the log is the game-end summary.
		int dropScans;
		int opportunityTries;
		int regularTries;
		int dropSummaryTick = -1;
		string dropSummaryLast = "";

		void LogDropSummary(int tick, bool force)
		{
			if (!force && dropSummaryTick >= 0 && tick - dropSummaryTick < 750)
				return;

			var line = $"A={OpportunityDrops} B={RegularDrops} aborts={OpportunityAborts} scans={dropScans} tries_A={opportunityTries} tries_B={regularTries}";
			if (line == dropSummaryLast)
				return;

			dropSummaryTick = tick;
			dropSummaryLast = line;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): ENGDROP summary {line} (tick {tick})");
		}

		// ENG-FOG-COMPETENCE-01 D0a (DEV only; observer: no RNG draw, no order, no world write, no clock). Per-game capture counters: refusals by
		// reason and caller, captures by value bucket / kind / half / owner, the first enemy-base and tech capture ticks, and engineer-ticks.
		// The summary line is cumulative (the last one in the log is the game-end summary); real capture outcomes are their own rows (eng_capture_result).
		readonly EngineerCaptureLedger captureLedger = new();
		int captureLedgerSummaryTick = -1;
		bool captureLedgerFinal;
		string captureLedgerLast = "";
		const int CaptureLedgerSummaryTicks = 3000;

		// Final summary: called by the scheduler's game-over (every registered seat) and, idempotently, by the first BotTick that sees a decided game
		// (an unscheduled bot). No engineer-time is added at the end: it stops at the last live sample, so dead time is not counted.
		void IBotGameOverFlush.FlushGameOver()
		{
			if (captureLedgerFinal)
				return;

			captureLedgerFinal = true;
#if CAMEO_DEV_LOGGING
			if (sneakMover != null)
				RecordSneak(sneakMover, sneakStarted, "terminal", "game_over");
			foreach (var (engineer, job) in assigned)
				if (job.FromSneak)
					RecordSneak(engineer, job.SneakJourneyTick, "terminal", "game_over", job.Target?.ActorID);
#endif
			LogCaptureLedger(true);
		}

		void LogCaptureLedger(bool force)
		{
			var tick = world.WorldTick; // one clock for attempts, samples and summaries
			if (!force && captureLedgerSummaryTick >= 0 && tick - captureLedgerSummaryTick < CaptureLedgerSummaryTicks)
				return;

			var line = captureLedger.Summary(tick) + " " + shadowPriority.Summary("shadow_priority");
			if (line == captureLedgerLast && !captureLedgerFinal)
				return;

			captureLedgerSummaryTick = tick;
			captureLedgerLast = line;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): eng_capture_summary {line} final={(captureLedgerFinal ? 1 : 0)}");
			foreach (var row in captureLedger.ClassRows())
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): eng_capture_class {row} tick={tick}");
		}

		// Report classes only: yard (BaseBuilding), production, refinery, tech site, other. The map half compares the target's distance to the own
		// start with the nearest enemy start (public map data; never an input).
		static EngKind KindOf(ActorInfo info) =>
			info.HasTraitInfo<BaseBuildingInfo>() ? EngKind.Yard
			: info.HasTraitInfo<ProductionInfo>() ? EngKind.Production
			: info.HasTraitInfo<RefineryInfo>() ? EngKind.Refinery
			: IsTechSiteInfo(info) ? EngKind.Tech
			: EngKind.Other;

		EngHalf HalfOfTarget(Actor target)
		{
			long own = (target.Location - player.HomeLocation).LengthSquared;
			var nearest = long.MaxValue;
			foreach (var p in world.Players)
				if (p != player && !p.NonCombatant && !p.Spectating && player.RelationshipWith(p) == PlayerRelationship.Enemy)
					nearest = Math.Min(nearest, (target.Location - p.HomeLocation).LengthSquared);

			return EngineerCaptureLedger.HalfOf(own, nearest);
		}

		void ClassifyCaptureAttempt(Assignment assignment, Actor target)
		{
			assignment.DevValue = CostOf(target);
			assignment.DevKind = KindOf(target.Info);
			assignment.DevHalf = HalfOfTarget(target);
			assignment.DevEnemyOwned = Read(target, out var owner) && owner != null && player.RelationshipWith(owner) == PlayerRelationship.Enemy;
			assignment.DevPriority = priorityCapturableTypes.Contains(target.Info.Name.ToLowerInvariant());
			assignment.DevFirstTick = world.WorldTick;
			assignment.DevClassed = true;
			captureLedger.Attempt(world.WorldTick, assignment.DevValue, assignment.DevKind, assignment.DevHalf, assignment.DevEnemyOwned);
		}

		// ENG-FOG-COMPETENCE-01 D0b-1 (DEV only; R1-R3: no ConsiderEscort, BlockedByEscort, Danger, SafeRoute, TryRoute and no RNG draw; the omniscient
		// read is a pure read passed to a pure comparison; nothing here writes a field the live pass reads). PRIORITY PASS ONLY (the random pass is a
		// separate slice: its live list is a compatibility-filtered, option-windowed, per-engineer ordering a shadow cannot reproduce without routing).
		// Compared at one named stage: the first target of the priority pass's own ordered list (after the real draw, the live filters and the real escort
		// filter, before any routing) against the first target the omniscient list would give by the same ordering key (squared distance to the base
		// centre). Ties break by actor id in the shadow (the real order is enumeration order). The eventual real outcome is its own row (eng_capture_result).
		// Work is bounded in UNITS: enumerated CaptureManager actors, counted before any filter or secondary work.
		readonly ShadowTally shadowPriority = new();
		readonly List<ShadowCand> shadowCands = new();
		readonly Dictionary<ActorInfo, bool> shadowTypeOk = new();
		int shadowEvaluations;
		const int ShadowEveryEvaluations = 8;
		const int ShadowActorCap = 2000;
		const int ShadowRowEvery = 8; // equal samples are logged one in this many; every difference is logged

		bool ShadowDue() => shadowEvaluations++ % ShadowEveryEvaluations == 0;

		bool ShadowTypeOk(ActorInfo info)
		{
			if (!shadowTypeOk.TryGetValue(info, out var ok))
			{
				ok = priorityCapturableTypes.Contains(info.Name.ToLowerInvariant());
				shadowTypeOk[info] = ok;
			}

			return ok;
		}

		bool ShadowEscortHeld(Actor a)
		{
			if (!Info.EscortDefendedCaptures || !EscortEligible(a))
				return false;

			var defence = DefenceValue(a);
			var matches = escort != null && escort.Target == a;
			return EngineerAdmissionShadow.EscortHeld(true, true, defence, matches,
				matches && EscortReady(OwnArmedValueNear(a), defence, escort.InitialDefenceValue, Info.EscortSuperiority, Info.EscortThinnedPercent));
		}

		// Plain values, no delegates and no closures.
		void ShadowPick(int shardRank, int shardSize, HashSet<WPos> claimsAhead, WPos baseCenter, Actor fogPick)
		{
			shadowCands.Clear();
			var budget = new EngineerAdmissionShadow.Budget(ShadowActorCap);
			foreach (var pair in world.ActorsWithTrait<CaptureManager>())
			{
				if (!budget.TryVisit())
				{
					shadowPriority.AddTruncated();
					return;
				}

				var a = pair.Actor;
				if (!a.IsInWorld || a.IsDead || !ShadowTypeOk(a.Info))
					continue;

				var omni = Info.CapturableRelationships.HasRelationship(player.RelationshipWith(a.Owner));
				var admitted = JudgeCore(a, out var judged) && Info.CapturableRelationships.HasRelationship(player.RelationshipWith(judged));
				if (!omni && !admitted)
					continue;

				var unseen = !a.CanBeViewedByPlayer(player);
				shadowCands.Add(new ShadowCand(a.ActorID, CaptureRules.CaptureShardTier(shardRank, shardSize, TeamBlackboard.CaptureShard(a.Location, shardSize)),
					(a.CenterPosition - baseCenter).LengthSquared, CostOf(a), omni, admitted, unseen,
					!unseen || FogEngCrateGate.RememberedAlive(player, a), unseen && FogEngCrateGate.RememberedOwner(player, a) != a.Owner,
					false, false, false, false));
			}

			var shadow = EngineerAdmissionShadow.First(shadowCands);
			var why = ShadowWhy.None;
			ShadowCand s = default;
			Actor shadowActor = null;
			if (shadow >= 0)
			{
				s = shadowCands[shadow];
				shadowActor = world.GetActorById(s.Id);
				var same = fogPick != null && fogPick.ActorID == s.Id;
				if (!same && shadowActor != null)
					s = s.WithFlags(Dormant(shadowActor), TargetFull(shadowActor), claimsAhead != null && claimsAhead.Contains(world.Map.CenterOfCell(shadowActor.Location)), ShadowEscortHeld(shadowActor));

				why = EngineerAdmissionShadow.Explain(s, same);
			}

			shadowPriority.Add(shadow >= 0, fogPick != null, why);
			var differs = shadow >= 0 ? why != ShadowWhy.None : fogPick != null;
			if (!differs && shadowPriority.Samples % ShadowRowEvery != 0)
				return;

			if (shadow < 0 && fogPick == null)
				return;

			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): eng_shadow_pick tick={world.WorldTick} pass=priority fog_id={fogPick?.ActorID ?? 0} fog_type={fogPick?.Info.Name ?? "none"} fog_value={(fogPick != null ? CostOf(fogPick) : 0)} fog_dist_cells2={(fogPick != null ? (fogPick.CenterPosition - baseCenter).LengthSquared >> 20 : -1)} fog_half={(fogPick != null ? HalfOfTarget(fogPick).ToString() : "none")} shadow_id={(shadow >= 0 ? s.Id : 0)} shadow_type={shadowActor?.Info.Name ?? "none"} shadow_value={(shadow >= 0 ? s.Value : 0)} shadow_dist_cells2={(shadow >= 0 ? s.Key >> 20 : -1)} shadow_half={(shadowActor != null ? HalfOfTarget(shadowActor).ToString() : "none")} excluded_by={(shadow >= 0 ? why : ShadowWhy.FogOnly)} candidates={shadowCands.Count}");
		}

		void RecordCaptureResult(Assignment job, bool success)
		{
			if (!job.DevClassed)
				return;

			captureLedger.Result(world.WorldTick, job.DevValue, job.DevKind, job.DevHalf, job.DevEnemyOwned, success, job.DevPriority);
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): eng_capture_result target={job.Target?.Info.Name} value={job.DevValue} kind={job.DevKind} half={job.DevHalf} enemy_owned={(job.DevEnemyOwned ? 1 : 0)} pass={job.Pass ?? "none"} success={(success ? 1 : 0)} ticks_since_first_order={world.WorldTick - job.DevFirstTick} via_transport={(job.ViaTransport ? 1 : 0)} priority={(job.DevPriority ? 1 : 0)} tick={world.WorldTick}");
		}
#endif

		DropScheduler DropTiers => dropScheduler ??= new DropScheduler(
			BotDifficultyLadder.Scale(Info.DropChancePctEasy, Info.DropChancePctHard, player, Info.DropChancePctHard),
			BotDifficultyLadder.Scale(Info.DropIntervalTicksEasy, Info.DropIntervalTicksHard, player, Info.DropIntervalTicksHard),
			BotDifficultyLadder.Scale(Info.DropInitialDelayTicksEasy, Info.DropInitialDelayTicksHard, player, Info.DropInitialDelayTicksHard));

		/// <summary>The scheduler owns transport drops; false = the legacy roll (the DEV ed_engdrop Disabled arm, or a module without the flag).</summary>
		bool UsesDropScheduler => Info.UseDropScheduler && !ablateEngDrop.Off(player, AblationIds.EngDrop);
		BotPeriod routeRecheck; // STAGGER-06 E070: call-counted F1 K=RouteRecheckTicks x0=0; frozen across a disabled gap (lastSeen), not reset on enable
		BotCooldown repairCooldown;
		int nextRepairJob;
		int housekeptTick = -1;
		CPos initialBaseCenter;

		// Telemetry (debug.log). SkippedClaimed counts evaluations that left an idle engineer alone because another
		// module holds it — each is a chance for the order pair that used to collide.
		public int CaptureOrders { get; private set; }
		public int BridgeOrders { get; private set; }
		public int BuildingRepairOrders { get; private set; }
		public int StuckStops { get; private set; }
		public int SkippedClaimed { get; private set; }

		/// <summary>Capture targets passed over because even the safest route was too exposed.</summary>
		public int UnsafeRoutes { get; private set; }

		/// <summary>Routed captures whose remaining route turned exposed and were given a fresh safe route.</summary>
		public int Reroutes { get; private set; }

		/// <summary>Routed captures pulled back to the base because no safe route remained.</summary>
		public int Pullbacks { get; private set; }

		/// <summary>Stealth targets passed over because more than StealthMaxDefenders armed enemies guard them.</summary>
		public int GuardedSkips { get; private set; }

		/// <summary>Capture attempts stood down to an outranking ally's published claim, plus denied escort plans (TC-2e).</summary>
		public int SupersededCaptures { get; private set; }

		/// <summary>A7 C5: rides the provider agreed to abort because an outranking ally claimed the capture target.</summary>
		public int SupersededRideAborts { get; private set; }

		// TC-2e (AI_ARCHITECTURE §12.17): the live capture missions' target cell centres — repair and
		// bridge jobs are not claims. A waiting escort plan counts: it already holds its target.
		public IReadOnlyList<WPos> CaptureClaimPositions
		{
			get
			{
				var positions = new List<WPos>();
				foreach (var job in assigned.Values)
					if (job.Job == EngineerJob.Capture && job.Target != null)
						positions.Add(world.Map.CenterOfCell(job.Target.Location));

				if (escort?.Target != null)
					positions.Add(world.Map.CenterOfCell(escort.Target.Location));

				return positions;
			}
		}

		// ENGINEER-CAP-10PCT (maintainer 2026-10-12): +1 per KNOWN capturable target this bot has
		// fog-fairly seen and not captured — neutral tech buildings plus priority-listed enemy
		// structures. Reported raw; the unit builder clamps it into the capturer cap. §19.5's fog
		// exception does NOT apply here: the allowance only counts honestly-visible targets.
		int capturerAllowanceTick = -1, capturerAllowanceCached;

		public int CapturerTargetAllowance
		{
			get
			{
				if (IsTraitDisabled)
					return 0;

				if (capturerAllowanceTick == world.WorldTick)
					return capturerAllowanceCached;

				capturerAllowanceTick = world.WorldTick;
				var count = 0;
				var trackBases = SneakOn && !sneakClosed;

				// PERF-UB-SHARED-LISTS-01: one list of these actors for all bots, by their rules only, in the order of World.Actors.
				// Sight, life, owner and relationship stay this bot's own live tests.
				var sites = SharedCaptureSites.Of(world);
#if CAMEO_DEV_LOGGING
				SharedCaptureSites.Parity(world, sites);
#endif
				foreach (var site in sites)
				{
					if (!site.HasCaptureManager && !(trackBases && site.SneakBase))
						continue;

					var a = site.Actor;
					if (!a.CanBeViewedByPlayer(player) || a.IsDead || !a.IsInWorld || a.Owner == player)
						continue;

					if (trackBases && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy && site.SneakBase)
						sneakBases.Add(a.Owner);

					if (a.TraitOrDefault<CaptureManager>() == null)
						continue;

					var name = a.Info.Name.ToLowerInvariant();
					var relationship = player.RelationshipWith(a.Owner);
					if (!CountsTowardCapturerAllowance(
							relationship == PlayerRelationship.Neutral,
							relationship == PlayerRelationship.Enemy && priorityCapturableTypes.Contains(name),
							capturableTypes.Count == 0 || capturableTypes.Contains(name)))
						continue;

					count++;
				}

				return capturerAllowanceCached = count;
			}
		}

		/// <summary>Pure seam: a target feeds the engineer allowance only as a neutral tech building
		/// or a priority-listed enemy structure, inside the capturable whitelist when one exists.</summary>
		public static bool CountsTowardCapturerAllowance(bool neutralOwned, bool enemyPriorityListed, bool capturableWhitelistOk)
			=> capturableWhitelistOk && (neutralOwned || enemyPriorityListed);

		// TECH-CONTEST-01 (c): tech-site scan state. techSiteInfos is built once at load from the rules, so the scan never walks the rules;
		// the candidate buffer is reused across scans (no per-scan list or LINQ).
		readonly HashSet<ActorInfo> techSiteInfos;
		readonly List<TechSiteCandidate> techSiteBuffer = new();
		int nextTechContestScanTick;

		struct TechSiteCandidate
		{
			public Actor Site;
			public TechContestRules.TechSiteState State;
			public int Tier;
			public long DistanceSq;
			public int Order;
		}

		static readonly Comparison<TechSiteCandidate> TechSiteOrder = (x, y) =>
		{
			var byTier = x.Tier.CompareTo(y.Tier);
			if (byTier != 0)
				return byTier;

			var byDistance = x.DistanceSq.CompareTo(y.DistanceSq);
			return byDistance != 0 ? byDistance : x.Order.CompareTo(y.Order);
		};

		static bool IsTechSiteInfo(ActorInfo info)
		{
			var medInfo = info.TraitInfoOrDefault<MapEditorDataInfo>();
			return TechContestRules.IsTechSitePlaced(info.HasTraitInfo<TechSiteMarkerInfo>(), info.HasTraitInfo<BuildingInfo>(),
				info.HasTraitInfo<CapturableInfo>(), info.HasTraitInfo<BuildableInfo>(), medInfo != null && medInfo.Categories.Contains("Decoration"));
		}

		public EngineerBotModule(Actor self, EngineerBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			routeRecheck = BotPeriod.F1(world.WorldTick, 0, Info.RouteRecheckTicks);
			escortEpisodes = new BotClaimEpisodeCounter(player.InternalName, nameof(EngineerBotModule),
				self.Info.TraitInfos<EngineerBotModuleInfo>().ToList().IndexOf(info));
			maximumCaptureTargetOptions = Math.Max(1, info.MaximumCaptureTargetOptions);
			decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			techSiteInfos = new HashSet<ActorInfo>(world.Map.Rules.Actors.Values.Where(IsTechSiteInfo));

			var shared = self.Info.TraitInfos<CaptureManagerBotModuleCAInfo>().FirstOrDefault();
			capturingTypes = info.CapturingActorTypes.Count > 0 || shared == null ? info.CapturingActorTypes : shared.CapturingActorTypes;
			priorityCapturableTypes = info.PriorityCapturableActorTypes.Count > 0 || shared == null ? info.PriorityCapturableActorTypes : shared.PriorityCapturableActorTypes;
			capturableTypes = info.CapturableActorTypes.Count > 0 || shared == null ? info.CapturableActorTypes : shared.CapturableActorTypes;

			var jobs = new List<EngineerJob>();

			// One owner per decision (architecture audit): when the dedicated CN bridge module is
			// enabled on this actor (cn3_bridge_repair), it owns hut repair — Engineer keeps the job
			// only as its fallback. TraitsImplementing is safe here; unitBuilders below does the same.
			if (info.RepairableHutActorTypes.Count > 0
				&& !self.TraitsImplementing<BridgeRepairBotModule>().Any(t => !t.IsTraitDisabled))
				jobs.Add(EngineerJob.RepairBridge);
			if (info.RepairableActorTypes.Count > 0)
				jobs.Add(EngineerJob.RepairBuilding);
			repairJobs = jobs.ToArray();

			unitBuilders = self.TraitsImplementing<IBotRequestUnitProduction>().ToArray();
		}

		protected override void TraitEnabled(Actor self)
		{
			if (Info.EngSneak && journey == null)
			{
				var rng = BotRng.For(player, AblationIds.EngSneak);
				journey = new SquadManagerBotModuleCA.EngineerJourney(n => rng.Next(n));
			}

			// Avoid all AIs reevaluating on the same tick (both parents do this).
			captureTicks = BotPeriod.F1(player.World.WorldTick, BotRng.For(player, nameof(EngineerBotModule)).Next(Info.MinimumCaptureDelay), Info.MinimumCaptureDelay);
			var repairDelay = BotRng.For(player, nameof(EngineerBotModule)).Next(Info.AssignRoleDelay);
			repairCooldown = new BotCooldown { Due = player.World.WorldTick + Math.Max(1, repairDelay) };

			// ENGDROP: the schedule starts once (a re-enable keeps its deadlines, like routeRecheck). No random number here:
			// Trigger B's draw happens only at a due visit.
			if (!dropStarted && Info.UseDropScheduler)
			{
				dropState = DropTiers.Start(player.World.WorldTick);
				dropStarted = true;
			}
		}

		void IBotPositionsUpdated.UpdatedBaseCenter(CPos newLocation) { initialBaseCenter = newLocation; }

		void IBotPositionsUpdated.UpdatedDefenseCenter(CPos newLocation) { }

		/// <summary>What happened to an engineer this module ordered. Free of world state so it can be tested.</summary>
		public static EngineerCheck Check(bool gone, bool idle, bool moving, bool movedSinceSample,
			int ticksSinceOrder, int ticksSinceSample, int graceTicks, int sampleTicks)
		{
			if (gone)
				return EngineerCheck.Gone;

			// A queued order reaches the unit a few ticks late: an engineer idle inside the grace is still on its way.
			if (idle)
				return ticksSinceOrder >= graceTicks ? EngineerCheck.Done : EngineerCheck.Working;

			// The AS stuck rule: moving, yet at the same spot a whole sample interval later.
			if (moving && !movedSinceSample && ticksSinceSample >= sampleTicks && ticksSinceOrder >= graceTicks)
				return EngineerCheck.Stuck;

			return EngineerCheck.Working;
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (player.WinState != WinState.Undefined)
			{
#if CAMEO_DEV_LOGGING
				// Final summary: the first tick this bot sees its game decided, after the last outcomes, forced so a capture after the last interval is counted.
				((IBotGameOverFlush)this).FlushGameOver();
#endif
				return;
			}

#if CAMEO_DEV_LOGGING
			engPhaseStart = OpenRA.Mods.CA.DevCheckClock.Now();
			engPhases.Begin(engPhaseStart, "missions");
#endif
			CheckBusyDeadline();

			if (sneakMover != null)
				MaintainSneak(bot);

			if (spyMission != null)
				MaintainInfiltration(bot);

			var visitTick = BotVisitClock.Of(bot).VisitTick;
#if CAMEO_DEV_LOGGING
			LogCaptureLedger(false);
			engPhases.Next("repair");
#endif
			if (repairCooldown.Ready(visitTick))
			{
				repairCooldown.Start(visitTick, Info.AssignRoleDelay);
				if (repairJobs.Length > 0)
				{
					Housekeep(bot);
					var job = repairJobs[nextRepairJob];
					nextRepairJob = (nextRepairJob + 1) % repairJobs.Length;
					if (job == EngineerJob.RepairBridge)
						QueueRepairBridgeOrder(bot);
					else
						QueueRepairBuildingOrder(bot);
				}
			}

#if CAMEO_DEV_LOGGING
			engPhases.Next("recheck");
#endif
			if (Info.RouteRecheckTicks > 0 && Info.MaxExposedRouteCells >= 0 && routeRecheck.TryFire(BotVisitClock.Of(bot)))
			{
				var tick = world.WorldTick;
				var leases = BotUnitLeases.Of(player);
				foreach (var (a, job) in assigned.ToList())
					if (job.Route != null && !job.ViaTransport && job.Job == EngineerJob.Capture && !IsGone(a))
						Recheck(bot, leases, a, job, tick);
			}

#if CAMEO_DEV_LOGGING
			engPhases.Next("drop");
			engDropScanTicks = 0;
			engDropTries = 0;
			BeginDropSplit();
#endif
			// ENGDROP: before the ordinary capture planning, so a drop takes its crew first (A commits before B).
			if (dropStarted && UsesDropScheduler)
				RunDropScheduler(bot, visitTick);

#if CAMEO_DEV_LOGGING
			EndDropSplit();
			engPhases.Next("capture");
#endif
			// ENGINEER-FOOT-LIST-AHEAD-01 (row engineer_foot_list_ahead_01): shortly before a capture visit is due, a judged list that would be too old then
			// is rebuilt now, so the walk has a tick of its own. The visit itself is not moved.
			FootListAhead(visitTick);

			if (captureTicks.TryFire(BotVisitClock.Of(bot)))
			{
#if CAMEO_DEV_LOGGING
				BeginCaptureSplit();
#endif
				Housekeep(bot);
#if CAMEO_DEV_LOGGING
				SetCapturePart(CapturePart.Candidates);
#endif
				QueueCaptureOrders(bot);
#if CAMEO_DEV_LOGGING
				EndCaptureSplit();
				engPhases.Next("spy");
#endif
				if (Info.SpyPolicy && Info.SharedMissionCore)
					VisitInfiltration(bot);
			}
			else if (deferredExit != null && spyMission == null && Info.SpyPolicy && Info.SharedMissionCore)
			{
				if (deferredExit.Tick + 1 == world.WorldTick)
					VisitInfiltration(bot);
				deferredExit = null;
			}
#if CAMEO_DEV_LOGGING
			EndEngineerPhases();
#endif
		}

		/// <summary>
		/// ENGDROP: one bot visit. The scheduler says which triggers are due; late visits coalesce (no catch-up draws). A due B
		/// visit consumes exactly one draw from this module's bot stream and reloads from this visit whether it succeeds, is
		/// refused or finds nothing; if A launched a run in the same visit the draw is still consumed but B does not run.
		/// </summary>
		void RunDropScheduler(IBot bot, int visitTick)
		{
			if (dropRecheck.Ready(visitTick))
			{
				dropRecheck.Start(visitTick, Info.DropRiskRecheckTicks);
#if CAMEO_DEV_LOGGING
				DropMark(DropPart.Recheck);
#endif
				RecheckDropRuns(bot);
#if CAMEO_DEV_LOGGING
				DropMark(DropPart.Rest);
#endif
			}

			var tiers = DropTiers;
			var visit = tiers.Visit(dropState, visitTick);
			dropState = visit.State;
#if CAMEO_DEV_LOGGING
			LogDropSummary(visitTick, false);
#endif
			if (!visit.ScanOpportunity && !visit.DrawRegular)
				return;

			int? roll = visit.DrawRegular ? BotRng.For(player, nameof(EngineerBotModule)).Next(100) : null;
#if CAMEO_DEV_LOGGING
			if (visit.ScanOpportunity)
				dropScans++;
#endif
			var admitted = visit.ScanOpportunity && TryScheduledDrop(bot, true);
			if (visit.TryRegular(roll, tiers.ChancePercent, admitted) && TryScheduledDrop(bot, false))
			{
				RegularDrops++;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): ENGDROP B launch #{RegularDrops} (roll {roll} < chance {tiers.ChancePercent}; A admitted this visit: {admitted}) (tick {visitTick})");
				LogDropSummary(visitTick, true);
#endif
			}
		}

		bool IsGone(Actor a) => a.IsDead || !a.IsInWorld || a.Owner != player;

		/// <summary>Renew the leases of working engineers, release finished ones, stop stuck ones. Once per tick.</summary>
		void Housekeep(IBot bot)
		{
			var tick = world.WorldTick;
			if (housekeptTick == tick)
				return;

			housekeptTick = tick;
			HousekeepEscort(tick);
			var leases = BotUnitLeases.Of(player);
			foreach (var (a, job) in assigned.ToList())
			{
				// ENG-T: a passenger is out of the world while it rides, so the normal checks would read it as gone.
				if (job.ViaTransport)
				{
					var provider = TransportProvider();
					if (provider != null && provider.TryConsumeDelivered(a, out var delivered))
					{
						// L3-E-c (E3): with the switch on, the lease is claimed before the capture order. A refused claim drops the job and issues no order:
						// TryConsumeDelivered has already handed the passenger back, so there is no ride left to retry.
						if (PartingLeaseOn && !BotUnitLeases.TryClaim(leases, a, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks))
						{
							assigned.Remove(a);
							EndMission(a, job, EngineerCheck.Working);
							continue;
						}

						job.ViaTransport = false;
						job.OrderedTick = job.SampleTick = tick;
						job.SamplePos = a.CenterPosition;
						var t = delivered ?? job.Target;
						bot.QueueOrder(new Order("CaptureActor", a, Target.FromActor(t), true));
						BotMissionLog.Write(new BotMissionRecord
						{
							Player = player, MissionId = job.MissionId, Attempt = job.Attempt, State = BotMissionAttemptState.Progressing,
							Executor = "Engineers", MissionType = "capture", TargetCell = t.Location, Units = 1
						});
						BotUnitLeases.TryClaim(leases, a, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks);
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
							Log.Write("debug", $"AI ({player.ClientIndex}): ENG transport HAND-BACK engineer {a.ActorID} delivered at {a.Location} -> capture {t.Info.Name} {t.ActorID} (tick {tick})");
#endif
						continue;
					}

					if (provider != null && provider.IsHandlingPassenger(a))
					{
						// §19.6: the run hands each passenger's lease to the provider for the ride —
						// renew ours only once it is back or free, so housekeeping isn't a refused
						// claim against the transport module on every pass.
						if (!BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))
							BotUnitLeases.TryClaim(leases, a, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks);
						continue;
					}

					// Dropped by the provider (or no provider any more): from here the normal checks decide.
					job.ViaTransport = false;
					job.OrderedTick = tick;
				}

				var moving = !IsGone(a) && a.CurrentActivity?.ChildActivity?.ActivityType == ActivityType.Move;
				var check = Check(IsGone(a), !IsGone(a) && a.IsIdle, moving, IsGone(a) || a.CenterPosition != job.SamplePos,
					tick - job.OrderedTick, tick - job.SampleTick, Info.OrderGraceTicks, Info.AssignRoleDelay);

				switch (check)
				{
					case EngineerCheck.Gone:
						assigned.Remove(a);

						// WIRE-FIX-01 A9: a unit that left the world alive (cargo) keeps its lease under the lifecycle rows; the job record is gone, so the lease goes too.
						// Ends only a lease this module still holds: one handed to a transport for the ride is another owner's and is left alone.
						BotMissionLease.EndHeld(leases, a, LeaseOwner);
						EndMission(a, job, check);
						break;
					case EngineerCheck.Done:
						assigned.Remove(a);
						BotMissionLease.EndHeld(leases, a, LeaseOwner);
						EndMission(a, job, check);
						break;
					case EngineerCheck.Stuck:
						assigned.Remove(a);
						EndMission(a, job, check);
						stuckUntil[a] = tick + Info.StuckRetryTicks;
						StuckStops++;

						// Order before release: a Stop issued while the lease is still held reads as the
						// claim's own last act at the order gate; releasing first would leave the Stop
						// unattributed and the next module's order counted crossed (GC-1 StandDownWalkers).
						if (PartingLeaseOn)
							PartOrder(bot, leases, a, new Order("Stop", a, false), PurposeOf(job.Job));
						else if (BotMissionLease.PartingHelperOn(leases))
							BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, a, LeaseOwner, new Order("Stop", a, false), null);
						else
						{
							bot.QueueOrder(new Order("Stop", a, false));
							BotMissionLease.EndHeld(leases, a, LeaseOwner);
						}
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
							Log.Write("debug", $"AI ({player.ClientIndex}): ENG stuck {a.Info.Name} {a.ActorID} on {job.Job}, stopped and released (tick {tick})");
#endif
						break;
					default:
						if (!BotUnitLeases.TryClaim(leases, a, LeaseOwner, PurposeOf(job.Job), Info.LeaseTicks) && PartingLeaseOn)
						{
							// L3-E fix B: another owner took the unit (a preempt). The job is dead: drop it. No order, no release.
							assigned.Remove(a);
							EndMission(a, job, EngineerCheck.Working);
							break;
						}
						if (tick - job.SampleTick >= Info.AssignRoleDelay)
						{
							job.SampleTick = tick;
							job.SamplePos = a.CenterPosition;
						}

						break;
				}
			}

			foreach (var a in stuckUntil.Where(kv => kv.Value <= tick || IsGone(kv.Key)).Select(kv => kv.Key).ToList())
				stuckUntil.Remove(a);
		}

		// UBA-SPEC-01 L3-E fix A: the parting order is queued first (the lease is still ours at the order gate), then the
		// owner's lease is renewed to the parting length, so it expires by itself. A refused renewal means another owner holds the
		// unit, and the release is then a no-op for us.
		void PartOrder(IBot bot, IBotUnitLeases leases, Actor a, Order order, BotLeasePurpose purpose)
		{
			BotMissionLease.OrderThenPart(bot.QueueOrder, leases, a, LeaseOwner, order, purpose, Info.PartingLeaseTicks);
		}

		bool PartingLeaseOn => Info.PartingLease;

		/// <summary>Re-scores the remaining route of a walking engineer. Returns true when the attempt ended (pull back).</summary>
		bool Recheck(IBot bot, IBotUnitLeases leases, Actor a, Assignment job, int tick)
		{
			var target = job.Target;
			if (target == null || job.Job != EngineerJob.Capture || (job.FromSneak && !target.CanBeViewedByPlayer(player)) || !Read(target, out _))
				return false;

			if (job.FromSneak)
			{
				var lethal = SneakKnownLethal(target.Location);
#if CAMEO_DEV_LOGGING
				if (lethal != null && ObserveSneakGate(a, target, job.Route, NearestRouteCell(job.Route, a.Location),
					target.Location, ExposedLimitNow(), lethal, "recheck"))
#else
				if (lethal != null && SneakRouteAccepts(job.Route, NearestRouteCell(job.Route, a.Location), target.Location,
					Info.ApproachCells, ExposedLimitNow(), sneakManager.EngineerSneakExposure, lethal))
#endif
					return false;

				return PullBackCapture(bot, leases, a, job, "sneak_route_exposed");
			}

			var remaining = RemainingExposure(job.Route, a.Location, target.Location, Info.ApproachCells, c => Danger(a, c));
			if (remaining <= ExposedLimitNow())
				return false;

			var fresh = SafeRoute(a, target, "recheck");
			if (fresh == null && RouteRefused)
				return false; // a budget refusal is not "exposed": keep the route and re-check at the next interval
			if (fresh != null && ExposedCells(fresh.Select(c => (c, Danger(a, c))), target.Location, Info.ApproachCells) <= ExposedLimitNow())
			{
				if (PartingLeaseOn && !BotUnitLeases.TryClaim(leases, a, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks))
					return false; // L3-E fix B: a refused claim issues no reroute; Housekeep drops the job at its next pass.

				var waypoints = Waypoints(fresh, Info.RouteWaypointSpacing, Info.ApproachCells, target.Location);
				for (var i = 0; i < waypoints.Count; i++)
					bot.QueueOrder(new Order("Move", a, Target.FromCell(world, waypoints[i]), i > 0));

				bot.QueueOrder(new Order("CaptureActor", a, Target.FromActor(target), waypoints.Count > 0));
				job.Route = fresh;
				job.OrderedTick = job.SampleTick = tick;
				job.SamplePos = a.CenterPosition;
				Reroutes++;
				BotUnitLeases.TryClaim(leases, a, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks);
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): ENG reroute {a.Info.Name} {a.ActorID} -> {target.Info.Name} {target.ActorID}: {remaining} exposed cells ahead > {ExposedLimitNow()} (tick {tick}; reroutes {Reroutes}, pullbacks {Pullbacks})");
#endif
				return false;
			}

			return PullBackCapture(bot, leases, a, job, "route_exposed", remaining);
		}

		bool PullBackCapture(IBot bot, IBotUnitLeases leases, Actor a, Assignment job, string reason, int remaining = 0)
		{
			assigned.Remove(a);
			PartCaptureHome(bot, leases, a);
			EndMission(a, job, EngineerCheck.Working, true);
			Pullbacks++;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): ENG pullback {a.Info.Name} {a.ActorID} from {job.Target.Info.Name} {job.Target.ActorID}: {remaining} exposed cells ahead, {reason} (tick {world.WorldTick}; reroutes {Reroutes}, pullbacks {Pullbacks})");
#endif
			return true;
		}

		void PartCaptureHome(IBot bot, IBotUnitLeases leases, Actor mover)
		{
			var move = new Order("Move", mover, Target.FromCell(world, initialBaseCenter), false);
			if (PartingLeaseOn)
				PartOrder(bot, leases, mover, move, BotLeasePurpose.Capture);
			else if (BotMissionLease.PartingHelperOn(leases))
				BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, mover, LeaseOwner, move, null);
			else
			{
				bot.QueueOrder(move);
				BotMissionLease.EndHeld(leases, mover, LeaseOwner);
			}
		}

		/// <summary>Exposed cells still AHEAD of the engineer: the route cells after the one nearest its cell, outside the
		/// approach of the target. Free of world state so it can be tested.</summary>
		public static int RemainingExposure(IReadOnlyList<CPos> route, CPos engineerCell, CPos target, int approachCells, Func<CPos, int> danger)
		{
			if (route == null || route.Count == 0)
				return 0;

			var count = 0;
			for (var i = NearestRouteCell(route, engineerCell) + 1; i < route.Count; i++)
				if ((route[i] - target).LengthSquared > approachCells * approachCells && danger(route[i]) > 0)
					count++;

			return count;
		}

		static int NearestRouteCell(IReadOnlyList<CPos> route, CPos engineerCell)
		{
			var at = 0;
			for (var i = 1; i < route.Count; i++)
				if ((route[i] - engineerCell).LengthSquared < (route[at] - engineerCell).LengthSquared)
					at = i;

			return at;
		}

		/// <summary>The stealth gate, free of world state so it can be tested: guarded when more than `max` defenders (-1 = off).</summary>
		public static bool StealthGuarded(int defenders, int max) => max >= 0 && defenders > max;

		/// <summary>RankTargetsBySafety's score (higher is better), free of world state so it can be tested: value per cell
		/// of effective cost, each exposed cell costing `exposureWeight` cells of walking.</summary>
		public static double RankScore(int value, int distanceCells, int exposedCells, int exposureWeight) =>
			(double)Math.Max(0, value) / (1 + Math.Max(0, distanceCells) + (long)Math.Max(0, exposureWeight) * Math.Max(0, exposedCells));

		// FOG-ENGCRATE-01: generic-bot capture and bridge-hut scans read the fog. Off = the Check*ForVisibility flags, as before.
		bool FogOn => Info.FogEngCrate && !ablateFogEngCrate.Off(player, AblationIds.FogEngCrate);
		// FOG-REMEMBER-01: the frozen-record reads (Read, CanCapture) need FogOn and their own switch; Judge keeps the FOG-ENGCRATE admission while only FogOn is on.
		bool RememberOn => FogOn && Info.FogRemember && !ablateFogRemember.Off(player, AblationIds.FogRemember);
		// FOG-REMEMBER-01: one judgment reads the world once per actor. Read: alive, and the owner the bot judges it by. A seen actor is read
		// live; an unseen one only through its frozen record (no record = not alive, fail closed). No fog (row off) = the live reads, as before.
		bool Read(Actor a, out OpenRA.Player owner)
		{
			if (RememberOn && !a.CanBeViewedByPlayer(player))
			{
				owner = FogEngCrateGate.RememberedOwner(player, a);
				return FogEngCrateGate.RememberedAlive(player, a);
			}

			owner = a.Owner;
			return !a.IsDead && a.IsInWorld;
		}

		// Scan admission (the old capture-filter gate) in one call: with the fog row on it is Read; with only the Check*ForVisibility flag a seen
		// actor is also required. Cheap static pre-filters belong in the caller, before this call.
		bool Judge(Actor a, out OpenRA.Player owner)
		{
			var judged = JudgeCore(a, out owner);
#if CAMEO_DEV_LOGGING
			if (!judged && FogOn && !a.CanBeViewedByPlayer(player))
				captureLedger.Refuse(EngRefusal.NoRecord, 3, a.ActorID);
#endif
			return judged;
		}

		// The admission itself, free of any counter: the D0b shadow calls this so it never inflates the refusal ledger.
		bool JudgeCore(Actor a, out OpenRA.Player owner)
		{
			if (!FogOn && Info.CheckCaptureTargetsForVisibility && !a.CanBeViewedByPlayer(player))
			{
				owner = null;
				return false;
			}

			if (FogOn && !RememberOn && !FogEngCrateGate.Admits(player, a))
			{
				owner = null;
				return false;
			}

			return Read(a, out owner);
		}

		// FOG-REMEMBER-01 (Sol FIX): capture eligibility of a candidate. CaptureManager.CanTarget(CaptureManager) reads the LIVE owner through the
		// target, so an unseen (remembered) target is judged by its frozen record instead: CanTarget(FrozenActor, ...). Seen, or row off = the live check.
		bool CanCapture(CaptureManager captor, Actor target, CaptureManager targetCapture)
		{
#if CAMEO_DEV_LOGGING
			using var eligibilityTime = TimeCapture(CapturePart.Eligibility);
#endif
			if (RememberOn && !target.CanBeViewedByPlayer(player))
			{
				var frozen = player.FrozenActorLayer?.FromID(target.ActorID);
				return frozen != null && (captor.CanTarget(frozen, false) || captor.CanTarget(frozen, true));
			}

			return captor.CanTarget(targetCapture);
		}

		// ENG-CAPTURE-PERF-01: the same count from the per-tick list; row off = the world scan per target.
		int GuardingEnemies(Actor capturer, Actor target) =>
			DangerIndexOn
				? DangerIndexNow().CountIn(target.CenterPosition, Info.EnemyAvoidanceRadius.Length, (player, capturer), GuardCounts)
				: world.FindActorsInCircle(target.CenterPosition, Info.EnemyAvoidanceRadius)
					.Count(u => u.Info.HasTraitInfo<AttackBaseInfo>() && Judge(u, out var judged)
						&& !SquadManagerBotModuleCA.DisguiseFools(u, player.PlayerActor)
						&& player.RelationshipWith(judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(u));

		readonly List<(Actor Target, double Score, int Ordinal)> safetyRanks = new();

		internal static List<T> RankBySafety<T>(List<(T Target, double Score, int Ordinal)> ranks, int tries)
		{
			ranks.Sort(static (left, right) =>
			{
				var byScore = right.Score.CompareTo(left.Score);
				return byScore != 0 ? byScore : left.Ordinal.CompareTo(right.Ordinal);
			});

			var count = Math.Min(tries, ranks.Count);
			var ranked = new List<T>(count);
			for (var i = 0; i < count; i++)
				ranked.Add(ranks[i].Target);

			return ranked;
		}

		/// <summary>Orders the try-candidates by RankScore over the nearest CaptureTargetTries x 2 (the rest are dropped).</summary>
		List<Actor> RankBySafety(Actor capturer, IEnumerable<Actor> candidates)
		{
#if CAMEO_DEV_LOGGING
			using var captureSpan = TimeCapture(CapturePart.Rank);
#endif
			var tries = Math.Max(1, Info.CaptureTargetTries);
			try
			{
				foreach (var target in candidates.OrderBy(t => (t.CenterPosition - capturer.CenterPosition).LengthSquared).Take(tries * 2))
				{
					var route = SafeRoute(capturer, target, "rank");
					var exposed = route == null ? int.MaxValue / 2 :
						ExposedCells(route.Select(c => (c, Danger(capturer, c))), target.Location, Info.ApproachCells);
					var score = RankScore(target.GetSellValue(), (target.Location - capturer.Location).Length, exposed, Info.ExposureWeight);
					safetyRanks.Add((target, score, safetyRanks.Count));
				}

				return RankBySafety(safetyRanks, tries);
			}
			finally
			{
				safetyRanks.Clear();
				if (safetyRanks.Capacity > BotActorBuckets.RetainCapacity)
					safetyRanks.Capacity = 0;
			}
		}

		/// <summary>FB2: how many capturers the safe-target count justifies (Frans
		/// DemandTargetsPerCapturer / MaximumDemandCapturers). Static for tests.</summary>
		public static int DemandCapturersDesired(int safeTargets, int maximum, int targetsPerCapturer) =>
			Math.Min(Math.Max(0, maximum), Math.Max(0, safeTargets) / Math.Max(1, targetsPerCapturer));

		// FB2 (Frans SpecOps, DESIGN §19.5 omniscient-owner exemption applies to the same scans the
		// assign path already runs): count the safe capturable targets across EVERY capturable owner —
		// the assign path picks one random owner because one attempt needs one target, but demand is a
		// production question and must see the whole opportunity set deterministically. "Safe" reuses
		// the assign path's own gates (full / dormant / escort-blocked); route and guard checks still
		// apply when a real engineer is dispatched.
		void DemandCapturers(IBot bot, int liveCapturers)
		{
#if CAMEO_DEV_LOGGING
			using var captureSpan = TimeCapture(CapturePart.Demand);
#endif
			// R16-12/13: the demand compares live PLUS pending (queued, reserved, emitted or still waiting) with what the targets justify, so an engineer already on its way
			// is never asked for twice (the old test asked per type and per builder, and its pending count was the intent store alone).
			var pending = PendingCapturers(bot);
			if (liveCapturers + pending >= Math.Max(0, Info.MaximumDemandCapturers))
				return;

			var sneaking = SneakOn;
			var targets = world.Actors.Where(a => (sneaking ? a.Info.HasTraitInfo<CaptureManagerInfo>() : a.TraitOrDefault<CaptureManager>() != null)
				&& Judge(a, out var judged)
				&& Info.CapturableRelationships.HasRelationship(player.RelationshipWith(judged)));
			if (capturableTypes.Count > 0)
				targets = targets.Where(t => capturableTypes.Contains(t.Info.Name.ToLowerInvariant()));

			var safeTargets = targets.Count(t => !TargetFull(t) && !Dormant(t) && !BlockedByEscort(t));
			if (SneakOpportunity)
				safeTargets = Math.Max(safeTargets, Math.Max(1, Info.DemandTargetsPerCapturer));
			if (CapturerNeeded(liveCapturers, pending, DemandCapturersDesired(safeTargets, Info.MaximumDemandCapturers, Info.DemandTargetsPerCapturer)))
				RequestCapturer(bot);
		}

		/// <summary>R16-12/13: another capturer is requested only while the live ones plus those already pending stay below the desired count. Static for tests.</summary>
		public static bool CapturerNeeded(int live, int pending, int desired) => Math.Max(0, live) + Math.Max(0, pending) < desired;

		/// <summary>
		/// R16-13: capturers asked for and not yet alive, each order once: requests still WAITING at an ENABLED builder (a disabled builder never serves its requests, so they
		/// do not count) plus the production census in flight (queued, reserved or emitted and not yet visible in a queue). With a census the intent side counts waiting
		/// requests only, so an emitted request that BuildIntentTracking=ON keeps in the store is not counted twice; without a census the whole store is the only evidence.
		/// </summary>
		int PendingCapturers(IBot bot)
		{
#if CAMEO_DEV_LOGGING
			using var captureSpan = TimeCapture(CapturePart.Demand);
#endif
			var census = player.PlayerActor.TraitOrDefault<IBotProductionCensus>();
			var pending = 0;
			foreach (var name in capturingTypes)
			{
				foreach (var builder in unitBuilders)
					if (UnitBuilderPick.Enabled(builder))
						pending += census != null && builder is UnitBuilderBotModuleCA unitBuilder ? unitBuilder.WaitingRequestCount(name) : builder.RequestedProductionCount(bot, name);

				pending += census?.InFlight(name) ?? 0;
			}

			return pending;
		}

		// ScoutBotModule.RequestScout's contract with the R16-12 proof: ordinal-sorted names, skip a type no queue of this faction can build, and hand the request to the first
		// enabled builder that serves it.
		void RequestCapturer(IBot bot)
		{
			foreach (var name in capturingTypes.OrderBy(n => n, StringComparer.Ordinal))
			{
				// Unloaded ContentPacks leave their actor names out of Rules.Actors; TryGetValue is load-bearing.
				if (!world.Map.Rules.Actors.TryGetValue(name, out var actorInfo))
					continue;
				if (actorInfo?.TraitInfoOrDefault<BuildableInfo>() is not { } buildable)
					continue;
				if (!buildable.Queue.Any(q => OpenRA.Mods.CA.AIUtils.FindQueues(player, q).Any(pq => pq.BuildableItems().Any(b => b.Name == name))))
					continue;

				var builder = UnitBuilderPick.First(unitBuilders, actorInfo);
				if (builder == null)
					continue;

				builder.RequestUnitProduction(bot, name);
				return;
			}
		}

		static BotLeasePurpose PurposeOf(EngineerJob job) => job == EngineerJob.Capture ? BotLeasePurpose.Capture : BotLeasePurpose.Engineer;

		/// <summary>An engineer this module may order now: ours, idle, not already on a job, not benched, not held by another module.</summary>
		bool Available(Actor a, IBotUnitLeases leases, bool allowFlyIdle)
		{
			if (a == sneakMover || IsGone(a) || assigned.ContainsKey(a) || stuckUntil.ContainsKey(a) || spyMission?.Mover == a)
				return false;

			if (!(a.IsIdle || (allowFlyIdle && a.CurrentActivity is FlyIdle)))
				return false;

			if (BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))
			{
				SkippedClaimed++;
				return false;
			}

			return true;
		}

		bool Assign(IBot bot, IBotUnitLeases leases, Actor engineer, EngineerJob job, Order order, Actor target,
			IReadOnlyList<CPos> waypoints = null, List<CPos> route = null, bool fromSneak = false)
		{
#if CAMEO_DEV_LOGGING
			using var captureSpan = TimeCapture(CapturePart.Assign);
#endif
			if (!(job == EngineerJob.Capture && MissionCoreOn(leases) && !Info.SpyPolicy
				? BeginSharedMission(leases, engineer, BotLeasePurpose.Capture)
				: BotUnitLeases.TryClaim(leases, engineer, LeaseOwner, PurposeOf(job), Info.LeaseTicks)))
			{
#if CAMEO_DEV_LOGGING
				if (job == EngineerJob.Capture)
					captureLedger.Refuse(EngRefusal.AssignFailed, 3, target.ActorID);
#endif
				return false;
			}

			var tick = world.WorldTick;
			var assignment = new Assignment
			{
				Job = job, OrderedTick = tick, SampleTick = tick, SamplePos = engineer.CenterPosition, Target = target, Route = route, FromSneak = fromSneak
			};
#if CAMEO_DEV_LOGGING
			if (fromSneak)
				assignment.SneakJourneyTick = sneakStarted;
#endif
			assigned[engineer] = assignment;
			if (waypoints != null && waypoints.Count > 0)
			{
				// Walk the safe route: the first leg replaces whatever the engineer was doing, the rest queue behind it,
				// and the capture order (queued) follows the last waypoint.
				for (var i = 0; i < waypoints.Count; i++)
					bot.QueueOrder(new Order("Move", engineer, Target.FromCell(world, waypoints[i]), i > 0));
			}

			bot.QueueOrder(order);
			if (job == EngineerJob.Capture)
			{
				StartMission(assignment, engineer);
				if (escort != null && escort.Target == target)
					escort.Committed = true;
			}

			switch (job)
			{
				case EngineerJob.Capture: CaptureOrders++; break;
				case EngineerJob.RepairBridge: BridgeOrders++; break;
				default: BuildingRepairOrders++; break;
			}

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): ENG {job} {engineer.Info.Name} {engineer.ActorID} -> {target.Info.Name} {target.ActorID} (tick {tick}; captures {CaptureOrders}, bridges {BridgeOrders}, repairs {BuildingRepairOrders}, stuck {StuckStops}, skipped-claimed {SkippedClaimed})");
#endif
			return true;
		}

		void QueueCaptureOrders(IBot bot)
		{
			if (capturingTypes.Count == 0)
				return;

			var leases = BotUnitLeases.Of(player);

			// TC-2e (AI_ARCHITECTURE §12.17): the cells outranking allied bots already claim, off the team
			// blackboard — one read per evaluation. Flag off or 1v1 leaves null and every gate below is the
			// no-op it is today.
			var claimsAhead = CaptureClaimsAhead();

			bool ClaimedByOutrankingAlly(Actor target) => this.ClaimedByOutrankingAlly(target, claimsAhead);

			// BF-2 (AI_ARCHITECTURE §12.26): the deterministic shard tier — in-shard targets sort
			// first, out-of-shard stays eligible after them. Size 1 makes every tier 0, the no-op.
			var shardSize = 1;
			var shardRank = 0;
			if (Info.PreferShardCaptureTargets && !ablateTeamCaptureShard.Off(player, AblationIds.TeamCaptureShard))
				(shardRank, shardSize) = TeamBlackboard.ClaimRank(player);

			int ShardTier(Actor target) =>
				CaptureRules.CaptureShardTier(shardRank, shardSize, TeamBlackboard.CaptureShard(target.Location, shardSize));

			if (claimsAhead != null && claimsAhead.Count > 0)
			{
				// Stand down an in-flight capture whose target an outranking ally now claims — the same
				// release path as a finished job (unassigned, mission ended, lease out) plus a Stop.
				foreach (var (a, job) in assigned.ToList())
				{
					if (!CaptureRules.SupersedesCapture(job.Job == EngineerJob.Capture, job.Target != null, () => ClaimedByOutrankingAlly(job.Target)))
						continue;

					// A7 C5: a job that still rides with the transport provider is the provider's to end (CaptureRules.SupersedeStepFor).
					var rideProvider = job.ViaTransport ? TransportProvider() : null;
					var step = CaptureRules.SupersedeStepFor(job.ViaTransport, rideProvider != null, job.RunId != null, job.AbortRequested);
					if (step != CaptureRules.SupersedeStep.StandDown)
					{
						if (step == CaptureRules.SupersedeStep.AbortRide)
						{
							job.AbortRequested = true;

							// The call is outside the DEV block: both builds make the same call (DecisionLogParityTest).
							if (rideProvider.RequestAbort(bot, job.RunId, a, "superseded"))
								SupersededRideAborts++;
#if CAMEO_DEV_LOGGING
							if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
								Log.Write("debug", $"AI ({player.ClientIndex}): ENG capture superseded on a ride: run {job.RunId} engineer {a.ActorID}, ride aborts honoured {SupersededRideAborts} (tick {world.WorldTick})");
#endif
						}

						continue;
					}

					assigned.Remove(a);
					EndMission(a, job, EngineerCheck.Working, superseded: true);
					SupersededCaptures++;

					// Order before release (same shape as the Stuck path above).
					if (PartingLeaseOn)
						PartOrder(bot, leases, a, new Order("Stop", a, false), PurposeOf(job.Job));
					else if (BotMissionLease.PartingHelperOn(leases))
						BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, a, LeaseOwner, new Order("Stop", a, false), null);
					else
					{
						bot.QueueOrder(new Order("Stop", a, false));
						BotMissionLease.EndHeld(leases, a, LeaseOwner);
					}
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): ENG capture superseded {a.Info.Name} {a.ActorID} -> {job.Target.Info.Name} {job.Target.ActorID} (tick {world.WorldTick}; superseded {SupersededCaptures})");
#endif
				}

				// The waiting escort plan is the same claim without a walking engineer — deny it too.
				// (A committed plan is ended by the stand-down above through its MissionId.)
				if (escort != null && CaptureRules.SupersedesCapture(true, escort.Target != null, () => ClaimedByOutrankingAlly(escort.Target)))
				{
					BotMissionLog.Write(new BotMissionRecord
					{
						Player = player, MissionId = escort.MissionId, Event = BotMissionEvent.Denied, Reason = BotMissionReasons.Superseded,
						Executor = "Engineers", MissionType = "capture", TargetCell = escort.Target.Location, Value = escort.DefenceValue
					});
					SupersededCaptures++;
					escort = null;
				}
			}

			var capturers = world.ActorsHavingTrait<Captures>()
				.Where(a => a.Owner == player && capturingTypes.Contains(a.Info.Name.ToLowerInvariant()))
				.Select(a => new TraitPair<CaptureManager>(a, a.TraitOrDefault<CaptureManager>()))
				.Where(tp => tp.Trait != null)
				.ToList();
			var liveCapturers = capturers.Count;
#if CAMEO_DEV_LOGGING
			captureLedger.SampleEngineers(world.WorldTick, liveCapturers);
#endif
			capturers = capturers.Where(tp => Available(tp.Actor, leases, false)).ToList();

			// FB2: safe targets justify building a specialist even when none is available — without
			// this, the first capturer only ever appears by unit-mix luck (the enumeration above is
			// the module's own-units scan; the demand count includes assigned and riding engineers).
			if (Info.UseDemandCapturers && !ablateDemandCapturers.Off(player, AblationIds.DemandCapturers))
				DemandCapturers(bot, liveCapturers);

			RetryBusyPlan(bot, leases, capturers, claimsAhead);
			if (capturers.Count == 0)
				return;

			var next = 0;
			var baseCenter = world.Map.CenterOfCell(initialBaseCenter);

			if (CaptureRules.UsesPriorityPass(BotRng.For(player, nameof(EngineerBotModule)).Next(100), Info.PriorityCaptureChance))
			{
				var priorityTargets = world.Actors.Where(a =>
					priorityCapturableTypes.Contains(a.Info.Name.ToLowerInvariant()) && Judge(a, out var judged)
						&& Info.CapturableRelationships.HasRelationship(player.RelationshipWith(judged)));

				// DESIGN §19.5: the engineer owner's fog exception.

				var candidates = priorityTargets.Where(t => !TargetFull(t) && !Dormant(t) && !ClaimedByOutrankingAlly(t)).OrderBy(ShardTier).ThenBy(a => (a.CenterPosition - baseCenter).LengthSquared).ToList();
				ConsiderEscort(candidates);
				var ordered = candidates.Where(t => !BlockedByEscort(t)).ToList();
#if CAMEO_DEV_LOGGING
				if (ShadowDue())
					ShadowPick(shardRank, shardSize, claimsAhead, baseCenter, ordered.Count > 0 ? ordered[0] : null);
#endif

				// As the CA parent: each attempt uses up a target; a capturer is used up only when it is sent.
				var attempts = PriorityAllOn ? 0 : Math.Min(capturers.Count, ordered.Count);
				if (PriorityAllOn)
					next = PriorityAllCandidates(bot, leases, capturers, ordered, next);
				for (var i = 0; i < attempts && next < capturers.Count; i++)
				{
					var capturer = capturers[next];
					var target = ordered[i];
					var captureManager = target.TraitOrDefault<CaptureManager>();
					if (captureManager != null && CanCapture(capturer.Trait, target, captureManager) && TryRoute(capturer.Actor, target, out var waypoints, out var fullRoute)
						&& Assign(bot, leases, capturer.Actor, EngineerJob.Capture, new Order("CaptureActor", capturer.Actor, Target.FromActor(target), true), target, waypoints, fullRoute))
						next++;
				}

				if (next >= capturers.Count)
					return;
			}

			// TECH-CONTEST-01 S4b-1 (DESIGN_03, USER ruling 12-09 via the Leader: placed-capturable basis): the engineer leg of the tech contest.
			int TechContestEngineers(IBot bot, IBotUnitLeases leases, List<TraitPair<CaptureManager>> engineers, int first)
			{
				// Only capture-capable actors are visited, and only those whose type is a tech site (set built at load). The buffer is reused.
				techSiteBuffer.Clear();
				foreach (var pair in world.ActorsWithTrait<CaptureManager>())
				{
					var a = pair.Actor;
					if (!techSiteInfos.Contains(a.Info) || !Judge(a, out var owner) || owner == null)
						continue;

					var relationship = player.RelationshipWith(owner);
					var candidate = TechContestRules.IsTechCandidate(true, owner == player, Info.CapturableRelationships.HasRelationship(relationship));
					if (!candidate || TargetFull(a) || Dormant(a) || ClaimedByOutrankingAlly(a))
						continue;

					var state = relationship == PlayerRelationship.Enemy ? TechContestRules.TechSiteState.EnemyHeld : TechContestRules.TechSiteState.Neutral;
					techSiteBuffer.Add(new TechSiteCandidate
					{
						Site = a,
						State = state,
						Tier = ShardTier(a),
						DistanceSq = (a.CenterPosition - baseCenter).LengthSquared,
						Order = techSiteBuffer.Count,
					});
				}

				techSiteBuffer.Sort(TechSiteOrder);
				var index = first;
				var techRetries = 0; // ENG-HANDOFF: one due route retry per pass, as in the other two passes
				for (var i = 0; i < techSiteBuffer.Count && i < Info.MaximumCaptureTargetOptions; i++)
				{
					if (index >= engineers.Count)
						break;

					var (site, state) = (techSiteBuffer[i].Site, techSiteBuffer[i].State);
					var engineer = engineers[index];
					var captureManager = site.TraitOrDefault<CaptureManager>();
					if (captureManager == null || !CanCapture(engineer.Trait, site, captureManager))
					{
						RecordCapture(world.WorldTick, "tech_contest", "skipped", "cannot_capture", site);
						continue;
					}

					// ENG-HANDOFF (design 05 section 4.6.2): the tech-contest pass honours the route-retry wait like the other two passes. A held site whose
					// transport stamps moved may still be handed off (a transport arrived); it is never route-tested inside its wait.
					if (HandoffOn && RouteRetryHeld(site, ref techRetries))
					{
						if (TechContestRules.WantsEngineer(state) && TryHandoffWhileHeld(bot, leases, engineer.Actor, site, "tech_contest"))
							index++;

						continue;
					}

					RecordCapture(world.WorldTick, "tech_contest", "requested", state.ToString(), site);
					var reachable = TryRoute(engineer.Actor, site, out var waypoints, out var fullRoute);
					if (HandoffOn)
					{
						if (reachable)
							NoteRouteAccepted(site);
						else
							NoteRouteRefused(site);
					}

					var sendEngineer = state == TechContestRules.TechSiteState.Neutral
						? reachable
						: TechContestRules.PlanEnemyHeld(state, reachable).SendEngineer;
					if (!sendEngineer)
					{
						// ENG-HANDOFF (F4): only a site whose plan wants an engineer is offered to the transport; a "no_send" site never is.
						if (!reachable && TechContestRules.WantsEngineer(state) && TryHandoff(bot, leases, engineer.Actor, site, "tech_contest"))
						{
							index++;
							continue;
						}

						RecordCapture(world.WorldTick, "tech_contest", "skipped", reachable ? "no_send" : "unreachable", site);
#if CAMEO_DEV_LOGGING
						if (!reachable) RecordCapture(world.WorldTick, "tech_contest", "route_cause", routeCauseDev, site);
#endif
						continue;
					}

					if (Assign(bot, leases, engineer.Actor, EngineerJob.Capture, new Order("CaptureActor", engineer.Actor, Target.FromActor(site), true), site, waypoints, fullRoute))
					{
						TagCapturePass(engineer.Actor, "tech_contest", true);
						RecordCapture(world.WorldTick, "tech_contest", "sent", state.ToString(), site);
						index++;
					}
				}

				return index;
			}

			if (Info.TechContestRecapture && next < capturers.Count && TechContestRules.ScanDue(world.WorldTick, nextTechContestScanTick))
			{
				nextTechContestScanTick = TechContestRules.NextScanTick(world.WorldTick, BotRng.For(player, nameof(EngineerBotModule)).Next(TechContestRules.ScanJitterTicks));
				next = TechContestEngineers(bot, leases, capturers, next);
				if (next >= capturers.Count)
					return;
			}

			// Priority capture and the tech contest keep first refusal. Only one idle reserve can leave.
			if (sneakMover == null && SneakOpportunity && world.WorldTick >= sneakRetry)
			{
				for (var i = next; i < capturers.Count; i++)
				{
					var candidate = capturers[i];
					if (leases == null || leases.LeaseOf(candidate.Actor) != null || candidate.Actor.TraitOrDefault<Mobile>() == null)
						continue;

					if (SightedObjective(candidate, claimsAhead) == null && LaunchSneak(bot, leases, candidate))
						capturers.RemoveAt(i);

					break;
				}

				if (next >= capturers.Count)
					return;
			}

			var randPlayers = world.Players.Where(p => !p.Spectating
				&& Info.CapturableRelationships.HasRelationship(player.RelationshipWith(p))).ToList();
			if (randPlayers.Count == 0)
				return;

			var randPlayer = randPlayers.Random(BotRng.For(player, nameof(EngineerBotModule)));
			var remaining = capturers.Skip(next).ToList();

			// PERF-EXP-ENG-01: the cheap static test first (the actor type has a CaptureManager); the survivors below require one anyway, so the result is unchanged.
			var options = world.Actors.Where(a => (!Info.PerfCapturePrefilter || a.Info.HasTraitInfo<CaptureManagerInfo>()) && Judge(a, out var judged) && judged == randPlayer);

			// ENGINEER-FOOT-CAPTURE-COST-01 (row engineer_foot_capture_cost_01): the judged list of all capture-capable actors is kept for up to
			// FootCandidateTicks and read per owner; the lazy query above is then never walked. Row off = the world is judged at every visit, as before.
			if (FootCandidateCostOn)
				options = FootJudgedOf(randPlayer);

			var capturable = options
				.Where(target =>
				{
					var captureManager = target.TraitOrDefault<CaptureManager>();
					return captureManager != null && remaining.Any(tp => CanCapture(tp.Trait, target, captureManager));
				})
				.OrderBy(ShardTier).ThenByDescending(target => target.GetSellValue())
				.Take(maximumCaptureTargetOptions);

			if (capturableTypes.Count > 0)
				capturable = capturable.Where(target => capturableTypes.Contains(target.Info.Name.ToLowerInvariant()));

			var targets = capturable.Where(t => !ClaimedByOutrankingAlly(t)).ToList();
			if (targets.Count == 0)
				return;

			var retriesThisPass = 0; // C7 slice (b), C5 and S2: one retry route check per pass, not per capturer
			var availableTargets = new List<Actor>(targets.Count);
			for (var ci = 0; ci < remaining.Count; ci++)
			{
				var capturer = remaining[ci];
				// Take and both filters preserve the shard / sell-value order above.
				// Only the escort exclusion can change during ConsiderEscort.
				availableTargets.Clear();
				foreach (var candidateTarget in targets)
					if (!TargetFull(candidateTarget) && !Dormant(candidateTarget))
						availableTargets.Add(candidateTarget);
				ConsiderEscort(availableTargets);

				// Nearest first. A full, dormant, escort-blocked or unsafe target passes the engineer on to the next one, so
				// with MaxEngineersPerTarget 1 engineers spread over DIFFERENT targets (TargetFull is re-read per engineer:
				// the previous engineer's Assign already counts). CaptureTargetTries 1 = the parents' single nearest target.
				var open = availableTargets.Where(t => !BlockedByEscort(t));
				var tries = Info.RankTargetsBySafety
					? RankBySafety(capturer.Actor, open)
					: open.OrderBy(ShardTier).ThenBy(t => (t.CenterPosition - capturer.Actor.CenterPosition).LengthSquared)
						.Take(Math.Max(1, Info.CaptureTargetTries))
						.ToList();
				foreach (var target in tries)
				{
					if (RouteRetryHeld(target, ref retriesThisPass))
					{
						// ENG-HANDOFF: a held site whose transport stamps moved may be handed off inside its wait; it is never route-tested there.
						if (HandoffOn && !StealthTargetGuarded(capturer.Actor, target) && TryHandoffWhileHeld(bot, leases, capturer.Actor, target, "random"))
							break;

						continue;
					}

					if (StealthTargetGuarded(capturer.Actor, target))
						continue;

					// ENG-T: sometimes a stealth infiltration rides in. Transport answers a hot or missing ground route,
					// so the roll precedes the route check; the provider plans its own way in, and a refused run falls
					// through to the foot path. The roll is drawn only when it can matter, so a chance of 0 leaves
					// LocalRandom's sequence — and every later random choice — exactly as before.
					// ENGDROP: with the scheduler on, drops come from RunDropScheduler and this roll (and its draw) never runs.
					if (!UsesDropScheduler && CaptureRules.ShouldRollForTransport(Info.TransportChance, EscortEligible(target))
						&& WantsTransport(true, BotRng.For(player, nameof(EngineerBotModule)).Next(100), Info.TransportChance)
						&& TransportProvider() is IBotCaptureTransportProvider provider)
					{
						NoteRolledForTransport(target); // ENG-HANDOFF (F5): the roll asked the provider for this target; no second offer in this pass
						var used = TryTransportRun(bot, leases, remaining.Skip(ci).Select(tp => tp.Actor).ToList(), target, targets, provider);
						if (used > 0)
						{
							ci += used - 1;
							break;
						}
					}

					if (!TryRoute(capturer.Actor, target, out var waypoints, out var fullRoute))
					{
						NoteRouteRefused(target);
						if (TryHandoff(bot, leases, capturer.Actor, target, "random"))
							break;

						RecordCapture(world.WorldTick, "random", "refused", "route_refused", target);
						continue;
					}

					NoteRouteAccepted(target); // C7 slice (b), S1: the route was accepted, so the next refusal starts from the base wait
					var sent = Assign(bot, leases, capturer.Actor, EngineerJob.Capture, new Order("CaptureActor", capturer.Actor, Target.FromActor(target), true), target, waypoints, fullRoute);
					TagCapturePass(capturer.Actor, "random", sent);
					RecordCapture(world.WorldTick, "random", sent ? "assigned" : "refused", sent ? "random_pass" : "assign_failed", target);
					break;
				}
			}
		}

		/// <summary>F7 CAPTURE-01 (row eng_prio_all_candidates): the priority pass considers every candidate in order. Each capturer may try up to
		/// CaptureTargetTries candidates per evaluation; route searches stay inside the per-tick cap. Candidates are the same seen-or-remembered
		/// list as before, so the pass stays fog-honest. Returns the index of the next capturer still to send.</summary>
		int PriorityAllCandidates(IBot bot, IBotUnitLeases leases, List<TraitPair<CaptureManager>> capturers, List<Actor> ordered, int next, bool busyRetry = false)
		{
			var budget = (capturers.Count - next) * Math.Max(1, Info.CaptureTargetTries);
			var routed = 0;
			var retriesThisPass = 0;
			foreach (var target in ordered)
			{
				if (next >= capturers.Count || routed >= budget)
					break;

				var capturer = capturers[next];
				var captureManager = target.TraitOrDefault<CaptureManager>();
				if (captureManager == null || !CanCapture(capturer.Trait, target, captureManager))
				{
					RecordCapture(world.WorldTick, "priority", "refused", "not_capturable", target);
					continue;
				}

				if (RouteRetryHeld(target, ref retriesThisPass))
				{
					if (busyRetry)
						return next;

					// ENG-HANDOFF: a held site whose transport stamps moved may be handed off inside its wait; it is never route-tested there.
					if (HandoffOn && TryHandoffWhileHeld(bot, leases, capturer.Actor, target, "priority"))
						next++;

					continue;
				}

				routed++;
				if (!TryRoute(capturer.Actor, target, out var waypoints, out var fullRoute))
				{
					if (busyRetry)
					{
						NoteRouteRefused(target);
						LogBusyPlan("refused", exposedAtGate ? "exposed" : "route_refused");
						return next;
					}

					NoteRouteRefused(target);
					if (TryHandoff(bot, leases, capturer.Actor, target, "priority"))
					{
						next++;
						continue;
					}

					RecordCapture(world.WorldTick, "priority", "refused", "route_refused", target);
					continue;
				}

				NoteRouteAccepted(target); // C7 slice (b), S1: the route was accepted, so the next refusal starts from the base wait
				if (busyRetry && TryBusyDrop(bot, leases, capturer.Actor, target))
					return next + 1;

				var sent = Assign(bot, leases, capturer.Actor, EngineerJob.Capture, new Order("CaptureActor", capturer.Actor, Target.FromActor(target), true), target, waypoints, fullRoute);
				var pass = busyRetry ? busyPlan.Pass : "priority";
				TagCapturePass(capturer.Actor, pass, sent);
				if (!busyRetry)
					RecordCapture(world.WorldTick, "priority", sent ? "assigned" : "refused", sent ? "priority_pass" : "assign_failed", target);
				else if (!sent)
					LogBusyPlan("refused", "assign_failed");
				if (sent)
					next++;
			}

			return next;
		}

		/// <summary>F7 CAPTURE-01: one capture row (pass, decision, reason, target). Observation only: no RNG draw, order or world write; a no-op
		/// unless the decision log is on.</summary>
		void RecordCapture(int tick, string pass, string decision, string reason, Actor target)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "engineer")
				.Int("seat", System.Array.IndexOf(world.Players, player))
				.Str("topic", "capture")
				.Str("pass", pass)
				.Str("decision", decision)
				.Str("reason", reason)
				.Long("target_id", target.ActorID)
				.Str("target", target.Info.Name)
				.Int("cx", target.Location.X)
				.Int("cy", target.Location.Y));
		}

		/// <summary>ENG-T's gate, free of world state so it can be tested.</summary>
		public static bool WantsTransport(bool stealthTarget, int roll, int chancePct) => stealthTarget && chancePct > 0 && roll < chancePct;

		int AvoidanceCells => Math.Max(1, (Info.EnemyAvoidanceRadius.Length + 1023) / 1024);

		EngineerAreaIntel AreaMemory => areaIntel ??= new EngineerAreaIntel(player, AreaThreats);

		/// <summary>What the bot knows of the area around one target, the route the craft will take and the landing ring (scouted memory only).</summary>
		AreaIntel DropArea(Actor target, IReadOnlyList<CPos> routeSamples) =>
			AreaMemory.Assess(target.Location, AvoidanceCells, routeSamples, null, world.WorldTick, Info.DropFreshTicks);

		/// <summary>Enemy defences, army, anti-air and detectors the bot has seen (visible now or remembered), with their reach. Cached per tick.</summary>
		IReadOnlyList<AreaThreat> AreaThreats()
		{
			if (areaThreatTick == world.WorldTick)
				return areaThreats;

			areaThreatTick = world.WorldTick;
			areaThreats.Clear();
			var situation = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation;
			if (situation == null)
				return areaThreats;

			defenceProviders ??= player.PlayerActor.TraitsImplementing<IBotRememberedDefenceProvider>().ToArray();
			var ranges = new Dictionary<CPos, int>();
			foreach (var provider in defenceProviders)
				foreach (var d in provider.RememberedDefences())
					ranges[d.Cell] = Math.Max(ranges.GetValueOrDefault(d.Cell), d.MaxRangeCells);

			foreach (var enemy in world.Players)
			{
				if (enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
					continue;

				foreach (var o in situation.Remembered(enemy).OrderBy(o => o.ActorID))
				{
					if (!o.Combat && !o.Defence && !o.AntiAir && !o.Detector)
						continue;

					// A static defence reaches as far as its longest weapon plus the margin; a unit as far as the module's own
					// avoidance radius (the same notion GuardingEnemies uses) plus the margin.
					var reach = (o.Defence && ranges.TryGetValue(o.Location, out var range) ? range : AvoidanceCells) + Info.DropExclusionMarginCells;
					areaThreats.Add(new AreaThreat(o.Location, o.Value, reach, o.Defence, o.Combat && !o.Building && !o.Defence, o.AntiAir,
						o.Detector, o.DetectorRangeCells));
				}
			}

			return areaThreats;
		}

		/// <summary>The run's hard exclusion geometry from the same memory: anti-air discs for aircraft, ground discs for every landing and target.</summary>
		DropConstraints BuildDropConstraints() => ConstraintsFor(AreaThreats(), world.Map.CenterOfCell, world.WorldTick);

		/// <summary>Most exclusion zones a run carries. More remembered threats than this and the geometry would be clipped (a clipped zone is a hole
		/// the craft may cross), so there are NO constraints: null, and Trigger A refuses.</summary>
		internal const int MaxDropZones = 256;

		internal static DropConstraints ConstraintsFor(IReadOnlyList<AreaThreat> threats, Func<CPos, WPos> centreOf, int tick) =>
			threats.Count > MaxDropZones
				? null
				: new DropConstraints(threats.Select(th => new DropExclusion(centreOf(th.Cell),
					WDist.FromCells(Math.Max(1, th.RangeCells)).Length, th.AntiAir ? DropExclusionKind.AntiAir : DropExclusionKind.Ground)), tick);

		/// <summary>Trigger A may plan a target's route again only DropPlanRetryTicks after the last plan (or refusal).</summary>
		internal static bool PlanDue(int now, int lastPlanTick, int retryTicks) => lastPlanTick <= 0 || now - lastPlanTick >= retryTicks;

		/// <summary>Trigger A's candidates: the ranked targets that pass BOTH the threat prefilter and the plan throttle, cut to the try count AFTER
		/// filtering, so a throttled or defended target never uses up a try that a later, plannable one could have had.</summary>
		internal static IEnumerable<T> TriggerATries<T>(IEnumerable<T> ranked, Func<T, bool> noThreat, Func<T, bool> planDue, int tries) =>
			ranked.Where(t => noThreat(t) && planDue(t)).Take(Math.Max(1, tries));

		readonly Dictionary<uint, int> dropPlanTick = [];

		/// <summary>DESIGN 19.5: the engineer owner is omniscient as a whole, so target choice reads the world as the legacy loop does.</summary>
		List<Actor> DropTargets(List<Actor> capturers)
		{
			HashSet<WPos> claimsAhead = null;
			if (Info.UseTeamCaptureClaims && !ablateTeamCaptureClaims.Off(player, AblationIds.TeamCaptureClaims))
				claimsAhead = TeamBlackboard.ClaimsAheadOf(TeamBlackboard.CollectBroadcasts(player), player.InternalName);

			return world.ActorsHavingTrait<CaptureManager>()
				.Where(t => !DropScanCostOn || DropTypeListed(t))
				.Where(t => Judge(t, out var judged)
						&& Info.CapturableRelationships.HasRelationship(player.RelationshipWith(judged))
						&& !EscortEligible(t, judged) && !TargetFull(t) && !Dormant(t)
					&& (capturableTypes.Count == 0 || capturableTypes.Contains(t.Info.Name.ToLowerInvariant()))
					&& (claimsAhead == null || !claimsAhead.Contains(world.Map.CenterOfCell(t.Location)))
					&& (capturers == null || capturers.Any(c => CanCapture(c.TraitOrDefault<CaptureManager>(), t, t.TraitOrDefault<CaptureManager>()))))
				.OrderBy(t => t.ActorID)
				.ToList();
		}

		/// <summary>
		/// ENGDROP: try to start one transport run now. opportunity = Trigger A, see <see cref="TryOpportunityRun"/>. Otherwise Trigger B: any
		/// stealth building the foot path's own guard test accepts, up to TransportRunMax stops, and the provider may queue a transport for the next
		/// try. Targets are ranked value per cell of distance, actor id as the tie-break.
		/// </summary>
		bool TryScheduledDrop(IBot bot, bool opportunity)
		{
			if (capturingTypes.Count == 0 || TransportProvider() is not { } provider)
				return false;

			var leases = BotUnitLeases.Of(player);
#if CAMEO_DEV_LOGGING
			DropMark(DropPart.Scan);
			var dropScanStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			// ENGINEER-DROP-SCAN-COST-01: Trigger A and the regular drop of one visit read the same crew and target list, as long as no try was made.
			var dropScanCached = DropScanCostOn && dropScanCacheTick == world.WorldTick;
			var capturers = dropScanCached ? dropScanCapturers : world.ActorsHavingTrait<Captures>()
				.Where(a => a.Owner == player && capturingTypes.Contains(a.Info.Name.ToLowerInvariant())
					&& a.TraitOrDefault<CaptureManager>() != null && Available(a, leases, false))
				.OrderBy(a => a.ActorID)
				.ToList();
			if (capturers.Count == 0)
				return false;

			// ENGINEER-DROP-SCAN-COST-01 (row engineer_drop_scan_cost_01): after a Trigger A scan with no try, the next scans stop here, before the
			// target list is built, until the window ends or a cheap sign changes: the free capturers or the transport supply. Never while a drop run
			// is under way. A new or lost target and dormant, full and team-claim changes wait for the window.
			var dropScanSign = default(EngineerDropScanMemo);
			if (opportunity && DropScanCostOn)
			{
				dropScanSign = DropScanSign(capturers.Count, provider.TransportAvailabilityVersion);
#if CAMEO_DEV_LOGGING
				// ENGINEER-DROP-SCAN-TIMING-01 (DEV only): the same test, and one ENG-DROP-SCAN-SKIP-01 line when a skip ends.
				if (DropScanHeldDev(dropScanMemo.Reopened(world.WorldTick, dropScanSign, DropRunActive())))
					return false;
#else
				if (dropScanMemo.Holds(world.WorldTick, dropScanSign, DropRunActive()))
					return false;
#endif
			}

			var dropTargets = dropScanCached ? dropScanTargets : DropTargets(capturers);
			if (DropScanCostOn)
			{
				dropScanCacheTick = world.WorldTick;
				dropScanCapturers = capturers;
				dropScanTargets = dropTargets;
			}

			var pool = dropTargets
				.Where(t => opportunity || !StealthTargetGuarded(capturers[0], t))
				.ToList();
#if CAMEO_DEV_LOGGING
			// ENG-CAPTURE-PERF-01: the module's own share of a drop visit (crew, targets, guard test); the rest of sub_drop_us is the tries, that is the transport provider.
			engDropScanTicks += System.Diagnostics.Stopwatch.GetTimestamp() - dropScanStart;
			engDropPool += pool.Count;
			DropMark(DropPart.Filter);
#endif
			if (pool.Count == 0)
			{
				// ENGINEER-DROP-SCAN-COST-01: nothing to capture is also a Trigger A scan without a try.
				if (opportunity && DropScanCostOn)
					dropScanMemo = dropScanSign;

				return false;
			}

			var dropTriesMade = 0;

			// Trigger A: a target whose area holds remembered defence, army or anti-air cannot qualify, so it must not use up one of the few tries.
			var ranked = pool
				.OrderByDescending(t => RankScore(t.GetSellValue(), (t.Location - capturers[0].Location).Length, 0, 0))
				.ThenBy(t => t.ActorID)
				.AsEnumerable();
			// A target whose area is not yet Known still passes the threat filter (the stamps only exist once its route has been planned, see
			// TryOpportunityRun). The plan throttle rotates them: a target planned (or refused) in the last DropPlanRetryTicks drops out here, so the
			// next scan's CaptureTargetTries window reaches the next unknown target instead of re-planning the same few.
			var tries = opportunity
				? TriggerATries(ranked,
					t => SearchCostOn ? DropThreatFree(t)
						: AreaMemory.Assess(t.Location, AvoidanceCells, [], null, world.WorldTick, Info.DropFreshTicks).ThreatValue == 0,
					t => !dropPlanTick.TryGetValue(t.ActorID, out var lastPlan) || PlanDue(world.WorldTick, lastPlan, Info.DropPlanRetryTicks),
					Info.CaptureTargetTries)
				: ranked.Take(Math.Max(1, Info.CaptureTargetTries));

			foreach (var first in tries)
			{
				var crew = capturers.OrderBy(c => (c.CenterPosition - first.CenterPosition).LengthSquared).ThenBy(c => c.ActorID).ToList();

				// ENGINEER-DROP-SCAN-COST-01: a try may move leases and missions, so nothing of this scan is kept.
				dropTriesMade++;
				dropScanCacheTick = -1;
				dropScanMemo = default;
#if CAMEO_DEV_LOGGING
				DropMark(DropPart.Rest);
				engDropTries++;
				if (opportunity)
					opportunityTries++;
				else
					regularTries++;
#endif
				if (opportunity)
				{
					if (TryOpportunityRun(bot, leases, crew, first, provider))
					{
						OpportunityDrops++;
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
							Log.Write("debug", $"AI ({player.ClientIndex}): ENGDROP A launch #{OpportunityDrops} -> {first.Info.Name} {first.ActorID} (tick {world.WorldTick})");
						LogDropSummary(world.WorldTick, true);
#endif
						return true;
					}
				}
				else if (TryTransportRun(bot, leases, crew, first, pool, provider) > 0)
					return true;

#if CAMEO_DEV_LOGGING
				DropMark(DropPart.Filter);
#endif
			}

			// ENGINEER-DROP-SCAN-COST-01: a Trigger A scan that found nothing to try is remembered; see EngineerDropScanMemo.
			if (opportunity && DropScanCostOn && dropTriesMade == 0)
				dropScanMemo = dropScanSign;

			return false;
		}

		/// <summary>
		/// ENGDROP Trigger A for one target: the route the transport will ACTUALLY fly or drive is the provider's own planned journey for the first
		/// startable existing craft (no planned route at decision time = not Trigger A; the target waits for Trigger B). The cells the bot sees now
		/// along it are stamped; the run qualifies only when the target area, that planned route and the landing ring are KNOWN (fresh stamps) and
		/// hold zero remembered or observed defence, army and anti-air. One engineer, one vetted stop; existing craft only, never a production
		/// request, with the memory's hard exclusion constraints.
		/// </summary>
		bool TryOpportunityRun(IBot bot, IBotUnitLeases leases, List<Actor> crew, Actor target, IBotCaptureTransportProvider provider)
		{
			if (dropPlanTick.TryGetValue(target.ActorID, out var lastPlan) && !PlanDue(world.WorldTick, lastPlan, Info.DropPlanRetryTicks))
				return false;

			if (dropPlanTick.Count > 64)
				dropPlanTick.Clear();

			dropPlanTick[target.ActorID] = Math.Max(1, world.WorldTick);

#if CAMEO_DEV_LOGGING
			DropMark(DropPart.Area);
#endif
			var constraints = BuildDropConstraints();
#if CAMEO_DEV_LOGGING
			if (constraints != null)
				DropMark(DropPart.Plan);
#endif
			if (constraints == null || !provider.TryPlanCaptureRoute([crew[0]], [target], constraints, out var journey))
				return false;

#if CAMEO_DEV_LOGGING
			DropMark(DropPart.Area);
#endif
			var samples = VisibilityStamps.SampleRoute(journey, Info.DropRouteSamples);
			AreaMemory.Observe(target.Location, AvoidanceCells, samples, world.WorldTick);
			if (!DropArea(target, samples).Undefended)
				return false;

#if CAMEO_DEV_LOGGING
			DropMark(DropPart.Rest);
#endif
			return TryTransportRun(bot, leases, crew, target, [target], provider, allowProduction: false, constraints, opportunity: true, samples, journey) > 0;
		}

		/// <summary>Re-check each in-flight Trigger A run against the memory: a gone target or newly seen defence/army/anti-air at the target, on the
		/// corridor or at the landing aborts the run once through the provider's own safe retreat path.</summary>
		void RecheckDropRuns(IBot bot)
		{
			if (TransportProvider() is not { } provider)
				return;

			foreach (var (a, job) in assigned.ToList())
			{
				if (!job.ViaTransport || !job.Opportunity || job.RunId == null || job.AbortRequested || job.Target == null)
					continue;

				string reason = null;
				if (!Read(job.Target, out var jobOwner) || jobOwner == null
					|| !Info.CapturableRelationships.HasRelationship(player.RelationshipWith(jobOwner)))
					reason = "target_gone";
				else if (DropArea(job.Target, job.RouteSamples ?? []).ThreatValue > 0)
					reason = "evidence_contradicted";

				if (reason == null)
					continue;

				job.AbortRequested = true;
				if (provider.RequestAbort(bot, job.RunId, a, reason))
				{
					OpportunityAborts++;
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): ENGDROP A abort #{OpportunityAborts} run {job.RunId} engineer {a.ActorID} -> {job.Target.Info.Name} {job.Target.ActorID}: {reason} (tick {world.WorldTick})");
					LogDropSummary(world.WorldTick, true);
#endif
				}
			}
		}

		/// <summary>The enabled transport provider, resolved at use (never cached: LC4's bug class).</summary>
		IBotCaptureTransportProvider TransportProvider() =>
			player.PlayerActor.TraitsImplementing<IBotCaptureTransportProvider>().FirstOrDefault(p => p is not IDisabledTrait d || !d.IsTraitDisabled);

		/// <summary>The visiting order of a run, free of world state so it can be tested: start at `start`, then always the
		/// nearest unvisited stop (squared cell distance), at most `max` stops.</summary>
		public static List<int> GreedyRoute(IReadOnlyList<CPos> stops, int start, int max)
		{
			var route = new List<int> { start };
			var left = Enumerable.Range(0, stops.Count).Where(i => i != start).ToList();
			while (route.Count < max && left.Count > 0)
			{
				var from = stops[route[^1]];
				var next = left.MinBy(i => (stops[i] - from).LengthSquared);
				route.Add(next);
				left.Remove(next);
			}

			return route;
		}

		/// <summary>ENG-T: one run of up to TransportRunMax engineers, one per stealth building; returns the engineers used.</summary>
		int TryTransportRun(IBot bot, IBotUnitLeases leases, List<Actor> candidates, Actor first, List<Actor> pool, IBotCaptureTransportProvider provider,
			bool allowProduction = true, DropConstraints constraints = null, bool opportunity = false, IReadOnlyList<CPos> routeSamples = null,
			IReadOnlyList<CPos> vettedRoute = null)
		{
			// The stops: the chosen building, then other stealth buildings that are free for an attempt.
			var stops = new List<Actor> { first };
			stops.AddRange(pool.Where(t => t != first && !TargetFull(t) && !Dormant(t) && !EscortEligible(t)));
			var order = GreedyRoute(stops.Select(t => t.Location).ToList(), 0, Math.Min(Info.TransportRunMax, candidates.Count));

			var passengers = new List<Actor>();
			var targets = new List<Actor>();
			foreach (var engineer in candidates)
			{
				if (passengers.Count == order.Count)
					break;

				if (!BotUnitLeases.TryClaim(leases, engineer, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks))
					continue;

				passengers.Add(engineer);
				targets.Add(stops[order[passengers.Count - 1]]);
			}

			// ENGDROP: Trigger A vetted the route for crew[0] alone; any other passenger set is a different run.
			var bindBroken = opportunity && (passengers.Count != 1 || passengers[0] != candidates[0]);

			// ENGDROP: Trigger A asks the side-effect-free readiness first; only a ready run reaches the commit request.
			string runId = null;
			if (passengers.Count == 0 || bindBroken
#if CAMEO_DEV_LOGGING
				|| (opportunity && DropMark(DropPart.Ready))
#endif
				|| (opportunity && !provider.CanStartCaptureRun(passengers, targets, constraints ?? DropConstraints.None))
#if CAMEO_DEV_LOGGING
				|| DropMark(DropPart.Commit)
#endif
				|| !(constraints != null
					? provider.TryRequestConstrainedCaptureRun(bot, passengers, targets, constraints, allowProduction, opportunity ? vettedRoute : null, out runId)
					: provider.TryRequestCaptureRun(bot, passengers, targets)))
			{
#if CAMEO_DEV_LOGGING
				DropMark(DropPart.Rest);
#endif
				foreach (var p in passengers)
					BotMissionLease.EndHeld(leases, p, LeaseOwner);

				return 0;
			}

#if CAMEO_DEV_LOGGING
			DropMark(DropPart.Rest);
			if (captureHandoffOn)
				captureRunId = runId;
#endif
			var tick = world.WorldTick;
			for (var k = 0; k < passengers.Count; k++)
			{
				var job = new Assignment
				{
					Job = EngineerJob.Capture, OrderedTick = tick, SampleTick = tick, SamplePos = passengers[k].CenterPosition,
					Target = targets[k], ViaTransport = true, RunId = runId, Opportunity = opportunity, RouteSamples = routeSamples
				};
				assigned[passengers[k]] = job;
				CaptureOrders++;
				StartMission(job, passengers[k], "Transport");
			}

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): ENG transport run: {passengers.Count} engineer(s) -> {string.Join(", ", targets.Select(t => $"{t.Info.Name} {t.ActorID}"))} (tick {tick})");
#endif

			// The remaining candidates list may skip engineers whose claim failed; the caller advances by the scanned count.
			return candidates.IndexOf(passengers[^1]) + 1;
		}


		/// <summary>
		/// The route gate for one capture. MaxExposedRouteCells &lt; 0: the parents' check (a path exists; no waypoints).
		/// Otherwise the least-exposed path, rejected when too exposed; its waypoints are returned for the order.
		/// </summary>
		/// <summary>The stealth-guard veto, shared by the foot and transport paths: a stealth target ringed by more
		/// than StealthMaxDefenders armed guards is skipped entirely — escorted targets never gate on it.</summary>
		bool StealthTargetGuarded(Actor capturer, Actor target)
		{
			if (Info.StealthMaxDefenders < 0 || EscortEligible(target))
				return false;

			var defenders = GuardingEnemies(capturer, target);
			if (!StealthGuarded(defenders, Info.StealthMaxDefenders))
				return false;

			GuardedSkips++;
#if CAMEO_DEV_LOGGING
			captureLedger.Refuse(EngRefusal.Guarded, 3, target.ActorID);
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): ENG stealth target {target.Info.Name} {target.ActorID} guarded by {defenders} > {Info.StealthMaxDefenders} (tick {world.WorldTick}; guarded {GuardedSkips})");
#endif
			return true;
		}

		void NoteRouteRefused(Actor target)
		{
			// C7 slice (b): each refusal doubles the wait, up to the learned base and the cap. Never dropped.
			if (RouteRetryOn)
				RouteRetryRules.Refuse(routeRetry, target.ActorID, world.WorldTick, RouteRetryBaseTicksNow(), RouteRetryMaxTicksNow());
		}

		void NoteRouteAccepted(Actor target)
		{
			// C7 slice (b), S1: an accepted route starts the next refusal from the base wait again.
			if (RouteRetryOn)
				RouteRetryRules.Accept(routeRetry, target.ActorID);
		}

		// C7 slice (b): true = do not route-check this site now. A site with no memo is never held.
		bool RouteRetryHeld(Actor target, ref int retriesThisPass)
		{
			SyncRouteRetryTopology();
			var held = RouteRetryRules.Held(routeRetry, target.ActorID, RouteRetryOn, world.WorldTick, ref retriesThisPass);
#if CAMEO_DEV_LOGGING
			if (held)
				captureLedger.Refuse(EngRefusal.RetryHeld, 3, target.ActorID);
#endif
			return held;
		}

		// RCA_02 (Orchestrator ruling 12-12): a change of the transport topology generation (a bridge changed) can make a refused site reachable,
		// so the route-retry memo is cleared and every refused site is checked again at once. Generation bumps only on a bridge change (TacticalMapBotModule).
		int routeRetryTopologyGeneration = int.MinValue;
		int routeRetryTopologyTick = -1;

		void SyncRouteRetryTopology()
		{
			if (routeRetryTopologyTick == world.WorldTick)
				return;

			routeRetryTopologyTick = world.WorldTick;
			var topology = HandoffTopology();
			if (topology == null)
				return; // not ready (a rebuild is running, or no topology yet): nothing changed, so nothing is cleared
			var generation = topology.Generation;
			if (generation == routeRetryTopologyGeneration)
				return;

			routeRetryTopologyGeneration = generation;
			routeRetry.Clear();
		}

		// ENG-HANDOFF (design 05 section 4.6.3, F5): the in-line transport roll asked the provider for this target in this tick.
		void NoteRolledForTransport(Actor target)
		{
			if (!HandoffOn)
				return;

			if (rolledForTransportTick != world.WorldTick)
			{
				rolledForTransport.Clear();
				rolledForTransportTick = world.WorldTick;
			}

			rolledForTransport.Add(target.ActorID);
		}

		/// <summary>The shared transport topology, resolved at use (never cached in a field). Null = none is ready; the hand-off then works without a landmass.</summary>
		IBotTransportTopology HandoffTopology() =>
			world.WorldActor.TraitsImplementing<IBotTransportTopology>().FirstOrDefault(t => t.Ready);

		static int LandmassOf(IBotTransportTopology topology, CPos cell) =>
			topology != null && topology.TryGetGroundLandmassId(cell, out var id) ? id : 0;

		// The landmass ids on and around the target's footprint (8 neighbours). Terrain only: public map knowledge.
		static IEnumerable<int> TargetLandmasses(IBotTransportTopology topology, Actor target)
		{
			if (topology == null)
				yield break;

			var footprint = target.OccupiesSpace?.OccupiedCells().Select(c => c.Cell) ?? new[] { target.Location };
			foreach (var cell in OpenRA.Mods.Common.Util.ExpandFootprint(footprint, true))
				if (topology.TryGetGroundLandmassId(cell, out var id))
					yield return id;
		}

		/// <summary>Only an actual transport handoff consumes the engineer. A waiting target holds no unit.</summary>
		bool TryHandoff(IBot bot, IBotUnitLeases leases, Actor engineer, Actor target, string pass)
		{
			if (HandoffCore(bot, leases, engineer, target, pass, false))
				return true;

			if (pass == "random" || pass == "priority")
				KeepBusyPlan(target, pass);

			return false;
		}

		/// <summary>ENG-HANDOFF: the same offer for a site inside its route-retry wait, made only when a remembered answer's stamps moved (a transport arrived,
		/// the target changed owner, the topology changed). A site with no remembered answer is left to its wait.</summary>
		bool TryHandoffWhileHeld(IBot bot, IBotUnitLeases leases, Actor engineer, Actor target, string pass) =>
			HandoffCore(bot, leases, engineer, target, pass, true);

		bool HandoffCore(IBot bot, IBotUnitLeases leases, Actor engineer, Actor target, string pass, bool heldOnly)
		{
			if (!HandoffOn)
				return false;

			if (TransportProvider() is not { } provider)
			{
#if CAMEO_DEV_LOGGING
				HandoffRefusedDev("no_transport_owned");
#endif
				return false;
			}

#if CAMEO_DEV_LOGGING
			using var captureSpan = TimeCapture(CapturePart.Handoff);
#endif

			var tick = world.WorldTick;
			if (rolledForTransportTick == tick && rolledForTransport.Contains(target.ActorID))
				return false;

			var topology = HandoffTopology();
			var landmass = LandmassOf(topology, engineer.Location);
			var key = new ReachKey(target.ActorID, landmass);
			var generation = topology?.Generation ?? 0;
			Read(target, out var owner);
			var ownerKey = owner == null ? -1 : Array.IndexOf(world.Players, owner);
			var availability = provider.TransportAvailabilityVersion;
			if (heldOnly && !ReachMemoRules.StampsMoved(reachMemo, key, generation, ownerKey, availability))
				return false;

			if (ReachMemoRules.Hit(reachMemo, key, generation, ownerKey, availability, tick))
			{
#if CAMEO_DEV_LOGGING
				HandoffRefusedDev("memo_wait");
#endif
				return false;
			}

			// S1: one provider call per bot per tick across the three passes. A candidate that loses the slot gets no memo entry and is tried on a later pass.
			if (!ReachMemoRules.TakeCallSlot(ref handoffCallTick, tick))
			{
#if CAMEO_DEV_LOGGING
				HandoffRefusedDev("no_slot");
#endif
				return false;
			}

			SweepReachMemo(tick);
			var watch = decisionHub?.Decisions.Enabled == true ? System.Diagnostics.Stopwatch.StartNew() : null;
			var unreachable = ReachMemoRules.OnOtherLandmass(topology != null, landmass, TargetLandmasses(topology, target));

			// N3: with no exclusion geometry (too many remembered threats to carry) the run is refused here; the provider is not asked without constraints.
#if CAMEO_DEV_LOGGING
			BeginCaptureHandoff();
#endif
			var constraints = BuildDropConstraints();
#if CAMEO_DEV_LOGGING
			if (captureHandoffOn)
				DropMark(DropPart.Rest);
#endif
			var used = constraints == null ? 0 : TryTransportRun(bot, leases, [engineer], target, [target], provider, true, constraints);
			var queued = used > 0;
#if CAMEO_DEV_LOGGING
			reachMemo.TryGetValue(key, out var previous);
			EndCaptureHandoff(engineer, target, pass, landmass, queued, constraints != null, previous, generation, ownerKey, availability, tick);
			if (!queued)
				HandoffRefusedDev(constraints == null ? "constraints_unavailable" : unreachable ? "other_landmass" : "transport_path_refused");
#endif
			if (queued)
				TagCapturePass(engineer, pass, true);

			reachTargets[target.ActorID] = target;
			var changed = ReachMemoRules.Store(reachMemo, key, queued ? ReachVerdict.HandoffQueued : ReachVerdict.HandoffRefused, unreachable,
				generation, ownerKey, availability, tick, RouteRetryBaseTicksNow(), RouteRetryMaxTicksNow());

			HandoffCalls++;
			if (queued)
				HandoffsQueued++;

			if (watch != null)
				RecordHandoff(tick, pass, queued ? "handoff_queued" : "handoff_refused",
					constraints == null ? "constraints_unavailable" : unreachable ? "other_landmass" : "route_refused",
					target, landmass, changed, (int)watch.ElapsedMilliseconds);

			return queued;
		}

		// Entries of targets that are gone are dropped, at most once per ReachMemoSweepTicks and only on a tick that makes a provider call.
		const int ReachMemoSweepTicks = 512;
		readonly Dictionary<uint, Actor> reachTargets = [];

		void SweepReachMemo(int tick)
		{
			if (tick - reachMemoSweepTick < ReachMemoSweepTicks)
				return;

			reachMemoSweepTick = tick;
			ReachMemoRules.DropDead(reachMemo, id => reachTargets.TryGetValue(id, out var a) && !a.IsDead && !a.Disposed);
			foreach (var id in reachTargets.Where(kv => kv.Value.IsDead || kv.Value.Disposed).Select(kv => kv.Key).ToList())
				reachTargets.Remove(id);
		}

		/// <summary>ENG-HANDOFF counters (tests and the DEV summary): provider calls made by the hand-off, and the runs the provider accepted.</summary>
		public int HandoffCalls { get; private set; }
		public int HandoffsQueued { get; private set; }

		// One DEV row per provider call of the hand-off (bounded by the memo), with its cost so the PERF gate can count calls of 5 ms or more.
		void RecordHandoff(int tick, string pass, string decision, string reason, Actor target, int landmass, bool changed, int ms)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "engineer")
				.Int("seat", System.Array.IndexOf(world.Players, player))
				.Str("topic", "capture")
				.Str("pass", pass)
				.Str("decision", decision)
				.Str("reason", reason)
				.Long("target_id", target.ActorID)
				.Str("target", target.Info.Name)
				.Int("cx", target.Location.X)
				.Int("cy", target.Location.Y)
				.Int("landmass", landmass)
				.Bool("verdict_changed", changed)
				.Int("handoff_ms", ms));
		}

		// The learned base wait, read once through IBotLearnedKnobs. No provider or no artifact = the prior Info.RouteRetryBaseTicks.
		int RouteRetryBaseTicksNow() =>
			RefineryLearn.Resolve(RouteRetryKnobs(), RouteRetryRules.LearnedKnob, Info.RouteRetryBaseTicks,
				RouteRetryRules.MinBaseTicks, Math.Max(RouteRetryRules.MinBaseTicks, RouteRetryMaxTicksNow()));

		// RCA_03 (learnables ruling 12-12): the cap is a learned prior too (engineer.route_retry_cap), not a fixed number.
		int RouteRetryMaxTicksNow() =>
			RefineryLearn.Resolve(RouteRetryKnobs(), RouteRetryRules.LearnedCapKnob, Info.RouteRetryMaxTicks,
				RouteRetryRules.MinBaseTicks, RouteRetryRules.MaxCapTicks);

		// RCA_03 (learnables ruling 12-12): the exposure limit of a safe route is learned (engineer.route_exposed_cells); the mode switch stays on Info.
		int ExposedLimitNow() =>
			RefineryLearn.Resolve(RouteRetryKnobs(), RouteRetryRules.LearnedExposedKnob, Info.MaxExposedRouteCells,
				0, RouteRetryRules.MaxExposedCellsBound);

		IBotLearnedKnobs RouteRetryKnobs()
		{
			if (!routeRetryKnobsLooked)
			{
				routeRetryKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				routeRetryKnobsLooked = true;
			}

			return routeRetryKnobs;
		}

		void TagCapturePass(Actor engineer, string pass, bool sent)
		{
			// C7 slice (c): the pass that ordered this attempt, read back at EndMission for the receipt rows. Observation only.
			if (sent && assigned.TryGetValue(engineer, out var job))
				job.Pass = pass;
		}

#if CAMEO_DEV_LOGGING
		int routeWindowDev = -1, routeChecksDev, routeFailsDev;
		readonly Dictionary<string, int> handoffReasonDev = new Dictionary<string, int>();

		// RCA_02: one count per handoff refusal, by reason (observation only).
		void HandoffRefusedDev(string reason) =>
			handoffReasonDev[reason] = handoffReasonDev.TryGetValue(reason, out var n) ? n + 1 : 1;

		string HandoffReasonsDev() => string.Join(", ", handoffReasonDev.Select(kv => kv.Key + "=" + kv.Value));
		double routeMsDev;

		void RouteCheckDev(double ms, bool routed)
		{
			routeChecksDev++;
			routeMsDev += ms;
			if (!routed)
				routeFailsDev++;
		}
#endif

		bool TryRoute(Actor capturer, Actor target, out IReadOnlyList<CPos> waypoints, out List<CPos> fullRoute)
		{
			exposedAtGate = false;
#if CAMEO_DEV_LOGGING
			using var captureSpan = TimeCapture(CapturePart.FootGate);
			var routeWatch = System.Diagnostics.Stopwatch.StartNew();
			var routed = TryRouteCore(capturer, target, out waypoints, out fullRoute);
			RouteCheckDev(routeWatch.Elapsed.TotalMilliseconds, routed);
			if (captureSplitOn)
			{
				captureFootTries++;
				if (!routed)
					captureFootRefused++;
			}
			return routed;
#else
			return TryRouteCore(capturer, target, out waypoints, out fullRoute);
#endif
		}

		bool TryRouteCore(Actor capturer, Actor target, out IReadOnlyList<CPos> waypoints, out List<CPos> fullRoute)
		{
#if CAMEO_DEV_LOGGING
			// RCA_02: DEV-only counters, one summary row per 3000-tick window (observation only; no decision reads them).
			var window = world.WorldTick / 3000;
			if (window != routeWindowDev)
			{
				if (routeChecksDev > 0)
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"ENG route checks window {routeWindowDev}: {routeChecksDev} calls, {routeFailsDev} refused, {routeMsDev:F1} ms, handoff refusals [{HandoffReasonsDev()}] (client {player.ClientIndex})");

				routeWindowDev = window;
				routeChecksDev = routeFailsDev = 0;
				handoffReasonDev.Clear();
				routeMsDev = 0;
			}
#endif
#if CAMEO_DEV_LOGGING
			routeCauseDev = Info.MaxExposedRouteCells < 0 ? "path_check_only" : "";
#endif
			waypoints = null;
			fullRoute = null;
			if (Info.MaxExposedRouteCells < 0)
				return SafePath(capturer, target).Type != TargetType.Invalid;

			var route = SafeRoute(capturer, target, "gate");
			if (route == null)
				return false;

#if CAMEO_DEV_LOGGING
			var traceExposure = CaptureExposureRowDue(target.ActorID);
			var maxDanger = 0;
			var exposed = traceExposure
				? ExposedCells(route.Select(c =>
				{
					var danger = Danger(capturer, c);
					if (!InApproach(c, target.Location, Info.ApproachCells))
						maxDanger = Math.Max(maxDanger, danger);
					return (c, danger);
				}), target.Location, Info.ApproachCells)
				: ExposedCells(route.Select(c => (c, Danger(capturer, c))), target.Location, Info.ApproachCells);
			var shadowLimit = ExposedLimitNow();
			ObserveRouteGate(capturer, target, route, exposed, shadowLimit);
			if (exposed > shadowLimit)
#else
			var exposed = ExposedCells(route.Select(c => (c, Danger(capturer, c))), target.Location, Info.ApproachCells);
			if (exposed > ExposedLimitNow())
#endif
			{
				exposedAtGate = true;
				UnsafeRoutes++;
#if CAMEO_DEV_LOGGING
				if (captureSplitOn)
					captureExposedRefused++;
				if (traceExposure)
					RecordCaptureExposureRefusal(capturer, target, exposed, shadowLimit, maxDanger);

				captureLedger.Refuse(EngRefusal.Exposed, 0, target.ActorID);
				routeCauseDev = "exposure";
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): ENG route to {target.Info.Name} {target.ActorID} too exposed: {exposed} cells under fire > {ExposedLimitNow()} (tick {world.WorldTick}; unsafe {UnsafeRoutes})");
#endif
				return false;
			}

			waypoints = Waypoints(route, Info.RouteWaypointSpacing, Info.ApproachCells, target.Location);
			fullRoute = route;
			return true;
		}

		/// <summary>Cells of the route within reach of armed enemies, the final approach (within `approachCells` of the
		/// target) excluded. Free of world state so it can be tested.</summary>
		public static int ExposedCells(IEnumerable<(CPos Cell, int Danger)> route, CPos target, int approachCells) =>
			route.Count(c => c.Danger > 0 && (c.Cell - target).LengthSquared > approachCells * approachCells);

		/// <summary>ENGINEER-CAPTURE-01 F-2: a cell of the final approach (within `approachCells` of the target), exactly the cells ExposedCells leaves out and Waypoints stops at.
		/// Free of world state so it can be tested.</summary>
		public static bool InApproach(CPos cell, CPos target, int approachCells) =>
			(cell - target).LengthSquared <= approachCells * approachCells;

		/// <summary>Every `spacing`-th cell of a source-first route, stopping before the final approach (the capture
		/// order walks that part). Free of world state so it can be tested.</summary>
		public static List<CPos> Waypoints(IReadOnlyList<CPos> route, int spacing, int approachCells, CPos target)
		{
			var result = new List<CPos>();
			spacing = Math.Max(1, spacing);
			for (var i = spacing; i < route.Count; i += spacing)
			{
				if ((route[i] - target).LengthSquared <= approachCells * approachCells)
					break;

				result.Add(route[i]);
			}

			return result;
		}

		readonly Dictionary<CPos, int> dangerCache = [];
		int dangerCacheTick = -1;

		// The current cost counts armed enemies admitted by Judge. With fog memory on, an unseen actor needs
		// a frozen ownership record; the cost still samples the qualifying actor's position.
		// Cached per tick: one evaluation routes several engineers over the same cells.
		void ExpireDangerCache()
		{
			// ENG-ROUTE-01: with the budget on a cell's value is reused for DangerCacheTicks ticks (1 = the old per-tick cache; the tick delta is >= 1 whenever the tick changed).
			if (world.WorldTick - dangerCacheTick >= (RouteBudgetOn ? Math.Max(1, Info.DangerCacheTicks) : 1))
			{
				dangerCache.Clear();
				dangerCacheTick = world.WorldTick;
			}
		}

		int Danger(Actor capturer, CPos loc)
		{
			ExpireDangerCache();

			if (dangerCache.TryGetValue(loc, out var d))
				return d;

			NoteDangerMiss();
			var center = world.Map.CenterOfCell(loc);
			var sum = 0L;

			// ENG-CAPTURE-PERF-01: the same sum from the per-tick list; row off = the world scan per cell.
			if (DangerIndexOn)
			{
				sum = SearchCostOn
					? DangerCountedNow(capturer).Sum(center, Info.EnemyAvoidanceRadius.Length, capturer, DangerListed)
					: DangerIndexNow().Sum(center, Info.EnemyAvoidanceRadius.Length, capturer, DangerCounts);
#if CAMEO_DEV_LOGGING
				DangerParity(capturer, center, sum);
#endif
			}
			else
				foreach (var u in world.FindActorsInCircle(center, Info.EnemyAvoidanceRadius))
					if (u.Info.HasTraitInfo<AttackBaseInfo>() && Judge(u, out var judged)
							&& !SquadManagerBotModuleCA.DisguiseFools(u, capturer.Owner.PlayerActor)
							&& capturer.Owner.RelationshipWith(judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(u))
						sum += Math.Max(0, Info.EnemyAvoidanceRadius.Length - (center - u.CenterPosition).Length);

			// Bounded so a long route through a crowded base cannot overflow the path cost.
			return dangerCache[loc] = (int)Math.Min(sum, 1 << 20);
		}

		// PERF-UB-ENG-02: PathExistsForLocomotor reads terrain only, and a refused ranking and its route gate ask the same
		// pair in one tick. The first answer for the tick is reused, and a NoPath is remembered as well.
		bool PathExistsCached(Mobile mobile, CPos from, CPos to)
		{
			var now = world.WorldTick;
			if (pathExists.TryGet(now, mobile.Locomotor, from, to, out var known))
				return known;

			var exists = mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, from, to);
			pathExists.Store(now, mobile.Locomotor, from, to, exists);
			return exists;
		}

		/// <summary>The least-exposed path from the engineer to a cell next to the target, source first; null when none (or, with ENG-ROUTE-01 on, when the search was deferred or over budget: unsafe for this visit).</summary>
		List<CPos> SafeRoute(Actor capturer, Actor target, string caller = "", CPos? sneakRear = null, Func<CPos, bool> sneakLethal = null,
			CPos? exitFrom = null)
		{
#if CAMEO_DEV_LOGGING
			using var routeTime = TimeCapture(CapturePart.RouteSearch);
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("route_capture");
#endif
			RouteRefused = false;

			// ENGINEER-NO-ROUTE-MEMORY-01 (row engineer_no_route_memory_01): the ranking gets "no route" without a search for a site whose route-retry wait still runs.
			if (!sneakRear.HasValue && caller == "rank" && RankSearchHeld(target))
				return null;

			var tick = world.WorldTick;
			var routes = SafeRouteCA.For(player);
			var pair = ((ulong)capturer.ActorID << 32) | target.ActorID;
			var reuse = !sneakRear.HasValue && RouteReuseOn;
			if (reuse && routes.TryMemo(tick, CaptureRouteCaller, pair, out var memo))
				return memo.ToList();

			var mobile = capturer.TraitOrDefault<Mobile>();
			var origin = exitFrom ?? capturer.Location;
			if (exitFrom.HasValue)
			{
				if (mobile == null || !PathExistsCached(mobile, origin, initialBaseCenter))
					return null;
			}
			else if (mobile == null || !PathExistsCached(mobile, capturer.Location, target.Location))
			{
#if CAMEO_DEV_LOGGING
				captureLedger.Refuse(EngRefusal.NoPath, EngineerCaptureLedger.CallerIndex(caller), target.ActorID);
				routeCauseDev = "no_path";
#endif
				return null;
			}

			// ENG-ROUTE-01: at most SafeRouteCallsPerTick searches per world tick across the ranking, the recheck and the route gate; a deferred one is unsafe for this visit.
			var budget = sneakRear.HasValue || RouteBudgetOn;
			if (budget && (sneakRear.HasValue || Info.SafeRouteCallsPerTick > 0) &&
				!routes.TakeCallerSlot(tick, CaptureRouteCaller, RouteCallCap, sneakRear.HasValue ? 1 : 0, out var cap))
			{
				RouteCallsDeferred++;
				RouteRefused = true;
#if CAMEO_DEV_LOGGING
				captureLedger.Refuse(EngRefusal.CallCap, EngineerCaptureLedger.CallerIndex(caller), target.ActorID);
				routeCauseDev = "call_cap";
				if (CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): ENG saferoute caller={caller} deferred (call cap {cap}) tick {tick}");
#endif
				return null;
			}

			// A remembered overrun still takes a caller slot, but no engine search.
			var holdOverrun = !sneakRear.HasValue && budget;
			if (holdOverrun && routes.OverrunHeld(tick, CaptureRouteCaller, pair))
			{
				RouteRefused = true;
#if CAMEO_DEV_LOGGING
				captureLedger.Refuse(EngRefusal.OverrunMemo, EngineerCaptureLedger.CallerIndex(caller), target.ActorID);
				routeCauseDev = "memo";
#endif
				return null;
			}

			var footprint = exitFrom.HasValue ? new HashSet<CPos> { initialBaseCenter } :
				target.OccupiesSpace?.OccupiedCells().Select(c => c.Cell).ToHashSet() ?? [target.Location];
			var ring = new HashSet<CPos>();
			foreach (var c in footprint)
				for (var dx = -1; dx <= 1; dx++)
					for (var dy = -1; dy <= 1; dy++)
					{
						var n = new CPos(c.X + dx, c.Y + dy);
						if (!footprint.Contains(n) && world.Map.Contains(n) &&
							(exitFrom.HasValue || sneakRear is not CPos rear || SneakRearCell(n, target.Location, rear)))
							ring.Add(n);
					}

			if (sneakRear.HasValue && ring.Count == 0)
				return null;

			var limit = sneakRear.HasValue ? Math.Max(1, Info.SafeRouteExpansionBudget) : budget ? Info.SafeRouteExpansionBudget : 0;

			// ENG-CAPTURE-PERF-01: the bound on one visit. Only a cell whose danger is not yet known can stop the search, so a search over known cells always finishes.
			var visitLimit = !sneakRear.HasValue && budget ? Info.SafeRouteVisitBudget : 0;

			// ENGINEER-CAPTURE-01 F-2: approach cells (within ApproachCells of the target) charge no danger, the rule ExposedCells applies, and still count toward SafeRouteExpansionBudget.
			var approachFree = RouteApproachFreeOn;
			var approachTarget = target.Location;
			var approachCells = Info.ApproachCells;
#if CAMEO_DEV_LOGGING
			var watch = System.Diagnostics.Stopwatch.StartNew();
#endif
			int Cost(CPos loc)
			{
				if (sneakRear.HasValue)
				{
					var threat = sneakManager.EngineerSneakExposure(loc);
					if (InApproach(loc, approachTarget, approachCells))
						return loc != origin && sneakLethal(loc) ? PathGraph.PathCostForInvalidPath : 0;

					return threat;
				}

				if (approachFree && InApproach(loc, approachTarget, approachCells))
					return 0;

				if (visitLimit > 0)
				{
					ExpireDangerCache();
					if (VisitBudgetSpent(visitLimit, DangerMissesNow(), dangerCache.ContainsKey(loc)))
						throw new SafeRouteCA.DeferSearch();
				}

				return Danger(capturer, loc);
			}

			List<CPos> Search(Func<CPos, int> cost)
			{
#if CAMEO_DEV_LOGGING
				using var routeObservation = new SafeRouteCA.Observation(player, sneakRear.HasValue ? "sneak" : "capture");
#endif
				return mobile.PathFinder.FindPathToTargetCellByPredicate(
					capturer, [origin], ring.Contains, sneakRear.HasValue ? BlockedByActor.None : BlockedByActor.Stationary, cost);
			}

			// ENGINEER-SEARCH-COST-01 (row engineer_search_cost_01): a search that would only repeat the over-budget search of this engineer in this tick is not run;
			// the slot, the overrun memory and the refusal stay the same.
			var flood = SearchCostOn && !sneakRear.HasValue && limit > 0 && visitLimit == 0;
			var approachZone = approachFree ? approachCells : -1;
			var repeated = flood && floodMemo.Repeats(tick, capturer.ActorID, origin, approachTarget, approachZone, limit, ring);
			if (flood && !repeated)
				floodMemo.Begin(tick, capturer.ActorID, origin, approachTarget, approachZone, limit);
#if CAMEO_DEV_LOGGING
			if (repeated)
				FloodParityDev(capturer, mobile, origin, ring, Cost, limit, target);
#endif

			var result = routes.RunSearch(new SafeRouteCA.Request(tick, caller, reuse ? pair : 0, null,
				limit, Cost, Search, OverrunHoldTicks: holdOverrun ? RouteOverrunMemoryTicks : 0,
				MemoOwner: CaptureRouteCaller, OverrunKey: pair, NormalizeFrom: origin, CountDistinct: budget,
				KnownOverrun: repeated, FirstCost: flood && !repeated ? floodMemo.Note : null));
			if (flood && !repeated)
				floodMemo.End(result.Status == SafeRouteCA.Status.Overrun);

			if (result.Status == SafeRouteCA.Status.Deferred)
			{
				// Deferred like a search past the call cap: unsafe for this visit, no overrun memory, the next visit tries again.
				RouteCallsDeferred++;
				RouteRefused = true;
#if CAMEO_DEV_LOGGING
				captureLedger.Refuse(EngRefusal.CallCap, EngineerCaptureLedger.CallerIndex(caller), target.ActorID);
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): ENG saferoute caller={caller} deferred (visit budget {visitLimit}) tick {world.WorldTick}");
#endif
				return null;
			}
			if (result.Status == SafeRouteCA.Status.Overrun)
			{
				RouteBudgetOverruns++;
				RouteRefused = true;
#if CAMEO_DEV_LOGGING
				captureLedger.Refuse(EngRefusal.RouteOverrun, EngineerCaptureLedger.CallerIndex(caller), target.ActorID);
				routeCauseDev = "overrun";
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): ENG saferoute caller={caller} OVERRUN {capturer.Info.Name}->{target.Info.Name} evaluations>{limit} ring={ring.Count} {watch.ElapsedMilliseconds} ms tick {world.WorldTick} (overruns {RouteBudgetOverruns}, deferred {RouteCallsDeferred})");
#endif
				return null;
			}

#if CAMEO_DEV_LOGGING
			// D0a: a report at 5 ms (the PERF RULE gate), was 50 ms; the work units (evaluations) are in the line. Never an input.
			if (watch.ElapsedMilliseconds >= 5)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): ENG saferoute caller={caller} SLOW {capturer.Info.Name}->{target.Info.Name} evaluations={result.Cells} ring={ring.Count} path={result.Path.Count} {watch.ElapsedMilliseconds} ms tick {world.WorldTick}");
#endif
			if (result.Status == SafeRouteCA.Status.NoPath)
			{
#if CAMEO_DEV_LOGGING
				captureLedger.Refuse(EngRefusal.NoPath, EngineerCaptureLedger.CallerIndex(caller), target.ActorID);
				routeCauseDev = "no_path";
#endif
				return null;
			}

			return result.Path.ToList();
		}

		// CA parent verbatim, kept for MaxExposedRouteCells < 0 (the default until its A/B). It is only a reachability
		// check: the goal predicate `loc => true` matches the start cell, so the danger cost is never scored along any
		// route, and the caller discards the path anyway (maintainer's question, 2026-09-30). SafeRoute is the real one.
		Target SafePath(Actor capturer, Actor target)
		{
			var mobile = capturer.TraitOrDefault<Mobile>();
			if (mobile == null)
				return Target.Invalid;

			var locomotor = mobile.Locomotor;
			if (!mobile.PathFinder.PathExistsForLocomotor(locomotor, capturer.Location, target.Location))
				return Target.Invalid;

			var path = mobile.PathFinder.FindPathToTargetCellByPredicate(
				capturer, new[] { capturer.Location }, loc => true, BlockedByActor.Stationary,
				loc => world.FindActorsInCircle(world.Map.CenterOfCell(loc), Info.EnemyAvoidanceRadius)
					.Where(u => Judge(u, out var judged) && capturer.Owner.RelationshipWith(judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(u))
					.Where(u => !SquadManagerBotModuleCA.DisguiseFools(u, capturer.Owner.PlayerActor))
					.Sum(u => Math.Max(WDist.Zero.Length, Info.EnemyAvoidanceRadius.Length - (world.Map.CenterOfCell(loc) - u.CenterPosition).Length)));

			return path.Count == 0 ? Target.Invalid : Target.FromActor(target);
		}

		void QueueRepairBridgeOrder(IBot bot)
		{
			if (Info.RepairingActorTypes.Count == 0)
				return;

			var leases = BotUnitLeases.Of(player);
			var repairers = world.ActorsHavingTrait<RepairsBridges>()
				.Where(a => a.Owner == player && Info.RepairingActorTypes.Contains(a.Info.Name) && Available(a, leases, true))
				.ToList();

			if (repairers.Count == 0)
				return;

			// Few bridge huts per map, so a list is fine (AS parent).
			var huts = world.ActorsWithTrait<BridgeHut>()
				.Where(at => Info.RepairableHutActorTypes.Contains(at.Actor.Info.Name) && at.Trait.BridgeDamageState >= DamageState.Dead)
				.Select(at => at.Actor).ToList();
			huts.AddRange(world.ActorsWithTrait<LegacyBridgeHut>()
				.Where(at => Info.RepairableHutActorTypes.Contains(at.Actor.Info.Name) && at.Trait.BridgeDamageState >= DamageState.Dead)
				.Select(at => at.Actor));

			if (FogOn || Info.CheckRepairTargetsForVisibility)
				huts.RemoveAll(h => !(FogOn ? FogEngCrateGate.Admits(player, h) : h.CanBeViewedByPlayer(player)));

			SendOneRepairer(bot, leases, repairers, huts, EngineerJob.RepairBridge, "RepairBridge");
		}

		void QueueRepairBuildingOrder(IBot bot)
		{
			if (Info.RepairingActorTypes.Count == 0)
				return;

			var leases = BotUnitLeases.Of(player);
			var repairers = world.ActorsHavingTrait<InstantlyRepairs>()
				.Where(a => a.Owner == player && Info.RepairingActorTypes.Contains(a.Info.Name) && Available(a, leases, true))
				.ToList();

			if (repairers.Count == 0)
				return;

			// Allied buildings only: the bot knows its own and its allies' base, no fog involved.
			var targets = world.ActorsHavingTrait<InstantlyRepairable>().Where(t =>
			{
				if (!Info.RepairableActorTypes.Contains(t.Info.Name) || t.Owner.RelationshipWith(player) != PlayerRelationship.Ally)
					return false;

				var health = t.TraitOrDefault<IHealth>();
				return health != null && health.DamageState >= Info.RepairableDamageState;
			}).ToList();

			SendOneRepairer(bot, leases, repairers, targets, EngineerJob.RepairBuilding, "InstantRepair");
		}

		/// <summary>AS parent: the first repairer that reaches its nearest target goes; one per evaluation.</summary>
		void SendOneRepairer(IBot bot, IBotUnitLeases leases, List<Actor> repairers, List<Actor> targets, EngineerJob job, string orderString)
		{
			if (targets.Count == 0)
				return;

			foreach (var r in repairers)
			{
				foreach (var target in targets.OrderBy(a => (r.Location - a.Location).LengthSquared))
				{
					if (!AIUtils.PathExist(r, target.Location, target))
						continue;

					if (Assign(bot, leases, r, job, new Order(orderString, r, Target.FromActor(target), true), target))
						return;

					break;
				}
			}
		}

		/// <summary>The escort rule, free of world state so it can be tested: an undefended target needs no escort;
		/// otherwise our armed value near it must reach `superiorityPct` percent of the defenders'.</summary>
		public static bool EscortReady(int ownValue, int defenceValue, int superiorityPct) =>
			defenceValue <= 0 || (long)ownValue * 100 >= (long)defenceValue * superiorityPct;

		/// <summary>Superiority AND thinning: the defenders must also have fallen to `thinnedPct` percent of their value
		/// at publish. Free of world state so it can be tested.</summary>
		public static bool EscortReady(int ownValue, int defenceValue, int initialDefenceValue, int superiorityPct, int thinnedPct) =>
			defenceValue <= 0 || (EscortReady(ownValue, defenceValue, superiorityPct)
				&& (long)defenceValue * 100 <= (long)Math.Max(defenceValue, initialDefenceValue) * thinnedPct);

		static int CostOf(Actor a) => a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

		// DESIGN §19.5: the engineer owner is omniscient as a whole (maintainer 2026-09-30) — these scans see through fog.
		// FOG-REMEMBER-01: the defenders are read through Read, like GuardingEnemies. Row off = the live owner and dead flag, exactly as before;
		// row on = an unseen defender counts only through its frozen record.
		int DefenceValue(Actor target) =>
			world.FindActorsInCircle(target.CenterPosition, Info.EnemyAvoidanceRadius)
				.Where(u => !SquadManagerBotModuleCA.DisguiseFools(u, player.PlayerActor))
				.Where(u => u.Info.HasTraitInfo<AttackBaseInfo>() && Read(u, out var judged)
					&& player.RelationshipWith(judged) == PlayerRelationship.Enemy)
				.Sum(CostOf);

		int OwnArmedValueNear(Actor target) =>
			world.FindActorsInCircle(target.CenterPosition, Info.EnemyAvoidanceRadius)
				.Where(u => !u.IsDead && u.IsInWorld && u.Owner == player && u.Info.HasTraitInfo<AttackBaseInfo>()
					&& !u.Info.HasTraitInfo<BuildingInfo>())
				.Sum(CostOf);

		/// <summary>
		/// Maintainer 2026-09-30: escorts are ONLY for tech buildings (neutral, or a PriorityCapturableActorTypes
		/// entry) in an unsafe area. A building in the enemy's base is taken by stealth — an escort would give the
		/// engineer away — so it is never escorted: the engineer sneaks in alone along SafePath.
		/// </summary>
		public static bool EscortEligible(bool enemyOwned, bool priorityType) => priorityType || !enemyOwned;

		bool EscortEligible(Actor target) => Read(target, out var owner) && EscortEligible(target, owner);

		bool EscortEligible(Actor target, OpenRA.Player owner) =>
			EscortEligible(player.RelationshipWith(owner) == PlayerRelationship.Enemy,
				priorityCapturableTypes.Contains(target.Info.Name.ToLowerInvariant()));

		/// <summary>True when a defended tech target may not be attempted yet: escorts on, defenders present, and no
		/// ready escort plan for exactly this target. Enemy-base buildings are never blocked (stealth).</summary>
		bool BlockedByEscort(Actor target)
		{
#if CAMEO_DEV_LOGGING
			using var captureSpan = TimeCapture(CapturePart.Escort);
#endif
			if (!Info.EscortDefendedCaptures || !EscortEligible(target))
				return false;

			var defence = DefenceValue(target);
			if (defence <= 0)
			{
#if CAMEO_DEV_LOGGING
				if (escort?.Target == target && TrackCaptureEscort() is { } trace)
				{
					trace.Defence = 0;
					trace.Thinned = trace.Ready = true;
				}
#endif
				return false;
			}

			// One evaluation, one decision: no plan, another target's plan, or a matching plan that is not ready all block.
			var blocked = escort == null || escort.Target != target;
			if (!blocked)
			{
				escort.DefenceValue = defence;
				var ownNear = OwnArmedValueNear(target);
				blocked = !EscortReady(ownNear, defence, escort.InitialDefenceValue, Info.EscortSuperiority, Info.EscortThinnedPercent);
#if CAMEO_DEV_LOGGING
				if (TrackCaptureEscort() is { } trace)
				{
					trace.NearValue = ownNear;
					trace.Defence = defence;
					trace.Thinned = (long)defence * 100 <= (long)Math.Max(defence, escort.InitialDefenceValue) * Info.EscortThinnedPercent;
					trace.Ready = !blocked;
				}
#endif
			}

#if CAMEO_DEV_LOGGING
			if (blocked)
				captureLedger.Refuse(EngRefusal.EscortBlocked, 3, target.ActorID);
#endif
			return blocked;
		}

		/// <summary>Opens the one escort plan for the first defended candidate (the candidates arrive best first).</summary>
		void ConsiderEscort(IEnumerable<Actor> candidates)
		{
#if CAMEO_DEV_LOGGING
			using var captureSpan = TimeCapture(CapturePart.Escort);
#endif
			if (!Info.EscortDefendedCaptures || escort != null)
				return;

			foreach (var t in candidates)
			{
				if (!EscortEligible(t))
					continue;

				var defence = DefenceValue(t);
				if (defence <= 0)
					continue;

				escort = new EscortPlan
				{
					Episode = escortEpisodes.Admit(),
					Target = t, MissionId = CaptureMissionId(t.Info.Name, t.ActorID), SinceTick = world.WorldTick, DefenceValue = defence,
					InitialDefenceValue = defence
				};
#if CAMEO_DEV_LOGGING
				TrackCaptureEscort();
#endif

				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player, MissionId = escort.MissionId, Event = BotMissionEvent.Published,
					Executor = "Engineers", MissionType = "capture", TargetCell = t.Location, Value = defence
				});
				return;
			}
		}

		/// <summary>Ends a plan whose target is gone or ours, and denies one whose escort never came.</summary>
		void HousekeepEscort(int tick)
		{
			if (escort == null || escort.Committed)
				return;

			var t = escort.Target;
			if (!Read(t, out var escortOwner) || escortOwner == player)
			{
				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player, MissionId = escort.MissionId, Event = BotMissionEvent.Denied, Reason = BotMissionReasons.TargetGone,
					Executor = "Engineers", MissionType = "capture"
				});
				escort = null;
				return;
			}

			if (tick - escort.SinceTick < Info.EscortWaitTicks)
				return;

#if CAMEO_DEV_LOGGING
			if (CaptureEscortDev.Latest(player) is { } trace && trace.Episode == escort.Episode)
			{
				trace.TimedOut = true;
				trace.TimeoutTick = tick;
				captureEndedEscort = trace;
			}
#endif
			// No escort in time: no execution attempt ever existed — mission feedback, then the shelf.
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = player, MissionId = escort.MissionId, Event = BotMissionEvent.Denied, Reason = BotMissionReasons.NoUnits,
				Executor = "Engineers", MissionType = "capture", TargetCell = t.Location, Value = escort.DefenceValue
			});
			Shelve(escort.MissionId, tick);
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = player, MissionId = escort.MissionId, Event = BotMissionEvent.Dormant, Reason = BotMissionReasons.NoUnits,
				Executor = "Engineers", MissionType = "capture", TargetCell = t.Location
			});
			escort = null;
		}

		/// <summary>The escort seam: one standing guard request at the escorted target while its mission lives.</summary>
		IReadOnlyList<BotProtectionRequest> IBotProtectionRequestProvider.ProtectionRequests =>
			escort == null || !Read(escort.Target, out _)
				? []
				: [new BotProtectionRequest(escort.Target.Location, EscortRequestValue(escort.DefenceValue, EscortRequestFloor()), world.WorldTick + Info.EscortRequestTicks, escort.Episode)];

		/// <summary>A target already carrying `max` live capture attempts takes no more (max ≤ 0: no limit).</summary>
		public static bool TargetFull(int liveAttempts, int max) => max > 0 && liveAttempts >= max;

		bool TargetFull(Actor target) =>
			TargetFull(assigned.Values.Count(j => j.Job == EngineerJob.Capture && j.Target == target), Info.MaxEngineersPerTarget);

		// MC1 (docs/design/AI_MISSION_CARDS.md): every capture is a mission card. The mission is the building (its
		// strategic reason survives a lost engineer, and a change of owner); each engineer sent at it is one attempt.
		public static string CaptureMissionId(string actorType, uint actorId) => $"capture:{actorType}:{actorId}";

		/// <summary>The dormant shelf's trigger, free of world state so it can be tested.</summary>
		public static bool GoesDormant(int failStreak, int threshold) => threshold > 0 && failStreak >= threshold;

		/// <summary>S1: the escalating shelf. Episode 1 rests CaptureDormantTicks; every further shelve of the
		/// same mission adds another, capped at CaptureDormantEscalationMax × base. Free of world state.</summary>
		public static int DormantWindowTicks(int baseTicks, int episode, int escalationMax)
		{
			if (baseTicks <= 0)
				return 0;
			var multiplier = Math.Clamp(episode, 1, Math.Max(1, escalationMax));
			return (int)Math.Min(int.MaxValue, (long)baseTicks * multiplier);
		}

		/// <summary>Parks a mission on the dormant shelf for this episode's escalated window.</summary>
		int Shelve(string missionId, int tick)
		{
			var episode = dormantEpisodes.GetValueOrDefault(missionId) + 1;
			dormantEpisodes[missionId] = episode;
			var until = tick + DormantWindowTicks(Info.CaptureDormantTicks, episode, Info.CaptureDormantEscalationMax);
			dormantUntil[missionId] = until;
			return until;
		}

		bool Dormant(Actor target) =>
			dormantUntil.TryGetValue(CaptureMissionId(target.Info.Name, target.ActorID), out var until) && world.WorldTick < until;

		/// <summary>How a capture attempt ended, free of world state so it can be tested. Order matters: an engineer
		/// consumed by a successful capture is also "dead" (Actor.IsDead includes Disposed).</summary>
		public static (BotMissionAttemptState State, string Reason) CaptureVerdict(bool targetOurs, bool stuck, bool engineerDead, bool targetGone)
		{
			if (targetOurs)
				return (BotMissionAttemptState.Success, BotMissionReasons.Done);

			if (stuck)
				return (BotMissionAttemptState.Released, BotMissionReasons.Stuck);

			if (engineerDead)
				return (BotMissionAttemptState.Failed, BotMissionReasons.LostUnits);

			if (targetGone)
				return (BotMissionAttemptState.Released, BotMissionReasons.TargetGone);

			return (BotMissionAttemptState.Released, BotMissionReasons.Dropped);
		}

		void StartMission(Assignment job, Actor engineer, string executor = "Engineers")
		{
			var target = job.Target;
			job.MissionId = CaptureMissionId(target.Info.Name, target.ActorID);

			// A card leaving the shelf is its own event, before the attempt that follows it.
			if (dormantUntil.Remove(job.MissionId))
				BotMissionLog.Write(new BotMissionRecord
				{
					Player = player, MissionId = job.MissionId, Event = BotMissionEvent.Reopened, Reason = BotMissionReasons.Timeout,
					Executor = "Engineers", MissionType = "capture", TargetCell = target.Location
				});

			job.Attempt = missionAttempts.GetValueOrDefault(job.MissionId) + 1;
			missionAttempts[job.MissionId] = job.Attempt;
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = player, MissionId = job.MissionId, Attempt = job.Attempt, State = BotMissionAttemptState.Committed,
				Executor = "Engineers", MissionType = "capture", TargetCell = target.Location, Units = 1
			});
#if CAMEO_DEV_LOGGING
			// One classification point for both assignment paths (walking order and transport run). A refused request never reaches here.
			if (job.Job == EngineerJob.Capture)
				ClassifyCaptureAttempt(job, target);
#endif
		}

		void EndMission(Actor engineer, Assignment job, EngineerCheck check, bool pulledBack = false, bool superseded = false)
		{
			if (job.MissionId == null)
				return;

			// The escorted attempt is over either way: the escort's job ends with it.
			if (escort != null && escort.MissionId == job.MissionId)
				escort = null;

			var target = job.Target;
			OpenRA.Player targetOwner = null;
			var targetGone = target == null || !Read(target, out targetOwner);
			var (state, reason) = CaptureVerdict(!targetGone && targetOwner == player, check == EngineerCheck.Stuck,
				engineer.IsDead, targetGone);

			// C7 slice (c): receipts, decision log only. ownership_changed = the bot SEES its own ownership at the verdict; every other
			// end of a tagged capture is "ended" with its verdict reason. Orders and idle engineers are not receipts.
			if (job.Job == EngineerJob.Capture && target != null)
				foreach (var row in CaptureReceipts.EndRows(job.Pass, state == BotMissionAttemptState.Success, target.CanBeViewedByPlayer(player)))
					RecordCapture(world.WorldTick, job.Pass, row, reason, target);
#if CAMEO_DEV_LOGGING
			if (job.Job == EngineerJob.Capture)
				RecordCaptureResult(job, state == BotMissionAttemptState.Success);
#endif

							// A voluntary retreat (RouteRecheckTicks): released, outmatched; it does not feed the dormant shelf.
							if (pulledBack && state == BotMissionAttemptState.Released && reason == BotMissionReasons.Dropped)
								reason = BotMissionReasons.Outmatched;

							// TC-2e: a stand-down to an outranking ally's published claim — released, superseded;
							// like the voluntary retreat, it does not feed the dormant shelf.
							if (superseded && state == BotMissionAttemptState.Released && reason == BotMissionReasons.Dropped)
								reason = BotMissionReasons.Superseded;
#if CAMEO_DEV_LOGGING
			if (job.FromSneak)
				RecordSneak(engineer, job.SneakJourneyTick, "terminal", reason, target?.ActorID);
#endif
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = player, MissionId = job.MissionId, Attempt = job.Attempt, State = state, Reason = reason,
				Executor = "Engineers", MissionType = "capture", TargetCell = target?.Location, Units = 1,

				// Where the attempt ended: for a lost engineer, where it fell (on the route or at the target).
				UnitCell = world.Map.CellContaining(engineer.CenterPosition)
			});

			// The dormant shelf: a success clears both streaks; consecutive losses rest the mission.
			// A consecutive `Released/outmatched` run feeds the retreat shelf instead — a voluntary
			// retreat is not a failure, but sustained commit-retreat churn still rests the target.
			if (state == BotMissionAttemptState.Success)
			{
				if (job.Job == EngineerJob.Capture && SneakOn && sneakLossDelay > 0)
					RecordSneakResult(false);

				missionFailStreak.Remove(job.MissionId);
				missionRetreatStreak.Remove(job.MissionId);
			}
			else if (state == BotMissionAttemptState.Failed)
			{
				missionRetreatStreak.Remove(job.MissionId);
				var streak = missionFailStreak.GetValueOrDefault(job.MissionId) + 1;
				missionFailStreak[job.MissionId] = streak;
				if (GoesDormant(streak, Info.CaptureFailuresBeforeDormant))
				{
					missionFailStreak.Remove(job.MissionId);
					Shelve(job.MissionId, world.WorldTick);
					BotMissionLog.Write(new BotMissionRecord
					{
						Player = player, MissionId = job.MissionId, Event = BotMissionEvent.Dormant, Reason = BotMissionReasons.Outmatched,
						Executor = "Engineers", MissionType = "capture", TargetCell = target?.Location
					});
				}
			}
			else if (state == BotMissionAttemptState.Released && reason == BotMissionReasons.Outmatched)
			{
				var retreats = missionRetreatStreak.GetValueOrDefault(job.MissionId) + 1;
				missionRetreatStreak[job.MissionId] = retreats;
				if (GoesDormant(retreats, Info.CaptureRetreatsBeforeDormant))
				{
					missionRetreatStreak.Remove(job.MissionId);
					Shelve(job.MissionId, world.WorldTick);
					BotMissionLog.Write(new BotMissionRecord
					{
						Player = player, MissionId = job.MissionId, Event = BotMissionEvent.Dormant, Reason = BotMissionReasons.Outmatched,
						Executor = "Engineers", MissionType = "capture", TargetCell = target?.Location
					});
				}
			}
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			if (IsTraitDisabled)
				return null;

			var nodes = new List<MiniYamlNode> { new("InitialBaseCenter", FieldSaver.FormatValue(initialBaseCenter)) };

			// ENGDROP: the scheduler's two deadlines (world ticks fit an int). The bot RNG streams are not saved by any module.
			if (dropStarted)
			{
				nodes.Add(new("DropNextOpportunityTick", FieldSaver.FormatValue((int)dropState.NextOpportunityTick)));
				nodes.Add(new("DropNextRegularTick", FieldSaver.FormatValue((int)dropState.NextRegularTick)));
			}

			return nodes;
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			// Existing saves contain no escort admission history. Identity remains UNKNOWN after load;
			// do not change legacy save fields, orders or restore behavior to manufacture provenance.
			escortEpisodes.Invalidate();
			if (escort != null)
				escort.Episode = default;
			if (self.World.IsReplay)
				return;

			var nodes = data.ToDictionary();
			if (nodes.TryGetValue("InitialBaseCenter", out var node))
				initialBaseCenter = FieldLoader.GetValue<CPos>("InitialBaseCenter", node.Value);

			if (Info.UseDropScheduler && nodes.TryGetValue("DropNextOpportunityTick", out var opportunityNode)
				&& nodes.TryGetValue("DropNextRegularTick", out var regularNode))
			{
				dropState = new DropScheduleState(
					FieldLoader.GetValue<int>("DropNextOpportunityTick", opportunityNode.Value),
					FieldLoader.GetValue<int>("DropNextRegularTick", regularNode.Value));
				dropStarted = true;
			}
		}
	}
}

