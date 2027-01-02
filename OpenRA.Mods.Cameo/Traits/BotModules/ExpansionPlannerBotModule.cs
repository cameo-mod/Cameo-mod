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
using System.Collections.Immutable;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using BotCallPeriod = OpenRA.Mods.CA.BotCallPeriod;
using BotRng = OpenRA.Mods.CA.BotRng;
using BotVisitClock = OpenRA.Mods.CA.BotVisitClock;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using CAAIUtils = OpenRA.Mods.CA.AIUtils;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	[Desc("Phase EX-0 of the expansion planner (docs/design/AI_ARCHITECTURE.md §12.13): scores every resource field",
		"we hold no refinery at by value x safety / time-until-it-pays and keeps the best one as the target field.",
		"Telemetry only: nothing reads the target yet (EX-1 makes the base builder walk toward it).")]
	public class ExpansionPlannerBotModuleInfo : ConditionalTraitInfo, NotBefore<ResourceMapBotModuleInfo>
	{
		[Desc("Ticks between two re-plans.")]
		public readonly int ReplanTicks = 250;

		[Desc("How far (cells) one new building extends the base: the step of the building line toward a field.")]
		public readonly int LinkStepCells = 4;

		[Desc("Compare up to three short-range field destinations before choosing the next crawl target.")]
		public readonly bool CrawlFieldLookaheadEnabled = false;

		[Desc("How far (cells) a field's resource edge may be from the tiles of a building that gives buildable area for",
			"its anchor to be claimable — the law's refinery sits flush to the field, so the field edge, not the spreader,",
			"is what must be in reach. A field farther than this needs link buildings (the base crawl) first.")]
		public readonly int ReachCells = 6;

		[Desc("YARD-SITE-SAFE-01A: bind a bot expansion transform to a checked arrival cell and retreat uncovered MCVs when a yard stands.")]
		public readonly bool YardSiteSafe01A = false;

		[Desc("YARD-SITE-SAFE-01B: rank safe MCV expansion fields by routed distance and require an accepted escort for contested sites.")]
		public readonly bool YardSiteSafe01B = false;

		[Desc("When a yard loss leaves at most one standing, recover an expansion MCV at a safe local site.")]
		public readonly bool McvDeployOnYardLoss01 = false;

		[Desc("Radius (cells) around a field's resource centre in which our own combat units count as its guard.")]
		public readonly int GuardRadiusCells = 12;

		[Desc("Smoothing (ticks) added to the time-until-it-pays, so a field next to the yard does not divide by ~0.")]
		public readonly int TauTicks = 750;

		[Desc("Window (ticks) over which the income used to turn costs into time is measured.")]
		public readonly int IncomeWindowTicks = 1500;

		[Desc("EX-1: publish the target field to the base builder, whose BaseCrawl placements then walk toward it.",
			"False = telemetry only (EX-0).")]
		public readonly bool DriveBaseCrawl = false;

		[Desc("TF-1 (FINDINGS_2026-10-11_turtle_regression increment 1): bound OPTIONAL crawl-link supply to a",
			"per-target allowance that only paid link admissions spend, gated on deterministic frontier progress",
			"toward the aim — a stalled route parks until the target moves. Mandatory power and refinery",
			"deployment never consult it. False = the traced unbounded supply (default off).")]
		public readonly bool BoundCrawlLinkSupply = false;

		[Desc("TF-1: paid cost an optional-link episode may supply before the route parks. 0 = no cost bound.")]
		public readonly int OptionalLinkCostAllowance = 6000;

		[Desc("TF-1: paid links an optional-link episode may supply before the route parks. 0 = no count bound.")]
		public readonly int OptionalLinkCountAllowance = 4;

		[Desc("TF-1: re-plans an outstanding paid link may go without advancing the frontier before the route",
			"parks. At ReplanTicks=250, 6 re-plans is ~1500 ticks — a slow build's produce-and-place window.")]
		public readonly int OptionalLinkNonprogressReplans = 6;

		/// <summary>Measured re-plans a pending queue intent may go unobserved in production before it drops uncharged.</summary>
		public readonly int OptionalLinkPendingReplans = 2;

		[Desc("CRAWL-SAFETY (FINDINGS_2026-10-12 S3): scout, escort, defend and army-parity gates on the",
			"optional crawl link. An unexplored aim is scouted first (the want waits ScoutWaitReplans while",
			"publishing a scout-interest cell); a contested frontier (remembered enemy value at the aim)",
			"publishes a front defence until covered and an escort request until our guard outweighs the",
			"threat; while the remembered own-vs-enemy army ratio sits below the difficulty-scaled floor no",
			"optional link is wanted at all (army production keeps priority); N links lost near the frontier",
			"park the target's route for LossParkTicks. Mandatory power bypasses every gate. False = the want",
			"rides bare (default off).")]
		public readonly bool UseCrawlSafety = false;

		[Desc("Request a ground defence for an exposed committed crawl anchor or a newly claimed field refinery.")]
		public readonly bool FrontObjectiveDefence = false;

		[Desc("DEF-COVER-01 coverage and queue work units per world tick. The learned grant is clamped to 32–128.")]
		public readonly int FrontCoverWorkPerTick = 64;

		[Desc("BWM step 5 slice 7 (ablation row bwm_team_claims, neutral): the planner joins its team's keyed claim board (TeamClaimBoard: TryClaim / Release / Holder with expiry by tick, first key crawlplan:<fieldId>).",
			"No consumer moves in this slice. Off = TeamClaims() answers null and nothing is armed.")]
		public readonly bool UseTeamClaimBoard = false;

		[Desc("CRAWL D7 on the team claim board (ablation row crawl_goal_claim_board, neutral): the one owner per crawl goal lives on the board key crawlplan:<fieldId> instead of the registry's goal claims.",
			"The claim expires after the learned crawl.team_claim_stale_ticks without route progress (renewed on progress), a reached goal keeps its key until its refinery stands or the refinery wait ends,",
			"a defeated member's key is removed by the next claimant. Needs crawl_team_goal_claim and bwm_team_claims. Off, or no board = the registry path, unchanged.")]
		public readonly bool UseCrawlGoalClaimBoard = false;

		[Desc("Request bounded front defence for a newly operational remote refinery when observed enemy threat reaches it or its dock.",
			"A stalled disabled queue can admit one recovery; if it re-enables, one temporary overlap is possible.",
			"Uses the existing crawl safety defence claim and placement. False = no follow-through.")]
		public readonly bool ExpansionRefineryDefence = false;

		[Desc("CS: remembered own-vs-enemy army ratio below which no optional link is wanted, on the",
			"BotSituation.CombatRatioPct scale (100 = even, larger = we win) — the EASY end of the",
			"difficulty line, interpolated to the HARD end by bot rank. 0 disables the gate.")]
		public readonly int ArmyParityPctEasy = 40;

		public readonly int ArmyParityPctHard = 80;

		[Desc("CS: links lost within LossCellRadiusCells of one another park the target's route — the",
			"farmed-cell bound at the EASY end of the difficulty line (easier bots tolerate more farming).",
			"0 disables loss parking.")]
		public readonly int LossesToParkEasy = 5;

		public readonly int LossesToParkHard = 2;

		[Desc("CS: own building cells within this distance (cells) of the frontier->aim segment belong to",
			"the watched corridor — losses there count toward the park.")]
		public readonly int LossWatchRadiusCells = 14;

		[Desc("CS: lost cells this close together count as the same farmed cell.")]
		public readonly int LossCellRadiusCells = 4;

		[Desc("CS: ticks a loss-farmed target field stays out of the candidates.")]
		public readonly int LossParkTicks = 7500;

		[Desc("crawl_advance_only (CRAWL-LONG-01, row of the same name): under the refinery law a crawl placement must strictly reduce the distance from our buildable-area frontier to the aim, searched around the frontier;",
			"a wanted link with no forward cell is placed at a base cell and the crawl target is parked for CrawlNoAdvanceParkTicks, so the want ends instead of firing a power plant every re-plan. Needs DriveBaseCrawl. False = as before.")]
		public readonly bool CrawlAdvanceOnly = false;

		[Desc("With CrawlAdvanceOnly, reachable refinery anchors do not suppress a forward link when no owned queue has a refinery option or outstanding refinery work.",
			"Does not prove field identity or authorize a refinery. False preserves the existing global gate.")]
		public readonly bool CrawlUnbuildableRefineryDoesNotBlock = false;

		[Desc("crawl_advance_only: how long the crawl target stays out of the field choice after a wanted link found no forward cell.")]
		public readonly int CrawlNoAdvanceParkTicks = 3000;

		[Desc("crawl_advance_only: the crawl distance cap, in cells from the nearest own construction yard to the target field: CrawlMaxDistanceMin at the easiest tier up to CrawlMaxDistanceMax at the",
			"hardest, one equal-step line on the difficulty ladder with noob one step below (USER values 11-22: 30 + 5r = Noob 25, Easiest 30, Hard 50, God 75). A crawl whose target is beyond it is not started;",
			"a field within it is preferred as the crawl target. No own yard = no crawl.")]
		public readonly int CrawlMaxDistanceMin = 30;

		[Desc("crawl_advance_only: the cap at the hardest tier (see CrawlMaxDistanceMin).")]
		public readonly int CrawlMaxDistanceMax = 75;

		[Desc("crawl_advance_only: the cap for an owner that is not on the difficulty ladder (hard's value).")]
		public readonly int CrawlMaxDistanceUnranked = 50;

		[Desc("crawl_advance_search (CR-013, row of the same name): the forward test of crawl_advance_only runs inside the candidate search on the footprint of the resolved placement variant, and the search",
			"walks the legal cells in distance-to-aim order until one advances (bounded), so one non-advancing nearest cell no longer parks the field; it is parked only when no legal cell advances.",
			"Needs CrawlAdvanceOnly. False = only the first legal cell is tested, on the nominal footprint.")]
		public readonly bool CrawlAdvanceSearch = false;

		[Desc("crawl_target_sticky (CRAWL-LONG-01, row of the same name): once a crawl has started (a link was wanted toward a field) the field stays the target until it is reached, becomes invalid",
			"(taken, claimed, yielded to an ally, out of the field list) or the crawl_advance_only park fires; a better score elsewhere does not flip it. Needs DriveBaseCrawl. False = the target is re-picked every plan.")]
		public readonly bool CrawlTargetSticky = false;

		[Desc("BWM step 5 slice 8b follow-up (row fog_resource_sites, capability; needs fog_resource_view): the refinery fallback scan reads each cell's ore as the team can know it now (live where a member sees it, else remembered) instead of the live resource layer.",
			"False = the live layer.")]
		public readonly bool FogResourceSites = false;

		[Desc("crawl_ally_anchor (BS-03 c9 port, light team crawl): with the lobby option allybuild on, the visible allied construction yards are crawl anchors next to our own yards (the crawl cap and the",
			"target choice measure from the nearest of them) and the allied buildable-area buildings join the frontier the crawl closes on the aim from. Needs CrawlAdvanceOnly. False = own yards and own frontier only.")]
		public readonly bool CrawlAllyAnchor = false;

		[Desc("crawl_sticky_expiry (Opus V08G ruling a): a committed crawl target (CrawlTargetSticky) is released and parked for CrawlStickyExpiryTicks when our buildable-area frontier gets no closer to it for that long,",
			"for ANY reason (a refused want, a gate, a threat). Needs CrawlTargetSticky and CrawlAdvanceOnly or UseCrawlSafety (the park reads one of them). False = a commit lasts until reached, invalid or parked.")]
		public readonly bool CrawlStickyExpiry = false;

		[Desc("crawl_sticky_expiry: ticks without frontier progress before the commit is released, and how long the field is then parked.")]
		public readonly int CrawlStickyExpiryTicks = 3000;

		[Desc("crawl_pause_bound (Opus V08G ruling b, BS-03 c7 semantics): the crawl pauses while the CRAWL-SAFETY gate refuses it for enemy value at the frontier or aim; the pause lasts at most CrawlMaxPause ticks",
			"(900 + 150 r: Noob 750, Easiest 900, Hard 1500, God 2250), then the target is parked for CrawlPauseParkTicks and the commit released. The escort request is at least CrawlEscortValue (900 + 150 r).",
			"Mandatory power never pauses. Needs UseCrawlSafety. False = the safety refusals as before, unbounded.")]
		public readonly bool CrawlPauseBound = false;

		[Desc("crawl_pause_bound: the longest pause at the easiest / hardest tier (equal steps; noob one step below easiest) and for an owner off the ladder.",
			"The scaled value is the prior of the learned knob crawl.pause_bound_ticks (clamped to 250..4500); 0 or less = no bound and nothing learned.")]
		public readonly int CrawlMaxPauseEasiest = 900;

		public readonly int CrawlMaxPauseHardest = 2250;

		public readonly int CrawlMaxPauseUnranked = 1500;

		[Desc("crawl_pause_bound: the escort request value floor at the easiest / hardest tier (900 + 150 r) and for an owner off the ladder.")]
		public readonly int CrawlEscortValueEasiest = 900;

		public readonly int CrawlEscortValueHardest = 2250;

		public readonly int CrawlEscortValueUnranked = 1500;

		[Desc("crawl_pause_bound: how long the target stays parked after its pause ran out.")]
		public readonly int CrawlPauseParkTicks = 3000;

		[Desc("CS: re-plans an unexplored aim may hold the link want while scouts close in. 0 = hold until",
			"explored without bound (the interest cell keeps drawing scouts either way).")]
		public readonly int ScoutWaitReplans = 4;

		[Desc("CS: own guard value must reach this percent of the remembered enemy value at the front",
			"before a contested link admits — below it the frontier publishes an escort request instead.")]
		public readonly int FrontGuardPercent = 110;

		[Desc("CS: own armed-building value within FrontCoverRadiusCells of the frontier that a contested",
			"front demands before the next link — below it the planner publishes a front-defence want",
			"instead. 0 disables the defence want.")]
		public readonly int FrontCoverMinValue = 600;

		[Desc("CS: radius (cells) around the frontier anchor inside which own armed buildings count as",
			"front cover. The crawl's safety gate reads it as the prior of the learned knob crawl.front_cover_radius_cells (clamped to 4..20).")]
		public readonly int FrontCoverRadiusCells = 10;

		[Desc("CS: ticks a published escort request stays live between re-plans (re-emitted each plan).")]
		public readonly int EscortRequestTicks = 600;

		[Desc("EX-2: while the target field is in reach and unclaimed, ask the base builder for a refinery there, beyond",
			"its fixed optimum (every field in reach gets one). Needs DriveBaseCrawl, which publishes the target.")]
		public readonly bool DriveRefineries = false;

		[Desc("EX-2: an own refinery this close (cells) to a field's resource centre claims it.")]
		public readonly int ClaimRadiusCells = 8;

		[Desc("EX-2: refineries built while a field stayed unclaimed before the field is parked (a placement that keeps",
			"missing it must not turn into a refinery loop).")]
		public readonly int MaxClaimAttempts = 2;

		[Desc("EX-2: ticks a parked field is left out of the candidates.")]
		public readonly int ParkTicks = 3000;

		[Desc("EX-3: tell McvExpansionManagerBotModule where an MCV should found its next base (it still decides when).")]
		public readonly bool DriveMcvSite = false;

		[Desc("EX-3: only fields at least this many link buildings away are MCV sites; nearer ones the building line reaches.")]
		public readonly int McvMinHops = 3;

		[Desc("EX-3: smoothing (cells) added to the MCV's distance to a site, so the nearest field does not divide by ~0.")]
		public readonly int McvTauCells = 10;

		[Desc("LC3 (AI_REVIEW_FRANSOTTO P1a): the same field handed out this many times in a row is parked for ParkTicks.",
			"The MCV module only asks again for an IDLE MCV, so a repeat means the last attempt there failed (no deploy",
			"cell, blocked, or rejected); the module records its own checkspot, not ours, so without this the field comes",
			"back forever. 0 disables.")]
		public readonly int McvMaxSiteHandouts = 3;

		[Desc("M2-d 3b (registry switch McvSingleIssuer): the never-wander ladder's rung-4 search tests at most this many spiral cells per planner tick, across all MCVs,",
			"resuming where it stopped; it never runs inside the manager's ask. A perf budget, not a behaviour value: it bounds the work per tick and never decides where",
			"or whether an MCV goes (worst case ceil(cells / budget) planner ticks). Values below 1 count as 1.")]
		public readonly int McvLadderCellBudget = 400;

		[Desc("MCV-DEPLOY-FAIL-01 switch (ablation row mcv_deploy_fail_park): a field handed to an idle MCV whose deploy silently",
			"failed is parked for DeployFailParkTicks, and the per-MCV failed-handout breaker runs. Needs MCV-SAFE armed (the handouts are recorded by its guard pass); without it nothing is recorded and nothing changes. Off = the pre-fix handout rules.")]
		public readonly bool McvDeployFailPark = false;

		[Desc("Recover a failed tagged MCV plan through the existing single issuer and a bounded local deployment fallback.")]
		public readonly bool McvGrace01 = false;

		[Desc("MCV-ROUTE-COMMIT-01 (row mcv_route_commit_01; SECOND_YARD_TRACE E7DD0EDA): the idle clock of an MCV hand-out starts when the manager has ordered it, not when the planner",
			"was asked. A hand-out that was only asked for (the probe of an en-route abort sends a Stop, no order) is no failed deploy until the manager has had three scans to order it.",
			"Needs McvDeployFailPark and the registry switch McvSingleIssuer. Off = the clock runs from the first ask, as before.")]
		public readonly bool McvRouteCommit = false;

		[Desc("TEAMCLAIM-HALF-01 switch (ablation row teamclaim_enemy_half): the enemy half is a lower tier, not a ban. An MCV site in the enemy half is",
			"refused while the own side has a candidate (RequestMcv and the team-claim path), and offered only when that search finds none. A DEV log line per team-claim refusal. Off = the pre-change ban in RequestMcv and no team-path refusal.")]
		public readonly bool TeamClaimEnemyHalf = false;

		[Desc("EXPAND-FIX-01 F1 (ablation row mcv_ally_access): the long-MCV gate (short-crawl test, hops) measures from the own AND the visible allied construction yards, the same anchors the crawl uses.",
			"Needs crawl_ally_anchor (the lobby must allow building next to allied buildings); without it nothing changes. Off = the gate measures from the own yards only.")]
		public readonly bool McvAllyAccess = false;

		[Desc("EXPAND-FIX-01 F2 (ablation row mcv_ally_exclusion): a field is not an MCV target while an MCV site (own lease, own or allied claim, published allied lease) lies within max(ClaimRadiusCells, the short crawl range),",
			"nor within that range of a visible allied yard, nor within ClaimRadiusCells of a visible allied refinery. Off = ClaimRadiusCells around own and claimed sites only.")]
		public readonly bool McvAllyExclusion = false;

		[Desc("EXPAND-FIX-01 F3 (ablation row mcv_lease_publish): every MCV hand-out to a field is published at grant time as an actor-bound claim in the team expansion registry, after it is revalidated against the allied claims and MCVs standing near the site,",
			"so allied planners reserve its site at once. The claim is derived state (not counted against a bid limit) and is released when the MCV dies, deploys or gives its lease up. A save keeps the lease (MCV and site, key McvLeasesV1) and a load publishes its claim again",
			"before the first bot tick, so no ally can take the site in between. Needs McvAllyExclusion on the reading side. Off = hand-outs stay private.")]
		public readonly bool McvLeasePublish = false;

		[Desc("EXPAND-FIX-01 F4 (USER ruling 12-05, ablation row mcv_fallback_guard): the safe-path fallback sends an expansion MCV to the main base ONLY when the player has no construction yard at all (the last-yard recovery).",
			"With any yard, remote or not, the MCV is not sent to the base: it waits or takes the next field. Off = the pre-fix fallback.")]
		public readonly bool McvFallbackGuard = false;

		[Desc("EXPAND-FIX-01 F7 TEXP-STOP-01 (ablation row crawl_link_stop): a crawl link toward a field already in reach of a refinery spot stops at once, and the crawl redirects to the next field.",
			"Off = the crawl waits on the reached field for its refinery until the wait times out (the pre-fix behaviour).")]
		public readonly bool CrawlLinkStop = false;

		[Desc("CRAWL-REACH-02 slice A (ablation row crawl_placement_anchors): the crawl start gate admits a field within StartHops link hops of the NEAREST own building that gives buildable area (the engine's placement rule, Building.IsCloseEnoughToBase),",
			"not only within the short range of a construction yard; a link already placed is itself an anchor, so the chain can advance to a far field without a second yard. A building whose grant is disabled or of another area type no longer counts as a frontier.",
			"The crawl cap (CrawlMaxDistance) is still measured from the yards, and the MCV planner and the legacy path keep the yard list. Off = the yard-only start gate (the pre-fix behaviour).")]
		public readonly bool CrawlPlacementAnchors = false;

		[Desc("CRAWL-REACH-02 slice A: the prior of the learned knob crawl.start_hops (bounds 1..4), the link hops from the frontier within which a field may start a crawl; the seed 2 = McvMinHops - 1 is the window the yard rule had (14 cells), now measured from the frontier.",
			"Read through the learned-knob seam (global x own faction x enemy faction x observed style); without a provider the prior stands. Only read with CrawlPlacementAnchors on.")]
		public readonly int CrawlStartHops = 2;

		[Desc("MCV-FAR-FIELD-01 (row mcv_far_field_01; USER 12-23): a field the crawl may start toward now (its own start gate: crawl.start_hops, crawl cap, not parked, not taken) is the crawl's. An MCV is offered every other field first,",
			"best score first over a safe route, and a near field only when no other field is left, on the last try of an ask, or when the main yard is lost. A field the crawl does not take is open to an MCV whatever McvMinHops says.",
			"A running trip is never changed. Needs crawl_placement_anchors. Off = every field at McvMinHops or more is an MCV field.")]
		public readonly bool McvFarField = false;

		[Desc("MCV-FAR-FIELD-01: the prior of the learned knob crawl.start_hops (bounds 1..4) while the row is on, so the crawl may start toward the fields the MCV leaves to it. Off or ablated = CrawlStartHops.")]
		public readonly int McvFarFieldStartHops = 3;

		[Desc("CRAWL-LEARN-01 L1 COMMIT (ablation row crawl_goal_commit; PLAN_03): the crawl goal is ONE committed field, separate from the link. It is committed at the pick (not when a link is wanted), kept until it is reached, unreachable (parked, taken by an MCV or ally claim, beyond the crawl cap) or lost, or until another crawlable field beats it by the learned margin (CrawlCommitMarginPct),",
			"and it is admitted by the crawl cap and the park/reservation checks, not by the start hop window. A stall the bot caused itself (no link wanted at the last plan) never expires the goal. Needs crawl_target_sticky and crawl_field_lookahead. Off = the goal follows the lookahead head and the hop window decides the start (the pre-row behaviour).")]
		public readonly bool CrawlGoalCommit = false;

		[Desc("CRAWL-LEARN-01 L1: the prior of the learned knob crawl.commit_margin_pct (bounds 10..300), the percentage of the committed goal's score a challenger field must exceed it by before the goal is switched. Read through the learned-knob seam; without a provider the prior stands. Only read with CrawlGoalCommit on.")]
		public readonly int CrawlCommitMarginPct = 50;

		[Desc("CRAWL-LEARN-01 L2 FIELD ROUTE (ablation row crawl_route; PLAN_03; USER 12-09: crawl around a cliff, never over it): the aim of the crawl link is the next waypoint of a path of statically buildable cells from the own frontier to the committed goal field (a bounded, resumable A* over a coarse lattice),",
			"not the straight line to the field. A goal with no buildable path is parked and logged (no_buildable_path); while the bounded search is running no link is wanted (route_searching). Needs crawl_goal_commit. Off = the aim is the straight edge of the field (the pre-row behaviour).")]
		public readonly bool CrawlRoute = false;

		[Desc("CRAWL-LEARN-01 L2b ROLLING ROUTE (ablation row crawl_window; PLAN_03; USER addendum U1, 12-09): the next three crawl fields are chosen as ONE route: every ordered triple of the six best fields is scored as income over time per cell of construction route (route distances around cliffs and water, from the crawl route search; legs measured one search slice at a time),",
			"and the head of the best triple is the field the crawl picks when no goal is committed. Only the head is reserved against the MCV planner; fields 2 and 3 are free for it and the window is re-planned when one is taken. Needs crawl_route. Off = the lookahead's hop-count order (the pre-row behaviour).")]
		public readonly bool CrawlWindow = false;

		[Desc("CRAWL-LEARN-01 L2b: the prior of the learned knob crawl.route_discount_permille (bounds 1..100), the share of a field's income, in per mille, that is lost for every cell of construction route crawled before its refinery can start. Read through the learned-knob seam; without a provider the prior stands. Only read with CrawlWindow on.")]
		public readonly int CrawlRouteDiscountPermille = 15;

		[Desc("CRAWL-LEARN-01 F6a FORWARD CRAWL (ablation row crawl_forward; Orchestrator FIX_PLAN_20261209B_01 F6, USER 12-09: the crawl must advance regardless): a COMMITTED goal that still needs links is crawled toward whether or not a refinery anchor is claimable in reach (the 12-09 playtest refused 11 plans with claimable_anchors_in_reach and the chain only grew when a reactor was queued).",
			"The refinery keeps its place in the queue (the pipeline serves the expansion refinery before the planner's wants); the TF-1 spend allowance and the crawl safety gates still bound the link. Needs crawl_goal_commit. Off = a claimable anchor in reach holds the crawl link back (the pre-row behaviour).")]
		public readonly bool CrawlForward = false;

		[Desc("CRAWL-LEARN-01 F6b OBSERVED PRESENCE (ablation row crawl_presence; Orchestrator FIX_PLAN_20261209B_01 F6, fog-honest): the enemy economy the bot has OBSERVED on a field (an enemy refinery from a valid frozen snapshot, a harvester seen working within CrawlPresenceFreshTicks) inside the field's claim radius counts as threat at the field's centre, merged with the remembered region threat by the strongest reading.",
			"The field's Safety, score, the commit judge and the rolling route all read it, so a field the enemy has settled is re-judged at the next plan. A field the bot has not seen is never marked. Off = only the remembered region threat lowers a field (the pre-row behaviour).")]
		public readonly bool CrawlPresence = false;

		[Desc("CRAWL-LEARN-01 F6b: the threat, in credits, of one observed enemy refinery on a field (its strength as a settled expansion). A prior; the learned weight CrawlPresenceWeightPct scales it. Only read with CrawlPresence on.")]
		public readonly int CrawlPresenceRefineryValue = 2000;

		[Desc("CRAWL-LEARN-01 F6b: the threat, in credits, of one enemy harvester seen working on a field. Only read with CrawlPresence on.")]
		public readonly int CrawlPresenceHarvesterValue = 700;

		[Desc("CRAWL-LEARN-01 F6b: a harvester sighting counts for this many ticks after it was seen (a harvester seen long ago has moved on); 0 counts every sighting. A refinery sighting never expires: it comes from a valid frozen snapshot of a standing building.")]
		public readonly int CrawlPresenceFreshTicks = 1500;

		[Desc("CRAWL-LEARN-01 F6b: the prior of the learned knob crawl.presence_weight_pct (bounds 10..400), the share in per cent of an observed sighting's value that counts as threat. Read through the learned-knob seam; without a provider the prior stands. Only read with CrawlPresence on.")]
		public readonly int CrawlPresenceWeightPct = 100;

		[Desc("CRAWL-LEARN-01 F6d CONTEST THE MIDDLE (ablation row crawl_contest; Orchestrator ruling on Fable N1 of the F6 review, USER rule 12-06 contest the middle): an enemy settlement the bot has seen on a field (CrawlPresence) counts as threat only while the own army is BELOW the engage line over the strength observed there (yield). At or above the line (contest) the field keeps its score, stays a crawl candidate and is published through IBotContestTargetProvider with the cells of the enemy refinery and harvesters seen on it, for the army to kill. The own strength is the value of the own armed mobile units. Needs CrawlPresence. Off in code, armed in ai.yaml.")]
		public readonly bool CrawlContest = false;

		[Desc("CRAWL-LEARN-01 F6d: the prior of the learned knob crawl.contest_line_permille (bounds 1000..3000), the engage line in per mille of the observed enemy strength the own army must reach. 0 = the OUTMATCH engagement commit formula 1100 + 20 (r + 1), r the difficulty rank 0..10 read from the tier's BotLimits.RoleMixUnnamedTotalPct (10 + r). Only read with CrawlContest on.")]
		public readonly int CrawlContestLinePermille = 0;

		[Desc("CRAWL-LEARN-01 F6d: the difficulty rank r (0..10) taken when the bot has no BotLimits line to read it from. Only read with CrawlContest on.")]
		public readonly int CrawlContestFallbackRank = 5;

		[Desc("CRAWL-LEARN-01 F6c SCOUT THE GOAL (ablation row crawl_goal_scout; Orchestrator ruling on F6, fog-honest): the COMMITTED crawl goal's field is looked for in the bot's own vision every plan (its centre and four cells CrawlGoalScoutSampleCells away); a field not seen for the learned CrawlGoalStaleTicks (or never) is published as scout interest through the existing scout seam,",
			"so the scout module sends a scout to it and the sighting feeds crawl_presence. The row asks for a look; it spends nothing and holds no link back. Needs crawl_goal_commit. Off = the goal's field is only scouted when its aim cell is unexplored (the pre-row behaviour).")]
		public readonly bool CrawlGoalScout = false;

		[Desc("CRAWL-LEARN-01 F6c: the prior of the learned knob crawl.goal_stale_ticks (bounds 300..12000), the ticks the committed goal's field may stay out of the bot's vision before it is scouted. Read through the learned-knob seam; without a provider the prior stands. Only read with CrawlGoalScout on.")]
		public readonly int CrawlGoalStaleTicks = 1500;

		[Desc("CRAWL-LEARN-01 F6c: the distance in cells of the four cells around a field's centre whose vision also counts as seeing the field. Only read with CrawlGoalScout on.")]
		public readonly int CrawlGoalScoutSampleCells = 3;

		[Desc("CRAWL-FIX-E X1 TEAM PARITY (ablation row crawl_parity_team; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_02 C2): the crawl's army-parity gate (e) reads the TEAM ratio, own plus allied combat units (mutual Ally, undecided, viewable)",
			"against the same remembered enemy army, and the floor is the learned knob crawl.parity_floor_pct (bounds 20..150, prior = the difficulty-scaled ArmyParityPctEasy/Hard). In a 1v1 it equals the old ratio.",
			"The refusal reads 'army parity team {ratio}<{floor}'. Needs UseCrawlSafety. Off = gate (e) compares the own army alone with every enemy's remembered army (a 6v6 reads 1 army against 6).")]
		public readonly bool CrawlParityTeam = false;

		[Desc("PERF-EXP-ENG-01 item 1 (row perf_field_proximity): the replan's per-field scan reads the own buildings, guards and refineries through a bucket grid built once per replan, instead of walking every one of them for every field.",
			"The values are identical to the plain scans (nearest building length, guard value within GuardRadiusCells, refinery within ClaimRadiusCells); only the cost changes. Off = the plain scans.")]
		public readonly bool PerfFieldProximity = false;

		[Desc("PERF-EXP-ENG-01 item 4 (row perf_exp_load_models): the refinery field model and the refinery-demand zone model (a map-wide resource scan, a flood fill and the zone clustering, built once at the first replan, about tick 250) are built in the loading screen instead.",
			"At the first replan the valuable cells and the spreader cells are read again and compared with the ones the load model was built from; equal = the load model is used (identical result), different = it is dropped and built as before. Off = built at the first replan.")]
		public readonly bool PerfLoadModels = false;

		[Desc("MIDDLE-01 (PLAYTEST_20261210_INFORMAL_BEHAV_RCA_01 B1, Orchestrator ruling R-b): the army-parity gate (e) does not gate a crawl link inside the own defence cover.",
			"Cover = own armed-building value within FrontCoverRadiusCells of the frontier of at least FrontCoverMinValue (the same reading the contested-front gate uses). Beyond cover, or with FrontCoverMinValue 0, the gate applies as before.",
			"Needs UseCrawlSafety. Off = the parity gate reads every optional link.")]
		public readonly bool CrawlParityCoverExempt = false;
		[Desc("BOT-WORLD-MODEL-01 step 7 table 1 (row bwm_resource_field_table; needs perf_exp_load_models): the field model built in the loading screen is taken from the world's one resource-field table (BotMapModel) instead of scanned again by this bot.",
			"The validity rule is unchanged (a valuable cell entering or leaving the model, or a different spreader list, drops it at first use). No table, not ready or another valuable set = this bot builds its own, as with the row off.")]
		public readonly bool UseSharedFieldTable = false;

		/// <summary>True when this planner would build the field model at load and may take it from the world table.</summary>
		public bool UsesSharedFieldTable => UseSharedFieldTable && PerfLoadModels && FieldCoverage && DriveRefineries;

		[Desc("CRAWL-FIX-E X2 FLAP GUARD (ablation row crawl_goal_flap_guard; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_02 C3): the committed crawl goal's challenger is the first fitting entry of the itinerary the plan built, and after a beaten release",
			"that challenger is the pick; a same-plan re-commit of the released field keeps its clocks (row crawl_goal_recommit). With the sub-row crawl_parity_clock_hold a parity refusal starts the pause clock (pause_bound_parked ends it)",
			"and holds the stall clock for at most CrawlMaxPause ticks from the hold start on the committed goal. Needs crawl_goal_commit. Off = the challenger is the best score of all fields and the release returns the itinerary head.")]
		public readonly bool CrawlGoalFlapGuard = false;

		[Desc("CRAWL FULL COMMIT S2, D4 GOAL HOLD (ablation row crawl_goal_hold; CRAWL_FULL_COMMIT_DESIGN_02, USER 12-12): a committed crawl goal is kept until it is reached, gone or blocked.",
			"No other field takes it, whatever its score (the learned commit margin is left to the pick). A goal the plan no longer scores ends with its cause: an own refinery that serves it reads as reached,",
			"a parked goal ends with the reason of its park (blocked_no_path, blocked_no_forward). Needs crawl_goal_commit. Off = the goal is judged as before and a better field may take it (beaten_by_margin).")]
		public readonly bool CrawlGoalHold = false;

		[Desc("CRAWL FULL COMMIT S2, D7 ONE OWNER PER GOAL (ablation row crawl_team_goal_claim; CRAWL_FULL_COMMIT_DESIGN_02, checklist 02 C7 and C8): a committed crawl goal is published on the team registry",
			"with its commit tick. An ally's pick skips a field such a claim holds; the first committer keeps the field (same tick: lower seat); a claim with no route progress for the learned",
			"crawl.team_claim_stale_ticks lapses and allies may take the field; a reached goal keeps its claim until its refinery stands or the refinery wait ends; an ally's refinery at my goal ends it",
			"as team_served. Needs crawl_goal_hold. Off = goals are not published and two allies may crawl to the same field.")]
		public readonly bool CrawlTeamGoalClaim = false;

		[Desc("Prior of the learned knob crawl.team_claim_stale_ticks (bounds 750..3000): ticks without route progress after which a published crawl goal claim lapses for allies.")]
		public readonly int CrawlTeamClaimStaleTicks = 1500;

		[Desc("CRAWL-ALLYREF-01 (ablation row crawl_allyref_01): an allied refinery serves a crawl field only when a harvester can reach it from the field within AllyRefineryPathBound cells (8-neighbour steps over harvester-passable terrain).",
			"Off = the radial claim-radius test alone, as before. A cliff between the field and the refinery leaves the field unserved.")]
		public readonly bool CrawlAllyRefineryReach = false;

		[Desc("CRAWL-ALLYREF-01: prior for the harvester path bound in cells, resolved through RefineryKnobs key crawl.allyref_path_bound (learnables.yaml rank 313).")]
		public readonly int AllyRefineryPathBound = 8;

		[Desc("CRAWL FULL COMMIT S3 (ablation row crawl_cover_aim; CRAWL_FULL_COMMIT_DESIGN_02 D5 iv): the MIDDLE-01 parity exemption reads the own defence cover at the aim (the cell the next",
			"crawl link lands on), not at the frontier. A tower at the crawl's own head no longer exempts the next link beyond it. Needs UseCrawlSafety. Off = the cover is read at the frontier.")]
		public readonly bool CrawlCoverAim = false;

		[Desc("CRAWL FULL COMMIT S3 (ablation row crawl_admission_corridor; D5 ii): the contested-front gate reads the highest remembered threat on the crawl route nodes from the farthest",
			"attached node to the goal, not only at the frontier and the aim. With CrawlCoverAim a link that lands inside own cover passes the guard test. Needs UseCrawlSafety.",
			"Off = the threat is read at the frontier and the aim.",
			"Review ruling B1: the route reading never holds a link; beyond the threat at the two ends it only publishes an escort request, and it counts only recent memory (CrawlCorridorMemoryTicks).")]
		public readonly bool CrawlAdmissionCorridor = false;

		[Desc("CRAWL FULL COMMIT S3 (ablation row crawl_admission_each_link; D5 one link per admission): each plan that publishes the crawl link want opens one admission and the",
			"queue's order of that link uses it; a further optional link waits for the next plan (a fresh pass of the safety gate). Mandatory power is never refused. Needs UseCrawlSafety.",
			"Off = the queue that holds the claim may order again under the same admission.")]
		public readonly bool CrawlAdmissionEachLink = false;

		[Desc("Prior of the learned knob crawl.corridor_sample_nodes (bounds 4..16): how many route nodes the corridor threat reading samples.")]
		public readonly int CrawlCorridorSampleNodes = 8;

		[Desc("CRAWL FULL COMMIT S3 (review ruling B1 b): prior of the learned knob crawl.corridor_memory_ticks, the oldest memory (ticks since the region's newest sighting) the route",
			"reading of CrawlAdmissionCorridor counts. Older memory counts as unknown, so an old sighting decays out of the reading. Clamped to 250..7500.")]
		public readonly int CrawlCorridorMemoryTicks = 1500;

		[Desc("CRAWL-FIX-E X6 KEEP CASH (row crawl_exhausted_keep_cash, ablation crawl_link_probe; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_03 C4): the queue probes the crawl's forward search before it claims the link.",
			"A proven exhaustion refuses the claim of the crawl want, so the cash stays and the QUEUE-BUSY rescue starts the next legal item by need (the target parks as CrawlLinkNoAdvance does); when the rescue finds nothing,",
			"the link starts as on master if it is affordable and a legal base cell exists. A found cell is re-tested and reused at placement (row crawl_link_probe). Only on a queue whose QUEUE-BUSY rescue is on.",
			"Needs CrawlAdvanceSearch. Off = no probe: the link is claimed and paid, and an exhausted search at placement puts it at a base cell.")]
		public readonly bool CrawlExhaustedKeepCash = false;

		[Desc("CRAWL-LINK-01 F1 PROBE VETO (ablation row crawl_link_probe_veto; PLAYTEST_20261210_6V6_BEHAV_RCA_01 A, F-A1): a crawl link whose pre-start probe proved that no legal cell advances the frontier is never bought.",
			"K1 no longer starts it when the QUEUE-BUSY rescue finds nothing else (the rescue may still start a non-link item), and the target parks at the claim (CrawlLinkNoAdvance, CrawlNoAdvanceParkTicks)",
			"whether or not another item took the lane. Links whose probe finds a forward cell (or is still pending) start as before. Needs CrawlExhaustedKeepCash. Off = K1: the exhausted link starts and lands at a base cell.")]
		public readonly bool CrawlLinkProbeVeto = false;

		[Desc("CRAWL-LINK-01 F2 COMMITMENT (ablation row crawl_link_commitment; PLAYTEST_20261210_6V6_BEHAV_RCA_01 A, F-A3; S21_RULING_01 ruling 6, no hard cap): a per-bot ledger of paid crawl links not yet",
			"settled by frontier progress, which a target-field switch does not reset (TF-1 opens a fresh episode per field). Progress settles every outstanding link; a link without progress for",
			"OptionalLinkNonprogressReplans re-plans is written off and the non-progress streak grows. With nothing outstanding a link is always admitted; otherwise one more is admitted while the outstanding",
			"cost plus its cost fits the learned allowance (knob crawl.link_commit_allowance, prior CrawlLinkCommitAllowance), halved per write-off in the streak. A refusal is a TF-1 budget refusal with the",
			"reason 'outstanding commitment'. Mandatory power bypasses it. Needs BoundCrawlLinkSupply. Off = only the per-target allowance bounds the links.")]
		public readonly bool CrawlLinkCommitment = false;

		[Desc("CRAWL-FRONT-01 F1 (ablation row crawl_link_need; USER 12-18: barracks are preferred crawl links): a legal link already ready or in production in a Building queue IS the next link; with none queued the filler is chosen by a scored rule",
			"(crawl reach per cost plus the production queues the building adds; a power plant only when the power target admits it; production links only in Surplus when there is one), never by a name. Needs CrawlAdvanceOnly.",
			"crawl_power_exempt stays out of the way while the row is on. Off = the cheapest power plant first, else the cheapest other legal link.")]
		public readonly bool CrawlLinkNeed = false;

		[Desc("CRAWL-FRONT-01 F1: PRIOR of the learned weight of crawl reach per cost in the link score, per mille (knob crawl.link_reach_weight, bounds 0-5000, learnables.yaml rank 369).")]
		public readonly int CrawlLinkReachWeight = 1000;

		[Desc("CRAWL-FRONT-01 F1: PRIOR of the learned weight of production value (queues added) in the link score, per mille (knob crawl.link_prod_weight, bounds 0-5000, learnables.yaml rank 370).")]
		public readonly int CrawlLinkProdWeight = 1000;

		[Desc("CRAWL-FRONT-01 F3 (ablation row crawl_front_pace; design CRAWL_FRONT_01_DESIGN_FABLE_02): the crawl's pace. A new link at the head waits while the head is farther ahead of the held index (the farthest sampled route node,",
			"from the base with no gap, where the own army plus defence cover reaches CrawlHeldCoverValue and CrawlHeldGuardPct percent of the remembered enemy threat) than lead cells; the lead grows by one cell per CrawlLeadDecayTicks",
			"of waiting, so the crawl never stops for good. It decides WHEN, never where or what. Needs UseCrawlSafety and CrawlRoute. Off = no pace gate.")]
		public readonly bool CrawlFrontPace = false;

		[Desc("CRAWL-REACH-03 (ablation row crawl_parity_production_exempt, capability; PT1218 finding 4): the army-parity gate (e) does not apply to a crawl link that adds production (a building with a Production trait):",
			"a production link is the cure for a small army, so a small army must not keep it from going forward. The other gates (farmed route, unscouted aim, contested front, the pace) still judge it.",
			"Needs UseCrawlSafety. Off = the parity floor gates every optional link.")]
		public readonly bool CrawlParityProductionExempt = false;

		[Desc("CRAWL-FRONT-01 F3: PRIOR of the lead in route cells (knob crawl.lead_cells, bounds 2-40, learnables.yaml rank 371).")]
		public readonly int CrawlLeadCells = 12;

		[Desc("CRAWL-FRONT-01 F3: PRIOR of the ticks per extra lead cell, the exit of the gate (knob crawl.lead_decay_ticks, bounds 30-600, learnables.yaml rank 372).")]
		public readonly int CrawlLeadDecayTicks = 150;

		[Desc("CRAWL-FRONT-01 F3: PRIOR of the own cover value a route node needs to count as held (knob crawl.held_cover_value, bounds 100-6000, learnables.yaml rank 373).")]
		public readonly int CrawlHeldCoverValue = 600;

		[Desc("CRAWL-FRONT-01 F3: PRIOR of the percent of the remembered enemy threat the own cover must reach at a node (knob crawl.held_guard_pct, bounds 50-300, learnables.yaml rank 374).")]
		public readonly int CrawlHeldGuardPct = 110;

		[Desc("CRAWL-LINK-01 F2: the prior of the learned commitment allowance, in credits of paid-but-unsettled link spend (clamped to 0..20000; 0 = one outstanding link at a time).")]
		public readonly int CrawlLinkCommitAllowance = 2000;

		[Desc("CRAWL-LINK-01 F5 ROUTE PROGRESS (ablation row crawl_link_route_progress; S21_RULING_01 ruling 6): under crawl_route, a link that attaches a later cell of the same buildable path is frontier",
			"progress even when the next waypoint is farther away in a straight line (a detour): TF-1 settles its claims and the F2 commitment ledger settles. Needs CrawlRoute.",
			"Off = a moved route aim only re-baselines TF-1, so only a straight-line approach to the aim counts as progress.")]
		public readonly bool CrawlLinkRouteProgress = false;

		[Desc("CRAWL-LINK-01 F3 IN REACH (ablation row crawl_link_in_reach; PLAYTEST_20261210_6V6_BEHAV_RCA_01 A, F-A2): no crawl link is wanted while the own frontier already has the target field's edge in reach",
			"(the planner's claim reach: the nearest own buildable-area tile within ReachCells of the field's nearest resource cell). The blocker is then the refinery, not reach, so the target parks for",
			"CrawlNoAdvanceParkTicks with the reason in_reach_no_link. Needs CrawlAdvanceOnly. Off = the link is wanted while the field's hops (measured to its centre) stay above 0.")]
		public readonly bool CrawlLinkInReach = false;

		[Desc("G-REF-2 (M1-b of CONSOLIDATION_MASTER_PLAN_01; G_REF_2_DESIGN_02): ONE owner of \"can a refinery sit flush to this field\" (RefineryFlushSites), read by the claim filter, the in-reach park",
			"and the law placer, with moving actors ignored and a rescan only on a static change. Also the placement-only link carry (FX3). Off = the three old paths exactly, no carry.")]
		public readonly bool RefineryFlushOwner = false;

		[Desc("YARD-REFRESH-01 (ablation row yard_refresh; CRASH_ROOT_01 G1-G3): the own-yard list and the ExpandContext cache follow the yards at once. A yard that appears, is lost, is captured or transforms (the add and remove events of the asset index) rebuilds the list and bumps the context generation, instead of waiting for the next 250-tick replan walk.",
			"Off = the list changes only at the replan walk (the pre-fix behaviour). Needs the asset index, which this switch hooks.")]
		public readonly bool YardRefresh = false;

		[Desc("MCV-DEPLOY-FAIL-01: ticks a field whose handed-out deploy failed is left out of the candidates.")]
		public readonly int DeployFailParkTicks = 600;

		[Desc("MCV-ABORT-FIELD-01 (row mcv_abort_field_01): a real en-route abort parks its field only for McvAbortReturnTicks, the park is lifted at the first ask with no armed enemy",
			"in view near the MCV, and until then the MCV is offered only the aborted field or one no farther than it from the MCV or the base. Needs MCV-SAFE (the guard pass).",
			"Off = the field is parked for ParkTicks and the next field may be anywhere.")]
		public readonly bool McvAbortField = false;

		[Desc("MCV-ABORT-FIELD-01: ticks an en-route abort is remembered (the park of its field and the near-only offer). After it everything is as before.")]
		public readonly int McvAbortReturnTicks = 600;

		[Desc("SLAVE-MINER-FIELD-01 (row slave_miner_field_01): a mobile refinery the MCV manager drives (no construction MCV) goes to the nearest safe field with resources that no own or allied refinery serves,",
			"deploys on the legal cell nearest to the resources, holds that goal until the field is unsafe, empty or served, and packs up again when no resource cell is in reach.",
			"Off = the MCV field and construction-yard deploy rules drive it.")]
		public readonly bool SlaveMinerField = false;

		[Desc("SLAVE-MINER-FIELD-01: a deployed mobile refinery has resources while a resource cell lies within this many cells of its footprint; a deploy cell needs one that near.",
			"Learned as slave_miner.reach_cells, kept in 3..12.")]
		public readonly int SlaveMinerReachCells = 8;

		[Desc("SLAVE-MINER-FIELD-01: cells around a field centre searched for the deploy cell and for remaining resources.")]
		public readonly int SlaveMinerSiteRadiusCells = 12;

		[Desc("SLAVE-MINER-FIELD-01: ticks between looks at the deployed mobile refineries, and before a miner without a field looks again.")]
		public readonly int SlaveMinerCheckTicks = 101;

		[Desc("SLAVE-MINER-SPREAD-01 (row slave_miner_spread_01): a field takes one mobile refinery for every SlaveMinerCellsPerMiner resource cells (at least one) instead of one in all,",
			"and two mobile refineries never head for overlapping deploy cells. Needs SlaveMinerField. Off = a field is served by the first refinery within ClaimRadiusCells.")]
		public readonly bool SlaveMinerSpread = false;

		[Desc("SLAVE-MINER-SPREAD-01: resource cells of a field for each mobile refinery it takes. Learned as slave_miner.cells_per_miner, kept in 10..200.")]
		public readonly int SlaveMinerCellsPerMiner = 40;

		[Desc("MCV-DEPLOY-FAIL-01: failed handouts since an MCV last became a yard before the planner sends it to the base once.")]
		public readonly int McvMaxFailedDeploys = 6;

		[Desc("Greedy expansion: the planner requests construction-MCV production itself while a free field beyond the",
			"building line's reach (McvMinHops) exists, instead of waiting for the MCV module's high cash trigger.",
			"The engine module still decides where to send it (EX-3) and placement/dedup is unchanged.")]
		public readonly bool DriveMcvRequests = false;

		[Desc("Greedy expansion: DEPRECATED as a request gate (REF-1 B2 — the request is free and rides under the",
			"reserve; production is cash-gated at the queue). Kept for yaml compatibility; currently unused.")]
		public readonly int McvRequestReserve = 1500;

		[Desc("Greedy expansion: construction yards + construction MCVs + queued MCVs the driver aims for.",
			"The engine module's own count/cash gates still apply to its requests on top of this.")]
		public readonly int McvTargetCount = 3;

		[Desc("TEAM-EXPAND P1: build the public authored map atlas.")]
		public readonly bool TeamExpandAtlas = false;

		[Desc("TEAM-EXPAND P1: estimate depletion from observed stock at served fields.")]
		public readonly bool TeamExpandForecast = false;

		[Desc("TEAM-EXPAND P1: reserve a team site before requesting a construction MCV.")]
		public readonly bool TeamExpandClaim = false;

		[Desc("TEAM-EXPAND P1: raise the yard target from public site capacity and active player count.")]
		public readonly bool TeamExpandCapacityFloor = false;

		public readonly int TeamExpandLargeMapDiagonal = 180;
		public readonly int TeamExpandSmallClaims = 1;
		public readonly int TeamExpandLargeClaims = 2;
		public readonly int TeamExpandMaxExtraYards = 4;
		public readonly int TeamExpandBidSites = 8;
		public readonly int TeamExpandMcvBuildTicks = 875;
		public readonly int TeamExpandTravelTicksPerCell = 12;
		public readonly int TeamExpandDeployTicks = 100;
		public readonly int TeamExpandRefineryBuildTicks = 750;
		public readonly int TeamExpandSafetyMarginTicks = 750;
		public readonly int TeamExpandStockWeight = 16;
		public readonly int TeamExpandRegrowthWeight = 32;
		public readonly int TeamExpandAnchorDistanceWeight = 2;
		public readonly int TeamExpandDistanceWeight = 4;
		public readonly int TeamExpandThreatWeight = 1;
		public readonly int TeamExpandContestedWeight = 1;
		public readonly int TeamExpandEnemyProximityWeight = 4;

		[Desc("UT-4 (AI_ARCHITECTURE §12.13): the TechRush<->Expansion utility axis scales the appetite —",
			"an Expansion-leaning personality raises the effective McvTargetCount, a TechRush-leaning one",
			"lowers it. Needs DriveMcvRequests. genericbot-only module, so classic is unaffected.")]
		public readonly bool UseUtilityExpansionAppetite = false;

		[Desc("RM-03 (row rm03_yard_ramp, design RM_03_YARD_RAMP_DESIGN_02 49BFE42A): raise the construction-yard target to the demand floor of",
			"YardRampRows at the bot's elapsed world tick and own difficulty tier. A floor, combined once with the scale-target / utility result:",
			"it never lowers the target, never multiplies personality again, and McvDue's free-far-field and pipeline gates still apply. Ladder aliases (exploit_*)",
			"take their alias's tier; classic, fransbot, an unlisted type or a malformed table get floor 0. Needs DriveMcvRequests. False = the target of the base tip.")]
		public readonly bool UseRampedYardDemand = false;

		[Desc("RM-03: the ramp table, entries \"minTick:tier:desired\" (tier = a ladder bot type, noob..cameogod; desired 0..16). The floor is the largest",
			"desired over the rows whose tick and tier bounds are met, so it is monotone in both. One bad entry rejects the whole table. Values need",
			"designer/Opus approval; empty = floor 0.")]
		public readonly string[] YardRampRows = Array.Empty<string>();

		[Desc("UT-4: at the full Expansion pole the effective McvTargetCount grows by this many.")]
		public readonly int ExpansionAxisBonusMcvs = 2;

		[Desc("UT-4: at the full TechRush pole the effective McvTargetCount shrinks by this many (floor 1).")]
		public readonly int TechRushAxisMinusMcvs = 1;

		[Desc("EX-4 (AI_ARCHITECTURE §12.19): the appetite tracks the map, not a flat cap — while any reachable far",
			"field stays free, the driver keeps up to CoverAllFieldsMaxInflight construction MCVs in the queue on top",
			"of however many yards/MCVs already exist, so expansion only stops when every field is claimed (or",
			"unreachable/parked). Difficulty still paces it through BotLimits production intervals and the cash",
			"reserve — speed changes, the ceiling does not. Needs DriveMcvRequests.")]
		public readonly bool CoverAllFields = false;

		[Desc("EX-4: queued construction MCVs the cover-the-map driver holds in flight at once. Bounds the",
			"commitment, not the map: finished MCVs leave the queue and a new one is requested while fields remain.")]
		public readonly int CoverAllFieldsMaxInflight = 2;

		[Desc("BZ_production_scaling: on top of the active MCV target, admit up to ScalingMcvMaxExtra",
			"extra construction MCVs while windowed income holds above the difficulty line, a reachable",
			"far field stays free, and the army-parity floor admits expansion. Also makes MCV site",
			"handouts skip fields whose deploy annulus holds no placeable cell (MCV-EXPAND-IDLE).",
			"Armed by the increment switch; false keeps today's behaviour bit-identical.")]
		public readonly bool UseProductionScaling = false;

		[Desc("BZ: windowed income per tick admitting the extra-MCV arm (easiest pole; difficulty line via BotDifficultyLadder).")]
		public readonly int ScalingMcvIncomeEasy = 60;

		[Desc("BZ: windowed income bar (hardest pole).")]
		public readonly int ScalingMcvIncomeHard = 30;

		[Desc("BZ: concurrent extra MCVs over the active target (easiest pole).")]
		public readonly int ScalingMcvMaxExtraEasy = 1;

		[Desc("BZ: concurrent extra MCVs (hardest pole).")]
		public readonly int ScalingMcvMaxExtraHard = 3;

		[Desc("TC-2c (AI_ARCHITECTURE §12.17): yield a free field to an allied bot's published expansion claim",
			"when it outranks us (lower ClientIndex). Deterministic precedence, so contested fields converge",
			"instead of oscillating. Inert in 1v1 — no allied broadcasts exist.")]
		public readonly bool UseTeamExpansionClaims = false;

		[Desc("TC-2c: an allied claim this close (cells) to a field's resource centre contests it.")]
		public readonly int AllyClaimRadiusCells = 10;

		[Desc("TC-3 / BD (AI_ARCHITECTURE §12.18): score the Voronoi sector anchored at our own spawn",
			"first — a field belongs to the coalition sector anchor nearest it; foreign-sector fields keep",
			"CoalitionForeignSectorPercent of their score (reachable, deprioritized, never forbidden).",
			"Needs the master's UseCoalitionPlan publishing the anchors; inert in 1v1 (the only anchor",
			"is our own) and bit-identical when no provider publishes.")]
		public readonly bool UseCoalitionSectors = false;

		[Desc("TC-3 / BD: percent of its score a foreign-sector field keeps. 0 would still leave the",
			"argmax free to pick a foreign field when no own-sector field remains; higher values shrink",
			"the home bias.")]
		public readonly int CoalitionForeignSectorPercent = 35;

		[Desc("BEV (AI_MASTER_PLAN §3; DESIGN §19.4 keeps BevManagerBotModule unloaded because this owner covers it):",
			"a vehicle in the MCV module's McvTypes that is NOT a construction MCV and does not deploy into a refinery is",
			"a base-building vehicle (Japan's cores) and deploys next to the base, not at a far field. Construction MCVs",
			"(EX-3) and field refineries (Yuri's slave miner, Japan's core refinery) keep going to fields.")]
		public readonly bool BaseVehiclesAtBase = true;

		[Desc("REF-1 (AI_ARCHITECTURE §12.24 v2, DESIGN §19.1b; switch group AJ_field_coverage, default-on ruling",
			"2026-10-04): legacy anchor coverage. REF-LEARN-01 replaces the one-per-anchor rule with a learned zone cap.",
			"With REF-LEARN-01 off, a refinery needs a specific anchor in building reach to be unclaimed (unserved, not",
			"parked, not pending), never by comparing totals. Anchors are grouped into FIELDS (8-connected components",
			"of the map's valuable resource cells): the first anchor of every unserved field in reach claims first,",
			"extra spreaders of covered fields only when no field is still waiting. Placement is the placeable cell",
			"nearest the anchor whose footprint touches the field's resource cells (gap 0; gap 1 only when 0 is",
			"unplaceable; never more; no home fallback). Needs DriveRefineries.")]
		public readonly bool FieldCoverage = false;

		[Desc("CONSOLIDATE-03 P8 (b), row mcv_lease_stall_release: an MCV lease (McvLeaseBook) whose MCV has not changed cell for McvLeaseStallTicks ends: the lease is released and its field",
			"parked for ParkTicks (as an McvSafe abort does), so a stuck or deploy-pending MCV no longer holds its field in the avoid list and the claim filter for the whole game. No order is",
			"issued (the engine MCV manager stays the only owner of MCV orders). Needs FieldCoverage. Off = a live MCV holds its lease until it is gone.")]
		public readonly bool McvLeaseStallRelease = false;

		[Desc("mcv_lease_stall_release: ticks without a cell change after which the lease of a live MCV ends.")]
		public readonly int McvLeaseStallTicks = 1500;

		[Desc("EXP-REF-TXN-01, row exp_ref_txn (USER playtest 12-07): an expansion MCV's new yard is bound to its field by the engine transform itself (a team-claimed MCV too),",
			"the yard's own queue picks a refinery without waiting for the global want, a legal site farther from the field is used when no flush site exists, and a decision-log row",
			"reports every deploy, placement and missed deadline with the gate that held it. Needs FieldCoverage and DriveRefineries. Off = the lease-only distance handoff.")]
		public readonly bool ExpRefTxn = false;

		[Desc("exp_ref_txn: ticks from the MCV deploy within which the expansion refinery must be PLACED (USER 12-07: 750). Reporting only: a miss is logged, nothing is forced.")]
		public readonly int ExpRefTxnDeadlineTicks = 750;

		[Desc("exp_ref_txn: failed flush placement offers after which the farther same-field search may run.")]
		public readonly int ExpRefTxnNearAttempts = 2;

		[Desc("exp_ref_txn: ticks between two steps of the farther same-field search of one yard (pacing; a pass is about 6 preparation steps, then about 13 steps of at most 48 cells).")]
		public readonly int ExpRefTxnFartherScanTicks = 5;

		[Desc("exp_ref_txn: radius in cells around the yard the farther same-field search scans.")]
		public readonly int ExpRefTxnFartherRadiusCells = 14;

		[Desc("exp_ref_txn: ticks a yard waits after a whole farther pass found no site before the next pass starts.")]
		public readonly int ExpRefTxnFartherRetryTicks = 250;

		[Desc("exp_ref_txn: ticks a yard whose refinery want is held by a gate lets the shared building queue (Single and Hybrid queue types) serve the next yard.")]
		public readonly int ExpRefTxnSharedYieldTicks = 75;

		[Desc("exp_ref_txn: ticks between two tries to bind a new yard to its field while the field is unresolved or held by another yard.")]
		public readonly int ExpRefTxnBindRetryTicks = 75;

		[Desc("EXP-REF-TXN-01, row exp_yard_defence: an expansion yard is a defence objective from its deploy for as long as it lives (no finished refinery and no seen",
			"threat needed; it asks whenever its cover is short). Needs ExpRefTxn and ExpansionRefineryDefence. Off = only an operational, threatened expansion refinery asks.")]
		public readonly bool ExpYardDefence = false;

		[Desc("EXP-FOLLOWUP-01 (d1), row exp_site_ladder (M7 site ladder): every expansion yard with an exp_ref_txn record keeps its site counts (refinery, defence value",
			"through SiteDefenceValue.Friendly, defences, production kinds, depot, radar) inside the base builder's ExpansionSafetyScanCells, read in the replan census,",
			"and a rung derived from them (P1 refinery, P2 defence value below 600, P3 a production kind missing, P4 depot or radar missing, else Done). DEV rows:",
			"exp_site_state on a change only, exp_yard_lost when the yard is killed, sold or captured, exp_yard_packed when it turns back into an MCV. No order, no",
			"queue item and no placement changes in d1. Needs ExpRefTxn. Off = no ladder state and no rows.")]
		public readonly bool ExpSiteLadder = false;

		[Desc("MAIN-BUILDING-REFINERY-01, row main_building_drop_off_01: a main building (BaseBuilding trait), our own or an ally's, that also has the Refinery trait stays a drop-off point,",
			"but never counts as the refinery of a field: not in the coverage model, the field gate, the zone counts, the spacing, the site ladder or the team-served test of a crawl goal. By trait, no type list.",
			"Harvester counts are unchanged. Off = it serves every field in range like a refinery.")]
		public readonly bool MainBuildingDropOffOnly = false;

		[Desc("Relocate a persistently outmatched expansion yard to verified friendly ground through native redeploy. Requires ExpSiteLadder and McvSingleIssuer.")]
		public readonly bool ExpEvac = false;

		[Desc("REF-1: ticks an anchor stays pending after a produced refinery was committed to it — covers the window",
			"between the placement order and the building landing so a second refinery cannot claim the same anchor.")]
		public readonly int AnchorClaimPendingTicks = 2000;

		[Desc("FE-1: a field with a spreader within this many cells of its resource centre is represented by the spreader;",
			"a field without one is its own anchor.")]
		public readonly int SpreaderFieldRadiusCells = 12;

		[Desc("FE-1: an own refinery within this many cells of an anchor serves it (0 = ClaimRadiusCells).")]
		public readonly int AnchorServeRadiusCells = 0;

		[Desc("REF-FIELD-02 (USER PRIORITY 11-24, refinery spam): under FieldCoverage, a field takes at most RefineryFieldCap refineries",
			"(own standing within the serve radius of its anchors + pending commits), and a field where an own refinery was lost is locked",
			"(RefineryLostLockTicks, then until no enemy was seen there for RefineryLostQuietTicks). Never binds while no own refinery stands. Row rf_field_gate.")]
		public readonly bool RefineryFieldGate = false;

		[Desc("REF-FIELD-02: refineries per field (the total is at most fields in reach x this).")]
		public readonly int RefineryFieldCap = 2;

		[Desc("REF-FIELD-02: minimum ticks a field stays locked after an own refinery there was lost.")]
		public readonly int RefineryLostLockTicks = 3000;

		[Desc("REF-FIELD-02: after the minimum lock, the field stays locked until no enemy combat actor was seen near it for this many ticks.")]
		public readonly int RefineryLostQuietTicks = 1500;

		[Desc("REF-FIELD-02: a loss older than this many ticks no longer locks its field.")]
		public readonly int RefineryLostMemoryTicks = 12000;

		[Desc("REF-FIELD-02: radius (cells) around a locked field's anchor in which a visible enemy combat actor counts as a threat.")]
		public readonly int RefineryLostThreatRadiusCells = 10;

		[Desc("ref_rebuild_lost (row of the same name): a loss record (and its lock) ends as soon as an own refinery stands again within the serve radius of the lost cell,",
			"instead of lasting until RefineryLostMemoryTicks. The lock time and the quiet check on visible enemy combat actors (static defences included) are unchanged. Needs RefDemand. False = as before.")]
		public readonly bool RefRebuildLost = false;

		[Desc("REF-DEMAND-01 (Opus ruling + user final spec 2026-11-25, row ref_demand): under FieldCoverage the law's anchors are resource ZONES (every field's",
			"cells and spreader spots cut into zones of RefineryZoneRadius, built once) and the in-reach set is the DEMAND set — a zone within YardRadiusCells of an",
			"own construction yard (measured from the yard), reachable by a harvester from that yard (cached connectivity, no path search), not served by an allied",
			"refinery and holding fewer than RefineryPerZoneCap friendly refineries within RefinerySpacingCells — instead of ReachCells from the building tiles.",
			"The REF-FIELD-02 cap is RefineryPerZoneCap per zone, and no new law refinery stands within RefinerySpacingCells of a friendly (own or allied)",
			"refinery (RefinerySpacingFallbackCells when a zone's search finds no site). Off = the anchors and the ReachCells rule, unchanged.")]
		public readonly bool RefDemand = false;

		[Desc("REF-LEARN-01: learned refinery zone cap, spacing and tier targets; use priors without a learned provider. Default off; ablation row ref_learn.")]
		public readonly bool RefLearn = false;

		[Desc("FIELD-ORDER-VALUE-01: the refinery claim order ranks the fields without a refinery by expected income (value per unit from ResourceValues, full stock,",
			"distance, remembered danger) once a refinery stands, and the zones of one resource patch count as one field for \"has a refinery\".",
			"Needs RefDemand. Default off; ablation row field_order_value_01.")]
		public readonly bool FieldOrderValue = false;

		[Desc("FIELD-ORDER-VALUE-01: prior of the learned distance base in cells (field.dist_base_cells): a larger base makes distance count less.")]
		public readonly int FieldOrderDistBaseCells = 10;

		[Desc("FIELD-ORDER-VALUE-01: prior of the learned stock at which a field counts half (field.stock_half_value, in credits of the full field).")]
		public readonly int FieldOrderStockHalfValue = 20000;

		[Desc("FIELD-ORDER-VALUE-01: prior of the learned remembered enemy value (credits) at a field at which it counts half (field.danger_half_value).")]
		public readonly int FieldOrderDangerHalfValue = 2000;

		[Desc("FIELD-ORDER-VALUE-01 stage S2a: the crawl scores a field by its resource cells times the value of the resource on them (authored map, ResourceValues),",
			"so a rich field outranks a poor one of the same size in the crawl goal, the three-field window and the MCV site. Default off; ablation row field_order_crawl_01.")]
		public readonly bool FieldOrderCrawlValue = false;

		[Desc("FIELD-ORDER-VALUE-01 stage S2a: prior of the learned weight of the resource value in the crawl's field worth (field.crawl_value_weight_pct; 0 = cells only, 100 = the value of one unit, the income per harvester load).")]
		public readonly int FieldOrderCrawlWeightPercent = 100;

		[Desc("REF-DEMAND-01: radius (cells) of one resource zone: the greedy cover takes every uncovered point within it of the seed.")]
		public readonly int RefineryZoneRadius = 10;

		[Desc("REF-DEMAND-01: refineries per zone (the REF-FIELD-02 cap per zone with the switch on); friendly refineries within RefinerySpacingCells count.")]
		public readonly int RefineryPerZoneCap = 2;

		[Desc("ECO-TIMING-FLOOR (row eco_timing_floor, HANS_PROFILE_DESIGN_01 row 1, Opus V08G): at least 2 own refineries by EcoFloorRefinery2Tick and at least 3 by EcoFloorRefinery3Tick (Hard values), once fields",
			"are in reach: while fewer own refineries stand, the per-zone refinery cap is one higher (it lifts only the cap, never the ally-served, radius or reach verdicts). Needs RefDemand. False = the zone cap as before.")]
		public readonly bool EcoTimingFloor = false;

		[Desc("eco_timing_floor: the tick (at Hard) by which two own refineries should stand.")]
		public readonly int EcoFloorRefinery2Tick = 3700;

		[Desc("eco_timing_floor: the tick (at Hard) by which three own refineries should stand.")]
		public readonly int EcoFloorRefinery3Tick = 5000;

		[Desc("Own refinery target at the later economy timing floor. Still subject to reachable zones and placement gates.")]
		public readonly int EcoFloorLateRefineryTarget = 3;

		[Desc("eco_timing_floor: ticks before the floor tick at which the want starts (a refinery needs time to build and place).")]
		public readonly int EcoFloorLeadTicks = 500;

		[Desc("eco_timing_floor: ticks per ladder rank by which the floor ticks move (easier tiers later, harder earlier; equal steps around the Hard value). 0 = the same ticks on every tier.")]
		public readonly int EcoFloorStepTicks = 150;

		[Desc("REF-DEMAND-01: a zone with fewer resource cells than this takes 1 refinery; 0 = always RefineryPerZoneCap.")]
		public readonly int RefinerySecondPerZoneMinCells = 40;

		[Desc("REF-DEMAND-01: no new law refinery within this many cells of a friendly (own or allied) refinery; a friendly refinery this close to a zone",
			"anchor counts toward the zone's cap.")]
		public readonly int RefinerySpacingCells = 10;

		[Desc("REF-DEMAND-01: the spacing a zone's site search retries with when the full spacing leaves it no legal site.")]
		public readonly int RefinerySpacingFallbackCells = 5;

		[Desc("REF-DEMAND-01: a zone adds demand only while one of its points lies within this many cells of an own construction yard.")]
		public readonly int YardRadiusCells = 15;

		[Desc("A resource zone beside our buildable frontier can request a refinery beyond the yard radius, provided a harvester can reach it from an own yard.")]
		public readonly bool RefDemandCrawlReach = false;

		[Desc("REF-DEMAND-01: ticks between two refreshes of the cached yard-to-zone harvester connectivity; a changed yard set refreshes at once.")]
		public readonly int ReachRefreshTicks = 750;

		[Desc("FE-1: replans an anchor may stay wanted with no refinery gained before it is parked for ParkTicks",
			"(a claim whose placement keeps failing must not retry forever).")]
		public readonly int AnchorStuckReplans = 12;

		[Desc("ref_park_evaluated_only (row of the same name): an anchor wanted for AnchorStuckReplans re-plans is parked only when the building queue OFFERED the refinery in those re-plans.",
			"A want the stage never reached (queue busy, economy gate holding, an earlier stage taking the slot) is waiting, not failing. Needs RefDemand. False = every re-plan counts, as before.")]
		public readonly bool RefParkEvaluatedOnly = false;

		[Desc("REPAIR-B3: re-offers of the same uncommitted claim before the anchor is parked for",
			"RefineryClaimFailParkTicks (a claim whose site search keeps returning null must not churn).")]
		public readonly int RefineryClaimFailAttempts = 1;

		[Desc("REPAIR-B3: the bounded cooldown a claim-failed anchor is parked — shorter than ParkTicks so a",
			"transiently unplaceable anchor re-enters the market before the planner's terminal park fires.")]
		public readonly int RefineryClaimFailParkTicks = 1500;

		[Desc("REPAIR-B3: coverage-refresh ceilings — candidate site evaluations and directed pathfinder",
			"probes bound ONE WHOLE anchor-sweep (spanning ticks), never re-armed mid-refresh (R1).")]
		public readonly int CoverageSiteLimit = 32;

		public readonly int CoverageProbeLimit = 64;

		[Desc("REPAIR-B3: per-tick pacing for the same refresh — bounds the pathfinder spend in ONE world",
			"tick without touching the refresh ceilings above (a stopped anchor resumes next tick).")]
		public readonly int CoverageProbesPerTick = 8;

		[Desc("REPAIR-B3: route bound per directed leg in cells (milli-tiles = x1000) — a patch counts covered",
			"only when the outbound dock->patch AND the return patch->dock route each stay within it.")]
		public readonly int CoverageRouteLimitCells = 10;

		[Desc("REPAIR-B3: patch cells a (anchor, refinery) pair's route-probe walk advances per refresh —",
			"the walk resumes across refreshes until the field is exhausted, so an Unserved verdict only",
			"ever follows a fully-examined candidate set; each cell and each leg consumes budget.")]
		public readonly int CoveragePatchCellSample = 4;

		[Desc("P1 coverage cache: the coverage input step (refinery, buildable-area and spreader scans, the model build) runs only when an input",
			"changed since the last full build (actor add/remove edges, dock enabled states, RefDemand state, a cached actor gone). Decisions are unchanged;",
			"false restores the per-visit rebuild. Off in code, armed in ai.yaml (row p1_coverage_cache).")]
		public readonly bool CoverageInputEpoch = false;

		[Desc("REF2-LATE-01 fix C (row coverage_far_fields_01): when an own building or refinery re-opens the coverage check, a field with no own refinery inside the serve radius",
			"is unserved at once instead of waiting behind the path searches of the fields before it. Same answers and same searches, only earlier. Off = every field waits for its turn.")]
		public readonly bool CoverageFarFields = false;

		[Desc("REF2-LATE-01 fix B (row ally_home_field_01): a field within YardRadiusCells of a visible ally's construction yard, nearer to it than to any yard of ours, is not claimable and no crawl",
			"destination while that ally has fewer than two standing refineries. Ends at the learned tick expand.ally_home_until_tick (prior 5000, 3000 to 8000), when the ally has no yard or is out,",
			"when its yard cannot reach the field, and when we have no other field for our first or next refinery. Off = every field in build reach is claimable.")]
		public readonly bool AllyHomeField = false;

		[Desc("P1 coverage cache (DEV builds only): on a skipped visit, gather the inputs the old way and log COVERAGE-CACHE MISMATCH when they differ from the last full build.")]
		public readonly bool VerifyCoverageCache = false;

		[Desc("REF-2 P1a (retained-refinery fallback): cell-units a widened-site episode may consume per",
			"queue sweep — frontier cells enumerated, provider-disk cells materialized, rank evaluations",
			"and pick-time revalidations all charge against this bound, so the scan never spikes a tick.")]
		public readonly int RefineryFallbackScanCellBudget = 2000;

		[Desc("REF-2 P1a: ticks a consumed widened pass waits before re-listing — each re-list",
			"re-enumerates reach and re-samples occupancy under a fresh declared snapshot, so a",
			"drained scan retries instead of believing mixed-time evidence forever.")]
		public readonly int RefineryFallbackRelistEpochTicks = 500;

		[Desc("REF-2 P1a (maintainer relaxation ladder 2026-10-16): the last BOUNDED tier's",
			"maximum distance (cells) to the nearest declared resource cell. Tier t admits",
			"candidates at distance ≤ t+1 while t < this; the tier at this value is unrestricted",
			"(the constraint is fully removed — any legal cell qualifies). A pass that drains at",
			"the unrestricted tier, or over an empty domain, is a proven total-domain exhaustion",
			"and authorizes the queue's only permitted cancel of a completed refinery.")]
		public readonly int RefineryFallbackTierMaxDist = 16;

		[Desc("STALL-FIX-01 (switch CI): game ticks a retained refinery's fallback scan may stay Deferred",
			"before one poll is forced to completion (terminal tier, unlimited budget, one fresh pass) so it",
			"returns Site or an Exhausted verdict with that poll's own certificate. A multi-poll terminal pass",
			"cannot finish on a busy map: any actor spawn/death or a stale-mark overflow between its polls",
			"aborts it for a whole relist epoch. Cancel is still allowed only on Exhausted with a current",
			"certificate, and while this switch is on only on the SECOND Exhausted verdict of an unbroken chain,",
			"issued at least one relist epoch after the first (a Site or any non-Exhausted pass clears the chain).",
			"0 = off (the default; the poll path and the single-verdict cancel are unchanged).")]
		public readonly int RefineryFallbackForceAfterTicks = 0;

		[Desc("FE-1: the factor a site/field keeps when its bearing from the main base lies within CrawlSeparationDegrees of",
			"the crawl target, an own yard or another in-flight MCV site (deprioritised, never forbidden).")]
		public readonly double MinSeparationFactor = 0.25;

		[Desc("FE-1: the bearing window (degrees) inside which two directions count as the same direction.")]
		public readonly int CrawlSeparationDegrees = 35;

		[Desc("FE-1: score x (1 + SpreadBonus x distance to our nearest building / map diagonal), for the MCV site and the crawl target.")]
		public readonly double SpreadBonus = 1.0;

		[Desc("FE-1: a building closer than this (cells) to the main base has no usable bearing and is ignored by the separation factor.")]
		public readonly int MinBearingDistanceCells = 6;

		[Desc("CB_frontier_observe (P3a, DESIGN_2026-10-12_protected_frontier §7.1; switch group CB): run the read-only",
			"shadow of the protected-frontier stage machine against this planner's observed baseline behaviour and push",
			"outpost_stage rows (player-event version 2) to the telemetry observer. Records only — changes no flag,",
			"claim, provider output, order, budget, RNG draw or iteration order; absent observer = allocation-free.")]
		public readonly bool UseFrontierObservation = false;

		[Desc("Building queues searched for the refinery and the cheapest link building. Empty = the enabled base",
			"builder's own BuildingQueues (Cameo's classic mode builds from the player-level RABuilding queue).")]
		public readonly HashSet<string> BuildingQueues = new();

		[Desc("REFSCAN D-5 (design _12 + ERRATUM_01, TREATMENT arm): site-first anytime refinery search. A law refinery",
			"opens an episode when it enters the queue, searches during production under a per-visit unit cap, reserves",
			"its best site and places at READY from the bot module tick (READY to placed <= 75 ticks). False = CONTROL:",
			"the claim ladder, the park and the fallback poll at READY, exactly as before.")]
		public readonly bool RefinerySiteSearchEnabled = false;

		[Desc("REFSCAN sec 3.6 (F1): the completed-refinery cancel needs two Exhausted verdicts one relist epoch apart.",
			"In force when this is true OR the STALL-FIX-01 force bound is on. Lint L-C refuses the search with this false.")]
		public readonly bool RefineryCancelRequiresTwoVerdicts = false;

		[Desc("REFSCAN sec 6 (D-3): units (one legality check plus its score) a search visit may spend during production.")]
		public readonly int RefinerySearchVisitUnits = 64;

		[Desc("REFSCAN sec 4.3 (D-3): units per visit in the deadline phase (READY, no legal member).")]
		public readonly int RefinerySearchDeadlineVisitUnits = 512;

		[Desc("REFSCAN sec 3.3 F8 (D-3): units per visit for the O-3 static order. O-3 is the widened scan's own paged",
			"pass here, so this caps each O-3 poll's cell budget.")]
		public readonly int RefinerySearchOrderBuildUnits = 64;

		[Desc("REFSCAN sec 2 (D-3): ticks an admitted refinery may take to appear in its producer's queue.")]
		public readonly int RefinerySearchEpisodeBindGraceTicks = 75;

		[Desc("REFSCAN sec 4.1 (F5): L_o*, the order latency bound in ticks (PlaceBuilding issue to resolve), max",
			"observed. REF-LATENCY-01: 14, measured in the 1v1 playtest of 2026-12-06 (12 to 14 ticks); the placeholder 9 was below it, so every",
			"finished refinery was ordered a second time at another cell. Lint L-R: 2 * (V + L_o*) <= 75 for every N, so 14 is also the largest value.")]
		public readonly int RefineryOrderLatencyTicks = 14;

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);

			// REFSCAN lint L-C (sec 3.6): the search never runs without the two-verdict cancel.
			if (RefinerySiteSearchLogic.CancelKnobLintFails(RefinerySiteSearchEnabled, RefineryCancelRequiresTwoVerdicts))
				throw new YamlException($"{ai.Name}.ExpansionPlannerBotModule: lint L-C: RefinerySiteSearchEnabled is true but "
					+ "RefineryCancelRequiresTwoVerdicts is false.");

			if (!RefinerySiteSearchEnabled)
				return;

			// REFSCAN lint L-R (sec 4.4): 2 * (V + L_o*) <= 75 for N = 1..12 and a re-pack; any failing N is refused.
			var failed = RefinerySiteSearchLogic.LatencyLintFailures(RefineryOrderLatencyTicks);
			if (failed.Count > 0)
				throw new YamlException($"{ai.Name}.ExpansionPlannerBotModule: lint L-R: 2 * (V + {RefineryOrderLatencyTicks}) > "
					+ $"{RefinerySiteSearchLogic.DeadlineTicks} for {string.Join(", ", failed)}.");

			if (RefinerySearchVisitUnits < 1 || RefinerySearchDeadlineVisitUnits < RefinerySearchVisitUnits
				|| RefinerySearchOrderBuildUnits < 1 || RefinerySearchEpisodeBindGraceTicks < 0)
				throw new YamlException($"{ai.Name}.ExpansionPlannerBotModule: REFSCAN unit knobs out of range.");

			// REFSCAN lint L-M (sec 3.4, Haiku C1 on D-6): for every bot type that runs this planner, the placement
			// emitters are a subset of {QM, MXM}: the engine McvManagerBotModule is not configured, and no enabled
			// Fransbot base builder runs beside the planner.
			var lintM = RefineryEmitterLint.Failures(ai, this);
			if (lintM.Count > 0)
				throw new YamlException($"{ai.Name}.ExpansionPlannerBotModule: lint L-M: {string.Join("; ", lintM)}.");
		}

		public override object Create(ActorInitializer init) { return new ExpansionPlannerBotModule(init.Self, this); }
	}

	/// <summary>
	/// REFSCAN lint L-M: the bot types that enable the planner (per GrantConditionOnBotOwner) may not also enable a
	/// placement emitter the reservation mask cannot see — the engine McvManagerBotModule (not hooked by D-6) or a
	/// Fransbot base builder (its own emitters, scoped out in sec 3.4).
	/// </summary>
	public static class RefineryEmitterLint
	{
		public static List<string> Failures(ActorInfo ai, ConditionalTraitInfo planner)
		{
			var failures = new List<string>();
			var grants = ai.TraitInfos<GrantConditionOnBotOwnerInfo>().ToList();
			var bots = grants.SelectMany(g => g.Bots).Distinct().OrderBy(b => b, StringComparer.Ordinal).ToList();
			var emitters = ai.TraitInfos<ConditionalTraitInfo>()
				.Where(t => t is McvManagerBotModuleInfo || t.GetType().Name == "FransBaseBuilderBotModuleInfo")
				.ToList();

			foreach (var bot in bots)
			{
				var symbols = grants.Where(g => g.Bots.Contains(bot) && g.Condition != null)
					.Select(g => g.Condition).Distinct().ToDictionary(c => c, c => 1);
				if (!Enabled(planner, symbols))
					continue;

				foreach (var e in emitters)
					if (Enabled(e, symbols))
						failures.Add($"bot type '{bot}' enables both the planner and {e.GetType().Name}");
			}

			return failures;
		}

		static bool Enabled(ConditionalTraitInfo info, IReadOnlyDictionary<string, int> symbols) =>
			info.RequiresCondition == null || info.RequiresCondition.Evaluate(symbols);
	}

	public enum McvRole { Expansion, FieldRefinery, BaseBuilding }

	/// <summary>
	/// REF-1 (§12.24 v2): one resource FIELD — an 8-connected component of the map's initial valuable resource cells
	/// (public map data, frozen when the model is built; depletion under the fog is never re-read). Anchors carry the
	/// field id; the claim tier is 1 while no refinery serves the field, 2 for its additional spreaders.
	/// </summary>
	internal sealed class RefineryField
	{
		public readonly int Id;
		public readonly List<CPos> Cells;
		public readonly HashSet<CPos> CellSet;
		public readonly CPos Center;

		public RefineryField(int id, List<CPos> cells)
		{
			Id = id;
			Cells = cells;
			CellSet = new HashSet<CPos>(cells);
			Center = cells.Count == 0 ? CPos.Zero : new CPos((int)cells.Average(c => c.X), (int)cells.Average(c => c.Y));
		}
	}

	public partial class ExpansionPlannerBotModule : ConditionalTrait<ExpansionPlannerBotModuleInfo>, IBotTick, IBotExpansionTargetProvider,
		IBotMcvExpansionSiteProvider, IBotMcvExpansionOpportunityProvider, IBotPositionsUpdated, IBotExpansionAssistProvider,
		IBotProtectionRequestProvider, IBotScoutInterestProvider, IGameSaveTraitData, INotifyOtherProduction,
		OpenRA.Mods.CA.Traits.IBotDecisionSource, INotifyActorDisposing, INotifyAlliancesChanged, IWorldLoaded
	{
		public readonly struct FieldScore
		{
			public readonly int Index;
			public readonly CPos Center;
			public readonly int Value;
			public readonly int Hops;
			public readonly int PaybackTicks;
			public readonly int Threat;
			public readonly double Score;
			public readonly double Safety;

			public FieldScore(int index, CPos center, int value, int hops, int paybackTicks, int threat, double score, double safety = 1)
			{
				Safety = safety;
				Index = index;
				Center = center;
				Value = value;
				Hops = hops;
				PaybackTicks = paybackTicks;
				Threat = threat;
				Score = score;
			}
		}

		/// <summary>
		/// TF-1 (FINDINGS_2026-10-11_turtle_regression increment 1): the optional crawl-link episode
		/// ledger. Episodes key on the target field's centre; the bound spends only PAID link
		/// admissions — a queue's StartProduction intent is a pending CLAIM and becomes paid only
		/// when the item is seen in its production queue — and the route lives only while the
		/// frontier keeps closing on the aim. World-free: owners, item names, distances and aims are
		/// supplied, so the whole lifecycle — claim, acceptance, drop, progress, park, reset — is
		/// directly testable.
		/// </summary>
		public sealed class CrawlLinkAllowance
		{
			/// <summary>
			/// One queue's live admission: pending at order intent, paid once the item is observed in
			/// its production queue, removed once it leaves — accepted charges stand either way.
			/// </summary>
			public sealed class Claim
			{
				public readonly object Owner;
				public readonly string Item;
				public readonly int Cost;
				public int Age;
				public bool Paid;

				public Claim(object owner, string item, int cost)
				{
					Owner = owner;
					Item = item;
					Cost = cost;
				}
			}

			readonly Dictionary<object, Claim> claims = new();

			public CPos? Target { get; private set; }
			public int PaidCost { get; private set; }
			public int PaidCount { get; private set; }

			/// <summary>Outstanding unsettled admissions — pending intents and accepted-but-unprogressed claims.</summary>
			public int AwaitingProgress => claims.Count;

			public int NonprogressReplans { get; private set; }
			public bool Parked { get; private set; }
			public int BestDistanceSq { get; private set; } = -1;
			public CPos? LastAim { get; private set; }
			public IReadOnlyDictionary<object, Claim> Claims => claims;
			public bool HasClaims => claims.Count > 0;

			/// <summary>
			/// A changed target opens a fresh episode: the whole ledger, claims included, resets. A
			/// want that blinks off and back on under the SAME target must not re-open the
			/// allowance, so callers key on the field's centre and never pass null mid-route.
			/// Returns whether a new episode started — the caller logs the reset once.
			/// </summary>
			public bool ForTarget(CPos target)
			{
				if (Target == target)
					return false;

				Target = target;
				PaidCost = 0;
				PaidCount = 0;
				NonprogressReplans = 0;
				Parked = false;
				BestDistanceSq = -1;
				LastAim = null;
				claims.Clear();
				return true;
			}

			/// <summary>
			/// The per-replan frontier→aim measure. A moved aim re-baselines without counting; a
			/// strictly smaller distance is progress (every outstanding admission settles); anything
			/// else counts a stalled re-plan while claims are outstanding and `maxNonprogress` of
			/// them park the route. `distanceSq` &lt; 0 means the frontier could not be measured —
			/// nothing counts.
			/// </summary>
			/// <returns>Whether this measure was frontier progress (CRAWL-LINK-01 F2: the per-bot commitment ledger settles on it).</returns>
			public bool NoteDistance(int distanceSq, CPos? aim, int maxNonprogress, bool resetPaidOnProgress = false, bool routeProgress = false)
			{
				if (distanceSq < 0)
					return false;

				// CRAWL-LINK-01 F5 (row crawl_link_route_progress): the route's farthest attached path cell moved later on the same path. That is progress even when the new waypoint is farther away
				// in a straight line (a detour); the moved aim is the new baseline. Real progress also lifts a stall park of this episode (Fable N2: a parked episode dropped it).
				if (routeProgress)
				{
					Parked = false;
					LastAim = aim;
					BestDistanceSq = distanceSq;
					claims.Clear();
					NonprogressReplans = 0;
					if (resetPaidOnProgress)
					{
						PaidCost = 0;
						PaidCount = 0;
					}

					return true;
				}

				if (Parked)
					return false;

				if (LastAim != aim)
				{
					LastAim = aim;
					BestDistanceSq = distanceSq;
					return false;
				}

				if (distanceSq < BestDistanceSq)
				{
					BestDistanceSq = distanceSq;
					claims.Clear();
					NonprogressReplans = 0;

					// crawl_goal_commit (CRAWL-LEARN-01 L1 F1): with one committed far goal the episode never changes, so the paid bound of the episode would end the crawl after its 4th link whatever progress it made.
					// A link that advanced the frontier settles its spend: the bound then limits the links spent WITHOUT progress (the leg), not the length of the route.
					if (resetPaidOnProgress)
					{
						PaidCost = 0;
						PaidCount = 0;
					}

					return true;
				}

				if (claims.Count > 0 && ++NonprogressReplans >= maxNonprogress)
					Parked = true;

				return false;
			}

			/// <summary>
			/// An optional link is supplied only with progress evidence (a measured distance), no
			/// outstanding claim, headroom under the paid bounds, and a live route.
			/// `maxCost`/`maxCount` of 0 leave that bound uncapped.
			/// </summary>
			public bool OptionalLinkAdmissible(int cost, int maxCost, int maxCount, int distanceSq) =>
				!Parked && distanceSq >= 0 && claims.Count == 0
				&& (maxCost <= 0 || PaidCost + cost <= maxCost)
				&& (maxCount <= 0 || PaidCount < maxCount);

			/// <summary>
			/// The atomic admission gate — the queue calls it at the StartProduction order: the
			/// first queue through holds the pending claim, any second queue in the same window is
			/// refused (the published want alone admits nothing). A mandatory-power claim bypasses
			/// every bound — a real deficit outranks the allowance and any outstanding claim.
			/// Charges NOTHING: the claim becomes paid only when Reconcile sees it in production.
			/// </summary>
			public bool TryClaim(object owner, string item, int cost, bool mandatory, int maxCost, int maxCount)
			{
				if (claims.ContainsKey(owner))
					return true;

				if (!mandatory
					&& (Parked || claims.Count > 0
						|| (maxCost > 0 && PaidCost + cost > maxCost)
						|| (maxCount > 0 && PaidCount >= maxCount)))
					return false;

				claims[owner] = new Claim(owner, item, Math.Max(0, cost));
				return true;
			}

			/// <summary>
			/// Per-replan reconcile against what actually entered production: a pending claim seen
			/// in its queue becomes PAID — the charge lands here, never at intent; an unseen pending
			/// intent ages out dropped, uncharged; a paid item that left production keeps its
			/// charges — it consumed the spend window either way, and the route's progress check is
			/// what judges it.
			/// </summary>
			public void Reconcile(IReadOnlyDictionary<object, HashSet<string>> inflightByOwner, int maxPendingAge, List<int> newlyPaidCosts = null)
			{
				foreach (var claim in claims.Values.ToList())
				{
					var seen = inflightByOwner.TryGetValue(claim.Owner, out var items) && items.Contains(claim.Item);
					if (seen)
					{
						if (!claim.Paid)
						{
							claim.Paid = true;
							PaidCost = SaturateAdd(PaidCost, claim.Cost);
							PaidCount = SaturateAdd(PaidCount, 1);
							newlyPaidCosts?.Add(claim.Cost); // CRAWL-LINK-01 F2: the per-bot commitment ledger records the same links
						}

						continue;
					}

					if (claim.Paid || ++claim.Age >= maxPendingAge)
						claims.Remove(claim.Owner);
				}
			}

			static int SaturateAdd(int a, int b) => (int)Math.Min(int.MaxValue, (long)a + b);
		}

		/// <summary>
		/// CRAWL-SAFETY (FINDINGS_2026-10-12 S3): the crawl front ledger — the corridor watch that counts
		/// lost link buildings per cell and the scout-wait counter. World-free: watch sets, radii and
		/// re-plan bounds are supplied, so the whole lifecycle — watch diff, per-cell loss merge, park
		/// trigger, scout hold — is directly testable.
		/// </summary>
		public sealed class CrawlFrontSafety
		{
			readonly Dictionary<CPos, int> losses = new();
			HashSet<CPos> lastWatch = new();
			bool watching;

			public int ScoutWaitReplans { get; private set; }
			public int TotalLosses => losses.Values.Sum();

			/// <summary>
			/// Squared distance of <paramref name="p"/> to the segment a-b — the corridor the loss watch
			/// keeps is every own building cell within LossWatchRadiusCells of the frontier→aim line.
			/// The projection lands inside the segment by the dot product; the distance itself is
			/// |AP|² − dot²/|AB|² — pure integer math, deterministic on every client.
			/// </summary>
			public static long PointToSegmentDistanceSq(CPos p, CPos a, CPos b)
			{
				var abx = (long)b.X - a.X;
				var aby = (long)b.Y - a.Y;
				var denom = abx * abx + aby * aby;
				var apx = (long)p.X - a.X;
				var apy = (long)p.Y - a.Y;
				if (denom == 0)
					return apx * apx + apy * apy;

				var dot = apx * abx + apy * aby;
				if (dot <= 0)
					return apx * apx + apy * apy;

				if (dot >= denom)
				{
					var bpx = (long)p.X - b.X;
					var bpy = (long)p.Y - b.Y;
					return bpx * bpx + bpy * bpy;
				}

				return apx * apx + apy * apy - dot * dot / denom;
			}

			/// <summary>
			/// The per-replan corridor watch: cells gone since the last set count a loss at their own
			/// cell; cells within <paramref name="mergeRadiusCells"/> of each other pool their counts so
			/// a link rebuilt on the same farmed spot accumulates one count. A disappeared cell counts
			/// only while <paramref name="stillInCorridor"/> says it is — an advancing frontier slides
			/// cells out of the corridor without losing them. Returns the worst pooled count at a
			/// newly-lost cell and that cell — the caller compares it against the park bound.
			/// </summary>
			public int NoteWatch(IReadOnlyCollection<CPos> watch, int mergeRadiusCells, out CPos hottest,
				Predicate<CPos> stillInCorridor = null)
			{
				hottest = default;
				var worst = 0;
				if (watching)
					foreach (var cell in lastWatch)
						if (!watch.Contains(cell) && (stillInCorridor == null || stillInCorridor(cell)))
						{
							losses[cell] = losses.GetValueOrDefault(cell) + 1;
							var near = LossesNear(cell, mergeRadiusCells);
							if (near > worst)
							{
								worst = near;
								hottest = cell;
							}
						}

				lastWatch = new HashSet<CPos>(watch);
				watching = true;
				return worst;
			}

			/// <summary>The pooled loss count within <paramref name="radiusCells"/> of <paramref name="cell"/>.</summary>
			public int LossesNear(CPos cell, int radiusCells)
			{
				var radiusSq = (long)radiusCells * radiusCells;
				var sum = 0;
				foreach (var kv in losses)
					if ((kv.Key - cell).LengthSquared <= radiusSq)
						sum += kv.Value;

				return sum;
			}

			/// <summary>
			/// The scout-wait bound: an unexplored aim may hold the want while the counter stays under
			/// the bound — true while it still holds; a bound of 0 holds until explored forever.
			/// </summary>
			public bool ScoutHolds(int maxReplans) => maxReplans <= 0 || ++ScoutWaitReplans < maxReplans;

			public void ResetScoutWait() => ScoutWaitReplans = 0;

			/// <summary>The corridor ended (target or want gone) — the next watch diffs from nothing.</summary>
			public void ResetCorridor() => watching = false;
		}

		readonly World world;
		readonly OpenRA.Player player;
		readonly Dictionary<int, int> initialCells = new();
		readonly Dictionary<int, CPos> initialCenters = new();

		// BWM step 5 slice 8a (row fog_resource_view): the bot's team-memory door, resolved once; null when the bot has none (the live resource layer is read).
		IBotTeamMemory fogResourceSeam;
		bool fogResourceSeamResolved;

		AblationLatch ablateFogResourceSites; // ABLATE-01 hook fog_resource_sites (shared id with the base builder)
		bool FogResourceSitesOn => Info.FogResourceSites && !IsTraitDisabled && !ablateFogResourceSites.Off(player, AblationIds.FogResourceSites);

		IBotTeamMemory FogResourceViewSeam()
		{
			if (!fogResourceSeamResolved)
			{
				fogResourceSeamResolved = true;
				fogResourceSeam = player.PlayerActor.TraitsImplementing<IBotTeamMemory>().FirstOrDefault();
			}

			return fogResourceSeam;
		}
		readonly Queue<(int Tick, int Earned)> income = new();

		ResourceMapBotModule resourceMap;
		PlayerResources resources;
		IBotRegionThreatProvider[] threatProviders;
		BaseBuilderBotModuleCA[] baseBuilders;
		// STAGGER-06 C001/C002 (TIMER_TABLE_06, class P, form F3 with c0 = 0, K = ReplanTicks): ONE world-tick due for the
		// idle-path check and the main-path check, which shared the old `ticks` call counter (one increment per BotTick
		// call on either path, `++ticks % K == 0`). See BotCallPeriod: armed on the first call, frozen while the trait is
		// disabled (R2), not saved (a load re-arms, as `ticks` restarted at 0).
		// QW-B: the bot's phase p (0 unless it phase-offsets its timers) arms the counter at c0 = -p, so the replans run on
		// calls K + p, 2K + p, ... (never before call K): see BotCallPeriod.Call and IsReplanCall.
		BotCallPeriod replanCalls;
		string lastIdleReason;
		readonly Dictionary<int, int> claimAttempts = new();
		readonly Dictionary<int, int> parkedUntil = new();

		// LC3: the field last handed to an MCV and how many times in a row; fields an MCV's locomotor cannot reach
		// (kept as their own class: a future transport objective, FB1).
		(int Field, int Count) mcvHandout = (-1, 0);
		readonly HashSet<int> landUnreachableLogged = new();

		// BZ_production_scaling (MCV-EXPAND-IDLE H1): deployability is checked once per field while it is
		// parked — the yard profile per MCV type (transform target + footprint + offset) and the union of
		// the engine manager's deploy annuli, both resolved lazily.
		readonly HashSet<int> deployRejectedLogged = new();
		readonly Dictionary<string, (ActorInfo Info, BuildingInfo Building, CVec Offset)?> deployProfiles = new();
		(int Min, int Max)? deployAnnulus;
		IPathFinder pathFinder;
		Actor self;
		(int Field, int Refineries) wanting = (-1, 0);
		bool wantsRefinery;
		FieldScore? claimField;

		// FE-1 (§12.24): the anchors and the claim of the last re-plan, own-building cells for the spread factor, and the
		// MCV sites handed out whose MCV is still on the way (actor id -> site).
		List<CPos> anchors = new();
		int unservedInReach;
		CPos? anchorClaim;
		CPos? anchorClaimFieldCenter;
		(CPos? Anchor, int Replans, int Refineries) anchorStuck = (null, 0, 0);

		// ref_park_evaluated_only: set by the base builder when its stage offered the wanted refinery; read and cleared by the next re-plan.
		AblationLatch ablateParkEvaluated;
		bool refineryOfferedSinceReplan;
		bool ParkEvaluatedOnlyOn => Info.RefParkEvaluatedOnly && RefDemandArmed && !ablateParkEvaluated.Off(player, AblationIds.RefParkEvaluatedOnly);

		void IBotExpansionTargetProvider.RefineryPickOffered() => refineryOfferedSinceReplan = true;

		// REF-1 (§12.24 v2): the field model — connected components of the map's initial valuable resource cells, built
		// once — the field id of every anchor, the fields' cells indexed by field id (synthetic single-spreader fields
		// have none), the claimable anchors of the last re-plan in claim order, and the pending commits (a produced
		// refinery bound to an anchor that has not landed yet). Refinery cells and building TILES of the last re-plan
		// (the frontier IsCloseEnoughToBase measures against, not the top-lefts) are kept so NextRefineryClaim
		// re-ranks live at placement time.
		List<RefineryField> fields;
		int[] anchorFieldIds = Array.Empty<int>();
		List<IReadOnlyCollection<CPos>> fieldCellsById = new();
		readonly ExpansionYardRefineryHandoff yardRefineryHandoff = new();
		int spreaderAnchorCount;
		readonly Dictionary<CPos, int> anchorPendingUntil = new();
		List<CPos> lastRefineryCells = new();
		List<CPos> lastBuildingTiles = new();

		// REF-FIELD-02 (row rf_field_gate): refinery cells seen at the last anchor update, losses (cell -> tick), the last threat tick per
		// lost cell, and the per-tick field refinery counts behind the cap.
		AblationLatch ablateRefineryFieldGate;
		readonly HashSet<CPos> fieldGateSeenRefineries = new();
		readonly Dictionary<CPos, int> fieldGateLossTick = new();
		readonly Dictionary<CPos, int> fieldGateThreatTick = new();
		readonly Dictionary<int, int> fieldGateRefineries = new();
		readonly Dictionary<int, bool> fieldGateLocked = new();
		readonly HashSet<int> fieldGateFieldsOf = new();
		int fieldGateTick = -1;
		List<CPos> fieldGateCells;
		bool RefineryFieldGateOn => Info.RefineryFieldGate && LawActive && !ablateRefineryFieldGate.Off(player, AblationIds.RefineryFieldGate);

		// ref_rebuild_lost: a loss record ends when an own refinery stands again within the serve radius of the lost cell (the loss is replaced).
		AblationLatch ablateRebuildLost;
		bool RebuildLostOn => Info.RefRebuildLost && RefDemandArmed && !ablateRebuildLost.Off(player, AblationIds.RefRebuildLost);

		// ECON-A-FIX (R6): anchor holds owned by expansion demands — a demand's refinery takes its anchor
		// off every other claim while the item is still queued. The table is world-free; the probes below
		// wire it to served/parked/pending state.
		readonly RefineryAnchorReservations anchorReservations = new();

		// F1: the anchor model also feeds gate B's anchor-granular taken test — the assignment of the
		// last model build and the tick it ran on (built once per re-plan, before the scores loop).
		int[] lastAssigned = Array.Empty<int>();
		int anchorModelTick = -1;
		int unclaimedAnchorsInReach;
		// G-REF-1: the anchor indices of the last replan's claim order (reused, never reallocated per replan); the live count reads them against the current holds.
		readonly List<int> keptClaimOrder = new();
		int unservedFieldsInReach;
		int claimableAnchorsInReach;
		bool crawlWantBypassedRefineryGate;
		const int CrawlRefineryCensusWorkLimit = 512;
		readonly CrawlRefineryCensusBudget crawlRefineryCensusBudget = new();
		// Prepared once from the authored world rules. Never a cached tech or queue verdict.
		readonly ActorInfo[] crawlCensusRefineryCandidates;
		readonly HashSet<string> crawlCensusRefineryNames;
		readonly Dictionary<string, ActorInfo[]> crawlCensusRefineriesByQueueType;
		int unservedBeyondReach;

		// REF-1 B1 (§12.24 v2): the planner's own crawl supply — the cheapest crawl-eligible building it wants
		// produced while the target field is out of reach, and the aim refined to the field's resource edge.
		string wantedLinkBuilding;
		bool wantWasMandatory;
		CPos? crawlTargetEdge;

		// TF-1 (bounded optional supply): the episode ledger, the frontier anchor the queue searches around,
		// and the last refusal reason — logged once per change, not per re-plan.
		readonly CrawlLinkAllowance crawlAllowance = new();
		readonly List<int> crawlLinkPaidPending = new(); // CRAWL-LINK-01 F2: the TF-1 claims that became paid since the last measure (reused, no per-plan allocation)
		CPos? crawlFrontierAnchor;
		string lastCrawlRefusal;

		// CRAWL-SAFETY (S3): the front ledger and what it publishes per re-plan — the escort request for
		// the squad manager, the scout-interest cell for the scout module, the front-defence want with
		// its atomic in-flight claim for the base builder, and the per-target loss park.
		readonly CrawlFrontSafety frontSafety = new();
		readonly List<BotProtectionRequest> protectionRequests = new(1);
		readonly List<CPos> scoutInterestCells = new(1);
		readonly Dictionary<int, int> crawlParkedUntil = new();

		// crawl_advance_only: the placement asks (CrawlAdvanceOnly), the planner parks the target on a link that found no forward cell.
		AblationLatch ablateCrawlAdvance;
		bool CrawlAdvanceOnlyOn => Info.CrawlAdvanceOnly && Info.DriveBaseCrawl && LawActive && !ablateCrawlAdvance.Off(player, AblationIds.CrawlAdvanceOnly);

		// crawl_advance_search (CR-013): the placement searches past a non-advancing legal cell; needs crawl_advance_only.
		AblationLatch ablateCrawlSearch;
		bool CrawlAdvanceSearchOn => Info.CrawlAdvanceSearch && CrawlAdvanceOnlyOn && !ablateCrawlSearch.Off(player, AblationIds.CrawlAdvanceSearch);

		// crawl_target_sticky: the field index of the crawl in progress (-1 = none); set when a link is wanted toward it, cleared by ChooseTarget.
		AblationLatch ablateCrawlSticky;
		int crawlCommitIndex = -1;
		bool CrawlTargetStickyOn => Info.CrawlTargetSticky && Info.DriveBaseCrawl && LawActive && !ablateCrawlSticky.Off(player, AblationIds.CrawlTargetSticky);

		// MCV-DEPLOY-FAIL-01 (ablation row mcv_deploy_fail_park): the switch and its ablation latch.
		AblationLatch ablateMcvDeployFail;
		bool McvDeployFailParkOn => Info.McvDeployFailPark && !ablateMcvDeployFail.Off(player, AblationIds.McvDeployFailPark);

		// TEAMCLAIM-HALF-01 (ablation row teamclaim_enemy_half): the switch and its ablation latch. Off = the pre-change enemy-half ban in RequestMcv.
		AblationLatch ablateTeamClaimHalf;
		bool TeamClaimHalfOn => Info.TeamClaimEnemyHalf && !ablateTeamClaimHalf.Off(player, AblationIds.TeamClaimEnemyHalf);

		int CrawlMaxDistanceCells() => BotDifficultyLadder.Scale(Info.CrawlMaxDistanceMin, Info.CrawlMaxDistanceMax, player, Info.CrawlMaxDistanceUnranked);

		// crawl_ally_anchor: allied yards as extra cap anchors, only when the lobby allows building next to allied buildings (the engine's AnyGivesBuildableArea rule). The option never changes in a game.
		AblationLatch ablateCrawlAllyAnchor;
		bool? allyBuildEnabled;
		bool CrawlAllyAnchorOn => Info.CrawlAllyAnchor && CrawlAdvanceOnlyOn && !ablateCrawlAllyAnchor.Off(player, AblationIds.CrawlAllyAnchor)
			&& (allyBuildEnabled ??= world.WorldActor.TraitOrDefault<MapBuildRadius>()?.AllyBuildRadiusEnabled ?? false);

		/// <summary>The yards the crawl cap and the target choice measure from: our own, plus the visible allied ones with the row on. Pure merge, for the tests.</summary>
		public static IReadOnlyList<CPos> CrawlAnchors(IReadOnlyList<CPos> own, IReadOnlyList<CPos> allied)
		{
			if (allied == null || allied.Count == 0)
				return own;

			var all = new List<CPos>(own.Count + allied.Count);
			all.AddRange(own);
			all.AddRange(allied);
			return all;
		}

		IReadOnlyList<CPos> CrawlAnchorCells()
		{
			if (!CrawlAllyAnchorOn)
				return ownYardCells;

			// The visible allied yards come from the asset snapshot (EXPAND-FIX-01), not from a walk of the world's buildable-area actors; every entry is re-checked on the read.
			ReadAlliedAssets(snapshot, out var allied, out _);
			return CrawlAnchors(ownYardCells, allied);
		}

		/// <summary>
		/// crawl_advance_only / crawl_target_sticky: the target field. A committed crawl keeps its field while it still needs links (listed, Hops &gt; 0); otherwise the best-scored field within the
		/// crawl cap (<paramref name="cap"/> &lt; 0 = no cap; a field already in reach needs no crawl and is never capped), else the best-scored one (the cap then refuses to start a crawl toward it).
		/// Returns the position in <paramref name="scores"/> (-1 = none); <paramref name="keepCommit"/> = the commit stands. Pure, for the tests.
		/// </summary>
		public static int ChooseCrawlTarget(IReadOnlyList<FieldScore> scores, int committed, int cap, IReadOnlyList<CPos> yards, out bool keepCommit)
		{
			keepCommit = false;
			if (scores.Count == 0)
				return -1;

			if (committed >= 0)
			{
				for (var i = 0; i < scores.Count; i++)
					if (scores[i].Index == committed && scores[i].Hops > 0)
					{
						keepCommit = true;
						return i;
					}
			}

			if (cap >= 0)
			{
				for (var i = 0; i < scores.Count; i++)
					if (scores[i].Hops <= 0 || !CrawlBeyondCap(scores[i].Center, yards, cap))
						return i;
			}

			return 0;
		}

		/// <summary>crawl_advance_only: the aim lies beyond the crawl cap of every own yard (or there is no yard). Euclidean cells, as the planner's other distances. Pure, for the tests.</summary>
		public static bool CrawlBeyondCap(CPos aim, IReadOnlyList<CPos> yards, int cap)
		{
			if (yards == null || yards.Count == 0)
				return true;

			var capSq = (long)cap * cap;
			foreach (var y in yards)
				if ((long)(y - aim).LengthSquared <= capSq)
					return false;

			return true;
		}

		// crawl_sticky_expiry / crawl_pause_bound: progress and pause state of the committed crawl.
		AblationLatch ablateCrawlExpiry;
		AblationLatch ablateCrawlPause;
		bool CrawlStickyExpiryOn => CrawlTargetStickyOn && Info.CrawlStickyExpiry && (Info.UseCrawlSafety || CrawlAdvanceOnlyOn) && !ablateCrawlExpiry.Off(player, AblationIds.CrawlStickyExpiry);
		bool CrawlPauseBoundOn => Info.CrawlPauseBound && Info.UseCrawlSafety && Info.DriveBaseCrawl && LawActive && !ablateCrawlPause.Off(player, AblationIds.CrawlPauseBound);
		List<CPos> crawlOwnCells = new();
		int crawlProgressTick;
		int crawlProgressDist = int.MaxValue;
		int crawlPauseSince = -1;
		int crawlPauseField = -1;
		bool safetyThreatRefused;

		// CRAWL FULL COMMIT S3: learned (knob crawl.pause_bound_ticks); the prior is BotDifficultyLadder.Scale(CrawlMaxPauseEasiest, CrawlMaxPauseHardest, player, CrawlMaxPauseUnranked).
		int CrawlMaxPauseTicks() => CrawlPauseBoundTicksLearned;
		int CrawlEscortValue() => BotDifficultyLadder.Scale(Info.CrawlEscortValueEasiest, Info.CrawlEscortValueHardest, player, Info.CrawlEscortValueUnranked);

		/// <summary>crawl_sticky_expiry: the frontier got strictly closer to the aim than ever since the commit. Pure, for the tests.</summary>
		public static bool CrawlProgressed(int distance, int bestDistance) => distance < bestDistance;

		/// <summary>crawl_sticky_expiry: no progress for <paramref name="ticks"/> (0 = never). Pure, for the tests.</summary>
		public static bool CrawlStalled(int tick, int lastProgressTick, int ticks) => ticks > 0 && tick - lastProgressTick >= ticks;

		/// <summary>crawl_pause_bound: the pause start tick after this plan (-1 = not paused; an ongoing pause keeps its start). Pure, for the tests.</summary>
		public static int CrawlPauseStart(bool threatPaused, int pausedSince, int tick) => !threatPaused ? -1 : pausedSince >= 0 ? pausedSince : tick;

		/// <summary>crawl_pause_bound: the pause has lasted <paramref name="maxTicks"/> (0 = unbounded). Pure, for the tests.</summary>
		public static bool CrawlPauseExpired(int pausedSince, int tick, int maxTicks) => pausedSince >= 0 && maxTicks > 0 && tick - pausedSince >= maxTicks;

		/// <summary>crawl_pause_bound: the escort request value: the larger of the threat and the link cost, and with the row on at least the ladder value. Pure, for the tests.</summary>
		public static int EscortRequestValue(bool rowOn, int threat, int linkCost, int ladderValue) =>
			rowOn ? Math.Max(Math.Max(threat, linkCost), ladderValue) : Math.Max(threat, linkCost);

		int CrawlDistanceTo(CPos center)
		{
			var best = int.MaxValue;
			foreach (var c in crawlOwnCells)
				best = Math.Min(best, (c - center).Length);

			return best;
		}

		void CommitCrawl(FieldScore f)
		{
			crawlRecommitRestored = false;
			if (crawlCommitIndex == f.Index)
				return;

			crawlCommitIndex = f.Index;

			// CRAWL-FIX-E X2 change 2: the field released earlier in this same plan keeps its clocks (no same-plan flap resets the stall clock).
			if (RestoreRecommit(f.Index))
				return;

			crawlProgressTick = world.WorldTick;
			crawlProgressDist = CrawlDistanceTo(f.Center);
#if CAMEO_DEV_LOGGING
			CloseObservedCrawl("censored");
#endif
			crawlPauseSince = -1;
			crawlPauseField = f.Index;
		}

		// crawl_sticky_expiry: a commit whose frontier distance did not shrink for CrawlStickyExpiryTicks is released and its field parked (removed from this plan's list too, or the choice would re-pick it).
		void ExpireStalledCrawl(List<FieldScore> scores)
		{
			var idx = crawlCommitIndex;
			var at = scores.FindIndex(s => s.Index == idx);
			if (at < 0 || (CrawlFieldLookaheadOn && scores[at].Hops <= 0))
				return;

			// crawl_goal_commit: no link wanted at the last plan = a stall of our own (a refusal, a hold); the clock restarts and the goal is never parked by it.
			if (CrawlStallClockHeld())
				return;

			var tick = world.WorldTick;
			var dist = CrawlDistanceTo(scores[at].Center);
			if (CrawlProgressed(dist, crawlProgressDist))
			{
				crawlProgressDist = dist;
				crawlProgressTick = tick;
				crawlParityHold.OnProgress(tick); // R4: only progress gives the parity hold its budget back
				crawlStarveClock.OnProgress(); // S2-d: and the own-queue budget
				return;
			}

			if (!CrawlStalled(tick, crawlProgressTick, Info.CrawlStickyExpiryTicks))
				return;

			crawlParkedUntil[idx] = tick + Info.CrawlStickyExpiryTicks;
			crawlParkWhy.Remove(idx);
			scores.RemoveAt(at);
			RecordCrawlGoalReleased("stalled_parked");
			crawlCommitIndex = -1;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): CRAWL-EXPIRY released and parked field {idx} for {Info.CrawlStickyExpiryTicks} ticks: no frontier progress for {tick - crawlProgressTick} ticks (frontier distance {dist}, best {crawlProgressDist}), at tick {tick}");
#endif
		}

		readonly CrawlRefineryWait crawlRefineryWait = new();
		readonly Dictionary<int, int> crawlRefineryParkedUntil = new();

		const string CrawlLookaheadSaveKey = "CrawlLookaheadV1";
		CrawlLookaheadSave.State pendingCrawlLookaheadSave;

		CPos? CrawlGridCenter(int index) => index >= 0 && index < resourceMap.GetIndicesLength()
			? resourceMap.GetIndice(index)?.IndiceCenter : null;

		string SaveCrawlLookahead()
		{
			if (!CrawlFieldLookaheadOn)
				return null;

			// A save immediately after loading, before the resource map has ticked, must not lose the deferred state.
			if (pendingCrawlLookaheadSave != null)
				return CrawlLookaheadSave.Encode(pendingCrawlLookaheadSave);

			if (resourceMap == null || !resourceMap.IsTraitEnabled() || resourceMap.GetIndicesLength() == 0)
				return null;

			return CrawlLookaheadSave.Encode(CrawlLookaheadSave.Capture(world.WorldTick, resourceMap.GetIndiceColumnCount(),
				resourceMap.GetIndiceRowCount(), resourceMap.GetIndiceSideLength(), Info.CrawlNoAdvanceParkTicks,
				crawlItinerary, crawlRefineryParkedUntil, crawlRefineryWait.Snapshot, CrawlGridCenter));
		}

		void RestoreCrawlLookaheadWhenReady()
		{
			if (!CrawlFieldLookaheadOn || pendingCrawlLookaheadSave == null || resourceMap == null
				|| !resourceMap.IsTraitEnabled() || resourceMap.GetIndicesLength() == 0)
				return;

			var state = pendingCrawlLookaheadSave;
			pendingCrawlLookaheadSave = null;
			if (!CrawlLookaheadSave.TryRestore(state, world.WorldTick, resourceMap.GetIndiceColumnCount(),
				resourceMap.GetIndiceRowCount(), resourceMap.GetIndiceSideLength(), Info.CrawlNoAdvanceParkTicks,
				CrawlGridCenter, out var itinerary, out var parks))
				return;

			crawlItinerary = itinerary;
			crawlRefineryParkedUntil.Clear();
			foreach (var p in parks)
				crawlRefineryParkedUntil.Add(p.Key, p.Value);

			crawlRefineryWait.Restore(state.WaitField, state.WaitSince);
			// The following normal replan must still revalidate all fields and observed reach.
		}

		// G_REF_2_PARK_ORPHAN_RCA_01 F1 (Fable PASS 88936e03): the ONE "field reached" step, shared by the hops <= 0 path (ChooseTarget) and the in-reach Placeable park
		// (CrawlLinkInReachParks): the refinery-wait park, then the reached release. crawl_goal_commit (Fable C1): only the reached field's commit ends here; a farther committed
		// goal stands (it is judged later). crawlRefineryParkedUntil is already in the saved crawl state, so this adds no saved field (Fable N2).
		void CrawlFieldReached(int field, int tick)
		{
			crawlRefineryParkedUntil[field] = tick + Math.Max(1, Info.CrawlNoAdvanceParkTicks);
			if (!CrawlGoalCommitOn || crawlCommitIndex == field)
			{
				RecordCrawlGoalReleased("reached");
				crawlCommitIndex = -1;
			}
		}

		bool CrawlRefineryWaitParked(int field) =>
			crawlRefineryParkedUntil.TryGetValue(field, out var until) && world.WorldTick < until;
		readonly List<(int Field, CPos Center)> nextBuildFields = [];
		IReadOnlyList<(int Field, CPos Center)> IBotExpansionTargetProvider.CrawlNextFields =>
			LawActive && Info.DriveBaseCrawl && CrawlFieldLookaheadOn ? nextBuildFields : Array.Empty<(int, CPos)>();

		int[] crawlItinerary = Array.Empty<int>();
		AblationLatch ablateCrawlFieldLookahead;
		bool CrawlFieldLookaheadOn => Info.CrawlFieldLookaheadEnabled && Info.DriveBaseCrawl && CrawlAdvanceOnlyOn
			&& !ablateCrawlFieldLookahead.Off(player, AblationIds.CrawlFieldLookahead);

		bool CrawlDestinationReserved(CPos center, IReadOnlyList<CPos> teamClaimCenters = null) =>
			TakenByMcvSite(center, mcvLeases.Centers(), Info.ClaimRadiusCells)
			|| TakenByMcvSite(center, expansionMcvSites.Values, Info.ClaimRadiusCells)
			|| (CrawlFieldLookaheadOn && TakenByMcvSite(center,
				teamClaimCenters ?? LiveExpansionClaimCenters(), Info.ClaimRadiusCells));

		// This read is independent of McvReservationCenters/ActiveMcvReservationCenters and crawl target selection.
		// It includes saved own/allied claims before an MCV actor or lease exists, but never recovery hints.
		CPos[] LiveExpansionClaimCenters()
		{
			if (!CrawlFieldLookaheadOn)
				return Array.Empty<CPos>();

			var now = world.WorldTick;
			var centers = new List<CPos>();
			foreach (var (key, claim) in ExpansionClaims.Claims)
			{
				var ownerIsSelfOrAlly = key.Owner == player || key.Owner.IsAlliedWith(player);
				// Filter ownership before actor lookup: enemy claim IDs must never be resolved through live actor state.
				if (!ownerIsSelfOrAlly || claim.Player != key.Owner)
					continue;

				Func<bool> actorIsLive = null;
				if (claim.ActorId is uint actorId)
					actorIsLive = () =>
					{
						var actor = world.GetActorById(actorId);
						return actor != null && !actor.IsDead && actor.IsInWorld && actor.Owner == key.Owner;
					};

				if (ExpansionClaimReservationPolicy.ShouldReserve(ownerIsSelfOrAlly, claimantMatchesOwner: true,
						claim.ActorId.HasValue, claim.Expires, now, actorIsLive))
					centers.Add(key.Site);
			}

			return centers.Distinct().ToArray();
		}

		bool IsShortCrawlField(CPos center, IReadOnlyList<CPos> yards) =>
			!CrawlBeyondCap(center, yards, CrawlFieldLookahead.ShortRange(
				CrawlMaxDistanceCells(), Info.ReachCells, Info.LinkStepCells, Info.McvMinHops));

		// Target can be a general opportunity when the itinerary is empty. Such a fallback must
		// not reserve a parked crawl destination against the long-MCV planner.
		bool CrawlLookaheadEligible(FieldScore field, IReadOnlyList<CPos> yards = null, IReadOnlyList<CPos> teamClaimCenters = null) =>
			!CrawlRefineryWaitParked(field.Index)
			&& !(crawlParkedUntil.TryGetValue(field.Index, out var crawlUntil) && world.WorldTick < crawlUntil)
			&& !(parkedUntil.TryGetValue(field.Index, out var fieldUntil) && world.WorldTick < fieldUntil)
			&& CrawlStartEligible(field, yards ??= CrawlAnchorCells(), teamClaimCenters);

		// CRAWL-REACH-02 slice A: the yard rule (IsShortCrawlField, measured from the yards) OR, with the row on, the start reach from the frontier (field.Hops is already measured from the
		// nearest own placement anchor). The cap test runs only when the row is on and the field is inside the learned hop window, so a row-off call costs exactly what it did.
		bool CrawlStartEligible(FieldScore field, IReadOnlyList<CPos> yards, IReadOnlyList<CPos> teamClaimCenters)
		{
			var rowOn = CrawlPlacementAnchorsOn;
			var startHops = rowOn ? CrawlStartHopsLearned : 0;
			var beyondCap = rowOn && field.Hops <= startHops && CrawlBeyondCap(field.Center, yards, CrawlMaxDistanceCells());
			return CrawlStartGate.Eligible(field.Hops, IsShortCrawlField(field.Center, yards),
				CrawlDestinationReserved(field.Center, teamClaimCenters) || AllyHomeKeepsFromCrawl(field.Index, field.Center),
				rowOn, startHops, beyondCap);
		}

		FieldScore? ChooseTarget(List<FieldScore> scores)
		{
			RestoreCrawlLookaheadWhenReady();
			var sticky = CrawlTargetStickyOn;
			var capped = CrawlAdvanceOnlyOn;
			if (!sticky && !capped)
			{
				crawlRefineryWait.Observe(-1, world.WorldTick, 0);
				crawlCommitIndex = -1;
				return scores.Count > 0 ? scores[0] : null;
			}

			if (sticky && CrawlStickyExpiryOn && crawlCommitIndex >= 0)
				ExpireStalledCrawl(scores);

			var yards = CrawlAnchorCells();
			if (CrawlFieldLookaheadOn)
			{
				// Use one current claim snapshot for this candidate-ranking pass; later spend checks take a fresh snapshot.
				var teamClaimCenters = LiveExpansionClaimCenters();
				SeedCrawlGoalContext(yards, teamClaimCenters);
				var crawlCandidates = scores.Where(f => CrawlLookaheadEligible(f, yards, teamClaimCenters)).ToArray();

				// crawl_team_goal_claim (D7): a field an ally's goal claim holds is not a candidate (my own committed goal stays; C7 judges it).
				crawlCandidates = WithoutAllyGoals(crawlCandidates);
				var itinerary = CrawlFieldLookahead.Replan(crawlCandidates, crawlItinerary, Info.ReachCells, Info.LinkStepCells);
				itinerary = CrawlWindowOrder(crawlCandidates, itinerary);
				var reached = itinerary.Length > 0 && itinerary[0].Hops <= 0 ? itinerary[0].Index : -1;
				var tick = world.WorldTick;
				// EXPAND-FIX-01 F7 (TEXP-STOP-01): a field already in reach ends the link toward it at once, without waiting for its refinery; the park below then redirects the crawl.
				var stopLink = CrawlLinkStopOn && reached >= 0;
				if (stopLink || crawlRefineryWait.Observe(reached, tick, Info.CrawlNoAdvanceParkTicks))
				{
					if (stopLink)
							RecordCrawlLinkStop(reached, tick);

						// Timeout is neither service nor a placement failure. Leave queued work alone.
					CrawlFieldReached(reached, tick);

					crawlRefineryWait.Observe(-1, tick, 0);
					itinerary = CrawlFieldLookahead.Replan(crawlCandidates.Where(f => f.Index != reached).ToArray(),
						crawlItinerary, Info.ReachCells, Info.LinkStepCells);
					itinerary = CrawlWindowOrder(crawlCandidates.Where(f => f.Index != reached).ToArray(), itinerary);
#if CAMEO_DEV_LOGGING
					var flight = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Flight;
					if (flight?.FlightEnabled == true)
						flight.FlightRefineryWaitPark(Array.IndexOf(world.Players, player), tick, reached);
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-REFINERY-WAIT parked field {reached} at tick {tick}");
#endif
				}

				crawlItinerary = itinerary.Select(f => f.Index).ToArray();
				nextBuildFields.Clear();
				foreach (var field in itinerary)
					if (field.Hops > 0)
						nextBuildFields.Add((field.Index, field.Center));

				// crawl_goal_commit: the committed goal stands until reached, unreachable, lost or beaten by the learned margin; the lookahead head is only its challenger.
				if (CrawlGoalCommitOn)
				{
					var committedGoal = KeepCommittedGoal(scores, yards, teamClaimCenters, itinerary, out var flapPick);
					if (committedGoal.HasValue)
						return committedGoal;

					// CRAWL-FIX-E X2 change 1 (crawl_goal_flap_guard): after a beaten release the challenger that won the judgement is the pick, not the itinerary head.
					if (flapPick.HasValue)
						return flapPick;
				}

				if (itinerary.Length > 0)
				{
					if (crawlCommitIndex != itinerary[0].Index)
						crawlCommitIndex = -1;
					return itinerary[0];
				}

				crawlCommitIndex = -1;
			}
			else
			{
				nextBuildFields.Clear();
				crawlItinerary = Array.Empty<int>();
				crawlRefineryWait.Observe(-1, world.WorldTick, 0);
			}

			var at = ChooseCrawlTarget(scores, sticky ? crawlCommitIndex : -1, capped ? CrawlMaxDistanceCells() : -1, yards, out var keep);
			if (!keep)
				crawlCommitIndex = -1;

			return at >= 0 ? scores[at] : null;
		}
		string wantedFrontDefence;
		CPos? frontDefenceCell;
		(object Owner, string Item)? frontDefenceClaim;
		readonly ExpansionRefineryDefence expansionRefineryDefence = new();
		readonly ExpansionDefenceClaim expansionDefenceClaim = new();
		readonly ExpansionDefenceRecovery expansionDefenceRecovery = new();
		AblationLatch ablateExpansionRefineryDefence;
		uint? expansionDefenceSelected;
		bool ExpansionRefineryDefenceOn => Info.ExpansionRefineryDefence && Info.UseCrawlSafety
			&& Info.DriveBaseCrawl && LawActive && !ablateExpansionRefineryDefence.Off(player, AblationIds.ExpansionRefineryDefence);
		string safetyRefusal;

		// REF-1 B2: the cheapest buildable provider of a due MCV's missing prerequisite (td_gdi: the repair
		// facility). REF-1 B3: the last refinery estimate seen, kept so a transiently unbuildable refinery no
		// longer silences Target, the anchor claim and RequestMcv.
		string wantedMcvPrerequisite;
		(ActorInfo Info, int Cost, int BuildTicks) lastRefineryEstimate;

		// REPAIR-B3 (lead ruling 2026-10-10): the park records the owner whose placement failed —
		// the cooldown binds that demand's re-reserve only; a foreign demand can bind the freed
		// anchor at once (a contested anchor recycles fast). Null owner = a provider-side park
		// (offer-streak, stuck-anchor) with no failing demand.
		readonly Dictionary<CPos, (int Until, object Owner)> anchorParkedUntil = new();

		// CONSOLIDATE-03 P8 (b), row mcv_lease_stall_release.
		AblationLatch ablateMcvLeaseStall;
		bool McvLeaseStallOn => Info.McvLeaseStallRelease && Info.FieldCoverage && !ablateMcvLeaseStall.Off(player, AblationIds.McvLeaseStallRelease);

		// CONSOLIDATE-03 P8 (a): the ONE record of "this MCV is heading for this field" (replaces the bare per-MCV site map).
		readonly McvLeaseBook mcvLeases = new();
#if CAMEO_DEV_LOGGING
		readonly McvLeaseStream mcvLeaseStream = new();
#endif

		// P8 (a), DEV only: the equivalence hash of the lease events (EX-LEASE-STREAM). kind 0 = grant, else a McvLeaseEnd.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void LeaseObserved(int kind, uint id, int field, CPos center)
		{
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				mcvLeaseStream.Observe(world.WorldTick, player.ClientIndex, kind, id, field, center);
#endif
		}

		List<CPos> ownBuildingCells = new();
		List<CPos> ownYardCells = new();

		// REPAIR-B3 (shared coverage, SPEC_2026-10-09): the route-verified coverage model. Directed-leg
		// witnesses are keyed by (dock cell, patch cell, locomotor, leg) and carry the topology version
		// that produced them; a changed blocker cell inside a probed route invalidates that witness while
		// unrelated ones survive the version bump. Per-anchor verdicts ride a persistent cursor — a
		// refresh resumes where the per-tick budget stopped instead of restarting at the first anchor,
		// so an exhausted budget cannot starve the tail of the anchor list.
		readonly Dictionary<(CPos Dock, CPos Patch, string Locomotor, bool Outbound), RefineryRouteWitness> routeWitnesses = new();
		readonly Dictionary<(CPos Dock, CPos Patch, string Locomotor, bool Outbound), List<CPos>> routeWitnessPaths = new();
		readonly Dictionary<CPos, int> anchorOfferStreaks = new();

		// REF-2 P1a (retained-refinery fallback, Sol disposition 5FB81294): one widened-site episode
		// per held (producer, item) pair — the queue keeps polling it while its completed refinery
		// waits for a legal cell. Entries are replaced when the item changes, evicted when idle for
		// eight epochs or beyond the bounded cap, and every poll is cell-budgeted — a scan is memoized
		// work, never a commitment. The resource layer resolves lazily for the dock check.
		const int MaxFallbackScans = 16;
		readonly Dictionary<(uint ProducerId, string Item), RefineryFallbackScan> fallbackScans = new();
		readonly Dictionary<(uint ProducerId, string Item), int> fallbackScanTicks = new();
		IResourceLayer resourceLayer;
		bool fallbackEventsWired;
		RefineryProbeBudget coverageBudget = new(0, 0, 0);
		byte[] anchorCoverageVerdict = Array.Empty<byte>();
		readonly Dictionary<(int Anchor, int Refinery), long> coverageRanks = new();

		// REPAIR-B3 (R2): how far each (anchor, refinery) pair has walked its field's ordered patch
		// cells — the window advances CoveragePatchCellSample cells per refresh and persists across
		// refreshes under the same model version, so "unserved" is only ever declared after the whole
		// candidate set was examined (budget- or window-deferred pairs stay UNKNOWN).
		readonly Dictionary<(int Anchor, int Refinery), (int Version, int Index)> patchProbeProgress = new();
		// P1 D2: keyed on the inputs PatchCells reads (anchor, field id, the field's cell list by reference), not on the model version: a blocker-only change leaves the ordering as it was.
		readonly Dictionary<int, (int FieldId, IReadOnlyCollection<CPos> Cells, CPos Anchor, CPos[] Ordered)> patchCellsCache = new();
		readonly HashSet<(int Anchor, int Refinery)> evaluatedSites = new();
		int coverageVersion;
		int coverageCursor;
		int coveragePendingAnchors;
		int coverageModelSignature;
		int coverageSweepScanned;
		int coverageFirstBudgetDeferred = -1;
		HashSet<CPos> coverageBlockerCells;
		List<(CPos[] Cells, BitSet<DockType>[] Types, bool[] Enabled)> lastRefineryDocks = new();
		(Locomotor Locomotor, BitSet<DockType> DockType, MobileInfo Mobile)[] harvesterSpecs;

		// BEV: the base centre the base builder publishes (the parent BevManagerBotModule used the same signal), and the
		// construction MCVs of every MCV module on this player (Info-level: fixed for the match, safe to cache).
		CPos? baseCenter;
		readonly HashSet<string> constructionMcvTypes;
		readonly HashSet<string> constructionYardTypes;
		readonly Dictionary<string, McvRole> mcvRoles = new();
		IBotRequestUnitProduction[] unitBuilders;
		IBotUtilityAxes[] utilityAxesProviders;
		IBotScaleTargets[] scaleTargetProviders;

		// RM-03 (row rm03_yard_ramp): the parsed ramp table (empty when off or malformed) and its latch.
		IReadOnlyList<YardRamp.Row> yardRampRows = Array.Empty<YardRamp.Row>();
		AblationLatch ablateYardRamp;
		bool YardRampOn => Info.UseRampedYardDemand && !IsTraitDisabled && !ablateYardRamp.Off(player, AblationIds.YardRamp);

		public ExpansionPlannerBotModule(Actor self, ExpansionPlannerBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			ResolveLoadTimeAblations();
			HookAssetIndex(info);
			HookRefineryTxn(info);
			HookRefineryFlush(info);

			// BOT-DECISION-LOG-01 WP3: queued until the host installs the decision sink (a no-op in release).
			decisionHub = world.WorldActor.TraitOrDefault<OpenRA.Mods.CA.Traits.CameoLogHub>();
			decisionHub?.RegisterDecisionSource(this, self.Owner);
			constructionMcvTypes = self.Info.TraitInfos<McvExpansionManagerBotModuleInfo>()
				.SelectMany(i => i.ConstructionMcvTypes).ToHashSet();
			constructionYardTypes = self.Info.TraitInfos<McvExpansionManagerBotModuleInfo>()
				.SelectMany(i => i.ConstructionYardTypes).ToHashSet();

			if (info.CrawlUnbuildableRefineryDoesNotBlock)
			{
				var configured = self.Info.TraitInfos<BaseBuilderBotModuleCAInfo>()
					.SelectMany(i => i.RefineryTypes).ToHashSet(StringComparer.Ordinal);
				crawlCensusRefineryCandidates = world.Map.Rules.Actors.Values
					.Where(a => a.HasTraitInfo<RefineryInfo>() || configured.Contains(a.Name))
					.OrderBy(a => a.Name, StringComparer.Ordinal).ToArray();
				crawlCensusRefineryNames = crawlCensusRefineryCandidates.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
				// Exact stock CacheProducibles seeds keys by BuildableInfo's selector
				// and may retain ConditionPrerequisite entries. Include the union
				// from every authored producer; do not cache tech eligibility.
				var authored = world.Map.Rules.Actors.Values;
				var retained = authored.SelectMany(a => a.TraitInfos<ConditionPrerequisiteInfo>())
					.Where(p => p.Actor != null && crawlCensusRefineryNames.Contains(p.Actor)).ToArray();
				crawlCensusRefineriesByQueueType = authored.SelectMany(a => a.TraitInfos<ProductionQueueInfo>())
					.Select(q => q.Type).Where(type => type != null).Distinct(StringComparer.Ordinal)
					.ToDictionary(type => type, type => CrawlCensusCandidatesForCategory(crawlCensusRefineryCandidates,
						type, retained.Where(p => p.Queue.Contains(type)).Select(p => p.Actor).ToHashSet(StringComparer.Ordinal)),
						StringComparer.Ordinal);
			}
		}

		void IBotPositionsUpdated.UpdatedBaseCenter(CPos newLocation) { baseCenter = newLocation; }

		void IBotPositionsUpdated.UpdatedDefenseCenter(CPos newLocation) { }

		/// <summary>BEV's rule, free of world state so it can be tested.</summary>
		public static McvRole ClassifyMcv(bool constructionMcv, bool deploysIntoRefinery) =>
			constructionMcv ? McvRole.Expansion : deploysIntoRefinery ? McvRole.FieldRefinery : McvRole.BaseBuilding;

		McvRole RoleOf(ActorInfo vehicle)
		{
			if (mcvRoles.TryGetValue(vehicle.Name, out var role))
				return role;

			var into = vehicle.TraitInfos<TransformsInfo>().FirstOrDefault()?.IntoActor;
			var intoInfo = into != null && world.Map.Rules.Actors.TryGetValue(into, out var ai) ? ai : null;
			role = ClassifyMcv(constructionMcvTypes.Contains(vehicle.Name), intoInfo?.HasTraitInfo<RefineryInfo>() ?? false);
			mcvRoles[vehicle.Name] = role;
			return role;
		}

		/// <summary>The best field of the last re-plan; null when there is none (EX-1 reads it).</summary>
		public FieldScore? Target { get; private set; }

		public IReadOnlyList<FieldScore> LastScores { get; private set; } = Array.Empty<FieldScore>();

		// Keep the planner's field, fog, parking and claim filters but not the short-link itinerary.
		IEnumerable<CPos> IBotExpansionTargetProvider.ForwardFields =>
			LastScores.Where(f => f.Hops > 0 && !CrawlRefineryWaitParked(f.Index) && !ResourceFieldServed(f.Index)).Select(f => f.Center);

		// False until the first replan of this planner instance has scored the fields (after a load the lease book is back before that: see LeaseSiteStepFor).
		bool scoresBuilt;

		/// <summary>Telemetry only (12.24 FE-0): the last field handed to an MCV as its site. Never read by a decision.</summary>
		public CPos? LastMcvSite { get; private set; }

		CPos? IBotExpansionTargetProvider.ExpansionTarget => IsTraitDisabled || !Info.DriveBaseCrawl ? null : Target?.Center;

		bool IBotExpansionTargetProvider.WantsRefineryAtExpansionTarget => !IsTraitDisabled && Info.DriveRefineries && wantsRefinery;

		int IBotExpansionTargetProvider.ExpansionTargetClaimRadius => Info.ClaimRadiusCells;

		CPos? IBotExpansionTargetProvider.RefineryClaimTarget => IsTraitDisabled || !Info.DriveRefineries ? null
			: LawActive ? anchorClaim : claimField?.Center;

		bool LawActive => !IsTraitDisabled && Info.FieldCoverage && Info.DriveRefineries && anchors.Count > 0;

		bool IBotExpansionTargetProvider.RefineryLawActive => LawActive;

		int IBotExpansionTargetProvider.RefineryAnchorCount => LawActive ? anchors.Count : 0;

		int IBotExpansionTargetProvider.UnservedAnchorsInReach => LawActive ? unservedInReach : 0;

		CPos? IBotExpansionTargetProvider.RefineryClaimFieldCenter => LawActive ? anchorClaimFieldCenter : null;

		// REF-1 (§12.24 v2): the claim surface — the queue takes a full claim (anchor, field, tier, resource cells),
		// commits the anchor when the placement order issues, and gates production on the claimable count.
		RefineryAnchorClaim? IBotExpansionTargetProvider.NextRefineryClaim(CPos? near)
		{
			return LawActive ? ComputeClaim(near) : null;
		}

		CPos? IBotExpansionTargetProvider.RefineryHandoffField(uint producerId)
		{
			var fieldId = yardRefineryHandoff.FieldFor(producerId);
			return LawActive && fieldId is int f && f >= 0 && f < fields.Count ? fields[f].Center : null;
		}

		bool IBotExpansionTargetProvider.RefineryClaimMatchesHandoff(uint producerId, RefineryAnchorClaim claim)
		{
			var fieldId = yardRefineryHandoff.FieldFor(producerId);
			var claimFieldId = ResourceFieldIdForClaim(claim);
			var matches = (!fieldId.HasValue || claimFieldId == fieldId.Value)
				&& !HandoffReservedAgainst(claimFieldId, producerId);
			if (matches && fieldId.HasValue)
				yardRefineryHandoff.ClaimAvailable(producerId);

			return matches;
		}

		// A bound field is kept from other yards' queues, never from a shared queue (independent of exp_ref_txn: the lock-out under the Single and Hybrid queue
		// types is a bug with the row off too). No producer given (uint.MaxValue) or an unknown one = reserved, as before.
		bool HandoffReservedAgainst(int fieldId, uint producerId)
		{
			if (!yardRefineryHandoff.ReservedForOtherYard(fieldId, producerId))
				return false;

			var producer = producerId == uint.MaxValue ? null : world.GetActorById(producerId);
			var isYard = producer == null || constructionYardTypes == null || constructionYardTypes.Contains(producer.Info.Name);
			return yardRefineryHandoff.ReservedAgainst(fieldId, producerId, isYard);
		}

		void IBotExpansionTargetProvider.RefineryHandoffPlacementFailed(uint producerId) =>
			yardRefineryHandoff.PlacementFailed(producerId, world.WorldTick);

		void IBotExpansionTargetProvider.RefineryHandoffPlacementCommitted(uint producerId) =>
			yardRefineryHandoff.PlacementCommitted(producerId);

		RefineryAnchorClaim? IBotExpansionTargetProvider.NextRefineryClaim(uint producerId, CPos? near)
		{
			var fieldId = yardRefineryHandoff.FieldFor(producerId);
			if (!LawActive)
				return null;

			if (!fieldId.HasValue)
				return ComputeClaim(near, -1, producerId);

			if (ResourceFieldServed(fieldId.Value))
			{
				yardRefineryHandoff.Retire(producerId);
				return ComputeClaim(near, -1, producerId);
			}

			if (ResourceFieldPending(fieldId.Value))
			{
				yardRefineryHandoff.PlacementCommitted(producerId);
				yardRefineryHandoff.ClaimAvailable(producerId);
				return null;
			}

			if (yardRefineryHandoff.PlacementRetriesExhausted(producerId, world.WorldTick,
				Math.Max(2, Info.RefineryClaimFailAttempts + 2), Info.RefineryClaimFailParkTicks))
			{
				yardRefineryHandoff.Retire(producerId);
				return ComputeClaim(near, -1, producerId);
			}

			var claim = ComputeClaim(near, fieldId.Value, producerId);
			if (claim.HasValue)
				yardRefineryHandoff.ClaimAvailable(producerId);
			else if (yardRefineryHandoff.UnserviceableFor(producerId, world.WorldTick,
				Math.Max(Info.ParkTicks, Info.RefineryClaimFailParkTicks)))
			{
				yardRefineryHandoff.Retire(producerId);
				return ComputeClaim(near, -1, producerId);
			}

			return claim;
		}

		void IBotExpansionTargetProvider.RefineryClaimCommitted(CPos anchor) => CommitRefineryClaim(anchor, anchor);

		void IBotExpansionTargetProvider.RefineryClaimCommitted(CPos anchor, CPos site) => CommitRefineryClaim(anchor, site);

		void CommitRefineryClaim(CPos anchor, CPos site)
		{
			if (!LawActive)
				return;

			var tick = world.WorldTick;
			var until = tick + Info.AnchorClaimPendingTicks;
			anchorPendingUntil[anchor] = until;
			anchorOfferStreaks.Remove(anchor);
			ZonePendingRecord(anchor);
			AnchorPendingObserved(anchor, until);
			RefineryPlacedObserved(anchor, site);
			RefineryFirstPlacedRow(anchor, site); // REFINERY-FIRST-01, DEV only
			RememberFrontRefinery(anchor, site, until);

			// ECON-A-FIX (R6): a commit is ground truth — the demand's hold (if any) promoted to the
			// pending commit; the demand releases its side when the binding unwinds anyway.
			anchorReservations.Clear(anchor);

			// REPAIR-B3 (SPEC §3): the placed refinery covers every anchor inside its serve radius —
			// mark the whole unserved/unresolved set pending atomically at commit so a second queue
			// cannot admit a duplicate refinery for a sibling while this one is still in flight. Each
			// member's pending clears exactly when the route oracle verifies it covered, or on the
			// pending expiry if the site's docks never reach it — a false mark self-heals.
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			for (var a = 0; a < anchors.Count && a < anchorCoverageVerdict.Length; a++)
			{
				if (anchors[a] == anchor
					|| anchorCoverageVerdict[a] == (byte)RefineryCoverageVerdict.Covered
					|| !RefineryCoverageOracle.WithinServeRadius(site, anchors[a], serve))
					continue;

				anchorPendingUntil[anchors[a]] = until;
				anchorOfferStreaks.Remove(anchors[a]);
				anchorReservations.Clear(anchors[a]);
				ZonePendingRecord(anchors[a]);
				AnchorPendingObserved(anchors[a], until);
			}
		}

		void IBotExpansionTargetProvider.RefineryClaimPlacementFailed(CPos anchor)
		{
			if (LawActive)
				ParkFailedClaim(anchor, world.WorldTick, "placement failed (queue signal)");
		}

		void IBotExpansionTargetProvider.RefineryClaimPlacementFailed(CPos anchor, object owner)
		{
			if (LawActive)
				ParkFailedClaim(anchor, world.WorldTick, "placement failed (queue signal)", owner);
		}

		RefineryFallbackOutcome IBotExpansionTargetProvider.PollRefineryFallbackSite(Actor producer, string item,
			bool distanceToBaseIsImportant, out CPos? site)
		{
			return PollFallback(producer, item, distanceToBaseIsImportant, -1, true, out site);
		}

		/// <summary>
		/// REF-2 P1a widened poll, shared by the queue's READY path (<paramref name="cellBudget"/> &lt; 0: the
		/// per-sweep Info budget, as before) and REFSCAN O-3 (an explicit budget charged to the search visit).
		/// <paramref name="terminalSweep"/> = the caller's deadline phase (REFSCAN). V08F item 9 (Opus 11-25, Sol FIX_STATIC): it no longer
		/// gates the terminal sweep bound - every terminal-tier poll gets it (see below).
		/// </summary>
		RefineryFallbackOutcome PollFallback(Actor producer, string item, bool distanceToBaseIsImportant, int cellBudget,
			bool terminalSweep, out CPos? site)
		{
			site = null;
			if (!LawActive || producer == null || producer.IsDead || !producer.IsInWorld)
				return RefineryFallbackOutcome.NoUniverse;

			if (!world.Map.Rules.Actors.TryGetValue(item, out var actorInfo)
				|| actorInfo.TraitInfoOrDefault<BuildingInfo>() is not { } bi)
				return RefineryFallbackOutcome.NoUniverse;

			var now = world.WorldTick;
			var key = (producer.ActorID, item);
			if (!fallbackScans.TryGetValue(key, out var scan))
			{
				WireFallbackEvents();
				fallbackScans[key] = scan = new RefineryFallbackScan(Info.RefineryFallbackRelistEpochTicks) { ForceStartTick = now };
			}

			fallbackScanTicks[key] = now;
			PruneFallbackScans(now);

			// Terminal-tier polls must afford one complete same-tick coherence sweep on top of
			// the ordinary enumeration budget — the atom count scales with actors and rank
			// cells, so the terminal budget is sized to cover it (all work stays charged; an
			// undersized terminal budget would stall the pass into a hold).
			// V08F item 9: the bound is added on EVERY terminal-tier poll. Gated on terminalSweep (the REFSCAN deadline phase only), a
			// REFSCAN O-3 poll (<= ChunkUnits 16) could never finish the one-poll sweep of a live map, so the terminal tier - the only
			// tier that hands out a relaxed (fallback-spacing) site since ff244ccb - never advanced outside the deadline phase.
			var budget = cellBudget < 0 ? Info.RefineryFallbackScanCellBudget : cellBudget;
			var terminal = scan.Tier >= Info.RefineryFallbackTierMaxDist;
			if (terminal)
				budget += FallbackSweepBound();

			// STALL-FIX-01 (CI, Info.RefineryFallbackForceAfterTicks > 0): a scan deferred this long is forced
			// to completion in this one poll (the world is frozen inside it, so the sweep and drain cannot
			// drift); every other branch below, and the cancel rule, are unchanged. Off: ForceDue is false.
#if CAMEO_DEV_LOGGING
			var pollStart = terminal ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
#endif
			RefineryFallbackScan.Verdict verdict;
			if (scan.ForceDue(Info.RefineryFallbackForceAfterTicks, now))
			{
				verdict = scan.PollForced(Info.RefineryFallbackTierMaxDist, now,
					() => FallbackSnapshot(actorInfo, bi, producer, distanceToBaseIsImportant), out site);

#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				{
					var forced = RefineryFallbackScan.ForcedLine(player.ClientIndex, item, producer.ActorID,
						now - scan.ForceStartTick, Info.RefineryFallbackForceAfterTicks, scan.ForcedPolls, verdict, site,
						baseCenter ?? (producer.OccupiesSpace != null ? producer.Location : default), scan.LastPollWork, scan.Epochs, scan.ExhaustedChain, scan.ExhaustedConfirmed, now);
					Log.Write("debug", forced);
					OpenRA.Mods.CA.AIUtils.BotDebug(forced);
				}
#endif
			}
			else
				verdict = scan.Poll(budget, now,
					() => FallbackSnapshot(actorInfo, bi, producer, distanceToBaseIsImportant), out site);
#if CAMEO_DEV_LOGGING
			// V08F item 9 perf tag: a full sweep per terminal poll may spike; only terminal polls of 5 ms or more are written (the spike rule).
			if (terminal)
			{
				var pollMs = (System.Diagnostics.Stopwatch.GetTimestamp() - pollStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
				if (pollMs >= 5.0)
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"refinery_fallback_terminal_poll player={player.ClientIndex} item={item} producer={producer.ActorID} " +
							$"tick={now} ms={pollMs:F2} budget={budget} work={scan.LastPollWork} deadline={terminalSweep} verdict={verdict}");
			}
#endif

			switch (verdict)
			{
				case RefineryFallbackScan.Verdict.Site:
					// Episode resolved — drop the scan so a re-queued twin starts a fresh ladder.
					fallbackScans.Remove(key);
					fallbackScanTicks.Remove(key);
					return RefineryFallbackOutcome.Site;

				// BF5B8247(c): the certificate rides the scan — keep it live so
				// RefineryFallbackCertificateCurrent can re-verify the stamped atoms and the
				// dirty epoch at cancel time. The verdict replays inside its epoch.
				case RefineryFallbackScan.Verdict.Exhausted:
					return RefineryFallbackOutcome.Exhausted;

				// 6722A484: no other verdict may authorize a cancellation — a bounded drain,
				// an empty provider domain (NoUniverse) and a no-provider terminal pass all
				// hold, never Exhausted. Bounded drains advance the ladder and re-pass
				// immediately; a drained terminal pass waits out its epoch and re-lists.
				default:
					if (!scan.TerminalTier)
						scan.AdvanceTier();
					return RefineryFallbackOutcome.Deferred;
			}
		}

		bool IBotExpansionTargetProvider.RefineryFallbackCertificateCurrent(Actor producer, string item)
		{
			return producer != null
				&& fallbackScans.TryGetValue((producer.ActorID, item), out var scan)
				&& scan.CancelCertificateCurrent(RefineryLearn.RequireTwoVerdicts(RefLearnArmed, RefinerySiteSearchLogic.CancelRequiresTwoVerdicts(
					Info.RefineryCancelRequiresTwoVerdicts, Info.RefineryFallbackForceAfterTicks)));
		}

		void IBotExpansionTargetProvider.RefinerySiteCommitted(CPos site)
		{
			if (!LawActive)
				return;

			// REF-2 P1a: the widened commit is site-only — pending-cover exactly the anchors this
			// site's serve radius reaches (CommitRefineryClaim's coverage loop), atomically. No
			// offered anchor exists: nothing extra is pending-marked, streak-cleared or released.
			RefineryPlacedObserved(null, site);
			var until = world.WorldTick + Info.AnchorClaimPendingTicks;
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			for (var a = 0; a < anchors.Count && a < anchorCoverageVerdict.Length; a++)
			{
				if (anchorCoverageVerdict[a] == (byte)RefineryCoverageVerdict.Covered
					|| !RefineryCoverageOracle.WithinServeRadius(site, anchors[a], serve))
					continue;

				anchorPendingUntil[anchors[a]] = until;
				anchorOfferStreaks.Remove(anchors[a]);
				anchorReservations.Clear(anchors[a]);
				ZonePendingRecord(anchors[a]);
				AnchorPendingObserved(anchors[a], until);
			}
		}

		// REF-2 P1a (amended, coherent-current certificate BF5B8247(c)/6722A484): the frozen
		// per-pass inputs — enumeration factories, not materialized data, so every
		// preparation step pages under the sweep budget. The provider source yields one
		// entry per scanned GBA actor (null on filter-out); bounded tiers enumerate
		// provider Chebyshev squares while the terminal tier's domain is the whole map
		// unconditionally. The coherence source supplies the exact same-tick atom
		// sequence — every non-evented legality input, compared pairwise against rules'
		// own instances, never hashed (6722A484).
		RefineryFallbackScan.Snapshot FallbackSnapshot(ActorInfo actorInfo, BuildingInfo bi, Actor producer, bool distanceToBaseIsImportant)
		{
			var rba = actorInfo.TraitInfoOrDefault<RequiresBuildableAreaInfo>();

			// AMEND-C domain audit (the sole caller is the law-refinery branch; it forwards the
			// same flag the queue computes — always true today, but the domain rule is stated
			// for all cases): the legal domain is the whole map whenever the legality chain
			// cannot reject on base distance — the flag is false, the item has no RBA (the
			// engine's IsCloseEnoughToBase early-returns true, its RequiresBaseProvider check
			// never runs), or the player's DeveloperMode.BuildAnywhere is on (the same
			// early-return at Building.cs:233). Provider squares are complete only when the
			// check can actually fail (flag true, rba present, no BuildAnywhere): a legal
			// cell needs just ONE footprint tile within rba.Adjacent of a provider-covered
			// cell (Building.cs:267-273, Chebyshev by default; the IsCircular branch is
			// covered too since |d|∞ ≤ |d|₂), so |cell - provider|∞ is bounded by
			// extent + Adjacent + footprintExtent — the declared Chebyshev square.
			var buildAnywhere = player.PlayerActor.Trait<DeveloperMode>().BuildAnywhere;
			var wholeMap = !distanceToBaseIsImportant || rba == null || buildAnywhere;

			var mapBuildRadius = world.WorldActor.TraitOrDefault<MapBuildRadius>();
			var allyBuild = mapBuildRadius != null && mapBuildRadius.AllyBuildRadiusEnabled;
			var fpExtent = FootprintExtent(bi);
			var valuable = resourceMap?.Info.ValuableResourceTypes;
			var layer = FallbackResourceLayer();

			// Every dock counts (nexus/hatchery/assimilator carry several DockHost traits); no
			// DockHost falls back to the zero offset — the identical rule LawRefineryPlacement uses.
			var dockOffsets = actorInfo.TraitInfos<DockHostInfo>().Select(d => d.DockOffset).DefaultIfEmpty(WVec.Zero).ToList();

			// The declared read radius: how far from a topLeft its legality can consult a
			// changed cell — the footprint itself, the provider window IsCloseEnoughToBase
			// searches (a footprint tile within rba.Adjacent of a covered actor's cell —
			// the window is measured from the topLeft, not the provider's centre), and the
			// dock probes' reach (footprint tile plus dock offset). Slack covers bib cells
			// past the declared footprint.
			var dockReach = dockOffsets.Max(o => (int)(o.Length / 1024) + 1);
			var readRadius = fpExtent + Math.Max(rba?.Adjacent ?? 0, dockReach) + 2;

			// The footprint as relative offsets — the gap metric measures tile-to-resource
			// Chebyshev distance over every tile (80646D1B), never the raw top-left.
			var footprint = bi.Tiles(CPos.Zero).Select(t => new CVec(t.X, t.Y)).ToList();
			return new RefineryFallbackScan.Snapshot(
				() => FallbackProviderSource(producer, wholeMap ? null : rba, fpExtent, allyBuild),
				FallbackRankCellSource,
				() => world.Map.AllCells.GetEnumerator(),
				FallbackTierBound,
				footprint,
				() => FallbackCoherenceAtoms(distanceToBaseIsImportant),
				() => FallbackCoherenceAtoms(distanceToBaseIsImportant),
				FallbackMapIndex,
				FallbackIndexCell,
				readRadius,
				cell => world.Map.Contains(cell),
				topLeft => FallbackLegal(actorInfo, bi, producer, distanceToBaseIsImportant, dockOffsets, valuable, layer, topLeft, true),
				topLeft => FallbackLegal(actorInfo, bi, producer, distanceToBaseIsImportant, dockOffsets, valuable, layer, topLeft, false));
		}

		/// <summary>
		/// REF-2 P1a (maintainer relaxation ladder 2026-10-16, gap metric 80646D1B): tier t
		/// admits candidates whose nearest declared resource cell sits within t+1 cells of
		/// the footprint (Chebyshev gap) while t &lt;
		/// <see cref="ExpansionPlannerBotModuleInfo.RefineryFallbackTierMaxDist"/>; at the max
		/// tier the constraint is fully removed — the terminal tier, the whole-map domain,
		/// the only tier that may certify exhaustion.
		/// </summary>
		int FallbackTierBound(int tier)
		{
			return tier >= Info.RefineryFallbackTierMaxDist ? int.MaxValue : tier + 1;
		}

		/// <summary>
		/// BF5B8247(c)/6722A484: the exact coherence atom sequence — scalar flag set and
		/// coverage version first, the anchor/field list identities, then every actor's
		/// ownership/alliance/in-world base atom plus per-trait atoms for the legality-relevant
		/// traits (conditional buildable-area types by rules-set reference, composite
		/// BaseProvider.Ready, conditional Replaceable), then the rank cells in declared
		/// order. Pairwise comparison detects any drift with no collision surface; the same
		/// sequence is recomputed live for <c>RefineryFallbackCertificateCurrent</c>.
		/// </summary>
		IEnumerator<RefineryFallbackScan.CoherenceAtom> FallbackCoherenceAtoms(bool distanceToBaseIsImportant)
		{
			var mapBuildRadius = world.WorldActor.TraitOrDefault<MapBuildRadius>();
			var devMode = player.PlayerActor.Trait<DeveloperMode>();
			var scalars = (distanceToBaseIsImportant ? 1 : 0)
				| (devMode.BuildAnywhere ? 2 : 0)
				| (mapBuildRadius != null && mapBuildRadius.BuildRadiusEnabled ? 4 : 0)
				| (mapBuildRadius != null && mapBuildRadius.AllyBuildRadiusEnabled ? 8 : 0)
				| (devMode.FastBuild ? 16 : 0);
			yield return new RefineryFallbackScan.CoherenceAtom(0, 0, scalars, coverageVersion, null);
			yield return new RefineryFallbackScan.CoherenceAtom(6, 0, 0, 0, anchors);
			yield return new RefineryFallbackScan.CoherenceAtom(7, 0, 0, 0, fields);

			foreach (var a in world.Actors)
			{
				yield return new RefineryFallbackScan.CoherenceAtom(
					1, a.ActorID, (a.Owner.ClientIndex << 8) | (int)a.Owner.RelationshipWith(player),
					(a.IsInWorld ? 1 : 0) | (a.IsDead ? 2 : 0), null);

				// ALLOC-GC-01 batch 1: an actor whose info has no such trait has no such trait instance (each trait is created only by its own info), so the
				// lookup would yield nothing; the info test costs no allocation, the lookup costs 72 bytes. The atom sequence is unchanged.
				var t = 0;
				if (a.Info.HasTraitInfo<GivesBuildableAreaInfo>())
					foreach (var gba in a.TraitsImplementing<GivesBuildableArea>())
						yield return new RefineryFallbackScan.CoherenceAtom(
							2, a.ActorID, t++, gba.IsTraitDisabled ? 1 : 0, gba.AreaTypes);

				t = 0;
				if (a.Info.HasTraitInfo<BaseProviderInfo>())
					foreach (var bp in a.TraitsImplementing<BaseProvider>())
						yield return new RefineryFallbackScan.CoherenceAtom(
							3, a.ActorID, t++, bp.Ready() ? 1 : 0, null);

				t = 0;
				if (a.Info.HasTraitInfo<ReplaceableInfo>())
					foreach (var rep in a.TraitsImplementing<Replaceable>())
						yield return new RefineryFallbackScan.CoherenceAtom(
							4, a.ActorID, t++, rep.IsTraitDisabled ? 1 : 0, rep.Info.Types);
			}

			// Rank atoms: the declared rank set's exact content, in FallbackRankCellSource order.
			var a2 = anchors;
			foreach (var c in a2)
				yield return new RefineryFallbackScan.CoherenceAtom(5, 0, c.X, c.Y, null);

			var f = fields;
			if (f != null)
				foreach (var field in f)
					foreach (var c in field.Cells)
						yield return new RefineryFallbackScan.CoherenceAtom(5, 0, c.X, c.Y, null);
		}

		// The whole-map stream (Map.AllCells) yields cells in row-major MPos order, so a
		// cell's index is monotone over the enumeration — the frontier marks exactly the
		// already-evaluated prefix that an evented change can dirty.
		int FallbackMapIndex(CPos cell)
		{
			var uv = cell.ToMPos(world.Map);
			var w = world.Map.MapSize.Width;
			var h = world.Map.MapSize.Height;
			return uv.U < 0 || uv.V < 0 || uv.U >= w || uv.V >= h ? -1 : uv.V * w + uv.U;
		}

		CPos FallbackIndexCell(int index)
		{
			var w = world.Map.MapSize.Width;
			return new MPos(index % w, index / w).ToCPos(world.Map);
		}

		// An upper bound on one coherence sweep's atom count — scalar/header atoms, one base
		// atom plus up to three trait atoms per actor, one atom per rank cell — so terminal
		// polls can always complete a same-tick sweep before touching the domain.
		// V08F item 9 note (Sol PASS_STATIC b5eb7012): the bound assumes at most 7 trait atoms per actor (GivesBuildableArea +
		// BaseProvider + Replaceable) beyond its base atom, plus the 64 margin; no invariant enforces that for arbitrary rulesets.
		// An actor type with more of those traits shrinks the margin, and past it the terminal tier starves again (seen as
		// refinery_fallback_terminal_poll rows whose work equals the budget). Raise the per-actor factor here if a ruleset needs it.
		int FallbackSweepBound()
		{
			var atoms = 3 + anchors.Count;
			if (fields != null)
				foreach (var f in fields)
					atoms += f.Cells.Count;

			return atoms + world.Actors.Count() * 8 + 64;
		}

		// AAEA45F7 coverage wiring: every evented legality input feeds the scans' dirty
		// channel — occupancy through the ActorMap influence layer (IOccupySpace changes,
		// mobile moves included), resource cells through the resource layer, and terrain
		// overrides through CustomTerrain.CellEntryChanged (BuildableTerrainLayer writes the
		// indexer, which fires it — SmudgeLayer/Locomotor subscribe the same way).
		void WireFallbackEvents()
		{
			if (fallbackEventsWired)
				return;

			fallbackEventsWired = true;
			world.ActorMap.CellUpdated += FallbackDirtyCell;
			world.Map.CustomTerrain.CellEntryChanged += FallbackDirtyCell;
			var fallbackLayer = FallbackResourceLayer();
			if (fallbackLayer != null)
				fallbackLayer.CellChanged += FallbackResourceDirty;

			// A belief-only change (a cell newly seen differs from what the team remembered) raises no live CellChanged: the believed-ore channel marks the same cell dirty.
			if (Info.FogResourceSites && FogResourceViewSeam() is { } beliefSeam)
				beliefSeam.ResourceBeliefChanged += FallbackDirtyCell;
		}

		// Slice 8b follow-up: the fallback scan's resource layer, wrapped once so its reads follow the team's ore belief while row fog_resource_sites is armed (the live layer otherwise).
		IResourceLayer FallbackResourceLayer()
		{
			if (resourceLayer == null)
			{
				var live = world.WorldActor.TraitOrDefault<IResourceLayer>();
				resourceLayer = live != null && Info.FogResourceSites ? new FogResourceLayer(live, player, () => FogResourceSitesOn) : live;
			}

			return resourceLayer;
		}

		void FallbackDirtyCell(CPos cell)
		{
			foreach (var scan in fallbackScans.Values)
				scan.MarkDirtyCell(cell);
		}

		void FallbackResourceDirty(CPos cell, string resourceType) => FallbackDirtyCell(cell);

		/// <summary>
		/// REF-2 P1a: the declared reach-domain providers, streamed one actor per step — own
		/// (and allied when AllyBuildRadius) in-world actors whose GivesBuildableArea union
		/// overlaps the item's required area types, mirroring BuildingInfo.AnyGivesBuildableArea
		/// verbatim (an empty AreaTypes gives nothing; a disabled trait reads empty). A disk's
		/// Chebyshev reach covers every cell whose footprint could stand adjacent to one of
		/// the provider's covered cells. Null entries mark rejected actors so the scan charges
		/// one bounded step per scanned actor. Enumeration order is the trait map's ActorID
		/// order — deterministic across clients; global ordering lives in the pick phase. A
		/// null <paramref name="rba"/> suppresses enumeration entirely (whole-map domain).
		/// </summary>
		IEnumerator<RefineryFallbackScan.Provider?> FallbackProviderSource(Actor producer, RequiresBuildableAreaInfo rba, int fpExtent, bool allyBuild)
		{
			if (rba == null)
				yield break;

			foreach (var a in world.ActorsHavingTrait<GivesBuildableArea>())
			{
				RefineryFallbackScan.Provider? p = null;
				if (a.IsInWorld
					&& (a.Owner == player || (allyBuild && a.Owner.RelationshipWith(player) == PlayerRelationship.Ally))
					&& rba.AreaTypes.Overlaps(a.TraitsImplementing<GivesBuildableArea>()
						.Where(gba => !gba.Info.OnlyAllowPlacementFromSelf || a == producer)
						.SelectMany(gba => gba.AreaTypes)))
					p = new RefineryFallbackScan.Provider(a.Location, ProviderCellExtent(a) + rba.Adjacent + fpExtent, a.ActorID);

				yield return p;
			}
		}

		/// <summary>
		/// REF-2 P1a: the full engine-legality predicate — identical to LawRefineryPlacement's
		/// chain: CanPlaceBuilding, IsCloseEnoughToBase under the same distance flag, then the
		/// ∃-dock rule — a cell fails only when EVERY dock offset is blocked; one clear dock
		/// suffices. (AMEND-B: the first revision required all docks clear, which silently
		/// narrowed the declared domain on multi-DockHost items.)
		/// </summary>
		bool FallbackLegal(ActorInfo actorInfo, BuildingInfo bi, Actor producer, bool distanceToBaseIsImportant,
			IReadOnlyList<WVec> dockOffsets, IReadOnlySet<string> valuable, IResourceLayer layer, CPos topLeft, bool exhaustionProof)
		{
			// REF-DEMAND-01: a site returned must be at the full spacing (SpacingAllowed), but the exhaustion proof counts a fallback-spacing
			// site (5 to 10 cells from a friendly refinery) as legal, so a held refinery is never cancelled while only those remain.
			// REFSCAN sec 3.1: the one shared implementation (same chain, same order, same ∃-dock rule).
			return BaseBuilderQueueEvalCA.RefinerySiteLegal(world, player, layer, actorInfo, bi, producer,
					distanceToBaseIsImportant, dockOffsets, valuable, topLeft)
				&& (!RefDemandArmed || (exhaustionProof ? SpacingTierAt(topLeft) != RefineryDemand.SpacingRefused : SpacingTierAt(topLeft) == RefineryDemand.SpacingAllowed));
		}

		/// <summary>
		/// REF-2 P1a: the declared rank cells — every anchor plus the field model's resource
		/// cells (a spreaderless field's center is still a resource point), streamed one per
		/// step and deduped scan-side. The member lists are captured by reference and are only
		/// ever replaced wholesale — never mutated in place — so a held enumeration sees a
		/// frozen snapshot.
		/// </summary>
		IEnumerator<CPos> FallbackRankCellSource()
		{
			var a = anchors;
			foreach (var c in a)
				yield return c;

			var f = fields;
			if (f != null)
				foreach (var field in f)
					foreach (var c in field.Cells)
						yield return c;
		}

		static int FootprintExtent(BuildingInfo bi)
		{
			var extent = 1;
			foreach (var t in bi.Tiles(CPos.Zero))
				extent = Math.Max(extent, Math.Max(Math.Abs(t.X), Math.Abs(t.Y)) + 1);
			return extent;
		}

		static int ProviderCellExtent(Actor a)
		{
			// The cells the provider covers: its occupied cells, unioned with its full building
			// tile set (the influence cells incl. bib) so the reach superset cannot miss a legal cell.
			var extent = 1;
			foreach (var ios in a.TraitsImplementing<IOccupySpace>())
				foreach (var (cell, _) in ios.OccupiedCells())
					extent = Math.Max(extent, Math.Max(Math.Abs(cell.X - a.Location.X), Math.Abs(cell.Y - a.Location.Y)) + 1);

			if (a.Info.TraitInfoOrDefault<BuildingInfo>() is { } abi)
				foreach (var t in abi.Tiles(a.Location))
					extent = Math.Max(extent, Math.Max(Math.Abs(t.X - a.Location.X), Math.Abs(t.Y - a.Location.Y)) + 1);

			return extent;
		}

		void PruneFallbackScans(int now)
		{
			var staleAfter = Info.RefineryFallbackRelistEpochTicks * 8;
			foreach (var key in fallbackScanTicks.Where(kv => now - kv.Value > staleAfter).Select(kv => kv.Key).ToList())
			{
				fallbackScanTicks.Remove(key);
				fallbackScans.Remove(key);
			}

			if (fallbackScans.Count <= MaxFallbackScans)
				return;

			// AMEND-D: explicit ordinal item comparison — the tuple member comparison routes
			// through culture-sensitive string ordering, which can diverge across clients.
			foreach (var key in fallbackScanTicks
				.OrderBy(kv => kv.Value)
				.ThenBy(kv => kv.Key.ProducerId)
				.ThenBy(kv => kv.Key.Item, StringComparer.Ordinal)
				.Take(fallbackScans.Count - MaxFallbackScans)
				.Select(kv => kv.Key)
				.ToList())
			{
				fallbackScanTicks.Remove(key);
				fallbackScans.Remove(key);
			}
		}

		// ECON-A-FIX (R6): the claim surface's three states, evaluated uniformly for the claim order and
		// the reservation probes — blocked: off the market right now; committed: the field counts as
		// covered (a pending commit or a live reservation); taken: ground truth owns it (served, parked
		// or pending-committed) — a reservation cannot attach to or survive a taken anchor.
		bool AnchorBlockedForClaims(int i, int tick)
		{
			var anchor = anchors[i];
			return (anchorParkedUntil.TryGetValue(anchor, out var park) && tick < park.Until)
				|| (anchorPendingUntil.TryGetValue(anchor, out var pend) && tick < pend)
				|| AllyHomeBlocks(i, tick)
				|| anchorReservations.LiveAt(anchor, tick)
				|| FieldGateBlocks(i, tick);
		}

		// REF-FIELD-02 (row rf_field_gate): the anchor's field is at its refinery cap, or locked after a lost refinery. One block shared by
		// every claim path (the anchor update, ComputeClaim and the future-tiles claim), so the claimable count and the placement agree.
		bool FieldGateBlocks(int i, int tick)
		{
			if (!RefineryFieldGateOn || i >= anchorFieldIds.Length || lastRefineryCells.Count == 0)
				return false;

			if (fieldGateTick != tick || !ReferenceEquals(fieldGateCells, lastRefineryCells))
				FieldGateRefresh(tick);

			var field = anchorFieldIds[i];
			return RefineryFieldGateCA.Blocks(true, lastRefineryCells.Count,
				RefineryFieldGateCA.Capped(fieldGateRefineries.GetValueOrDefault(field), RefDemandZones ? ZoneCapAt(field) + EcoFloorLift() : Info.RefineryFieldCap),
				fieldGateLocked.GetValueOrDefault(field));
		}

		void FieldGateRefresh(int tick)
		{
			fieldGateTick = tick;
			fieldGateCells = lastRefineryCells;
			fieldGateRefineries.Clear();
			fieldGateLocked.Clear();
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			var fieldsOf = fieldGateFieldsOf;
			foreach (var r in lastRefineryCells)
			{
				fieldsOf.Clear();
				for (var a = 0; a < anchors.Count && a < anchorFieldIds.Length; a++)
					if (RefineryCoverageOracle.WithinServeRadius(r, anchors[a], serve))
						fieldsOf.Add(anchorFieldIds[a]);

				foreach (var f in fieldsOf)
					fieldGateRefineries[f] = fieldGateRefineries.GetValueOrDefault(f) + 1;
			}

			// A pending commit is a refinery on its way: it counts toward its field's cap until it lands (then it is a standing one).
			for (var a = 0; a < anchors.Count && a < anchorFieldIds.Length; a++)
				if (anchorPendingUntil.TryGetValue(anchors[a], out var pend) && tick < pend)
					fieldGateRefineries[anchorFieldIds[a]] = fieldGateRefineries.GetValueOrDefault(anchorFieldIds[a]) + 1;

			foreach (var kv in fieldGateLossTick)
			{
				if (!RefineryFieldGateCA.Locked(tick, kv.Value, fieldGateThreatTick.GetValueOrDefault(kv.Key, -1), Info.RefineryLostLockTicks,
						Info.RefineryLostQuietTicks, Info.RefineryLostMemoryTicks))
					continue;

				for (var a = 0; a < anchors.Count && a < anchorFieldIds.Length; a++)
					if (RefineryCoverageOracle.WithinServeRadius(kv.Key, anchors[a], serve))
						fieldGateLocked[anchorFieldIds[a]] = true;
			}
		}

		// REF-FIELD-02: a refinery cell seen last update and gone now is a loss; a remembered loss whose surroundings hold a visible enemy combat
		// actor is threatened now (fog-honest: only actors this player can see). Forgotten losses are dropped.
		void FieldGateTrackLosses(List<CPos> refineryCells, int tick)
		{
			if (!RefineryFieldGateOn)
				return;

			foreach (var c in fieldGateSeenRefineries)
				if (!refineryCells.Contains(c))
					fieldGateLossTick[c] = tick;

			var appeared = RebuildLostOn && fieldGateLossTick.Count > 0 ? refineryCells.Where(c => !fieldGateSeenRefineries.Contains(c)).ToList() : null;
			fieldGateSeenRefineries.Clear();
			foreach (var c in refineryCells)
				fieldGateSeenRefineries.Add(c);

			if (appeared != null && appeared.Count > 0)
			{
				var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
				foreach (var c in ReplacedLosses(fieldGateLossTick, appeared, tick, (r, lost) => RefineryCoverageOracle.WithinServeRadius(r, lost, serve)))
				{
					fieldGateLossTick.Remove(c);
					fieldGateThreatTick.Remove(c);
				}
			}

			var radius = WDist.FromCells(Info.RefineryLostThreatRadiusCells);
			foreach (var c in fieldGateLossTick.Keys.ToList())
			{
				if (tick - fieldGateLossTick[c] > Info.RefineryLostMemoryTicks)
				{
					fieldGateLossTick.Remove(c);
					fieldGateThreatTick.Remove(c);
					continue;
				}

				if (world.FindActorsInCircle(world.Map.CenterOfCell(c), radius).Any(a => !a.IsDead && a.Owner != null
						&& !SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor)
						&& a.Owner.RelationshipWith(player) == PlayerRelationship.Enemy && a.Info.HasTraitInfo<AttackBaseInfo>() && a.CanBeViewedByPlayer(player)))
					fieldGateThreatTick[c] = tick;
			}
		}

		/// <summary>
		/// ref_rebuild_lost: the lost cells whose loss is replaced: a refinery in <paramref name="appeared"/> (cells that were not standing at the previous update)
		/// within serve range of the lost cell, the loss recorded BEFORE <paramref name="now"/> (a refinery that vanishes and another that shows up in the same update is not a replacement).
		/// Pure, for the tests.
		/// </summary>
		public static List<CPos> ReplacedLosses(IReadOnlyDictionary<CPos, int> lossTicks, IReadOnlyCollection<CPos> appeared, int now, Func<CPos, CPos, bool> within)
		{
			var replaced = new List<CPos>();
			foreach (var kv in lossTicks)
				if (kv.Value < now && appeared.Any(r => within(r, kv.Key)))
					replaced.Add(kv.Key);

			return replaced;
		}

		bool AnchorCommittedForClaims(int i, int tick)
		{
			var anchor = anchors[i];
			return (anchorPendingUntil.TryGetValue(anchor, out var pend) && tick < pend)
				|| anchorReservations.LiveAt(anchor, tick);
		}

		bool AnchorTaken(CPos anchor, int tick)
		{
			var i = anchors.IndexOf(anchor);
			return (i >= 0 && (RefLearnArmed ? RefineryDemand.Covers(DemandVerdict(i)) : lastAssigned[i] >= 0))
				|| (anchorParkedUntil.TryGetValue(anchor, out var park) && tick < park.Until)
				|| (anchorPendingUntil.TryGetValue(anchor, out var pend) && tick < pend);
		}

		// REPAIR-B3 (lead ruling 2026-10-10): the reservation-channel taken probe — the fail
		// cooldown binds only the owner that failed, so a freed contested anchor re-binds to a
		// foreign demand immediately while the parked demand's own re-reserve waits it out.
		// Null-owner parks stay GLOBAL (VP rereview 560a413): the offer-channel churn bounds —
		// uncommitted-offer streaks and ParkTicks — carry no owner and must refuse every
		// demand's reservation exactly as the pre-scoping AnchorTaken did. The offer channel
		// itself stays globally parked (AnchorTaken above), which is what bounds the re-offer
		// churn.
		bool AnchorTakenForOwner(CPos anchor, int tick, object owner)
		{
			var i = anchors.IndexOf(anchor);
			return (i >= 0 && (RefLearnArmed ? RefineryDemand.Covers(DemandVerdict(i)) : lastAssigned[i] >= 0))
				|| (anchorPendingUntil.TryGetValue(anchor, out var pend) && tick < pend)
				|| (anchorParkedUntil.TryGetValue(anchor, out var park) && tick < park.Until
					&& (park.Owner == null || ReferenceEquals(park.Owner, owner)));
		}

		// Park-agnostic "taken" for the reservation sweep: a hold on a foreign-parked anchor is
		// still valid (it can activate for its owner during the cooldown), so only ground truth —
		// served or pending-committed — retires a live hold.
		bool AnchorServedOrPending(CPos anchor, int tick)
		{
			var i = anchors.IndexOf(anchor);
			return (i >= 0 && (RefLearnArmed ? RefineryDemand.Covers(DemandVerdict(i)) : lastAssigned[i] >= 0))
				|| (anchorPendingUntil.TryGetValue(anchor, out var pend) && tick < pend);
		}

		// ECON-A-FIX (R6): the demand's own claim — ranked from the outpost with its future yard
		// footprint counting as part of the frontier, so an expansion beyond today's buildable reach
		// still reserves its anchor (the reach-only quota must not gate the field the yard opens).
		RefineryAnchorClaim? IBotExpansionTargetProvider.DemandRefineryClaim(CPos near, IReadOnlyCollection<CPos> futureProviderTiles)
		{
			if (!LawActive)
				return null;

			var tick = world.WorldTick;
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			var tiles = futureProviderTiles == null || futureProviderTiles.Count == 0
				? lastBuildingTiles
				: lastBuildingTiles.Concat(futureProviderTiles).ToList();
			var order = ClaimOrder(anchors, anchorFieldIds, fieldCellsById, lastRefineryCells, tiles,
				serve, Info.ReachCells,
				i => AnchorBlockedForClaims(i, tick),
				i => AnchorCommittedForClaims(i, tick),
				near, out _, out _, out var tiers, out _, out _,
				RouteRank, CoverageUnknown, DemandOverride); // G-REF-2: no flush filter here, the outpost's future yard opens the field
			FieldOrderApply(order, tiers, tiles, near, lastRefineryCells.Count > 0, tick); // FIELD-ORDER-VALUE-01
			if (order.Count == 0)
				return null;

			var best = order[0];
			var fieldId = anchorFieldIds[best];
			var center = ClaimFieldCenter(fieldId, anchors[best]);
			return new RefineryAnchorClaim(anchors[best], center, fieldId, tiers[best], fieldCellsById[fieldId]);
		}

		bool IBotExpansionTargetProvider.TryReserveRefineryAnchor(CPos anchor, object owner, int untilTick)
		{
			var tick = world.WorldTick;
			return LawActive && anchorReservations.TryReserve(anchor, owner, tick, untilTick, a => AnchorTakenForOwner(a, tick, owner));
		}

		bool IBotExpansionTargetProvider.RefineryAnchorReserved(CPos anchor, object owner) =>
			LawActive && anchorReservations.LiveFor(anchor, owner, world.WorldTick)
				&& !AnchorTakenForOwner(anchor, world.WorldTick, owner);

		void IBotExpansionTargetProvider.ReleaseRefineryAnchor(CPos anchor, object owner) =>
			anchorReservations.Release(anchor, owner);

		// REPAIR-B3: the atomic set surface — a queued refinery's covered anchors bind as one
		// transaction (SPEC §3), so two parallel building queues can never split the set and each
		// admit a duplicate for a different half.
		bool IBotExpansionTargetProvider.TryReserveRefineryAnchors(CPos site, IReadOnlyCollection<CPos> set, object owner, int untilTick, int modelVersion)
		{
			var tick = world.WorldTick;
			if (!LawActive || (modelVersion >= 0 && modelVersion != coverageVersion))
				return false;

			// The table refreshes an existing owner's hold without consulting its taken probe.
			// Revalidate the provider park/pending/served state on renewal as well as admission.
			if (set.Any(a => AnchorTakenForOwner(a, tick, owner)))
				return false;

			var ok = anchorReservations.TryReserveAll(set, owner, tick, untilTick, a => AnchorTakenForOwner(a, tick, owner));
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): REPAIR-B3 reserve {set.Count} anchors for site {site} v{modelVersion}: {(ok ? "committed" : "refused")} at tick {tick}");
#endif
			return ok;
		}

		int IBotExpansionTargetProvider.RefineryCoverageModelVersion => LawActive ? coverageVersion : -1;

		int IBotExpansionTargetProvider.ReleaseRefineryAnchors(IReadOnlyCollection<CPos> set, object owner) =>
			anchorReservations.ReleaseAll(set, owner);

		int IBotExpansionTargetProvider.ReleaseRefineryAnchors(object owner) =>
			anchorReservations.ReleaseAllForOwner(owner);

		bool IBotExpansionTargetProvider.RefineryAnchorsReserved(IReadOnlyCollection<CPos> set, object owner)
		{
			var tick = world.WorldTick;
			return LawActive && anchorReservations.LiveSetFor(set, owner, tick) && !set.Any(a => AnchorTakenForOwner(a, tick, owner));
		}

		int IBotExpansionTargetProvider.RefineryCoveragePendingAnchors => LawActive ? coveragePendingAnchors : 0;

		IReadOnlyList<CPos> IBotExpansionTargetProvider.RefineryClaimCoveredAnchors(CPos anchor)
		{
			if (!LawActive)
				return Array.Empty<CPos>();

			var tick = world.WorldTick;
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			var set = new List<CPos>();
			for (var a = 0; a < anchors.Count; a++)
			{
				if ((a < anchorCoverageVerdict.Length && anchorCoverageVerdict[a] == (byte)RefineryCoverageVerdict.Covered)
					|| AnchorTaken(anchors[a], tick)
					|| !RefineryCoverageOracle.WithinServeRadius(anchor, anchors[a], serve))
					continue;

				set.Add(anchors[a]);
			}

			return set;
		}

		int IBotExpansionTargetProvider.UnclaimedAnchorsInReach => LawActive ? unclaimedAnchorsInReach : 0;

		// G-REF-1: the kept claim order read against the holds of this tick. An index at or past anchors.Count (the anchors were rebuilt after the last claim update) counts as blocked.
		// Allocation-free; the only cost is one FieldGateRefresh per tick when the field gate is on and nobody refreshed it yet (the same cached refresh every claim probe shares).
		int IBotExpansionTargetProvider.UnclaimedAnchorsInReachLive => LawActive ? UnclaimedLive(world.WorldTick) : 0;

		int UnclaimedLive(int tick)
		{
			var live = 0;
			for (var k = 0; k < keptClaimOrder.Count; k++)
			{
				var i = keptClaimOrder[k];
				if (i < anchors.Count && !AnchorBlockedForClaims(i, tick))
					live++;
			}

			return live;
		}

		// REF-1 B1/B2/B4 (§12.24 v2): the planner's crawl-supply want, the refined edge aim, the due MCV's
		// missing prerequisite, and the expansion-nudge metric — published only while the law runs, so classic
		// and switch-off see the interface defaults (unchanged behaviour).
		string IBotExpansionTargetProvider.WantedLinkBuilding =>
			LawActive && Info.DriveBaseCrawl ? wantedLinkBuilding : null;

		CPos? IBotExpansionTargetProvider.CrawlTargetEdge =>
			LawActive && Info.DriveBaseCrawl ? crawlTargetEdge : null;

		CPos? IBotExpansionTargetProvider.CrawlCommittedGoal =>
			LawActive && Info.DriveBaseCrawl && Target is FieldScore goal && goal.Index == crawlCommitIndex ? goal.Center : null;

		bool IBotExpansionTargetProvider.CrawlColonyOnly => LawActive && Info.DriveBaseCrawl && colonyQueues;

		// TF-1: the frontier anchor a bounded placement searches around (its own building cell nearest
		// the aim) and the queue's atomic admission gate — the first queue through claims the pending
		// link, a second queue in the same window is refused. Both ride the interface defaults
		// (null / admit) under classic and the switch-off path.
		CPos? IBotExpansionTargetProvider.CrawlFrontierAnchor =>
			LawActive && Info.DriveBaseCrawl && Info.BoundCrawlLinkSupply ? crawlFrontierAnchor : null;

		bool IBotExpansionTargetProvider.CrawlAdvanceOnly => CrawlAdvanceOnlyOn;

		bool IBotExpansionTargetProvider.CrawlAdvanceSearch => CrawlAdvanceSearchOn;

		bool IBotExpansionTargetProvider.CrawlAllyAnchor => CrawlAllyAnchorOn;

		// the liveness bound of the candidate search is the park knob itself: a search that only keeps blocked cells for this long ends in the park it would give a proven exhaustion (at least 1 tick: 0 would read "no bound")
		int IBotExpansionTargetProvider.CrawlSearchBoundTicks => CrawlAdvanceSearchOn ? Math.Max(1, Info.CrawlNoAdvanceParkTicks) : 0;

		void IBotExpansionTargetProvider.CrawlLinkNoAdvance()
		{
			if (!CrawlAdvanceOnlyOn || Target == null)
				return;

			crawlParkedUntil[Target.Value.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;
			NoteCrawlParkWhy(Target.Value.Index, CrawlGoalHold.BlockedNoForward);
			WithdrawCrawlPower();
			wantedLinkBuilding = null;
			RecordCrawlRefusal("no_forward_cell", Target);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-ADVANCE parked target field {Target.Value.Index} at {Target.Value.Center} for {Info.CrawlNoAdvanceParkTicks} ticks: the link found no forward cell, at tick {world.WorldTick}");
#endif
		}

		bool IBotExpansionTargetProvider.TryClaimCrawlLink(object owner, string item, int cost)
		{
			var currentCrawlIntent = LawActive && Info.DriveBaseCrawl && item == wantedLinkBuilding;
			var targetEligible = currentCrawlIntent && CrawlFieldLookaheadOn
				&& Target is FieldScore current && (CrawlLookaheadEligible(current) || CrawlGoalAdmits(current, true));
			if (!CrawlClaimAdmissionPolicy.Allows(currentCrawlIntent, CrawlFieldLookaheadOn,
					Target is FieldScore, targetEligible))
				return RefusedByOwnQueue(currentCrawlIntent);

			var mandatoryAdmission = wantWasMandatory;
			// A bypassed want is valid only while its admission basis still holds.
			if (currentCrawlIntent && crawlWantBypassedRefineryGate)
			{
				if (!CrawlAdvanceOnlyOn || !Info.CrawlUnbuildableRefineryDoesNotBlock)
					return RefusedByOwnQueue(currentCrawlIntent);

				if (!world.Map.Rules.Actors.TryGetValue(item, out var admittedInfo))
					return RefusedByOwnQueue(currentCrawlIntent);

				mandatoryAdmission = CrawlBypassMandatoryPower(
					player.PlayerActor.TraitOrDefault<PowerManager>()?.ExcessPower < 0,
					HasPositiveDefaultPower(admittedInfo));
				if (!CrawlBypassAdmissionAllowed(wantWasMandatory, mandatoryAdmission, HasRefineryWorkOrOption))
					return RefusedByOwnQueue(currentCrawlIntent);
			}

			// CRAWL FULL COMMIT S3 (row crawl_admission_each_link, D5): the admission of this plan is already used by an ordered link. Not an own-queue hold and not a budget
			// refusal: no clock flag changes, and the next plan that publishes the want opens a new admission.
			if (currentCrawlIntent && CrawlAdmissionSpent(mandatoryAdmission))
				return RefusedBySpentAdmission();

			if (!currentCrawlIntent || !Info.BoundCrawlLinkSupply)
			{
				if (currentCrawlIntent)
					TagCrawlClaim(owner, item); // review note N2: the order that follows is the crawl link's

				return AcceptedByOwnQueue(currentCrawlIntent);
			}

			// The TF-1 allowance refusing the link is a BUDGET refusal (the stall clock runs, crawlRefusalRunsClock); it is not the own queue holding.
			var allowanceAccepts = crawlAllowance.TryClaim(owner, item, cost, mandatoryAdmission,
				Info.OptionalLinkCostAllowance, Info.OptionalLinkCountAllowance);
			if (!allowanceAccepts)
				crawlRefusalRunsClock = true;
			else
				TagCrawlClaim(owner, item); // review note N2

			return allowanceAccepts ? AcceptedByOwnQueue(true) : false;
		}

		// CRAWL-SAFETY (S3): the front-defence want, its aim cell (the frontier anchor) and the same
		// single-in-flight admission the crawl link uses — the first queue through claims it, a second
		// queue in the same window is refused. All ride the interface defaults (null / admit) under
		// classic and switch-off.
		string IBotExpansionTargetProvider.WantedFrontDefence =>
			LawActive && Info.DriveBaseCrawl && Info.UseCrawlSafety
				&& (frontObjective == null || FrontObjectiveLive(frontObjective.Value)) ? wantedFrontDefence : null;

		CPos? IBotExpansionTargetProvider.FrontDefenceCell =>
			LawActive && Info.DriveBaseCrawl && Info.UseCrawlSafety
				&& (frontObjective == null || FrontObjectiveLive(frontObjective.Value)) ? frontDefenceCell : null;

		bool IBotExpansionTargetProvider.TryClaimFrontDefence(object owner, string item, int cost)
		{
			if (item != wantedFrontDefence)
				return true;

			if (frontDefenceClaim is { } claim)
				return !expansionDefenceClaim.Active && ReferenceEquals(claim.Owner, owner);

			if (expansionDefenceSelected is uint refineryId && frontDefenceCell is CPos cell)
			{
				var queue = ExpansionDefenceQueueVerdict(item);
				if (!queue.MayStart || !expansionDefenceClaim.Begin(refineryId, cell, item, false))
					return false;
				if (queue.Recovery)
					expansionDefenceRecovery.StartedRecovery(item);
			}
			frontDefenceClaim = (owner, item);
			if (coverOuterFirst && baseCenter is CPos home && frontObjective is FrontSite picked && picked.Cell != home)
				lastPaidCoverLane = CoverLane(home, picked.Cell);
			paidFrontObjective = frontObjective;
			return true;
		}

		ExpansionDefenceRecovery.Verdict ExpansionDefenceQueueVerdict(string item)
		{
			var work = CAAIUtils.FindAllQueuesIncludingDisabled(player)
				.SelectMany(queue => queue.AllQueued().Where(i => i.Item == item)
					.Select(i => new ExpansionDefenceRecovery.Work(i, queue.Enabled, i.Done, i.RemainingTime,
						i.RemainingCost, i.ResourcesPaid, i.Paused))).ToArray();
			var grace = (int)Math.Min(int.MaxValue, Math.Max(1L, (long)Info.ReplanTicks * 2));
			return expansionDefenceRecovery.Observe(item, work, world.WorldTick, grace,
				identity => identity is ProductionItem prior && !prior.Queue.Actor.IsDead && !prior.Queue.Actor.Disposed
					&& prior.Queue.AllQueued().Any(i => ReferenceEquals(i, prior)));
		}

		// CRAWL-SAFETY (S3): the escort request for the squad manager and the scout-interest cell for
		// the scout module — re-published each re-plan while the front needs them, masked off-law like
		// the other provider surfaces (a lapsed law must not leave a stale front guarded or scouted).
		IReadOnlyList<BotProtectionRequest> IBotProtectionRequestProvider.ProtectionRequests
		{
			get
			{
				IReadOnlyList<BotProtectionRequest> crawl = LawActive && Info.DriveBaseCrawl && Info.UseCrawlSafety
					? protectionRequests : Array.Empty<BotProtectionRequest>();
				return YardSiteSelectionOn ? YardProtectionRequests(crawl) : crawl;
			}
		}

		IReadOnlyList<CPos> IBotScoutInterestProvider.ScoutInterestCells =>
			LawActive && Info.DriveBaseCrawl && (Info.UseCrawlSafety || CrawlGoalScoutOn) ? scoutInterestCells : Array.Empty<CPos>();

		string IBotExpansionTargetProvider.WantedMcvPrerequisite =>
			LawActive && Info.DriveMcvRequests ? wantedMcvPrerequisite : null;

		int IBotExpansionTargetProvider.UnservedAnchorsBeyondReach => LawActive ? unservedBeyondReach : 0;

		// REF-1: the field model for the telemetry (same assembly, record-only reads) — the provider's model so the
		// logged field ids are exactly the ones the law claimed with. Null until the first re-plan builds it.
		internal IReadOnlyList<RefineryField> ComponentFields => fields;
		internal IReadOnlyList<CPos> AnchorCells => anchors;
		internal IReadOnlyList<int> AnchorFieldIds => anchorFieldIds;
		internal IReadOnlyList<IReadOnlyCollection<CPos>> FieldCellsById => fieldCellsById;
		internal int SpreaderAnchorCount => spreaderAnchorCount;

		/// <summary>
		/// TC-3 (§12.18): the claim that wants a bodyguard — the current target field while its
		/// evaluated threat is non-trivial. Threat is the remembered-enemy sum the region threat
		/// providers publish at the field's centre (the same term Safety() folds into the score),
		/// so "contested" is the fog-honest memory, not a live peek. An uncontested target needs
		/// no escort and no target publishes nothing — null, never a behaviour change.
		/// </summary>
		WPos? IBotExpansionAssistProvider.ExpansionAssistTarget
		{
			get
			{
				if (IsTraitDisabled || !(Target is FieldScore target) || target.Threat <= 0)
					return null;

				return world.Map.CenterOfCell(target.Center);
			}
		}

		/// <summary>EX-2: a field counts as ours when an own refinery stands within the claim radius of its resource centre.</summary>
		public static bool Claimed(CPos center, IEnumerable<CPos> refineries, int claimRadiusCells)
		{
			return refineries.Any(r => (r - center).LengthSquared <= claimRadiusCells * claimRadiusCells);
		}

		bool ResourceFieldServed(int resourceFieldId)
		{
			for (var i = 0; i < anchors.Count && i < anchorFieldIds.Length; i++)
				if (ResourceFieldIdForAnchor(i) == resourceFieldId
					&& (RefLearnArmed ? RefineryDemand.Covers(DemandVerdict(i)) : i < lastAssigned.Length && lastAssigned[i] >= 0))
					return true;

			return false;
		}

		/// <summary>
		/// EX-2 loop guard: while we want a refinery at `field`, every refinery we gain without the field turning ours is a
		/// missed claim. Returns the updated state and whether the field must now be parked.
		/// </summary>
		public static ((int Field, int Refineries) Wanting, int Attempts, bool Park) TrackClaim(
			(int Field, int Refineries) wanting, int field, int refineries, int attempts, int maxAttempts)
		{
			if (wanting.Field != field)
				return ((field, refineries), attempts, false);

			if (refineries > wanting.Refineries)
				attempts += refineries - wanting.Refineries;

			return ((field, refineries), attempts, attempts >= maxAttempts);
		}

		protected override void TraitEnabled(Actor self)
		{
			this.self = self;
			pathFinder = self.World.WorldActor.TraitOrDefault<IPathFinder>();
			resourceMap = self.TraitsImplementing<ResourceMapBotModule>().FirstOrDefault(t => t.IsTraitEnabled());
			resources = self.TraitOrDefault<PlayerResources>();
			threatProviders = self.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			baseBuilders = self.TraitsImplementing<BaseBuilderBotModuleCA>().ToArray();
			unitBuilders = self.TraitsImplementing<IBotRequestUnitProduction>().ToArray();
			utilityAxesProviders = self.TraitsImplementing<IBotUtilityAxes>().ToArray();
			scaleTargetProviders = self.TraitsImplementing<IBotScaleTargets>().ToArray();
			if (Info.UseRampedYardDemand)
			{
				yardRampRows = YardRamp.Parse(Info.YardRampRows, out var rampError);
#if CAMEO_DEV_LOGGING
				if (rampError != null)
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({self.Owner.ClientIndex}): RM-03 YardRampRows rejected at entry '{rampError}': ramp floor 0");
#endif
			}
		}

		/// <summary>
		/// §12.13: score = V x S / (T + tau), S = 1 / (1 + threat / max(guard, 1)),
		/// T = cost / income + hops x link build time + refinery build time. Pure, for the tests.
		/// </summary>
		public static double Score(int value, int threat, int guard, int costCredits, double incomePerTick,
			int hops, int linkBuildTicks, int refineryBuildTicks, int tauTicks, out int paybackTicks)
		{
			// No income yet: every credit costs a tick, so fields still rank by cost, distance and value.
			var costTicks = incomePerTick > 0 ? costCredits / incomePerTick : costCredits;
			paybackTicks = (int)Math.Min(int.MaxValue, costTicks + (long)hops * linkBuildTicks + refineryBuildTicks);
			var safety = Safety(threat, guard);
			return value * safety / (paybackTicks + Math.Max(tauTicks, 1));
		}

		public static double Safety(int threat, int guard) => 1.0 / (1.0 + threat / (double)Math.Max(guard, 1));

		/// <summary>
		/// EX-3: the MCV site among the far fields (at least `minHops` links away): value x safety / (distance from the
		/// MCV + tau). Nearer fields are the building line's job (EX-1/EX-2). Null when no far field is free.
		/// </summary>
		public static FieldScore? McvSite(IEnumerable<FieldScore> fields, CPos mcv, int minHops, int tauCells,
			Func<FieldScore, bool> eligible = null, Func<FieldScore, double> weight = null)
		{
			FieldScore? best = null;
			var bestScore = double.MinValue;
			foreach (var f in fields)
			{
				if (f.Hops < minHops || (eligible != null && !eligible(f)))
					continue;

				var score = f.Value * f.Safety / ((f.Center - mcv).Length + Math.Max(tauCells, 1));

				// FE-1: separation x spread (null = master behaviour, bit-identical).
				if (weight != null)
					score *= weight(f);

				if (score > bestScore)
				{
					bestScore = score;
					best = f;
				}
			}

			return best;
		}

		/// <summary>Pure long-MCV gate shared by site demand and destination selection.</summary>
		public static bool McvLongSiteEligible(FieldScore field, int minHops, bool shortCrawl, bool activeCrawlTarget, bool parked, bool reserved) =>
			McvLongSiteEligible(field.Hops, minHops, shortCrawl, activeCrawlTarget, parked, reserved);

		/// <summary>The same gate on a given hops value (EXPAND-FIX-01 F1 feeds the hops measured from the own and the allied yards).</summary>
		public static bool McvLongSiteEligible(int hops, int minHops, bool shortCrawl, bool activeCrawlTarget, bool parked, bool reserved) =>
			hops >= minHops && !shortCrawl && !activeCrawlTarget && !parked && !reserved;

		FieldScore? ActiveCrawlField()
		{
			if (!Info.DriveBaseCrawl || Target is not FieldScore crawl)
				return null;

			if (CrawlFieldLookaheadOn && !CrawlLookaheadEligible(crawl))
			{
				// crawl_goal_commit: a committed goal inside the crawl cap is the active crawl even outside the start hop window, so the MCV planner leaves it alone.
				if (!CrawlGoalAdmits(crawl))
					return null;
			}

			if (CrawlAdvanceOnlyOn && !(CrawlTargetStickyOn && crawlCommitIndex == crawl.Index)
				&& CrawlBeyondCap(crawl.Center, CrawlAnchorCells(), CrawlMaxDistanceCells()))
				return null;

			return crawl;
		}

		bool ActiveCrawlDestination(CPos center) => ActiveCrawlDestination(center, ActiveCrawlField());

		bool ActiveCrawlDestination(CPos center, FieldScore? activeCrawl) =>
			activeCrawl is FieldScore crawl && (crawl.Center == center
				|| (crawl.Center - center).LengthSquared <= (long)Info.ClaimRadiusCells * Info.ClaimRadiusCells);

		bool LongMcvCenterEligible(CPos center)
		{
			// EXPAND-FIX-01: the anchors are the own yards plus the visible allied ones with F1 on; the allied yards and refineries exclude with F2 on. Both rows off = the own yards, as before.
			var x = ExpandContext();
			IReadOnlyList<CPos> anchors = x?.Anchors ?? ownYardCells;
			// P0 (anchors.Min on an empty list): a context cached before ownYardCells was replaced can still hold the old, empty list. No anchor = no site that counts as far from one.
			if (ownYardCells.Count == 0 || anchors.Count == 0 || IsShortCrawlField(center, anchors) || ActiveCrawlDestination(center))
				return false;

			if (x is { AllyExclusion: true } && ExpandFixPolicy.AllyExcluded(center, x.AllyYards, x.AllyRefineries, x.ReservationRadius, Info.ClaimRadiusCells) && RecordFieldAllyExcluded(center))
				return false;

			var distance = ExpandFixPolicy.NearestDistance(center, anchors);
			if (distance < 0)
				return false;

			return Hops(distance, Info.ReachCells, Info.LinkStepCells) >= Info.McvMinHops;
		}

		CPos[] ActiveMcvReservationCenters(uint? exceptMcvId = null)
		{
			var centers = new List<CPos>();
			foreach (var id in mcvLeases.Ids())
				if (id != exceptMcvId && mcvLeases.TryGet(id, out var lease))
					centers.Add(lease.Center);

			foreach (var (id, center) in expansionMcvSites)
				if (id != exceptMcvId)
					centers.Add(center);

			// EXPAND-FIX-01 F2/F3: what the allies hold (their registry claims) and the MCVs standing around, read by every site check that uses this list: the field gate, the team-expansion proposal and the replacement.
			if (McvAllyExclusionOn)
			{
				centers.AddRange(AlliedReservationCenters());
				AddPhysicalMcvCenters(centers, exceptMcvId);
			}

			return centers.ToArray();
		}

		bool ActiveMcvSiteReserved(CPos center, uint? exceptMcvId = null) =>
			TakenByMcvSite(center, ActiveMcvReservationCenters(exceptMcvId), McvReservationRadius());

		bool LongMcvSiteAvailable(CPos center) => LongMcvCenterEligible(center) && !ActiveMcvSiteReserved(center);

		CPos[] McvReservationCenters(uint? exceptMcvId = null)
		{
			var centers = new List<CPos>(ActiveMcvReservationCenters(exceptMcvId));

			if (ExpansionClaimOn)
			{
				var ownTeamSite = exceptMcvId.HasValue && expansionMcvSites.TryGetValue(exceptMcvId.Value, out var ownSite)
					? ownSite : (CPos?)null;
				foreach (var (key, claim) in ExpansionClaims.Claims)
				{
					if (!(key.Owner == player || key.Owner.IsAlliedWith(player)) || (ownTeamSite.HasValue && key.Site == ownTeamSite.Value))
						continue;

					// EXPAND-FIX-01 F3 (found closing R_EXPAND_FIX_05 finding 2): the claim published for THIS MCV's own lease is not a competitor of this MCV; without this line the lease-validity check above would release every
					// lease whose claim sits on its own site the next time the MCV is asked for a site (a restored lease at its first scored call, a live one at every later call).
					if (!ExpandFixPolicy.ClaimReservesAgainst(claim.ActorId, exceptMcvId))
						continue;

					centers.Add(key.Site);
				}
			}

			return centers.ToArray();
		}

		bool LongMcvFieldEligible(FieldScore field, uint? exceptMcvId = null) =>
			LongMcvFieldEligible(field, McvReservationCenters(exceptMcvId), ActiveCrawlField());

		bool LongMcvFieldEligible(FieldScore field, CPos[] reservationCenters, FieldScore? activeCrawl) =>
			LongMcvFieldEligible(field, reservationCenters, activeCrawl, ExpandContext());

		bool LongMcvFieldEligible(FieldScore field, CPos[] reservationCenters, FieldScore? activeCrawl, McvExpandContext x)
		{
			var parked = parkedUntil.TryGetValue(field.Index, out var until) && world.WorldTick < until;

			// EXPAND-FIX-01: a null context (both rows off) reads exactly what the gate always read: ClaimRadiusCells around the reserved sites, the own yards, the field's own hops.
			var reserved = TakenByMcvSite(field.Center, reservationCenters, x?.ReservationRadius ?? Info.ClaimRadiusCells);
			var allyExcluded = x is { AllyExclusion: true } && !reserved
				&& ExpandFixPolicy.AllyExcluded(field.Center, x.AllyYards, x.AllyRefineries, x.ReservationRadius, Info.ClaimRadiusCells);
			var hops = x is { AllyAccess: true }
				? ExpandFixPolicy.AccessHops(field.Hops, ExpandFixPolicy.NearestDistance(field.Center, x.AllyYards), Info.ReachCells, Info.LinkStepCells)
				: field.Hops;
			var result = McvLongSiteEligible(hops, Info.McvMinHops, IsShortCrawlField(field.Center, x?.Anchors ?? ownYardCells),
				ActiveCrawlDestination(field.Center, activeCrawl), parked, reserved || allyExcluded);
#if CAMEO_DEV_LOGGING
			if (x != null)
			{
				// The gate's verdict with both rows off, for the log: only a change made by EXPAND-FIX is written.
				var legacy = McvLongSiteEligible(field, Info.McvMinHops, IsShortCrawlField(field.Center, ownYardCells),
					ActiveCrawlDestination(field.Center, activeCrawl), parked, TakenByMcvSite(field.Center, reservationCenters, Info.ClaimRadiusCells));
				if (legacy && !result)
					ExpandFixFieldLog(field, allyExcluded ? "F2 ally_exclusion" : reserved ? "F2 reservation_radius" : "F1 ally_access",
						$"no longer an MCV target (hops {field.Hops} -> {hops}, radius {x.ReservationRadius}, allied yards {x.AllyYards.Count}, allied refineries {x.AllyRefineries.Count})");
				else if (!legacy && result)
					ExpandFixFieldLog(field, "F1 ally_access_opens", $"now an MCV target (hops {field.Hops} -> {hops})");
			}
#endif

			// MCV-FAR-FIELD-01: a free field the hop floor or the yard band above refused is an MCV field after all when the crawl does not take it, so no field is left without an owner.
			if (!result && McvFarFieldOn && !parked && !reserved && !allyExcluded && !ActiveCrawlDestination(field.Center, activeCrawl))
				return McvFarField.Opens(field.Hops, McvFieldNextToAllyYard(field.Center, x), McvFieldSideOf(field));

			return result;
		}

		// Both callers consume this sequence synchronously (Any or Count). Capture once
		// per enumeration, never across ticks, requests or final MCV handoffs.
		IEnumerable<FieldScore> FreeLongMcvFields()
		{
			CPos[] reservationCenters = null;
			FieldScore? activeCrawl = null;

			// MCV-FAR-FIELD-01: the near fields count only when no other field is free, so no MCV is bought for a field the base crawls to while a far one is open.
			var farFirst = McvFarFieldFirst();
			List<FieldScore> near = null;
			var far = false;
			foreach (var field in LastScores)
			{
				if (reservationCenters == null)
				{
					reservationCenters = McvReservationCenters();
					activeCrawl = ActiveCrawlField();
				}

				if (LongMcvFieldEligible(field, reservationCenters, activeCrawl))
				{
					if (farFirst && McvFieldSideOf(field) != McvFieldSide.Far)
					{
						(near ??= new List<FieldScore>()).Add(field);
						continue;
					}

					far = true;
					yield return field;
				}
			}

			if (!far && near != null)
				foreach (var field in near)
					yield return field;
		}

		bool IBotMcvExpansionOpportunityProvider.HasLongMcvOpportunity()
		{
			if (IsTraitDisabled || !Info.DriveMcvSite)
				return false;

			if (ExpansionClaimOn && expansionPending.Count > 0)
				return expansionPending.Any(p => PendingReservationUsable(ExpansionClaims, p));

			return FreeLongMcvFields().Any();
		}

		// ---- FE-1 (§12.24): pure helpers, free of world state so they can be tested ----

		/// <summary>
		/// FE-1: the anchors - every resource spreader (deduplicated, input order), then the centre of every field with no
		/// spreader within `spreaderRadiusCells` of it. One refinery per anchor.
		/// </summary>
		public static List<CPos> BuildAnchors(IEnumerable<CPos> spreaders, IEnumerable<CPos> fieldCenters, int spreaderRadiusCells)
		{
			var result = new List<CPos>();
			foreach (var s in spreaders)
				if (!result.Contains(s))
					result.Add(s);

			var spreaderCount = result.Count;
			var r2 = (long)spreaderRadiusCells * spreaderRadiusCells;
			foreach (var f in fieldCenters)
			{
				var covered = false;
				for (var i = 0; i < spreaderCount && !covered; i++)
					covered = (result[i] - f).LengthSquared <= r2;

				if (!covered && !result.Contains(f))
					result.Add(f);
			}

			return result;
		}

		/// <summary>
		/// FE-1: which refinery serves which anchor - a result per anchor, the refinery index or -1. Every
		/// refinery may serve EVERY anchor it reaches (REPAIR-B3 shared coverage, SPEC_2026-10-09 §2 —
		/// the retired 1:1 binding counted a cluster of spreaders beside one refinery as starving while the
		/// harvesters all docked there). Per anchor the best candidate wins by route rank (when supplied),
		/// then squared distance, then refinery index — deterministic across clients.
		/// R1 (SPEC §30 "a far same-field anchor does not inherit coverage"): the retired flush exception
		/// is gone — eligibility is the geometric radius from the refinery's own location, nothing else;
		/// the route oracle still gates whether in-radius coverage is actually usable.
		/// REPAIR-B3: <paramref name="routeRank"/> is the coverage oracle — (anchor, refinery) -&gt; the
		/// route-verified round-trip travel rank in milli-ticks, or null while unproven (UNKNOWN defers
		/// the anchor rather than counting it either way). Null oracle = pure geometric assignment.
		/// </summary>
		public static int[] AssignRefineries(IReadOnlyList<CPos> anchorCells, IReadOnlyList<CPos> refineries, int serveRadiusCells,
			Func<int, int, long?> routeRank = null)
		{
			var result = new int[anchorCells.Count];
			var r2 = (long)serveRadiusCells * serveRadiusCells;
			for (var a = 0; a < anchorCells.Count; a++)
			{
				var best = -1;
				var bestRank = long.MaxValue;
				var bestD = long.MaxValue;
				for (var r = 0; r < refineries.Count; r++)
				{
					var d = (anchorCells[a] - refineries[r]).LengthSquared;
					if (d > r2)
						continue;

					var rank = routeRank == null ? 0L : routeRank(a, r) ?? long.MaxValue;
					if (rank == long.MaxValue)
						continue;

					if (rank < bestRank || (rank == bestRank && (d < bestD || (d == bestD && r < best))))
					{
						best = r;
						bestRank = rank;
						bestD = d;
					}
				}

				result[a] = best;
			}

			return result;
		}

		/// <summary>
		/// REF-1 (v2): the field each refinery sits flush to — the field id whose resource cells come within
		/// Chebyshev 2 of a refinery tile (the law's own placement bound: footprint within gap 1 of the field),
		/// -1 when none. Distances tie-break to the lowest field id, matching the fields' own ordering.
		/// </summary>
		public static int[] RefineryFlushFields(IReadOnlyList<IReadOnlyCollection<CPos>> refineryTiles,
			IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells)
		{
			var result = new int[refineryTiles.Count];
			for (var r = 0; r < refineryTiles.Count; r++)
			{
				result[r] = -1;
				var tiles = refineryTiles[r];
				if (tiles == null)
					continue;

				var best = -1;
				var bestD = int.MaxValue;
				for (var f = 0; f < fieldCells.Count; f++)
				{
					var cells = fieldCells[f];
					if (cells == null || cells.Count == 0)
						continue;

					foreach (var t in tiles)
						foreach (var c in cells)
						{
							var d = Math.Max(Math.Abs(t.X - c.X), Math.Abs(t.Y - c.Y));
							if (d < bestD)
							{
								bestD = d;
								best = f;
							}
						}
				}

				if (bestD <= 2)
					result[r] = best;
			}

			return result;
		}

		/// <summary>
		/// REF-1 (§12.24 v2): one FIELD = one 8-connected component of valuable resource cells. Deterministic: each
		/// component's cells are sorted (X then Y) and the components are ordered by their smallest cell, so a field's
		/// id — its position in the result — is stable for the whole match.
		/// </summary>
		// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
		public static List<List<CPos>> ResourceFields(IEnumerable<CPos> resourceCells)
		{
			var remaining = new HashSet<CPos>(resourceCells);
			var fields = new List<List<CPos>>();
			while (remaining.Count > 0)
			{
				var seed = remaining.OrderBy(c => c.X).ThenBy(c => c.Y).First();
				var cells = new List<CPos>();
				var queue = new Queue<CPos>();
				queue.Enqueue(seed);
				remaining.Remove(seed);
				while (queue.Count > 0)
				{
					var c = queue.Dequeue();
					cells.Add(c);
					for (var dy = -1; dy <= 1; dy++)
						for (var dx = -1; dx <= 1; dx++)
						{
							if (dx == 0 && dy == 0)
								continue;

							var n = new CPos(c.X + dx, c.Y + dy);
							if (remaining.Remove(n))
								queue.Enqueue(n);
						}
				}

				cells.Sort((a, b) => a.X != b.X ? a.X - b.X : a.Y - b.Y);
				fields.Add(cells);
			}

			fields.Sort((a, b) => a[0].X != b[0].X ? a[0].X - b[0].X : a[0].Y - b[0].Y);
			return fields;
		}

		/// <summary>
		/// REF-1: the field id of every anchor. The first <paramref name="spreaderCount"/> anchors are spreaders — each maps to
		/// the field whose nearest valuable cell lies within <paramref name="mergeRadiusCells"/> of it; later anchors are the
		/// centres of spreaderless fields and map back to their own field. A spreader with no field in range gets a synthetic
		/// single-anchor field (id &gt;= fieldCells.Count, assigned in anchor order) — a field that keeps its own anchor.
		/// </summary>
		public static int[] AssignAnchorFields(IReadOnlyList<CPos> anchorCells, int spreaderCount,
			IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells, IReadOnlyList<CPos> fieldCenters, int mergeRadiusCells)
		{
			var result = new int[anchorCells.Count];
			var centerToField = new Dictionary<CPos, int>();
			for (var f = 0; f < fieldCenters.Count; f++)
				if (!centerToField.ContainsKey(fieldCenters[f]))
					centerToField[fieldCenters[f]] = f;

			var r2 = (long)mergeRadiusCells * mergeRadiusCells;
			var orphan = 0;
			for (var a = 0; a < anchorCells.Count; a++)
			{
				if (a >= spreaderCount && centerToField.TryGetValue(anchorCells[a], out var fieldId))
				{
					result[a] = fieldId;
					continue;
				}

				var best = -1;
				long bestD = long.MaxValue;
				for (var f = 0; f < fieldCells.Count; f++)
				{
					var cells = fieldCells[f];
					if (cells == null || cells.Count == 0)
						continue;

					foreach (var c in cells)
					{
						var d = (anchorCells[a] - c).LengthSquared;
						if (d < bestD)
						{
							bestD = d;
							best = f;
						}
					}
				}

				result[a] = best >= 0 && bestD <= r2 ? best : fieldCells.Count + orphan++;
			}

			return result;
		}

		/// <summary>
		/// REF-1: an anchor's coverage of its field — the count of the field's resource cells nearest to it among the
		/// field's own anchors. The first refinery of a field goes to the spreader covering the most cells.
		/// </summary>
		static void TallyAnchorCoverage(List<int> mates, IReadOnlyCollection<CPos> cells, IReadOnlyList<CPos> anchorCells, int[] coverage)
		{
			if (cells == null || cells.Count == 0)
				return;

			foreach (var c in cells)
			{
				var nearest = mates[0];
				var bestD = (anchorCells[nearest] - c).LengthSquared;
				for (var i = 1; i < mates.Count; i++)
				{
					var m = mates[i];
					var d = (anchorCells[m] - c).LengthSquared;
					if (d < bestD || (d == bestD && m < nearest))
					{
						bestD = d;
						nearest = m;
					}
				}

				coverage[nearest]++;
			}
		}

		/// <summary>
		/// REF-1 (§12.24 v2) refinery-claim order: the anchors the next refineries should claim, best first — tier 1: the
		/// representative anchor of every field with no refinery yet (of the field's claimable anchors, the one covering
		/// the most of the field's resource cells; ties: nearest our buildings, then lowest index), fields ordered home
		/// first; then tier 2: the still-unserved anchors of covered fields, each field's anchors farthest from its own
		/// refineries first. <paramref name="blocked"/> excludes parked or pending anchors from candidacy (they still
		/// count in the unserved metrics); <paramref name="committed"/> marks pending anchors — a field with a pending
		/// claim counts as covered, its other spreaders are tier 2. <paramref name="near"/> (the yard of an MCV-requested
		/// refinery) ranks within each tier by distance to it instead of to our buildings.
		/// <paramref name="anchorTier"/> returns each claimable anchor's tier (0 for the rest).
		/// REF-DEMAND-01: <paramref name="demand"/> (null = the old rule) is the zone demand verdict per anchor — it replaces both the
		/// ReachCells test (in reach = in demand) and the served test (served = the zone's cap is full or an ally serves it).
		/// </summary>
		public static List<int> ClaimOrder(
			IReadOnlyList<CPos> anchorCells, IReadOnlyList<int> anchorField, IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells,
			IReadOnlyList<CPos> refineries, IReadOnlyList<CPos> buildingTiles,
			int serveRadiusCells, int reachCells,
			Func<int, bool> blocked, Func<int, bool> committed, CPos? near,
			out int unservedAnchorsInReach, out int unservedFieldsInReach, out int[] anchorTier,
			out int claimableAnchorsInReach, out int unservedAnchorsBeyondReach,
			Func<int, int, long?> routeRank = null, Func<int, bool> coverageUnknown = null,
			Func<int, RefineryDemand.Verdict> demand = null, Func<int, bool> noFlushSite = null) =>
			ClaimOrderCore(null, 0, anchorCells, anchorField, fieldCells, refineries, buildingTiles,
				serveRadiusCells, reachCells, blocked, committed, near,
				out unservedAnchorsInReach, out unservedFieldsInReach, out anchorTier,
				out claimableAnchorsInReach, out unservedAnchorsBeyondReach,
				routeRank, coverageUnknown, demand, noFlushSite);

		// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
		static List<int> ClaimOrderCore(ClaimDistanceMemo distanceMemo, int geometryVersion,
			IReadOnlyList<CPos> anchorCells, IReadOnlyList<int> anchorField, IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells,
			IReadOnlyList<CPos> refineries, IReadOnlyList<CPos> buildingTiles,
			int serveRadiusCells, int reachCells,
			Func<int, bool> blocked, Func<int, bool> committed, CPos? near,
			out int unservedAnchorsInReach, out int unservedFieldsInReach, out int[] anchorTier,
			out int claimableAnchorsInReach, out int unservedAnchorsBeyondReach,
			Func<int, int, long?> routeRank = null, Func<int, bool> coverageUnknown = null,
			Func<int, RefineryDemand.Verdict> demand = null, Func<int, bool> noFlushSite = null)
		{
			unservedAnchorsInReach = 0;
			unservedFieldsInReach = 0;
			claimableAnchorsInReach = 0;
			unservedAnchorsBeyondReach = 0;
			var order = new List<int>();
			var n = anchorCells.Count;
			anchorTier = new int[n];
#if CAMEO_DEV_LOGGING
			var metrics = distanceMemo?.Cost;
			var timing = metrics != null && metrics.Active;
			if (timing && n == 0)
				metrics.CoreEnd = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			if (n == 0)
				return order;

			var assigned = AssignRefineries(anchorCells, refineries, serveRadiusCells, routeRank);
			var anchorsByField = new Dictionary<int, List<int>>();
			for (var a = 0; a < n; a++)
			{
				var field = anchorField[a];
				if (!anchorsByField.TryGetValue(field, out var list))
					anchorsByField[field] = list = new List<int>();
				list.Add(a);
			}

			// Synthetic single-spreader field ids sit beyond fieldCells.Count — the callers' per-id list spans them,
			// but a bare field list does not; size lookups by the highest id used and give synthetic fields no cells.
			var fieldCount = fieldCells.Count;
			foreach (var f in anchorField)
				fieldCount = Math.Max(fieldCount, f + 1);
			IReadOnlyCollection<CPos> CellsOf(int field) => field < fieldCells.Count ? fieldCells[field] : null;

			// buildingTiles are the footprint cells of our GivesBuildableArea buildings — the frontier the placement
			// test (IsCloseEnoughToBase) measures against. An anchor is "in reach" when its FIELD's resource edge is:
			// the law's refinery sits flush to the field, not to the spreader, so a spreader a few cells beyond the
			// frontier is still claimable while its field's edge is in reach (a spreader with no recorded field cells
			// — an orphan — keeps its own cell as the measure).
#if CAMEO_DEV_LOGGING
			var distanceStart = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
#endif
			var (anchorDist, fieldReach) = distanceMemo == null
				? ClaimDistanceMemo.Measure(anchorCells, fieldCells, fieldCount, buildingTiles)
				: distanceMemo.Get(geometryVersion, anchorCells, fieldCells, fieldCount, buildingTiles);
#if CAMEO_DEV_LOGGING
			if (timing)
			{
				var distanceEnd = System.Diagnostics.Stopwatch.GetTimestamp();
				metrics.Measured = true;
				metrics.Distance = distanceEnd - distanceStart;
				if (metrics.MissStart != 0)
					metrics.Build = distanceEnd - metrics.MissStart;
			}
#endif

			Func<int, int> rank = near.HasValue
				? a => (anchorCells[a] - near.Value).Length
				: a => anchorDist[a];

			var reachDist = new int[n];
			var served = new bool[n];
			var unknown = new bool[n];
			var fieldCovered = new bool[fieldCount];
			var inDemand = demand == null ? null : new bool[n];

			// G-REF-2 (claim filter): an anchor whose field the flush owner proved has no flush site is not in reach (null = the old rule).
			var noFlush = noFlushSite == null ? null : new bool[n];
			for (var a = 0; a < n; a++)
			{
				if (noFlush != null)
					noFlush[a] = noFlushSite(a);

				if (inDemand != null)
				{
					var verdict = demand(a);
					inDemand[a] = RefineryDemand.InReach(verdict);
					served[a] = RefineryDemand.Covers(verdict);
				}
				else
					served[a] = assigned[a] >= 0;
				unknown[a] = coverageUnknown != null && coverageUnknown(a);
				var field = anchorField[a];
				reachDist[a] = CellsOf(field) is { Count: > 0 }
					? fieldReach[field]
					: anchorDist[a];

				// REPAIR-B3: an UNKNOWN anchor defers — it is neither served nor claimable nor
				// backlog until the route oracle resolves it within budget.
				var inReach = (inDemand != null ? inDemand[a] : reachDist[a] <= reachCells) && (noFlush == null || !noFlush[a]);
				if (!served[a] && !unknown[a] && inReach)
					unservedAnchorsInReach++;
				if (!served[a] && !unknown[a] && !inReach)
					unservedAnchorsBeyondReach++;
				if (served[a] || (committed != null && committed(a)))
					fieldCovered[field] = true;
			}

			// Tier-1 backlog metric: a field in reach with no serving and no pending refinery still waits for its first
			// one — parked anchors count too (the backlog is honest even while it cannot be claimed right now).
			Func<int, bool> reachable = inDemand != null ? a => inDemand[a] : a => reachDist[a] <= reachCells;
			if (noFlush != null)
			{
				var baseReachable = reachable;
				reachable = a => baseReachable(a) && !noFlush[a];
			}
			foreach (var kv in anchorsByField)
				if (!fieldCovered[kv.Key] && kv.Value.Any(a => !served[a] && !unknown[a] && reachable(a)))
					unservedFieldsInReach++;

			Func<int, bool> claimable = a => !served[a] && !unknown[a] && reachable(a) && (blocked == null || !blocked(a));
			for (var a = 0; a < n; a++)
				if (claimable(a))
					claimableAnchorsInReach++;

			// Tier 1: one representative per field that has no refinery yet — the claimable anchor covering the most of
			// the field's cells (ties: rank, then lowest index). Fields ordered by their rep's rank, then field id.
			var tier1 = new List<(int Anchor, int Rank, int Field)>();
			// Each anchor belongs to one field. No cross-field clear or cross-call state.
			int[] coverageByAnchor = null;
			foreach (var kv in anchorsByField.OrderBy(kv => kv.Key))
			{
				if (fieldCovered[kv.Key])
					continue;

				var rep = -1;
				var bestCoverage = -1;
				var bestRank = int.MaxValue;
				foreach (var a in kv.Value.Where(claimable))
				{
#if CAMEO_DEV_LOGGING
					var representativeStart = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
#endif
					// Keep every mate in the distance contest, including blocked and unknown anchors.
					// A singleton wins all its cells. An unclaimable field does no work.
					if (rep < 0 && kv.Value.Count > 1)
						TallyAnchorCoverage(kv.Value, CellsOf(kv.Key), anchorCells, coverageByAnchor ??= new int[n]);
					var coverage = kv.Value.Count == 1 ? (CellsOf(kv.Key)?.Count ?? 0) : coverageByAnchor[a];
#if CAMEO_DEV_LOGGING
					if (timing)
						metrics.Candidate(representativeStart, CellsOf(kv.Key)?.Count ?? 0, kv.Value.Count, rep < 0);
#endif
					var r = rank(a);
					if (coverage > bestCoverage || (coverage == bestCoverage && r < bestRank))
					{
						rep = a;
						bestCoverage = coverage;
						bestRank = r;
					}
				}

				if (rep >= 0)
				{
					anchorTier[rep] = 1;
					tier1.Add((rep, bestRank, kv.Key));
				}
			}

			order.AddRange(tier1.OrderBy(t => t.Rank).ThenBy(t => t.Field).Select(t => t.Anchor));

			// Tier 2: the still-unserved anchors of covered fields — each field's claimable anchors farthest from the
			// refineries already serving it first; fields ordered by their best anchor's rank, then field id.
			var tier2Fields = new List<(int Rank, int Field, List<int> Anchors)>();
			foreach (var kv in anchorsByField.OrderBy(kv => kv.Key))
			{
				if (!fieldCovered[kv.Key])
					continue;

				var serving = kv.Value.Where(a => assigned[a] >= 0).Select(a => refineries[assigned[a]]).ToList();
				var cand = kv.Value.Where(claimable)
					.OrderByDescending(a => serving.Count == 0 ? 0 : serving.Min(r => (anchorCells[a] - r).LengthSquared))
					.ThenBy(rank)
					.ToList();
				if (cand.Count == 0)
					continue;

				var fieldRank = cand.Min(rank);
				foreach (var a in cand)
					anchorTier[a] = 2;
				tier2Fields.Add((fieldRank, kv.Key, cand));
			}

			foreach (var f in tier2Fields.OrderBy(t => t.Rank).ThenBy(t => t.Field))
				order.AddRange(f.Anchors);

			// The first refinery is never hostage to the reach test: with none built and none committed,
			// claim the unblocked unserved anchor nearest our base (or the requested yard) even beyond reach —
			// placement may still fail and park the anchor, and the next call walks to the next field.
			if (order.Count == 0 && refineries.Count == 0)
			{
				var anyCommitted = false;
				for (var a = 0; a < n; a++)
					if (committed != null && committed(a))
					{
						anyCommitted = true;
						break;
					}

				if (!anyCommitted)
				{
					var first = -1;
					var firstRank = int.MaxValue;
					for (var a = 0; a < n; a++)
					{
						if (served[a] || (blocked != null && blocked(a)))
							continue;

						var r = rank(a);
						if (r < firstRank)
						{
							first = a;
							firstRank = r;
						}
					}

					if (first >= 0)
					{
						anchorTier[first] = 1;
						order.Add(first);
					}
				}
			}

#if CAMEO_DEV_LOGGING
			if (timing)
				metrics.CoreEnd = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			return order;
		}

		/// <summary>FE-1: the bearing of `to` as seen from `from`, integer (WAngle.ArcTan).</summary>
		public static WAngle Bearing(CPos from, CPos to) => WAngle.ArcTan(to.Y - from.Y, to.X - from.X);

		/// <summary>FE-1: the smaller angle between two bearings, in WAngle units (0..512).</summary>
		public static int BearingDelta(WAngle a, WAngle b)
		{
			var d = Math.Abs(a.Angle - b.Angle) % 1024;
			return d > 512 ? 1024 - d : d;
		}

		/// <summary>
		/// FE-1: the separation factor of a site - `minFactor` when its bearing from `origin` (the main base) lies within
		/// `degrees` of the bearing of any `avoid` position (the crawl target, own yards, other in-flight MCV sites), else 1.
		/// A position closer than `minDistanceCells` to the origin has no usable bearing and is skipped.
		/// </summary>
		public static double SeparationFactor(CPos site, CPos origin, IEnumerable<CPos> avoid, int degrees, double minFactor, int minDistanceCells)
		{
			if ((site - origin).Length < 1)
				return 1;

			var siteBearing = Bearing(origin, site);
			var window = WAngle.FromDegrees(degrees).Angle;
			foreach (var other in avoid)
			{
				if ((other - origin).Length < Math.Max(minDistanceCells, 1))
					continue;

				if (BearingDelta(siteBearing, Bearing(origin, other)) <= window)
					return minFactor;
			}

			return 1;
		}

		/// <summary>FE-1: 1 + bonus x distance-to-our-nearest-building / map diagonal (unexplored ground wins ties).</summary>
		public static double SpreadFactor(int distanceToNearestBuildingCells, int mapDiagonalCells, double bonus)
		{
			return 1 + bonus * Math.Max(distanceToNearestBuildingCells, 0) / Math.Max(mapDiagonalCells, 1);
		}

		/// <summary>FE-1: is the field's centre within `radiusCells` of a site an MCV is already heading to?</summary>
		public static bool TakenByMcvSite(CPos center, IEnumerable<CPos> sites, int radiusCells)
		{
			return sites.Any(s => (s - center).LengthSquared <= (long)radiusCells * radiusCells);
		}

		/// <summary>
		/// EX-2c: the field the next refinery should claim — the best-scoring free field already in buildable
		/// reach (`scores` is score-sorted, parked and claimed fields never reach it). Any in-reach field
		/// qualifies, not only the crawl target: an outpost yard draws its refinery the moment it can place
		/// one. Pure, for the tests.
		/// </summary>
		public static FieldScore? BestClaimField(IReadOnlyList<FieldScore> scores)
		{
			for (var i = 0; i < scores.Count; i++)
				if (scores[i].Hops == 0)
					return scores[i];

			return null;
		}

		/// <summary>
		/// TC-2c: does an allied claim outrank ours on `field`? The lower ClientIndex wins — a stable,
		/// arbitrary precedence both bots compute identically, so a contested field converges instead of
		/// both allies yielding forever. Pure, for the tests.
		/// </summary>
		public static bool AllyClaimWins(WPos field, IEnumerable<(int ClientIndex, WPos Claim)> allyClaims,
			int myClientIndex, int radiusCells)
		{
			var radiusW = 1024L * radiusCells;
			foreach (var (index, claim) in allyClaims)
				if (index < myClientIndex && (field - claim).HorizontalLengthSquared <= radiusW * radiusW)
					return true;

			return false;
		}

		/// <summary>crawl_ally_dedupe (DEV trace): the client index of the outranking ally whose claim covers <paramref name="field"/>, -1 = none. Same rule as <see cref="AllyClaimWins"/>. Pure, for the tests.</summary>
		public static int AllyClaimWinner(WPos field, IEnumerable<(int ClientIndex, WPos Claim)> allyClaims, int myClientIndex, int radiusCells)
		{
			var radiusW = 1024L * radiusCells;
			foreach (var (index, claim) in allyClaims)
				if (index < myClientIndex && (field - claim).HorizontalLengthSquared <= radiusW * radiusW)
					return index;

			return -1;
		}

		// crawl_ally_dedupe (DEV only, Opus V08G ruling on CRAWL-ALLY-ANCHOR note 2): when an ally claim (TC-2c) removes a field from the crawl candidates, one debug line per (field, ally)
		// and 750 ticks: seat, ally seat, cell, tick. Compiled out of every release build; it feeds no decision.
#if CAMEO_DEV_LOGGING
		readonly Dictionary<(int Field, int Ally), int> allyDedupeLogged = new();
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TraceAllyDedupe(int fieldIndex, CPos center, IReadOnlyCollection<(int ClientIndex, WPos Claim)> allyClaims)
		{
#if CAMEO_DEV_LOGGING
			if (!Info.DriveBaseCrawl || !LawActive)
				return;

			var ally = AllyClaimWinner(world.Map.CenterOfCell(center), allyClaims, player.ClientIndex, Info.AllyClaimRadiusCells);
			if (ally < 0)
				return;

			var tick = world.WorldTick;
			if (allyDedupeLogged.TryGetValue((fieldIndex, ally), out var last) && tick - last < 750)
				return;

			allyDedupeLogged[(fieldIndex, ally)] = tick;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): CRAWL-ALLY-DEDUPE seat {player.ClientIndex} ally seat {ally} cell {center} field {fieldIndex} tick {tick}");
#endif
		}

		/// <summary>
		/// TC-3 / BD (§12.18): the Voronoi score percent — a field belongs to the coalition sector
		/// anchor nearest it (min HorizontalLengthSquared, the same horizontal measure AllyClaimWins
		/// uses, so terrain height cannot tilt a border). The anchor holding our own participant id
		/// keeps 100, a foreign anchor keeps `foreignPercent`; a distance tie goes to the ordinally
		/// smallest id so every member computes the identical partition. Pure, for the tests.
		/// </summary>
		public static int SectorScorePercent(WPos field, IReadOnlyDictionary<string, WPos> anchors,
			string myId, int foreignPercent)
		{
			if (anchors == null || anchors.Count == 0)
				return 100;

			string nearest = null;
			var best = long.MaxValue;
			foreach (var kv in anchors)
			{
				var d = (kv.Value - field).HorizontalLengthSquared;
				if (d < best || (d == best && string.CompareOrdinal(kv.Key, nearest) < 0))
				{
					best = d;
					nearest = kv.Key;
				}
			}

			return nearest == myId ? 100 : Math.Clamp(foreignPercent, 0, 100);
		}

		/// <summary>LC3: one more hand-out of `field`; returns the new streak and whether the field must now be parked.</summary>
		public static ((int Field, int Count) Streak, bool Park) TrackMcvHandout((int Field, int Count) streak, int field, int maxHandouts)
		{
			var count = streak.Field == field ? streak.Count + 1 : 1;
			if (maxHandouts > 0 && count > maxHandouts)
				return ((-1, 0), true);

			return ((field, count), false);
		}

		/// <summary>
		/// Greedy expansion: an extra construction MCV is worth its queue slot while a field beyond the building
		/// line's reach is free and we still hold the cash reserve. Pure, for the tests.
		/// </summary>
		public static bool ShouldRequestMcv(int cash, int reserve, bool farFieldFree, int activePlusQueued, int targetCount)
		{
			return farFieldFree && cash >= reserve && activePlusQueued < targetCount;
		}

		/// <summary>
		/// REF-1 B2: an MCV request is due when a far field is free and the pipeline has room — cash does NOT gate
		/// the request itself (production is cash-gated at the queue; a standing request rides under the reserve
		/// instead of waiting for a re-plan with high cash). Pure, for the tests.
		/// </summary>
		public static bool McvDue(bool farFieldFree, int activePlusQueued, int targetCount) =>
			farFieldFree && activePlusQueued < targetCount;

		/// <summary>
		/// REF-1 B2: the prerequisite entries of <paramref name="prerequisites"/> currently unmet AND fixable by
		/// building — '~' (any-provider group) and plain entries count; '!' entries are satisfied by absence, so
		/// nothing can build them away. Pure, for the tests.
		/// </summary>
		public static IEnumerable<string> MissingPrerequisiteTokens(IEnumerable<string> prerequisites, Func<string, bool> isMet)
		{
			foreach (var raw in prerequisites)
			{
				var token = raw.Replace("~", string.Empty);
				if (token.StartsWith("!", StringComparison.Ordinal) || isMet(raw))
					continue;

				yield return token;
			}
		}

		/// <summary>
		/// REF-1 B2: a construction MCV is due but no production queue offers it — find its unmet prerequisites
		/// and return the name of the cheapest building an enabled building queue could produce that provides one.
		/// Null = nothing actionable (all prereqs met yet still unproducible, or no buildable provider).
		/// </summary>
		string MissingMcvPrerequisite()
		{
			var techTree = player.PlayerActor.TraitOrDefault<TechTree>();
			if (techTree == null)
				return null;

			var missing = MissingPrerequisiteTokens(
					constructionMcvTypes
						.Select(n => world.Map.Rules.Actors.TryGetValue(n, out var ai) ? ai : null)
						.Where(ai => ai != null)
						.SelectMany(ai => ai.TraitInfos<BuildableInfo>().SelectMany(bi => bi.Prerequisites)),
					raw => techTree.HasPrerequisites(new[] { raw }))
				.ToHashSet();
			if (missing.Count == 0)
				return null;

			// Cheapest provider currently buildable on an enabled building queue — its own prereqs are met, so the
			// want can actually be produced. Ties by name keep the pick deterministic.
			return BuildingQueueTypes()
				.SelectMany(t => CAAIUtils.FindQueues(player, t))
				.Distinct()
				.Where(q => q.Enabled)
				.SelectMany(q => q.BuildableItems())
				.Where(b => b.HasTraitInfo<BuildingInfo>()
					&& b.TraitInfos<ITechTreePrerequisiteInfo>().Any(i => i.Prerequisites(b).Any(missing.Contains)))
				.OrderBy(b => b.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? int.MaxValue)
				.ThenBy(b => b.Name, StringComparer.Ordinal)
				.Select(b => b.Name)
				.FirstOrDefault();
		}

		/// <summary>
		/// UT-4: the effective MCV appetite under the TechRush&lt;-&gt;Expansion axis — Expansion leans add up to
		/// +expansionBonus at the pole, TechRush leans subtract up to -techrushMinus (floor 1: never zero appetite).
		/// Neutral (50) returns the base count verbatim. Pure, for the tests.
		/// </summary>
		public static int EffectiveMcvTargetCount(int baseTarget, int axis, int expansionBonus, int techrushMinus)
		{
			if (axis > IBotUtilityAxes.Neutral)
				return baseTarget + (int)Math.Round((axis - IBotUtilityAxes.Neutral) / (double)IBotUtilityAxes.Neutral * expansionBonus);

			return Math.Max(1, baseTarget - (int)Math.Round((IBotUtilityAxes.Neutral - Math.Max(0, axis)) / (double)IBotUtilityAxes.Neutral * techrushMinus));
		}

		// BZ_production_scaling: difficulty-line bars (identical Scale() call shape as the crawl-safety floor).
		int ScalingMcvIncomeBar => BotDifficultyLadder.Scale(Info.ScalingMcvIncomeEasy, Info.ScalingMcvIncomeHard, player, Info.ScalingMcvIncomeHard);
		int ScalingMcvMaxExtra => BotDifficultyLadder.Scale(Info.ScalingMcvMaxExtraEasy, Info.ScalingMcvMaxExtraHard, player, Info.ScalingMcvMaxExtraHard);
		int ScalingParityFloor => BotDifficultyLadder.Scale(Info.ArmyParityPctEasy, Info.ArmyParityPctHard, player, Info.ArmyParityPctHard);

		/// <summary>Windowed income per tick from the rolling sample queue (0 before the first sample).</summary>
		double CurrentIncomePerTick()
		{
			var first = income.Count > 0 ? income.Peek() : (Tick: world.WorldTick, Earned: CashLedger.Earned(resources));
			var span = Math.Max(1, world.WorldTick - first.Tick);
			return (CashLedger.Earned(resources) - first.Earned) / (double)span;
		}

		void RequestMcv(IBot bot)
		{
#if CAMEO_DEV_LOGGING
			expPhases.Next("mcv_fields");
			PollMcvWaitsDev();
#endif
			wantedMcvPrerequisite = null;
			if (unitBuilders == null || resources == null)
			{
#if CAMEO_DEV_LOGGING
				NoteMcvReasonDev("no_builder_or_resources", world.WorldTick);
#endif
				return;
			}

			// A construction MCV is requested only for a currently free long field: sites the crawl can
			// already reach, the active crawl destination, stale/parked fields and existing MCV claims do not count.
			var freeLongFieldCount = FreeLongMcvFields().Count();
			var farFieldFree = freeLongFieldCount > 0;

			// Yards + construction MCVs in the field + MCVs already in a queue (factory-level and player-level).
#if CAMEO_DEV_LOGGING
			expPhases.Next("mcv_actors");
#endif
			var active = world.Actors.Count(a => a.Owner == player && !a.IsDead
				&& (constructionMcvTypes.Contains(a.Info.Name) || constructionYardTypes.Contains(a.Info.Name)));
			// The trait registry already includes PlayerActor's shared queues.
			// Enumerate each registered queue once, retaining every queued item.
#if CAMEO_DEV_LOGGING
			expPhases.Next("mcv_queues");
#endif
			var queued = world.ActorsWithTrait<ProductionQueue>()
				.Where(tp => tp.Actor.Owner == player && tp.Trait.Enabled)
				.SelectMany(tp => tp.Trait.AllQueued())
				.Count(q => constructionMcvTypes.Contains(q.Item));

			// UT-4: the TechRush<->Expansion axis scales the appetite — Expansion personalities keep more
			// MCVs flowing, TechRush ones hold back (the engine's own gates still apply on top either way).
			// Scale targets (DESIGN 19.10): with an enabled provider the construction-yard target IS this count, and UT-4's
			// axis lean lives inside the provider (one multiplier, never two), so the planner applies neither fixed number.
#if CAMEO_DEV_LOGGING
			expPhases.Next("mcv_target");
#endif
			var targetCount = Info.McvTargetCount;
			if (scaleTargetProviders.TryTarget("conyard", out var scaledYards))
				targetCount = scaledYards;
			else if (Info.UseUtilityExpansionAppetite)
			{
				var axis = utilityAxesProviders?.FirstEnabledTraitOrDefault()?.UtilityTechRushExpansion ?? IBotUtilityAxes.Neutral;
				targetCount = EffectiveMcvTargetCount(Info.McvTargetCount, axis, Info.ExpansionAxisBonusMcvs, Info.TechRushAxisMinusMcvs);
			}

			// RM-03 (row rm03_yard_ramp): the elapsed-tick x own-tier demand floor, applied once to the scale/utility result above (that
			// result already carries personality; the floor adds none). Max only: the ramp can raise the target, never cap it.
			var rampFloor = 0;
			var preRampTarget = targetCount;
			if (YardRampOn)
			{
				rampFloor = YardRamp.Floor(world.WorldTick, YardRamp.RankFor(player), yardRampRows);
				if (rampFloor > targetCount)
					targetCount = rampFloor;
			}

			var coverFloor = 0;

			// EX-4: cover the whole map. The flat McvTargetCount ceiling is what made the stack stop at one
			// expansion — active yards count against it, so three yards meant "never request again". With
			// CoverAllFields the target becomes "as many active construction assets as exist, plus a bounded
			// inflight pipeline whenever a reachable far field is still free". freeFarFields==0 keeps a one-MCV
			// replacement allowance so a lost yard can be refounded.
			if (Info.CoverAllFields)
			{
				var freeFarFields = freeLongFieldCount;
				var inflightCap = Math.Min(Math.Max(freeFarFields, 1), Math.Max(1, Info.CoverAllFieldsMaxInflight));
				coverFloor = active + inflightCap;
				targetCount = Math.Max(targetCount, coverFloor);
			}

			// BZ_production_scaling: while windowed income holds over the difficulty line and the
			// army-parity floor admits expansion, the target carries up to ScalingMcvMaxExtra extra
			// construction MCVs (a missing situation snapshot admits, same as CRAWL-SAFETY). McvDue
			// still requires a free far field and pipeline headroom, and production stays cash-gated
			// at the queue — this raises the ceiling only.
			if (Info.UseProductionScaling)
			{
				var ratio = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.CombatRatioPct;
				targetCount += ProductionScalingCA.McvAllowance(
					ProductionScalingCA.IncomeMet(CurrentIncomePerTick(), ScalingMcvIncomeBar),
					farFieldFree,
					ratio == null || ArmyParityAdmits(ratio.Value, ScalingParityFloor),
					ScalingMcvMaxExtra);
			}

			// REF-1 B2: the request rides under the cash reserve — queueing the MCV costs nothing until
			// production starts, so the standing want must not wait for a re-plan that happens to see cash.
#if CAMEO_DEV_LOGGING
			expPhases.Next("mcv_ownership");
#endif
			if (ExpansionClaimOn)
			{
				// Cleanup must run while an MCV is already queued too; otherwise orphan actor claims and
				// expired request intents can survive indefinitely behind the admission early return.
				ReconcileExpansionOwnership(bot);
#if CAMEO_DEV_LOGGING
				expPhases.Next("mcv_reserve");
#endif
				if (queued > 0)
				{
					RevalidatePendingExpansionSites();
#if CAMEO_DEV_LOGGING
					NoteMcvReasonDev("queued", world.WorldTick);
#endif
					return;
				}
				else if (!TryReserveExpansionRequest(bot, active, ref targetCount))
				{
#if CAMEO_DEV_LOGGING
					NoteMcvReasonDev("reserve_refused", world.WorldTick);
#endif
					return;
				}
			}

#if CAMEO_DEV_LOGGING
			expPhases.Next("mcv_due");
#endif
			if (!McvDue(ExpansionClaimOn || farFieldFree, active + queued, targetCount))
			{
#if CAMEO_DEV_LOGGING
				NoteMcvReasonDev(!ExpansionClaimOn && !farFieldFree ? "not_due:no_far_field" : "not_due:pipeline_full", world.WorldTick);
#endif
				return;
			}

			var unitBuilder = unitBuilders.FirstEnabledTraitOrDefault();
			if (unitBuilder == null)
			{
#if CAMEO_DEV_LOGGING
				NoteMcvReasonDev("no_unit_builder", world.WorldTick);
#endif
				return;
			}

#if CAMEO_DEV_LOGGING
			expPhases.Next("mcv_producible");
#endif
			var producible = world.ActorsWithTrait<ProductionQueue>()
				.Where(a => a.Actor.Owner == player && a.Trait.Enabled)
				.SelectMany(a => a.Trait.BuildableItems())
				.Select(i => i.Name)
				.Where(constructionMcvTypes.Contains)
				.Distinct()
				.ToArray();
#if CAMEO_DEV_LOGGING
			expPhases.Next("mcv_request");
#endif
			if (producible.Length == 0)
			{
				// REF-1 B2: the MCV is due but not producible — its missing prerequisite becomes a building
				// want (td_gdi: the repair facility gating the MCV for ~10k ticks of the trace).
#if CAMEO_DEV_LOGGING
				expPhases.Next("mcv_prereq");
#endif
				wantedMcvPrerequisite = MissingMcvPrerequisite();
				if (wantedMcvPrerequisite != null)
				{
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): REF-1 MCV due but not producible — wants prerequisite building {wantedMcvPrerequisite} at tick {world.WorldTick}");
#endif
				}
#if CAMEO_DEV_LOGGING
				NoteMcvReasonDev("not_producible:" + (wantedMcvPrerequisite ?? "none"), world.WorldTick);
#endif
				return;
			}

			var mcvType = producible.Random(BotRng.For(player, nameof(ExpansionPlannerBotModule)));
			if (unitBuilder.RequestedProductionCount(bot, mcvType) > 0)
			{
#if CAMEO_DEV_LOGGING
				NoteMcvReasonDev("already_requested", world.WorldTick);
#endif
				return;
			}

			CPos selectedSite = default;
			ExpansionClaim selectedClaim = default;
			long requestId = 0;
			// EXPAND-FIX-01: TrySelectExpansionRequest ranks on the snapshot and admits only a site that passes the fresh local check (TeamSiteFresh); with none left nothing is requested and no claim is written, directly before RequestUnitProduction below.
			if (ExpansionClaimOn && (!TrySelectExpansionRequest(out selectedSite, out selectedClaim)
				|| !TryAllocateExpansionRequestId(out requestId)))
			{
#if CAMEO_DEV_LOGGING
				NoteMcvReasonDev("no_site_or_id", world.WorldTick);
#endif
				return;
			}

#if CAMEO_DEV_LOGGING
			BeginMcvWaitDev(mcvType, world.WorldTick);
#endif
			unitBuilder.RequestUnitProduction(bot, mcvType);
#if CAMEO_DEV_LOGGING
			NoteMcvReasonDev("requested", world.WorldTick);
#endif
			// The exact selected claim is committed only when the request lands; no second search after observer callbacks.
			if (requestId != 0 && ExpansionRequestPolicy.ShouldCommit(unitBuilder.RequestedProductionCount(bot, mcvType)))
				CommitExpansionRequest(mcvType, selectedSite, selectedClaim, requestId);
#if CAMEO_DEV_LOGGING
			if (YardRampOn)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): RM-03 ramp floor {rampFloor} vs target {preRampTarget} / cover {coverFloor}: "
						+ (YardRamp.Material(rampFloor, preRampTarget, coverFloor) ? "material" : "immaterial") + $" at tick {world.WorldTick}");

			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
			{
				var line = $"AI ({player.ClientIndex}): greedy MCV request {mcvType}: {active} active yards/MCVs, {queued} queued, cash {CashLedger.Bank(resources)}, at tick {world.WorldTick}";
				Log.Write("debug", line);
				OpenRA.Mods.CA.AIUtils.BotDebug(line);
			}
#endif
		}

		CPos? IBotMcvExpansionSiteProvider.McvExpansionSite(Actor mcv)
		{
			// A deploying yard relocation (no Mobile) keeps the MCV module's own choice.
			if (IsTraitDisabled || mcv == null || !mcv.Info.HasTraitInfo<MobileInfo>())
				return null;

			// BEV: a base-building vehicle deploys at home; the MCV module's deploy search takes the cells 2-20 around it.
			if (Info.BaseVehiclesAtBase && baseCenter.HasValue && RoleOf(mcv.Info) == McvRole.BaseBuilding)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): BEV {mcv.Info.Name} {mcv.ActorID} deploys at the base {baseCenter.Value} (not a construction MCV, not a refinery) at tick {world.WorldTick}");
#endif
				return baseCenter;
			}

			if (!Info.DriveMcvSite)
				return null;

			if (mcvLeases.TryGet(mcv.ActorID, out var savedLease))
			{
				// R_EXPAND_FIX_05 finding 2: a lease restored by a load exists before the first replan has scored any field, so there is nothing to judge its site against yet. Until the scores exist the saved site is held
				// (the MCV keeps its destination, the claim stays published) and the check below runs on the first scored call.
				var siteStep = ExpandFixPolicy.LeaseSiteStepFor(scoresBuilt, scoresBuilt && LastScores.Any(f => f.Center == savedLease.Center && LongMcvFieldEligible(f, mcv.ActorID)));
				if (siteStep == LeaseSiteStep.HoldSavedSite)
				{
					// M2-d N3 (Fable, 3a review): after a load the held site has no route yet, so an armed ask answers FieldSite(saved site, empty Via) on purpose:
					// the Via is set empty here explicitly (not left to the ClearVia at the top of McvArmedAnswer), and the manager drives its own path there.
					if (mcvPlanCapture == mcv)
						mcvIssuer.SetVia(mcv.ActorID, ImmutableArray<CPos>.Empty);

					return savedLease.Center;
				}

				if (siteStep == LeaseSiteStep.Release)
				{
					ReleaseMcvLease(mcv.ActorID);
					LeaseObserved((int)McvLeaseEnd.SiteInvalidated, mcv.ActorID, savedLease.Field, savedLease.Center);
				}
			}

			if (ExpansionClaimOn && RoleOf(mcv.Info) == McvRole.Expansion)
			{
				// EXPAND-FIX-01 F3: this early return is already published. TeamClaimedMcvSite returns a site only with an actor-bound claim of this MCV in the team registry (it re-checks the claim before it returns),
				// so the allies see it exactly as they see a hand-out below; a tracked MCV that acquires no site returns null (no hand-out, nothing to publish). An untracked MCV falls through to the field hand-out, which publishes its own claim.
				var site = TeamClaimedMcvSite(mcv, out var tracked);
				if (tracked)
					return site;
			}

			var tick = world.WorldTick;
			var locomotor = mcv.TraitOrDefault<Mobile>()?.Locomotor;
			var safe = McvSafeBegin();
			var rejected = new HashSet<int>();
			var enemyHalfAllowed = false;

			// MCV-ABORT-FIELD-01: while this MCV's last en-route abort is remembered, the ask is held to the aborted field and the fields no farther than it.
			var abortedField = -1;
			CPos abortedCentre = default;
			var abortNearOnly = safe != null && McvAbortFieldAsk(safe, mcv, tick, out abortedField, out abortedCentre);

			// MCV-FAR-FIELD-01: the near fields (the crawl's side) come last; nearTier turns to them in the loop below. The gate in Eligible is the hop floor then, McvSite only drops a field already in reach.
			var farFirst = McvFarFieldFirst();
			var nearTier = false;
			var minHops = McvFarFieldOn ? 1 : Info.McvMinHops;
			bool Eligible(FieldScore f)
			{
				if (!LongMcvFieldEligible(f, mcv.ActorID))
					return false;

				if (YardFieldBlocked(mcv, f.Center))
					return false;

				if (farFirst && (McvFieldSideOf(f) != McvFieldSide.Far) != nearTier)
					return false;

				// MCV-SAFE-01 (CG only): never a field inside a remembered enemy defence/production/artillery zone, nor one already refused for this MCV.
				if (safe != null && (rejected.Contains(f.Index) || !McvSafeSiteAllowed(safe, f)))
					return false;

				// DIAG-FIX-01 (CG only), TEAMCLAIM-HALF-01: the enemy half is a lower tier, never a ban. It is refused while the own side has a field, and offered once the probe below finds none.
				if (!enemyHalfAllowed && safe != null && McvSafeSiteInEnemyHalf(safe, f))
					return false;

				if (abortNearOnly && f.Index != abortedField && !McvAbortField.Near(mcv.Location, baseCenter, abortedCentre, f.Center))
					return false;

				if (parkedUntil.TryGetValue(f.Index, out var until) && tick < until)
					return false;

				// LC3: never send an MCV to a field its locomotor cannot reach (the MCV module's deploy search would
				// reject it and record its own checkspot, not this field).
				if (pathFinder != null && locomotor != null
					&& !pathFinder.PathMightExistForLocomotorBlockedByImmovable(locomotor, mcv.Location, f.Center))
				{
					if (landUnreachableLogged.Add(f.Index))
					{
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
							Log.Write("debug", $"AI ({player.ClientIndex}): LC3 field {f.Index} at {f.Center} is not reachable for {mcv.Info.Name} ({locomotor.Info.Name}) from {mcv.Location} at tick {tick}");
#endif
					}

					return false;
				}

				// BZ_production_scaling (MCV-EXPAND-IDLE H1): a field whose deploy annulus holds no cell the
				// yard can legally occupy is a dead handout — the MCV drives there and never deploys. Park it
				// like a stale handout; the park makes the re-check cheap while blockers may clear.
				if (Info.UseProductionScaling && !ScalingDeployCellExists(mcv, f.Center))
				{
					parkedUntil[f.Index] = tick + Info.ParkTicks;
					if (deployRejectedLogged.Add(f.Index))
					{
						RecordFieldRejected(mcv, f, tick);
#if CAMEO_DEV_LOGGING
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
							Log.Write("debug", $"AI ({player.ClientIndex}): BZ field {f.Index} at {f.Center} parked {Info.ParkTicks} ticks — no deployable cell in the annulus for {mcv.Info.Name} at tick {tick}");
#endif
					}

					return false;
				}

				return true;
			}

			// FE-1 (§12.24): MCV and crawl cover different ground. A site scores x SeparationFactor (its bearing from the main
			// base must differ from the crawl target's, any own yard's and any other in-flight MCV site's) x SpreadFactor
			// (far from everything we own). Null weight (switch off) = master behaviour.
			Func<FieldScore, double> weight = null;
			if (Info.FieldCoverage)
			{
				var origin = baseCenter ?? (ownYardCells.Count > 0 ? ownYardCells[0] : mcv.Location);
				var avoid = new List<CPos>(ownYardCells);
				if (Target is FieldScore crawl)
					avoid.Add(crawl.Center);

				mcvLeases.AddCentersExcept(mcv.ActorID, avoid);

				var diagonal = MapDiagonalCells();
				weight = f => SeparationFactor(f.Center, origin, avoid, Info.CrawlSeparationDegrees, Info.MinSeparationFactor, Info.MinBearingDistanceCells)
					* SpreadFactor(NearestOwnBuildingDistance(f.Center), diagonal, Info.SpreadBonus);
			}

			// MCV-SAFE-01 (CG only): forward-contain and full-field bonuses multiply the field score of every site that passed the exclusion.
			if (safe != null)
			{
				var baseWeight = weight;
				weight = f => (baseWeight?.Invoke(f) ?? 1.0) * McvSafeSiteFactor(safe, f);
			}

			var grace = mcvPlanCapture == mcv && WantsMcvGrace(mcv);
			// MCV-DEPLOY-FAIL-01: per-MCV breaker. Only with the switch on and McvSafe armed (the handout records come from the guard pass).
			if (!grace && McvDeployFailParkOn && safe != null)
			{
				mcvDeployFailState.TryGetValue(mcv.ActorID, out var known);
				// The base try is only taken when there is a base site; with none (fallback off, no base centre, not an expansion MCV) the field loop below goes on,
				// so a failure there still counts and the breaker leaves Base (Sonnet FIX A: it must never starve an MCV).
				if (McvDeployFailure.Decide(known, Info.McvMaxFailedDeploys) == McvDeployPhase.Base && McvSafeFallback(safe, mcv) is CPos baseCell)
				{
					NoteMcvHandout(mcv, McvHandoutKind.Base, -1, baseCell, tick);
					return baseCell;
				}
			}

			// TEAMCLAIM-HALF-01: the enemy half is a lower tier, never a ban. Probe the own side once; the enemy half is offered only when the own side has no eligible field.
			// The probe result is kept as the first pick, so Eligible runs once for the own side on this tick.
			FieldScore? ownSidePick = null;
			if (TeamClaimHalfOn && safe != null)
			{
				ownSidePick = McvSite(LastScores, mcv.Location, minHops, Info.McvTauCells, Eligible, weight);
				if (ownSidePick is null)
					enemyHalfAllowed = true;
			}

			// M2-d: true only inside an armed ask (the capture flag of McvArmedAnswer); off, nothing below changes.
			var capture = mcvPlanCapture == mcv;

			// At most one park per request: a parked field falls out and the next best is offered (CG: a field with no safe route is refused for this MCV and the next is tried).
			for (var attempt = 0; attempt < (safe != null ? 3 : 2); attempt++)
			{
				var pick = attempt == 0 && ownSidePick is FieldScore cached ? cached : McvSite(LastScores, mcv.Location, minHops, Info.McvTauCells, Eligible, weight);

				// TEAMCLAIM-HALF-01 S1: every own-side pick was rejected inside this loop (no route, park, claim refused), so the enemy half is offered once before the fallback.
				if (pick is null && safe != null && TeamClaimHalfOn && !enemyHalfAllowed)
				{
					enemyHalfAllowed = true;
					pick = McvSite(LastScores, mcv.Location, minHops, Info.McvTauCells, Eligible, weight);
				}

				// MCV-FAR-FIELD-01: no far field left, or the last try of this ask: the near fields are offered before the fallback, the own half first again.
				if (McvFarField.OfferNear(farFirst, nearTier, pick is not null, attempt, safe != null ? 3 : 2))
				{
					nearTier = true;
					enemyHalfAllowed = false;
					var nearPick = McvSite(LastScores, mcv.Location, minHops, Info.McvTauCells, Eligible, weight);
					if (nearPick is null && safe != null && TeamClaimHalfOn)
					{
						enemyHalfAllowed = true;
						nearPick = McvSite(LastScores, mcv.Location, minHops, Info.McvTauCells, Eligible, weight);
					}

					if (nearPick is null)
						nearTier = false;
					else
						pick = nearPick;
				}

				if (pick is not FieldScore s)
				{
					if (grace)
						return null;

					return safe != null ? McvSafeFallback(safe, mcv) : null;
				}

				List<CPos> safeRoute = null;
				if (safe != null && !McvSafeRoute(safe, mcv, s.Center, true, out safeRoute))
				{
					rejected.Add(s.Index);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): MS-0 field {s.Index} at {s.Center} has no route around the enemy zones for {mcv.Info.Name} {mcv.ActorID} at {mcv.Location}, tick {tick}");
#endif
					continue;
				}

				// M2-d K1 (armed ask only): the plan's Via is the thinned safe route. More than BotMcvPlan.MaxPlanVia waypoints left means this field is
				// not reachable on this ask (the route is never cut short), so it is refused like a field without a safe route and the next is tried.
				var planVia = ImmutableArray<CPos>.Empty;
				if (capture && safe != null && !McvPlanVia(safe, mcv, s.Center, safeRoute, out planVia))
				{
					rejected.Add(s.Index);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): M2D field {s.Index} at {s.Center}: more than {BotMcvPlan.MaxPlanVia} waypoints after thinning for {mcv.Info.Name} {mcv.ActorID}, not reachable on this ask, tick {tick}");
#endif
					continue;
				}

				RecordMcvSiteCandidate(mcv, s, tick);
				(mcvHandout, var park) = TrackMcvHandout(mcvHandout, s.Index, Info.McvMaxSiteHandouts);
				if (park)
				{
					parkedUntil[s.Index] = tick + Info.ParkTicks;
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): LC3 parked field {s.Index} at {s.Center} for {Info.ParkTicks} ticks: handed to an idle MCV more than {Info.McvMaxSiteHandouts} times in a row, no yard founded, at tick {tick}");
#endif
					continue;
				}

				// EXPAND-FIX-01 F3: published and revalidated in the same step as the grant; an ally that holds or stands near the site refuses this hand-out and the next field is tried.
				if (!TryPublishLeaseClaim(mcv, s.Center))
				{
					rejected.Add(s.Index);
					continue;
				}

				if (Info.FieldCoverage)
				{
					mcvLeases.Grant(mcv.ActorID, s.Index, s.Center, mcv.Location, tick);
					LeaseObserved(0, mcv.ActorID, s.Index, s.Center);
				}

				if (safe != null)
					McvSafeIssue(mcv, s.Index, safeRoute);

				// M2-d P1: the armed ask hands the thinned waypoints to the manager as the plan's Via; McvSafeIssue ordered none.
				if (capture)
					mcvIssuer.SetVia(mcv.ActorID, planVia);

#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): EX-3 MCV {mcv.Info.Name} at {mcv.Location} sent to field {s.Index} at {s.Center}: value {s.Value}, hops {s.Hops}, safety {s.Safety:F2}, hand-out {mcvHandout.Count}{(safe != null ? McvSafeZoneNote(safe, mcv, s) : string.Empty)} at tick {tick}");

				McvFarPickLog(mcv, s, farFirst, nearTier, safe, weight, tick);
#endif
				if (McvDeployFailParkOn && safe != null)
					NoteMcvHandout(mcv, McvHandoutKind.Field, s.Index, s.Center, tick);

				LastMcvSite = s.Center;
				return s.Center;
			}

			if (grace)
				return null;

			return safe != null ? McvSafeFallback(safe, mcv) : null;
		}

		/// <summary>
		/// BZ_production_scaling: does the yard this MCV transforms into have at least one legally placeable
		/// cell inside the engine manager's deploy annulus around the field centre? Mirrors the engine's
		/// FindDeployCell predicate verbatim (CanPlaceBuilding at cell + transform offset, the MCV ignored
		/// as a blocker). Null profile = nothing to validate — never reject on missing data.
		/// </summary>
		bool ScalingDeployCellExists(Actor mcv, CPos fieldCenter)
		{
			var profile = DeployProfile(mcv);
			if (profile == null)
				return true;

			var (info, bi, offset) = profile.Value;
			var annulus = deployAnnulus ??= DeployAnnulusRadii();
			return world.Map.FindTilesInAnnulus(fieldCenter, annulus.Min, annulus.Max)
				.Any(cell => world.CanPlaceBuilding(cell + offset, info, bi, mcv));
		}

		(ActorInfo Info, BuildingInfo Building, CVec Offset)? DeployProfile(Actor mcv)
		{
			if (deployProfiles.TryGetValue(mcv.Info.Name, out var cached))
				return cached;

			(ActorInfo Info, BuildingInfo Building, CVec Offset)? profile = null;
			var transforms = mcv.Info.TraitInfos<TransformsInfo>().FirstOrDefault();
			if (transforms != null && world.Map.Rules.Actors.TryGetValue(transforms.IntoActor, out var into)
				&& into.TraitInfoOrDefault<BuildingInfo>() is { } bi)
				profile = (into, bi, transforms.Offset);

			return deployProfiles[mcv.Info.Name] = profile;
		}

		/// <summary>
		/// The union of every deploy annulus the engine's McvExpansionManager can search under any mode —
		/// the site provider cannot see the live mode, so a field only parks when NO mode's annulus holds a
		/// placeable cell (conservative: never reject a field a live mode could still deploy on).
		/// </summary>
		(int Min, int Max) DeployAnnulusRadii()
		{
			var infos = self.Info.TraitInfos<McvExpansionManagerBotModuleInfo>().ToArray();
			if (infos.Length == 0)
				return (2, 20);

			return (infos.Min(i => Math.Min(i.CRmodeMinDeployRadius, i.CBmodeMinDeployRadius)),
				infos.Max(i => Math.Max(i.CRmodeMaxDeployRadius, i.CBmodeMaxDeployRadius)));
		}

		/// <summary>
		/// EX-2d: the centre to score/claim for a field — the live centre while resource cells exist;
		/// a depleted field's live centre collapses (the resource map recomputes it every scan and an
		/// empty field has none), so fall back to the remembered first-seen centre instead of aiming
		/// refineries at the map corner. Pure, for the tests.
		/// </summary>
		public static CPos EffectiveCenter(int liveCellCount, CPos liveCenter, CPos rememberedCenter)
		{
			return liveCellCount > 0 ? liveCenter : rememberedCenter;
		}

		/// <summary>Buildings needed to bring the base within reach of a field `distance` cells away.</summary>
		public static int Hops(int distanceCells, int reachCells, int stepCells)
		{
			var gap = distanceCells - reachCells;
			return gap <= 0 ? 0 : (gap + Math.Max(stepCells, 1) - 1) / Math.Max(stepCells, 1);
		}

		/// <summary>
		/// Field gate A: a live indice (its own cells) or a remembered one stays in play — regrowth keeps a
		/// depleted field worth revisiting. Pure, for the tests.
		/// </summary>
		public static bool FieldPresent(bool hasIndice, int liveResourceCells, bool remembered) =>
			hasIndice && (liveResourceCells > 0 || remembered);

		/// <summary>
		/// Field gate B: already ours (a refinery in the indice or within claim radius) or worthless —
		/// `value` is the first-seen cell count, so a live field never reaches this gate with zero.
		/// Under the refinery law the take is anchor-granular (F1): an indice that still holds an
		/// unserved anchor is not "ours" no matter how many refineries its other anchors already have —
		/// one refinery per ANCHOR means a multi-spreader single-indice field must stay claimable.
		/// Classic keeps the old shape: `lawActive` false makes the extra terms fall away entirely.
		/// Pure, for the tests.
		/// </summary>
		public static bool FieldTaken(int playerRefineries, bool claimed, int value, bool lawActive = false, bool indiceHasUnservedAnchor = false) =>
			value <= 0 || ((claimed || playerRefineries > 0) && !(lawActive && indiceHasUnservedAnchor));

		/// <summary>
		/// TC-2c (§12.17): yield to an outranking ally's broadcast claim; null or empty claims never yield.
		/// Pure, for the tests.
		/// </summary>
		public static bool YieldToAllyClaim(IReadOnlyCollection<(int ClientIndex, WPos Claim)> allyClaims,
			WPos field, int myClientIndex, int radiusCells) =>
			allyClaims != null && allyClaims.Count > 0 && AllyClaimWins(field, allyClaims, myClientIndex, radiusCells);

		/// <summary>
		/// The post-score multipliers in their fixed order — coalition-sector percent (TC-3), unexplored-spread
		/// bonus and MCV separation (FE-1). A null factor means "not applicable this plan". Pure, for the tests.
		/// </summary>
		public static double ApplyFieldScoreModifiers(double score, int? sectorPercent, double? spreadFactor, double? separationFactor)
		{
			if (sectorPercent.HasValue)
				score *= sectorPercent.Value / 100.0;

			if (spreadFactor.HasValue)
				score *= spreadFactor.Value;

			if (separationFactor.HasValue)
				score *= separationFactor.Value;

			return score;
		}

		/// <summary>
		/// The field-score ordering (F4): best score first; an exact tie goes to the lowest indice
		/// index. List.Sort is unstable, so a bare score comparison could rank two tied fields
		/// differently across runtimes — the index tie-break keeps every peer's pick identical.
		/// Pure, for the tests.
		/// </summary>
		public static int CompareFieldScore(FieldScore a, FieldScore b)
		{
			var c = b.Score.CompareTo(a.Score);
			return c != 0 ? c : a.Index.CompareTo(b.Index);
		}

		/// <summary>An in-flight MCV's site claim releases when the holder is gone, dead or no longer ours.</summary>
		public static bool SiteHolderGone(bool found, bool dead, bool inWorld, bool owned) =>
			!found || dead || !inWorld || !owned;

		int MapDiagonalCells()
		{
			var size = world.Map.MapSize;
			return (int)Math.Sqrt((long)size.Width * size.Width + (long)size.Height * size.Height);
		}

		int NearestOwnBuildingDistance(CPos cell)
		{
			var best = int.MaxValue;
			foreach (var b in ownBuildingCells)
				best = Math.Min(best, (b - cell).Length);

			return best == int.MaxValue ? 0 : best;
		}

		void IBotTick.BotTick(IBot bot)
		{
			SlowCallBegin();
			BotTickVisit(bot);
			SlowCallEnd();
		}

		// PERF-UB-PICK-01 item 4: the BotTick body, unchanged, one call deeper (the DEV slow-call guard of ExpansionPlannerBotModule.SlowCall.cs wraps the call).
		void BotTickVisit(IBot bot)
		{
			// EXPAND-FIX-01: one bounded page of the snapshot pass over the asset index (at most SnapshotPageEntries entries a tick; the index itself was seeded at world load).
			StepSnapshot();

			// LC4 (AI_REVIEW_FRANSOTTO P1c): TraitEnabled may run before the resource map's own condition is granted in
			// the same batch, so a null / disabled cache is re-resolved here instead of idling for the whole match.
			if (resourceMap == null || !resourceMap.IsTraitEnabled())
				resourceMap = self.TraitsImplementing<ResourceMapBotModule>().FirstOrDefault(t => t.IsTraitEnabled());

			if (resourceMap == null || resources == null)
			{
				if (ReplanDue(bot))
					Idle(resourceMap == null ? "no enabled ResourceMapBotModule" : "no PlayerResources");
				return;
			}

#if CAMEO_DEV_LOGGING
			FlushPlannerDev();
#endif
			CrawlSwitchStateLog(); // DEV only: the effective crawl switch states (the call vanishes from a release build)

			// MCV-SAFE-01 (CG only): en-route guard and loss memory for the expansion MCVs.
			McvSafeTick(bot);

			// M2-d M1/C1: the armed planner's per-MCV state follows the MCVs and their leases (nothing while the switch is off).
			McvIssuerSweep();

			// M2-d 3b: the never-wander ladder's rung-4 spiral (at most McvLadderCellBudget cells a tick, never inside the ask) and its DEV rows (nothing while the switch is off).
			McvLadderTick();
			SlowCallMark(SlowMarkMcvSafe);

			// SLAVE-MINER-FIELD-01: a deployed mobile refinery with no resource in reach packs up (nothing while the switch is off).
			SlaveMinerTick(bot);

			income.Enqueue((world.WorldTick, CashLedger.Earned(resources)));
			while (income.Count > 1 && world.WorldTick - income.Peek().Tick > Info.IncomeWindowTicks)
				income.Dequeue();

			// REPAIR-B3: the coverage oracle's per-tick budget step — decoupled from the replan cadence
			// so a refresh interrupted by the probe budget resumes where it stopped instead of starving
			// the tail of the anchor list for ReplanTicks at a time.
			if (Info.FieldCoverage && Info.DriveRefineries)
				CoverageTick();
			SlowCallMark(SlowMarkCoverage);

			// CRAWL FULL COMMIT S3 (row crawl_admission_each_link): the ordered crawl link left production, so plan early (at most once per ordered link), on the bot's next
			// stagger slot (review note N3). ReplanDue is still called exactly once per BotTick call; the regular cadence is not touched. A regular plan uses a pending early plan up.
			var crawlEarlyReplan = CrawlEarlyReplanDue();
			var regularReplan = ReplanDue(bot);
			if (!CrawlEarlyReplanSlot(bot, crawlEarlyReplan, regularReplan) && !regularReplan)
				return;

			Replan(bot);
		}

		// C001/C002: true on the call at which the old `++ticks % ReplanTicks == 0` (QW-B: `calls >= K && calls % K == phase`) was
		// true. Called exactly once per BotTick call (the idle path and the main path are exclusive), as the old increment was.
		bool ReplanDue(IBot bot)
		{
			var clock = BotVisitClock.Of(bot);
			return replanCalls.Call(clock.VisitTick, clock.Elapsed, Info.ReplanTicks,
				replanCalls.Armed ? 0 : BotSlotPhases.Resolve(bot, Info.ReplanTicks, 0));
		}

		// Pure oracle for tests (the QW-B rule BotCallPeriod must reproduce at N = 1): call number `calls` (1-based) is a replan
		// call. Phase 0 is the old `calls % replanTicks == 0`; a phase p moves every replan p calls later, and the first one is
		// never before call replanTicks.
		internal static bool IsReplanCall(int calls, int replanTicks, int phase) =>
			calls >= replanTicks && calls % replanTicks == phase;

		void Replan(IBot bot)
		{
			if (frontObjective != null)
			{
				frontObjective = null;
				wantedFrontDefence = null;
				frontDefenceCell = null;
			}

			crawlGapCandidate = null;
			var (refinery, link, crawlLink, defence, queues) = CheapestBuildables();
			// CRAWL-FRONT-01 F1 (row crawl_link_need): a queued legal link is the next link, else the scored filler; off = the pick above.
			if (CrawlLinkNeedOn)
				crawlLink = ApplyCrawlLinkNeed();
			SlowCallMark(SlowMarkBuildables);

			// REF-1 B3 (§12.24 v2): a transiently unbuildable refinery (prerequisite missing, queue disabled)
			// must not silence the planner — the estimate only feeds field scoring's payback term, so the last
			// known buildable, then any rules-listed refinery, stands in. Target, the anchor claim and
			// RequestMcv all keep running.
			if (refinery.Info != null)
				lastRefineryEstimate = refinery;
			refinery = RefineryEstimateOrFallback(refinery, lastRefineryEstimate, RulesRefineryEstimate);

			if (refinery.Info == null)
			{
				// No refinery exists at all (a mod without one). The last target and scores stay published —
				// a stale crawl aim beats none — and a standing MCV want still fires: the request is free and
				// production is cash-gated downstream.
				if (Info.DriveMcvRequests)
					RequestMcv(bot);
#if CAMEO_DEV_LOGGING
				expPhases.Next("no_ref_tail");
#endif
				WithdrawCrawlPower();
				Idle($"no refinery buildable ({queues} building queue(s) searched)");
				return;
			}

			// One pass over OUR OWN actors (always visible to us: fog-honest): the cells of the buildings that extend the
			// base (GivesBuildableArea; a captured derrick or a garrisoned house does not), and guard units.
			var buildingCells = new List<CPos>();
			var refineryCells = new List<CPos>();
			var expansionRefineries = ExpansionRefineryDefenceOn ? new List<ExpansionRefineryDefence.Refinery>() : null;

			// REF-1: the frontier/tiles the law actually measures — a refinery's footprint binds its anchor and a
			// building's tiles are the cells IsCloseEnoughToBase tests for adjacency; top-lefts would read too tight.
			var refineryTiles = new List<IReadOnlyCollection<CPos>>();
			var refineryDocks = new List<(CPos[] Cells, BitSet<DockType>[] Types, bool[] Enabled)>();
			var buildingTiles = new List<CPos>();
			var guards = new List<(CPos Cell, int Value)>();

			// CRAWL-SAFETY reads the armed-building ledger; CB_frontier_observe's shadow COVER stage
			// measures the same sum. Both are record/list fills only — the consumers stay gated on their
			// own flags, so widening the collection is behaviour-identical for each flag alone.
			var defences = Info.UseCrawlSafety || Info.UseFrontierObservation ? new List<(CPos Cell, int Value)>() : null;
			var objectiveDefences = expansionRefineries != null || expansionDefenceClaim.Active ? new List<(CPos Cell, int Value)>() : null;
			var producers = Info.UseFrontierObservation ? new List<CPos>() : null;
			var forwardAssets = Info.UseFrontierObservation ? new List<(uint Id, CPos Cell, int Value)>() : null;
			var allBuildingCells = new List<CPos>();
			var yardCells = new List<CPos>();
			var yardObservations = new List<ExpansionYardRefineryHandoff.Yard>();

			// CRAWL-REACH-02 slice A: with the row on, a building is a crawl frontier only when its grant is enabled and of the link's area type (the engine placement rule); row off = every GBA building, as before.
			var anchorRow = CrawlPlacementAnchorsOn;
			IReadOnlySet<string> anchorAreaTypes = null;
			var anchorRadiusOn = false;
			var anchorNeedsProvider = false;
			List<(CPos Cell, int RangeCells)> anchorProviders = null;
			var unfilteredBuildingCells = anchorRow ? new List<CPos>() : null;
			if (anchorRow)
			{
				anchorAreaTypes = crawlLink.Info?.TraitInfoOrDefault<RequiresBuildableAreaInfo>()?.AreaTypes;
				anchorRadiusOn = world.WorldActor.TraitOrDefault<MapBuildRadius>()?.BuildRadiusEnabled ?? false;
				anchorNeedsProvider = crawlLink.Info?.TraitInfoOrDefault<BuildingInfo>()?.RequiresBaseProvider ?? false;
				if (anchorRadiusOn && anchorNeedsProvider)
					anchorProviders = CollectCrawlBaseProviders();
			}

			// EXP-FOLLOWUP-01 (d1): the site ladder's counts ride on this walk (no second actor walk); null = ladder off or no ladder yard.
			var siteLadder = SiteLadderBegin();

			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || !a.IsInWorld)
					continue;

				if (siteLadder != null && a.Info.HasTraitInfo<BuildingInfo>())
					SiteLadderTally(siteLadder, a);

				// CB_frontier_observe: the shadow's watch census + ARM evidence — own in-world buildings
				// (the pass's own convention: construction state is not distinguished anywhere) and own
				// non-air-only producers.
				if (forwardAssets != null && a.Info.HasTraitInfo<BuildingInfo>())
					forwardAssets.Add((a.ActorID, a.Location, a.Info.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? 0));
				// Support actors may provide Production without occupying a map cell.
				if (producers != null && a.OccupiesSpace != null
					&& a.Info.TraitInfos<ProductionInfo>().Any(p => p.Produces.Any(t => t != "air")))
					producers.Add(a.Location);

				// The Refinery trait, from rules (the by-name lists are filled by the role rollout, §2.8).
				if (a.Info.HasTraitInfo<RefineryInfo>())
				{
					// MAIN-BUILDING-REFINERY-01: a main building is a drop-off point, never the refinery of a field.
					var servesField = CountsAsFieldRefinery(a.Info);
					NoteFieldRefinery(servesField);
					if (servesField)
						refineryCells.Add(a.Location);

					if (expansionRefineries != null && baseBuilders.Any(b => b.IsTraitEnabled() && b.IsRemoteExpansionCell(a.Location)))
					{
						var docks = a.TraitsImplementing<DockHost>().Where(d => d.IsEnabledAndInWorld)
							.Select(d => world.Map.CellContaining(d.DockPosition)).OrderBy(c => c.X).ThenBy(c => c.Y).ToArray();
						if (!ExpansionRefineryDefence.Operational(docks.Length > 0, a.TraitOrDefault<RefineryConstructionState>()?.IsIncomplete))
							expansionRefineries.Add(new ExpansionRefineryDefence.Refinery(a.ActorID, a.Location, a.Location, false));
						else
							foreach (var dock in docks)
								expansionRefineries.Add(new ExpansionRefineryDefence.Refinery(a.ActorID, a.Location, dock, true));
					}
					if (servesField && Info.FieldCoverage)
					{
						refineryTiles.Add(a.Info.TraitInfos<BuildingInfo>().FirstOrDefault()?.Tiles(a.Location).ToList());
						refineryDocks.Add(RefineryDockGeometry(a));
					}
				}

				if (constructionYardTypes.Contains(a.Info.Name))
				{
					yardCells.Add(a.Location);
					if (Info.FieldCoverage)
						yardObservations.Add(new ExpansionYardRefineryHandoff.Yard(a.ActorID, a.Location));
				}

				if (Info.FieldCoverage && a.Info.HasTraitInfo<BuildingInfo>())
					allBuildingCells.Add(a.Location);

				// CRAWL-SAFETY: armed own buildings count as front cover — collected for both GBA
				// branches, so a defence tower keeps scoring even without buildable area.
				if (defences != null && a.Info.HasTraitInfo<AttackBaseInfo>() && a.Info.HasTraitInfo<BuildingInfo>())
				{
					var value = a.Info.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? 0;
					defences.Add((a.Location, value));
					if (objectiveDefences != null && a.TraitsImplementing<AttackBase>().Any(t => !t.IsTraitDisabled && !t.IsTraitPaused))
						objectiveDefences.Add((a.Location, value));
				}

				if (a.Info.HasTraitInfo<GivesBuildableAreaInfo>())
				{
					// The fallback list keeps every GBA building (N1), and the tiles below stay unfiltered too: CoverageTick builds the same refinery-coverage model input with the unfiltered predicate, and whichever ran first wins.
					unfilteredBuildingCells?.Add(a.Location);
					if (!anchorRow || ServesAsCrawlAnchor(a, anchorAreaTypes, anchorRadiusOn, anchorNeedsProvider, anchorProviders))
						buildingCells.Add(a.Location);

					if (Info.FieldCoverage && a.Info.TraitInfos<BuildingInfo>().FirstOrDefault() is { } abi)
						buildingTiles.AddRange(abi.Tiles(a.Location));
				}
				else if (a.Info.HasTraitInfo<BuildingInfo>())
					continue;
				else if (a.Info.HasTraitInfo<AttackBaseInfo>() && !a.Info.HasTraitInfo<HarvesterInfo>())
					guards.Add((a.Location, a.Info.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? 0));
			}

			SlowCallMark(SlowMarkActors);

			// The yards of this very walk, kept before the early return below: a replan that finds no building must not leave the previous replan's yards in the cache (EXPAND-FIX-01 F4 / R_EXPAND_FIX_04 finding 4).
			CheckYardRefresh(yardCells);
			ownYardCells = yardCells;
			expandContextTick = int.MinValue; // the cached ExpandContext may hold the previous yards list as its anchors
			// CRAWL-REACH-02 N1 (Fable review R_CRAWL_REACH_02_A_32052C99_01): when no own grant serves the link (build radius on and no provider in range, an area-type mismatch) the old anchors stand: the replan never idles because of the filter.
			if (CrawlStartGate.UseUnfilteredFallback(buildingCells.Count, unfilteredBuildingCells?.Count ?? 0))
				buildingCells.AddRange(unfilteredBuildingCells);

			if (buildingCells.Count == 0)
			{
				WithdrawCrawlPower();
				Idle("no own building gives buildable area");
				return;
			}

			if (Info.FieldCoverage)
			{
				ownBuildingCells = allBuildingCells;
				if (Info.DriveRefineries)
					EnsureFieldModel();
				var newYards = yardRefineryHandoff.ObserveYards(yardObservations);
				var liveYardIds = yardObservations.Select(y => y.ActorId).ToHashSet();
				yardRefineryHandoff.NoteNewYards(newYards, world.WorldTick);
				yardRefineryHandoff.RemoveMissingYards(liveYardIds);

				// An MCV that is gone (deployed into a yard, or dead) no longer holds its site.
				foreach (var id in mcvLeases.Ids())
				{
					var heading = world.GetActorById(id);
					var transformedIntoYard = heading != null && constructionYardTypes.Contains(heading.Info.Name);
					if (transformedIntoYard || SiteHolderGone(heading != null, heading?.IsDead ?? false, heading?.IsInWorld ?? false, heading?.Owner == player))
					{
						if ((heading == null || heading.Owner == player) && mcvLeases.TryGet(id, out var endedLease))
							yardRefineryHandoff.NoteEndedLease(new ExpansionYardRefineryHandoff.Lease(id, endedLease.Center, world.WorldTick));

						LeaseObserved((int)McvLeaseEnd.HolderGone, id, mcvLeases.FieldOf(id), default);
						ReleaseMcvLease(id);
					}
					else if (McvLeaseStallOn)
					{
						// P8 (b): a live MCV that has not changed cell for McvLeaseStallTicks gives its lease up and its field is parked (no order).
						var leaseNow = world.WorldTick;
						mcvLeases.Note(id, heading.Location, leaseNow);
						if (mcvLeases.Stalled(id, leaseNow, Info.McvLeaseStallTicks))
						{
							var stalledField = mcvLeases.FieldOf(id);
							LeaseObserved((int)McvLeaseEnd.Stall, id, stalledField, heading.Location);
							ReleaseMcvLease(id);
							if (stalledField >= 0)
								parkedUntil[stalledField] = leaseNow + Info.ParkTicks;
						}
					}
				}

				RefineryTxnCensus(yardObservations, liveYardIds);
				SiteLadderSettle(siteLadder);
				SettleEvacuation(bot, siteLadder, yardCells, guards);
				if (Info.DriveRefineries && fields != null)
				{
					var deployAnnulus = DeployAnnulusRadii();
					var handoffLifetime = Math.Max(1, Info.ReplanTicks) * 2;
					foreach (var match in yardRefineryHandoff.MatchPending(world.WorldTick,
						deployAnnulus.Min, deployAnnulus.Max, handoffLifetime))
					{
						// The MCV lease stores the planner's field centre. Resolve an exact centre first,
						// then a unique containing component; ambiguous or unknown centres stay unbound.
						var fieldId = fields.FindIndex(f => f.Center == match.FieldCenter);
						if (fieldId < 0)
						{
							var containing = fields.Select((f, i) => (f, i)).Where(x => x.f.CellSet.Contains(match.FieldCenter)).Select(x => x.i).ToArray();
							if (containing.Length == 1)
								fieldId = containing[0];
						}

						yardRefineryHandoff.Bind(match.YardId, fieldId);
						RefineryTxnAdoptMatch(match, yardObservations, fieldId);
					}
				}
			}

			// The MCV/crawl range gate needs construction-yard anchors even when FieldCoverage is off (ownYardCells is set right after the actor walk above).

			// EXPAND-FIX-01 F3: the own MCV lease sites go to the team board every replan (after the sweep above released the ended ones).
			SweepLeaseClaims();

			var diagonalCells = Info.FieldCoverage ? MapDiagonalCells() : 1;
			var incomePerTick = CurrentIncomePerTick();
			var reach = Info.ReachCells;
			var scores = new List<FieldScore>();
			var fieldIndexCount = resourceMap.GetIndicesLength();
			var owned = 0;

			// TC-2c (§12.17): allied expansion claims off the team blackboard — only the ones that
			// outrank us (lower ClientIndex). No allies → empty → every field behaves as before.
			List<(int ClientIndex, WPos Claim)> allyClaims = null;
			if (Info.UseTeamExpansionClaims)
			{
				allyClaims = TeamBlackboard.CollectBroadcasts(player)
					.Where(b => b != null && b.ExpansionClaim != WPos.Zero)
					.Select(b => (b.ClientIndex, b.ExpansionClaim))
					.ToList();
			}

			// TC-3 / BD (§12.18): the coalition's Voronoi partition — every allied spawn anchor owns
			// the fields nearest it. Resolved once per re-plan; a missing provider or an empty anchor
			// map leaves every score untouched (1v1, flag off — bit-identical).
			IReadOnlyDictionary<string, WPos> sectorAnchors = null;
			if (Info.UseCoalitionSectors)
			{
				var anchors = player.PlayerActor.TraitsImplementing<IBotCoalition>()
					.FirstEnabledTraitOrDefault()?.Coalition?.SectorAnchors;
				if (anchors != null && anchors.Count > 0)
					sectorAnchors = anchors;
			}

			// F1 (lead ruling): the law's service is per ANCHOR, so gate B's indice-level refinery count
			// must not starve the second anchor of a multi-spreader single-indice field — the anchor
			// model builds before the scores loop and every indice still holding an unserved anchor
			// stays in play (crawl aim and MCV pipeline keep driving at it).
			var lawClaims = false;
			HashSet<ResourceIndice> unservedAnchorIndices = null;
			if (Info.FieldCoverage && Info.DriveRefineries)
			{
				EnsureAnchorModel(refineryCells, refineryTiles, buildingTiles, refineryDocks);
				lawClaims = LawActive;
				if (lawClaims && fieldIndexCount > 0)
					for (var a = 0; a < this.anchors.Count; a++)
						if (RefLearnArmed ? !RefineryDemand.Covers(DemandVerdict(a)) : lastAssigned[a] < 0)
							(unservedAnchorIndices ??= new HashSet<ResourceIndice>())
								.Add(resourceMap.FindClosestIndiceFromCPos(this.anchors[a]));
			}

			CollectCrawlPresence();
			BeginCrawlContest(guards);

			// PERF-EXP-ENG-01 item 1: the per-field reads below go through one bucket grid per point set, built once for this replan (same values as the plain scans, pinned by ProximityGridTest).
			ProximityGrid gridBuildings = null, gridAllBuildings = null, gridGuards = null, gridRefineries = null;
			if (Info.PerfFieldProximity)
			{
				gridBuildings = new ProximityGrid(buildingCells);
				gridAllBuildings = new ProximityGrid(allBuildingCells);
				gridGuards = new ProximityGrid(guards.Select(g => g.Cell).ToList(), guards.Select(g => g.Value).ToList());
				gridRefineries = new ProximityGrid(refineryCells);
			}

			var claimRadiusSquared = Info.ClaimRadiusCells * Info.ClaimRadiusCells;
			var guardRadiusSquared = Info.GuardRadiusCells * Info.GuardRadiusCells;

			for (var i = 0; i < resourceMap.GetIndicesLength(); i++)
			{
				var field = resourceMap.GetIndice(i);

				// BWM step 5 slice 8a (row fog_resource_view): with the row on, the field's cells and centre are what the team remembers (the authored start value until a member sees the field again), not the live
				// resource layer; a field nobody has seen empty is still there. Row off or no team memory: the live values, as before.
				var liveCells = field?.ResourceCellsCount ?? 0;
				var liveCenter = field != null ? field.ResourceCellsCenter : default;
				if (field != null && FogResourceViewSeam() is { } resourceSeam && resourceSeam.TryResourceIndiceView(resourceMap, i, out var seenView))
				{
					liveCells = seenView.Cells;
					liveCenter = seenView.Centre;
				}

				if (!FieldPresent(field != null, liveCells, initialCells.ContainsKey(i)))
				{
					NoteCrawlGoalDrop(i, CrawlLostCause.Depleted);
					HoldCrawlGoalDrop(i, CrawlLostCause.Depleted);
					continue;
				}

				// Ruling (c): the field's size at match start is public map data. The first scan of a field
				// fixes its value; depletion under the fog is never read (EX-1 adds depletion that was seen).
				if (!initialCells.TryGetValue(i, out var value))
				{
					initialCells[i] = value = liveCells;
					initialCenters[i] = liveCenter;
				}

				// The centre drifts as the field depletes (the resource map recomputes it every scan), so a refinery near
				// either the current or the first-seen centre claims it; otherwise a claimed field could look free again.
				// EX-2d: fully depleted fields report a degenerate live centre — score/aim at the remembered
				// first-seen centre instead (the field regrows; its location does not move).
				var center = EffectiveCenter(liveCells, liveCenter, initialCenters[i]);
				var claimed = gridRefineries != null
					? gridRefineries.AnyWithin(center, claimRadiusSquared) || gridRefineries.AnyWithin(initialCenters[i], claimRadiusSquared)
					: Claimed(center, refineryCells, Info.ClaimRadiusCells)
						|| Claimed(initialCenters[i], refineryCells, Info.ClaimRadiusCells);
				if (FieldTaken(field.PlayerRefineryCount, claimed, value, lawClaims,
						unservedAnchorIndices != null && unservedAnchorIndices.Contains(field)))
				{
					owned += value > 0 ? 1 : 0;
					NoteCrawlGoalDrop(i, CrawlLostCause.OfTaken(value));
					HoldCrawlGoalDrop(i, CrawlLostCause.OfTaken(value));
					continue;
				}

				if (parkedUntil.TryGetValue(i, out var until) && world.WorldTick < until)
				{
					NoteCrawlGoalDrop(i, CrawlLostCause.Parked);
					HoldCrawlGoalDrop(i, CrawlLostCause.Parked);
					continue;
				}

				// CRAWL-SAFETY (S3): a route that kept losing links at the same cells is parked —
				// another frontier gets the crawl until the farm expires.
				if ((Info.UseCrawlSafety || CrawlAdvanceOnlyOn) && crawlParkedUntil.TryGetValue(i, out var lossUntil) && world.WorldTick < lossUntil)
				{
					NoteCrawlGoalDrop(i, CrawlLostCause.CrawlParked);
					HoldCrawlGoalDrop(i, CrawlLostCause.CrawlParked);
					continue;
				}

				// TC-2c: an outranking ally already aims at this field — yield instead of stacking.
				NoteCrawlGoalAllyYield(i, center, allyClaims);
				if (YieldToAllyClaim(allyClaims, world.Map.CenterOfCell(center), player.ClientIndex, Info.AllyClaimRadiusCells))
				{
					HoldCrawlGoalDrop(i, CrawlLostCause.TakenAlly);
					TraceAllyDedupe(i, center, allyClaims);
					continue;
				}

				var distance = gridBuildings != null && gridBuildings.TryNearestLength(center, out var nearestBuilding)
					? nearestBuilding
					: buildingCells.Min(c => (c - center).Length);
				var hops = Hops(distance, reach, Info.LinkStepCells);
				var threat = threatProviders.MergedThreatAt(center);
				var guardValue = gridGuards != null
					? gridGuards.SumWithin(center, guardRadiusSquared)
					: guards.Where(g => (g.Cell - center).LengthSquared <= Info.GuardRadiusCells * Info.GuardRadiusCells)
						.Sum(g => g.Value);

				// crawl_presence (F6b): the enemy economy the bot has OBSERVED on the field joins the remembered region threat (the strongest reading); row off or nothing observed: the threat as it was.
				threat = CrawlFieldThreat(i, center, threat, guardValue);
				value = FieldWorth(i, initialCenters[i], value); // FIELD-ORDER-VALUE-01 S2a: cells x resource value (the cell count with the row off)
				var cost = refinery.Cost + hops * link.Cost;
				var score = Score(value, threat, guardValue, cost, incomePerTick, hops, link.BuildTicks, refinery.BuildTicks,
					Info.TauTicks, out var payback);

				// TC-3 / BD: own-sector fields keep their full score, foreign-sector fields keep
				// CoalitionForeignSectorPercent of it — deprioritized, never forbidden: the argmax
				// still picks a foreign field when no own-sector field is left.
				// FE-1: unexplored ground wins ties (spread), and the crawl prefers fields no MCV is already heading to.
				score = ApplyFieldScoreModifiers(score,
					sectorAnchors != null ? SectorScorePercent(world.Map.CenterOfCell(center), sectorAnchors,
						player.InternalName ?? "#" + player.ClientIndex, Info.CoalitionForeignSectorPercent) : (int?)null,
					Info.FieldCoverage ? SpreadFactor(allBuildingCells.Count > 0
						? (gridAllBuildings != null && gridAllBuildings.TryNearestLength(center, out var nearestAnyBuilding) ? nearestAnyBuilding : allBuildingCells.Min(c => (c - center).Length))
						: distance,
						diagonalCells, Info.SpreadBonus) : (double?)null,
					Info.FieldCoverage && mcvLeases.Count > 0 && TakenByMcvSite(center, mcvLeases.Centers(), Info.ClaimRadiusCells)
						? Info.MinSeparationFactor : (double?)null);

				scores.Add(new FieldScore(i, center, value, hops, payback, threat, score, Safety(threat, guardValue)));
			}

			SlowCallMark(SlowMarkFields);
			scores.Sort(CompareFieldScore);
			LastScores = scores;
			scoresBuilt = true;
			ObserveExpansionDepletion(refineryCells);
			var previous = Target?.Index;
			crawlOwnCells = buildingCells;
			Target = ChooseTarget(scores);
			CommitCrawlGoalAtPick();
			SyncCrawlTeamGoalClaim();
#if CAMEO_DEV_LOGGING
			var flight = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Flight;
			if (flight?.FlightEnabled == true)
				flight.FlightExpansion(Array.IndexOf(world.Players, player), world.WorldTick,
					new FlightExpansionObservation(Target?.Index ?? -1, scores.Count, Target?.Hops ?? -1,
						crawlItinerary.Length > 0 ? crawlItinerary[0] : -1,
						crawlItinerary.Length > 1 ? crawlItinerary[1] : -1,
						crawlItinerary.Length > 2 ? crawlItinerary[2] : -1, crawlCommitIndex, previous ?? -1));
#endif
			if (Target == null)
				Idle($"no free field ({fieldIndexCount} map indices, {initialCells.Count} with resources, {owned} already ours)");
			else
				lastIdleReason = null;
			SlowCallMark(SlowMarkTarget);

			// EX-2/EX-2c: want a refinery at the best free field already in reach — any in-reach field counts,
			// not only the crawl target, so an outpost yard claims its local field right away (EX-2c). Park a
			// field that keeps being missed.
			// FE-1 (§12.24): with the switch on, one refinery per anchor replaces this field-based claim.
			if (Info.FieldCoverage && Info.DriveRefineries)
			{
				UpdateAnchorClaim(refineryCells, refineryTiles, buildingTiles, refineryDocks);
				SlowCallMark(SlowMarkAnchorClaim);
				UpdateCrawlWant(crawlLink, defence, buildingTiles, buildingCells, guards, defences);
				// Bind only after the actual route, safety, refinery and commitment gates.
				crawlPowerWait = CrawlPowerWait.Publish(crawlPowerWait, crawlGapCandidate, wantedLinkBuilding,
					Target?.Index ?? -1, crawlTargetEdge, crawlFrontierAnchor);
				SlowCallMark(SlowMarkCrawlWant);
				UpdateLinkCarry();
				txnDefenceYardCells = RefineryTxnDefenceObjectives(expansionRefineries);
				UpdateExpansionRefineryDefence(expansionRefineries, defence, objectiveDefences);
				if (CrawlTargetStickyOn && wantedLinkBuilding != null && Target != null)
					CommitCrawl(Target.Value);
			}
			else
			{
				WithdrawCrawlPower();
				wantedLinkBuilding = null;
				crawlTargetEdge = null;
				frontSafety.ResetCorridor();
			}

#if CAMEO_DEV_LOGGING
			expPhases.Next("claim_leg");
#endif
			StepCrawlWindowLeg(buildingTiles, crawlLink);
#if CAMEO_DEV_LOGGING
			expPhases.Next("claim_front");
#endif
			UpdateFrontObjective(CoverDefenceOption(), buildingTiles);

#if CAMEO_DEV_LOGGING
			expPhases.Next("claim_select");
#endif
			(claimField, wantsRefinery) = ClaimSelection(lawClaims, wantsRefinery,
				lawClaims ? (FieldScore?)null : BestClaimField(scores));
#if CAMEO_DEV_LOGGING
			expPhases.Next("claim_dev");
#endif
#if CAMEO_DEV_LOGGING
			ObserveCrawlPublication();
			UpdateCrawlRefineryFollow(scores, refineryCells, refinery); // CRAWL-FIX-E X5, log only
#endif

#if CAMEO_DEV_LOGGING
			expPhases.Next("claim_track");
#endif
			if (lawClaims)
			{
				// The anchor claim (UpdateAnchorClaim) carries its own loop guard; TrackClaim is the field claim's.
			}
			else if (wantsRefinery && claimField is FieldScore want)
			{
				claimAttempts.TryGetValue(want.Index, out var attempts);
				var (state, now, park) = TrackClaim(wanting, want.Index, refineryCells.Count, attempts, Info.MaxClaimAttempts);
				wanting = state;
				claimAttempts[want.Index] = now;
				if (park)
				{
					RecordClaimParked(want, now, world.WorldTick);
					parkedUntil[want.Index] = world.WorldTick + Info.ParkTicks;
					claimAttempts.Remove(want.Index);
					claimField = null;
					wantsRefinery = false;
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					{
						var parked = $"AI ({player.ClientIndex}): EX-2 parked field {want.Index} at {want.Center} for {Info.ParkTicks} ticks: {now} refinery(ies) built without claiming it, at tick {world.WorldTick}";
						Log.Write("debug", parked);
						OpenRA.Mods.CA.AIUtils.BotDebug(parked);
					}
#endif
				}
			}
			else
				wanting = (-1, refineryCells.Count);

			// Telemetry (EX-0): a debug.log line whenever the target field changes, so a batch shows where each bot
			// wanted to expand and why. BotDebug alone only reaches the in-game chat.
			if (Target is FieldScore t && t.Index != previous)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				{
					var line = string.Format("AI ({0}): EX-0 target field {1} at {2}: value {3}, hops {4}, payback {5} ticks, threat {6}, score {7:F4} ({8} fields) at tick {9}",
						player.ClientIndex, t.Index, t.Center, t.Value, t.Hops, t.PaybackTicks, t.Threat, t.Score, scores.Count, world.WorldTick);
					Log.Write("debug", line);
					OpenRA.Mods.CA.AIUtils.BotDebug(line);
				}
#endif
			}

			// Greedy expansion: ask for the next construction MCV right away; the engine module would wait for its
			// high cash trigger first. LastScores is this tick's fresh list, so a freed field is seen immediately.
			SlowCallMark(SlowMarkClaims);
			if (Info.DriveMcvRequests)
				RequestMcv(bot);
			SlowCallMark(SlowMarkMcv);

			// CB_frontier_observe (P3a): the read-only shadow advances on this pass — a re-plan that returned
			// early never reached the field evidence, and the shadow's counters simply wait for the next one.
			if (Info.UseFrontierObservation)
				UpdateFrontierShadow(lawClaims, refineryCells, defences, producers, forwardAssets);
		}

		// ----- CB_frontier_observe (P3a): read-only shadow of the protected-frontier stage machine -----
		// DESIGN_2026-10-12_protected_frontier §2/§6/§7.1. Observation only: the ledger re-reads the
		// same evidence the pass just computed for its own decisions — it records what the baseline
		// crawl/refinery law already does and publishes nothing back. No claims, no provider output,
		// no order/budget/RNG/iteration effects. Every allocation lives behind UseFrontierObservation;
		// an absent observer resolves once to an empty array and the ledger stays free.

		/// <summary>
		/// Flat P3a constants — the design's tiered lines arrive with P3b+; the shadow reads the most
		/// permissive bound of each so observation censors as little as possible. Pure, for the tests.
		/// </summary>
		public static class FrontierObserveCA
		{
			public const int StageDeadlineTicks = 9000;    // FrontierStageDeadline easy bound (§7); CLAIM/ARM use half
			public const int MaxActive = 3;                // FrontierMaxActive hard bound
			public const int CoverMinValue = 450;          // FrontierCoverMinValue easy bound (§7: uncalibrated admission)
			public const int RadiusCells = 14;             // FrontierRadiusCells flat
			public const int RecordCap = 32;               // FrontierRecordCap flat (live + retired)
			public const int WatchCap = 64;                // FrontierWatchCap flat per record
			public const int LossRingCap = 16;             // FrontierLossRingCap flat
			public const int FreezeReplans = 12;           // FrontierFreezeReplans flat
			public const int SoftRetreatReplans = 3;       // FrontierSoftRetreatReplans flat
			public const int BackoffTicks = 6000;          // FrontierBackoffTicks easy bound
			public const int MaxBackoffEpisodes = 3;       // FrontierMaxBackoffEpisodes flat
			public const int ReentryReplans = 4;           // FrontierReentryReplans flat
			public const int LossesToPark = 2;             // LossesToPark hard bound
			public const int LossCellRadiusCells = 4;      // LossCellRadiusCells flat
			public const int ParityResumeMarginPct = 10;   // FrontierParityResumeMarginPct flat
			public const int MaxStalls = 2;                // §2: two stalls on one field retire it for the match

			/// <summary>§2: CLAIM and ARM run at half the stage deadline; EXTEND and COVER at the full one. Pure, for the tests.</summary>
			public static int StageDeadline(string stage, int deadlineTicks) =>
				stage is "claim" or "arm" ? deadlineTicks / 2 : deadlineTicks;

			/// <summary>§6 backoff ladder: the second episode doubles the park, the third and later quadruple it. Pure, for the tests.</summary>
			public static int BackoffTicksFor(int episode, int backoffTicks) =>
				backoffTicks * (episode <= 1 ? 1 : episode == 2 ? 2 : 4);

			/// <summary>§2: a stage retires when its immutable entry tick aged past its deadline. Pure, for the tests.</summary>
			public static bool DeadlineExpired(int entryTick, int now, int deadlineTicks) => now - entryTick >= deadlineTicks;

			/// <summary>
			/// §2 observed-completion projection: the shadow advances a stage when the baseline pass's own
			/// evidence resolves it — claim wanted (EXTEND), refinery completed (CLAIM), cover met (COVER),
			/// producer completed (ARM; its deadline resolves to HOLD by a separate rule, never a stall).
			/// Pure, for the tests.
			/// </summary>
			public static bool StageCompleted(string stage, bool claimWanted, bool refineryClaimed, bool coverMet, bool producerCompleted) =>
				stage switch
				{
					"extend" => claimWanted,
					"claim" => refineryClaimed,
					"cover" => coverMet,
					"arm" => producerCompleted,
					_ => false,
				};

			/// <summary>§6 censor labels — a refused admission or a saturated watch emits its reason, never silence. Pure, for the tests.</summary>
			public static string CensorReason(bool recordCapFull, bool maxActive, bool watchOverflow) =>
				recordCapFull ? "record_cap_full" : maxActive ? "max_active" : watchOverflow ? "watch_overflow" : null;
		}

		sealed class FrontierShadowRecord
		{
			public string Stage = "extend";
			public int StageEntryTick;
			public int Stalls;
			public int Episodes;
			public int FreezeReplans;
			public int SoftReplans;
			public int ReentryReplans;
			public int ParkedUntil;
			public int MissedWatchPass;
			public int UnknownLosses;
			public int RebuildsThisEpisode;
			public bool FieldGone;
			public bool WatchOverflowEmitted;
			public readonly Dictionary<uint, CPos> Watched = new();
			public readonly List<CPos> LostCells = new();
		}

		IBotFrontierStageObserver[] frontierObservers;
		IBotFrontierStageObserver[] FrontierObservers =>
			frontierObservers ??= world.WorldActor.TraitsImplementing<IBotFrontierStageObserver>().ToArray();

		// Lazy, per §7.1: the ledger allocates only under the flag — disarmed is bit-identical
		// (a single bool read per re-plan).
		Dictionary<int, FrontierShadowRecord> frontierRecords;
		HashSet<(int Field, string Reason)> frontierDeclines;
		Dictionary<uint, CPos> frontierWatchScratch;
		List<CPos> frontierLostScratch;

		void EmitFrontier(CPos cell, string stage, int cover, int risk, string reason, int episode)
		{
			var row = new FrontierStageRow(cell, stage, cover, risk, reason, episode, 0);
			foreach (var observer in FrontierObservers)
				observer.FrontierStageChanged(player, world.WorldTick, in row);
		}

		void EnterFrontier(FrontierShadowRecord rec, CPos cell, string stage, string reason, int cover, int risk)
		{
			rec.Stage = stage;
			rec.StageEntryTick = world.WorldTick;
			EmitFrontier(cell, stage, cover, risk, reason, rec.Episodes);
		}

		void RetireFrontier(FrontierShadowRecord rec, CPos cell, string reason, int cover, int risk)
		{
			// §2/§6: a stall-class retire counts stalls, not losses; every retire parks the field for the
			// episode-scaled backoff — unless two stalls landed, the episode cap is hit, or the field is
			// simply gone (a vanished field can never re-enter, so it abandons straight away).
			if (reason is "stall" or "freeze_timeout" or "soft_retreat")
				rec.Stalls++;

			var episodes = rec.Episodes + 1;
			if (reason != "field_vanished" && rec.Stalls < FrontierObserveCA.MaxStalls && episodes <= FrontierObserveCA.MaxBackoffEpisodes)
			{
				rec.Episodes = episodes;
				rec.RebuildsThisEpisode = 0;
				rec.LostCells.Clear();
				rec.ReentryReplans = 0;
				rec.ParkedUntil = world.WorldTick + FrontierObserveCA.BackoffTicksFor(episodes, FrontierObserveCA.BackoffTicks);
				EnterFrontier(rec, cell, "backoff", reason, cover, risk);
			}
			else
				EnterFrontier(rec, cell, "abandoned", reason, cover, risk);
		}

		bool UpdateFrontierWatch(FrontierShadowRecord rec, CPos cell, long radiusSq,
			List<(uint Id, CPos Cell, int Value)> forwardAssets, int cover, int risk)
		{
			// §7.2: a record watches the own buildings inside its radius — ids absent across two
			// consecutive passes count as `unknown` losses (never `killed`; the V2 cause channel is a
			// cross-check, not runtime input). Pooled losses inside the loss-cell radius force backoff.
			frontierWatchScratch.Clear();
			if (forwardAssets != null)
				foreach (var a in forwardAssets)
					if ((a.Cell - cell).LengthSquared <= radiusSq)
						frontierWatchScratch[a.Id] = a.Cell;

			frontierLostScratch.Clear();
			foreach (var kv in rec.Watched)
				if (!frontierWatchScratch.ContainsKey(kv.Key))
					frontierLostScratch.Add(kv.Value);

			rec.MissedWatchPass = frontierLostScratch.Count > 0 ? rec.MissedWatchPass + 1 : 0;
			var pooled = false;
			if (rec.MissedWatchPass >= 2)
			{
				rec.MissedWatchPass = 0;
				rec.UnknownLosses += frontierLostScratch.Count;
				var lossRadiusSq = (long)FrontierObserveCA.LossCellRadiusCells * FrontierObserveCA.LossCellRadiusCells;
				foreach (var kv in rec.Watched)
					if (!frontierWatchScratch.ContainsKey(kv.Key))
					{
						if (rec.LostCells.Count < FrontierObserveCA.LossRingCap)
							rec.LostCells.Add(kv.Value);
						else if (!rec.WatchOverflowEmitted)
						{
							rec.WatchOverflowEmitted = true;
							EmitFrontier(cell, rec.Stage, cover, risk, "watch_overflow", rec.Episodes);
						}
					}

				foreach (var id in rec.Watched.Keys.ToArray())
					if (!frontierWatchScratch.ContainsKey(id))
						rec.Watched.Remove(id);
				pooled = frontierLostScratch.Any(c => frontierLostScratch.Count(o => (o - c).LengthSquared <= lossRadiusSq) >= FrontierObserveCA.LossesToPark);
			}

			foreach (var kv in frontierWatchScratch)
			{
				if (rec.Watched.ContainsKey(kv.Key))
					continue;
				if (rec.Watched.Count >= FrontierObserveCA.WatchCap)
				{
					if (!rec.WatchOverflowEmitted)
					{
						rec.WatchOverflowEmitted = true;
						EmitFrontier(cell, rec.Stage, cover, risk, "watch_overflow", rec.Episodes);
					}

					break;
				}

				rec.Watched[kv.Key] = kv.Value;
				if (rec.LostCells.Contains(kv.Value))
					rec.RebuildsThisEpisode++;
			}

			return pooled;
		}

		void UpdateFrontierShadow(bool lawClaims, List<CPos> refineryCells,
			List<(CPos Cell, int Value)> defences, List<CPos> producers, List<(uint Id, CPos Cell, int Value)> forwardAssets)
		{
			if (FrontierObservers.Length == 0)
				return;

			frontierRecords ??= new();
			frontierDeclines ??= new();
			frontierWatchScratch ??= new();
			frontierLostScratch ??= new();

			var tick = world.WorldTick;
			var radiusSq = (long)FrontierObserveCA.RadiusCells * FrontierObserveCA.RadiusCells;
			var ratio = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.CombatRatioPct;
			var floor = ScalingParityFloor;
			var frozen = ratio.HasValue && ratio.Value < floor;
			var resumed = !ratio.HasValue || ratio.Value >= floor + FrontierObserveCA.ParityResumeMarginPct;
			var soft = ratio.HasValue && ratio.Value < floor / 2;
			var aimTarget = Target?.Index ?? -1;
			var aimClaim = wantsRefinery && claimField is FieldScore cf ? cf.Index : -1;

			var live = 0;
			foreach (var r in frontierRecords.Values)
				if (r.Stage is not "backoff" and not "abandoned")
					live++;

			foreach (var kv in initialCenters)
			{
				var i = kv.Key;
				var cell = kv.Value;
				var aimed = aimTarget == i || aimClaim == i;
				var claimWanted = aimClaim == i || (lawClaims && wantsRefinery && aimTarget == i);
				var claimed = Claimed(cell, refineryCells, Info.ClaimRadiusCells);
				var cover = defences == null ? 0 : defences.Where(d => (d.Cell - cell).LengthSquared <= radiusSq).Sum(d => d.Value);
				var risk = forwardAssets == null ? 0 : forwardAssets.Where(a => (a.Cell - cell).LengthSquared <= radiusSq).Sum(a => a.Value);
				var producer = producers != null && producers.Any(p => (p - cell).LengthSquared <= radiusSq);
				var hasIndice = resourceMap.GetIndice(i) != null;

				if (!frontierRecords.TryGetValue(i, out var rec))
				{
					// §5 start evidence is the baseline aim itself — the shadow only records fields the
					// planner is already driving at; caps decline once per (field, reason) per §6.
					if (!aimed)
						continue;

					var decline = FrontierObserveCA.CensorReason(
						frontierRecords.Count >= FrontierObserveCA.RecordCap,
						live >= FrontierObserveCA.MaxActive,
						false);
					if (decline != null)
					{
						if (frontierDeclines.Add((i, decline)))
							EmitFrontier(cell, "extend", cover, risk, decline, 0);
						continue;
					}

					rec = new FrontierShadowRecord { StageEntryTick = tick };
					frontierRecords[i] = rec;
					live++;
					EmitFrontier(cell, "extend", cover, risk, "aimed", 0);
					continue;
				}

				switch (rec.Stage)
				{
					case "abandoned":
						break;
					case "backoff":
						// §6: re-entry needs the §5 gates (the aim) to hold for FrontierReentryReplans
						// consecutive re-plans after the park expires; a lost aim resets the count.
						if (tick >= rec.ParkedUntil)
						{
							rec.ReentryReplans = aimed ? rec.ReentryReplans + 1 : 0;
							if (rec.ReentryReplans >= FrontierObserveCA.ReentryReplans && aimed)
								EnterFrontier(rec, cell, "extend", "reentry", cover, risk);
						}

						break;
					default:
						if (!hasIndice)
						{
							// §2: a field gone from the resource model retires early stages without a
							// loss; completed assets past CLAIM hold frozen — one transition, then quiet.
							if (!rec.FieldGone)
							{
								rec.FieldGone = true;
								if (rec.Stage is "extend" or "claim")
									RetireFrontier(rec, cell, "field_vanished", cover, risk);
								else
									EnterFrontier(rec, cell, "hold", "field_vanished", cover, risk);
							}

							break;
						}

						// §5/§2: below the parity floor the outpost freezes (a per-re-plan counter that
						// only resets at floor + margin); below half the floor a soft retreat builds.
						if (frozen)
							rec.FreezeReplans++;
						else if (resumed)
							rec.FreezeReplans = 0;

						rec.SoftReplans = soft ? rec.SoftReplans + 1 : 0;
						if (rec.FreezeReplans >= FrontierObserveCA.FreezeReplans)
						{
							RetireFrontier(rec, cell, "freeze_timeout", cover, risk);
							break;
						}

						if (rec.SoftReplans >= FrontierObserveCA.SoftRetreatReplans)
						{
							RetireFrontier(rec, cell, "soft_retreat", cover, risk);
							break;
						}

						if (UpdateFrontierWatch(rec, cell, radiusSq, forwardAssets, cover, risk))
						{
							RetireFrontier(rec, cell, "losses", cover, risk);
							break;
						}

						if (rec.Stage == "hold")
							break;

						var deadline = FrontierObserveCA.StageDeadline(rec.Stage, FrontierObserveCA.StageDeadlineTicks);
						if (FrontierObserveCA.DeadlineExpired(rec.StageEntryTick, tick, deadline))
						{
							// §2: ARM is optional — its deadline resolves to HOLD, never a stall.
							if (rec.Stage == "arm")
								EnterFrontier(rec, cell, "hold", "arm_deadline", cover, risk);
							else
								RetireFrontier(rec, cell, "stall", cover, risk);
							break;
						}

						if (FrontierObserveCA.StageCompleted(rec.Stage, claimWanted, claimed, cover >= FrontierObserveCA.CoverMinValue, producer))
						{
							var next = rec.Stage switch
							{
								"extend" => "claim",
								"claim" => "cover",
								"cover" => "arm",
								_ => "hold",
							};
							EnterFrontier(rec, cell, next, rec.Stage switch
							{
								"extend" => "claim_wanted",
								"claim" => "refinery_completed",
								"cover" => "cover_completed",
								_ => "producer_completed",
							}, cover, risk);
						}

						break;
				}
			}
		}

		/// <summary>
		/// REF-1 B1: the planner's own crawl-supply want — while the crawl target's field sits beyond reach and no
		/// anchor is claimable in reach, the cheapest crawl-eligible building should be produced and placed to close
		/// the gap. Power demand alone was the only supply before, and it retired the moment a bigger power plant
		/// unlocked (the trace's frontier freeze). Pure, for the tests.
		/// </summary>
		public static bool LinkBuildingWanted(bool driveBaseCrawl, int? targetHops, int claimableAnchorsInReach, bool linkAvailable) =>
			driveBaseCrawl && linkAvailable && targetHops > 0 && claimableAnchorsInReach == 0;

		// This deliberately does not map a ResourceIndice to a resource component.
		// The only exception is the proven absence of a current production option
		// or queued refinery work in the player's own production queues.
		public static int CrawlRefineryBlockCount(int globalCount, bool enabled, Func<bool> hasRefineryWorkOrOption) =>
			enabled && globalCount > 0 && !hasRefineryWorkOrOption() ? 0 : globalCount;

		// Shared work accounting for the planner and optional A7 revalidation.
		// The budget counts inspected own records, not global enumeration or elapsed time.
		internal sealed class CrawlRefineryCensusBudget
		{
			int tick = -1;
			int remaining;

			public bool Open(int now)
			{
				if (now < 0 || now < tick)
					return false;

				if (now != tick)
				{
					tick = now;
					remaining = CrawlRefineryCensusWorkLimit;
				}

				return remaining > 0;
			}

			public bool Take()
			{
				if (remaining <= 0)
					return false;

				remaining--;
				return true;
			}
		}

		// Read-only census scope is deliberately broader than exact production
		// admission. Stock parallel and exact Larva queues retain the base list
		// and tech set; Larva's egg slots track queued work, not a delivery list.
		// Bulk, active Starport and arbitrary subclasses still need a separate
		// observation contract; never infer absence from an unsupported queue.
		internal static bool CrawlCensusSupportsQueueType(Type type) =>
			type == typeof(ProductionQueue) || type == typeof(ClassicProductionQueue)
			|| type == typeof(ParallelProductionQueue) || type == typeof(ClassicParallelProductionQueue)
			|| type == typeof(LarvaProductionQueue);

		// This is an absence check for one known disabled shared queue, not a
		// general Starport admission/delivery adapter. Pending orders are checked
		// separately before using it. Any staged/queued work remains Unknown.
		internal static bool CrawlCensusCanSkipDisabledStarport(bool enabled, bool hasQueuedItem,
			int collecting, int pending, int active) =>
			!enabled && !hasQueuedItem && collecting == 0 && pending == 0 && active == 0;

		// A complete authored candidate set allows bounded direct membership checks.
		// Every check uses current CanBuild; no negative tech/queue result is cached.
		// On exhaustion preserve the veto. Null uses the original raw-key walk.
		internal static bool CrawlCensusHasRefineryOption<T>(IReadOnlyCollection<T> producible,
			IReadOnlyCollection<T> refineryCandidates, Func<T, bool> isRefinery,
			Func<T, bool> canBuild, Func<bool> takeWork)
		{
			if (refineryCandidates != null && refineryCandidates.Count < producible.Count)
			{
				foreach (var candidate in refineryCandidates)
					if (!takeWork() || canBuild(candidate))
						return true;

				return false;
			}

			foreach (var candidate in producible)
				if (!takeWork() || (isRefinery(candidate) && canBuild(candidate)))
					return true;

			return false;
		}

		// Pending producer logs are keyed by actor, not queue. Only remember a
		// completed negative probe within this one synchronous census invocation.
		// A positive or deferred result is never cached as absence.
		internal static bool CrawlCensusPendingBlocks(HashSet<uint> confirmedNoPending, uint producer, Func<bool> probe)
		{
			if (confirmedNoPending.Contains(producer))
				return false;

			if (probe())
				return true;

			confirmedNoPending.Add(producer);
			return false;
		}

		internal static ActorInfo[] CrawlCensusCandidatesForCategory(IEnumerable<ActorInfo> candidates, string queueType,
			ISet<string> retainedNames) => candidates.Where(a => BuildableInfo.GetTraitForQueue(a, queueType) != null
				|| retainedNames.Contains(a.Name)).ToArray();

		bool HasRefineryWorkOrOption()
		{
			if (!crawlRefineryCensusBudget.Open(world.WorldTick))
				return true;

			Func<bool> takeWork = crawlRefineryCensusBudget.Take;
			if (baseBuilders == null)
				return true;

			var hasEnabledBuilder = false;
			foreach (var builder in baseBuilders)
			{
				if (!takeWork())
					return true;

				hasEnabledBuilder |= builder.IsTraitEnabled();
			}

			if (!hasEnabledBuilder || crawlCensusRefineryNames == null)
				return true;

			// The builder's aggregate can lag cancellation or transfer. Classify
			// actual queue contents and pending orders against the rules catalogue.
			bool IsRefinery(ActorInfo info) => info == null || crawlCensusRefineryNames.Contains(info.Name)
				|| !world.Map.Rules.Actors.ContainsKey(info.Name);

			bool IsRefineryOrder(string name) => string.IsNullOrEmpty(name)
				|| !world.Map.Rules.Actors.TryGetValue(name, out var info) || IsRefinery(info);

			// Several Classic queues share the player actor. Scan its same
			// pending logs only once; never share this set with a later admission.
			var confirmedNoPending = new HashSet<uint>();
			foreach (var pair in world.ActorsWithTrait<ProductionQueue>())
			{
				if (pair.Actor.Owner != player)
					continue;

				if (!takeWork())
					return true;

				var queue = pair.Trait;
				bool PendingOrDeferred()
				{
					foreach (var builder in baseBuilders)
						if (!takeWork() || builder.HasPendingProducerOrderOrCensusDeferred(pair.Actor, world.WorldTick, IsRefineryOrder, takeWork))
							return true;

					return false;
				}

				if (CrawlCensusPendingBlocks(confirmedNoPending, pair.Actor.ActorID, PendingOrDeferred))
					return true;

				if (!CrawlCensusSupportsQueueType(queue.GetType()))
				{
					// D2k declares the Starport queue on Player, including players
					// without a Starport producer. It cannot be an unconditional veto.
					if (queue.GetType() == typeof(StarportBatchProductionQueue)
						&& queue is StarportBatchProductionQueue starport
						&& CrawlCensusCanSkipDisabledStarport(starport.Enabled, starport.CurrentItem() != null,
							starport.CollectingCount, starport.PendingBatchCount, starport.ActiveBatchCount))
						continue;

					return true;
				}

				foreach (var item in queue.AllQueued())
					if (!takeWork() || IsRefinery(item.ActorInfo))
						return true;

				if (!queue.Enabled)
					continue;

				var candidates = queue.Info.Type != null && crawlCensusRefineriesByQueueType != null
					&& crawlCensusRefineriesByQueueType.TryGetValue(queue.Info.Type, out var categoryCandidates)
					? categoryCandidates : crawlCensusRefineryCandidates;
				// With an empty complete catalogue the option helper would return
				// false regardless of current production-trait state. Pending orders
				// and every actual queued item have already been checked above.
				if (candidates != null && candidates.Length == 0)
					continue;

				// Match the pinned base AllItems/BuildableItems production-trait guard.
				// Charge the raw entries instead of the lazily filtered option yields.
				var hasMatchingProduction = false;
				var hasEnabledProduction = false;
				foreach (var production in pair.Actor.TraitsImplementing<Production>())
				{
					if (!takeWork())
						return true;

					if (!production.Info.Produces.Contains(queue.Info.Type))
						continue;

					hasMatchingProduction = true;
					hasEnabledProduction |= !production.IsTraitDisabled;
				}

				if (hasMatchingProduction && !hasEnabledProduction)
					continue;

				if (CrawlCensusHasRefineryOption(queue.Producible.Keys,
					candidates, IsRefinery, queue.CanBuild, takeWork))
					return true;
			}

			return false;
		}

		/// <summary>
		/// NW-REGRESS-01 (DEV crawl-want line): why <see cref="LinkBuildingWanted"/> is false, the first failing term in this order, or "wanted" when it is true. Pure, pinned against LinkBuildingWanted
		/// over the whole input grid by the tests (LinkBuildingWanted == (LinkWantOffReason == "wanted")).
		/// </summary>
		public static string LinkWantOffReason(bool driveBaseCrawl, int? targetHops, int claimableAnchorsInReach, bool linkAvailable)
		{
			if (!driveBaseCrawl)
				return "drive_crawl_off";

			if (!linkAvailable)
				return "no_link_building";

			if (targetHops == null)
				return "no_target_field";

			if (targetHops <= 0)
				return "target_in_reach";

			if (claimableAnchorsInReach != 0)
				return "claimable_anchors_in_reach";

			return "wanted";
		}

		// DEV only: the reason the crawl want is off, logged when it changes and at most once per 1500 ticks otherwise (the NW run showed 0 own buildings within 30 cells of the centre: this names the gate).
#if CAMEO_DEV_LOGGING
		string lastLinkWantOffReason;
		int nextLinkWantOffLogTick;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void LinkWantOffLog(int? targetHops, int claimable, string linkName)
		{
#if CAMEO_DEV_LOGGING
			var reason = LinkWantOffReason(Info.DriveBaseCrawl, targetHops, claimable, linkName != null);
			var now = world.WorldTick;
			if (reason == lastLinkWantOffReason && now < nextLinkWantOffLogTick)
				return;

			lastLinkWantOffReason = reason;
			nextLinkWantOffLogTick = now + 1500;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-WANT off, reason {reason}, hops {(targetHops.HasValue ? targetHops.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none")}, claimable anchors in reach {claimable}, link building {linkName ?? "none"}, tick {now}");
#endif
		}

		// DEV only (NW-REGRESS-01, Orchestrator order for the leave-one-out): the EFFECTIVE crawl switch states of this bot, so a duel log shows which rows were live. The rows are coupled
		// (crawl_advance_only gates crawl_ally_anchor, crawl_target_sticky gates crawl_sticky_expiry, every one needs the field-coverage law), so the yaml alone does not tell. Polled every 25 ticks,
		// logged on the first poll and whenever a state changes (the law turns on once the anchors exist). Reads only; no release build contains any of it.
#if CAMEO_DEV_LOGGING
		string lastCrawlSwitchState;
		int nextCrawlSwitchPollTick;
#endif

		/// <summary>The text of the CRAWL-SWITCHES DEV line. Pure, for the tests.</summary>
		public static string CrawlSwitchStateText(bool lawActive, bool advanceOnly, bool allyAnchor, bool targetSticky, bool stickyExpiry, bool pauseBound, int capCells)
		{
			static string S(bool on) => on ? "on" : "off";
			return $"law {S(lawActive)}, crawl_advance_only {S(advanceOnly)}, crawl_ally_anchor {S(allyAnchor)}, crawl_target_sticky {S(targetSticky)}, crawl_sticky_expiry {S(stickyExpiry)}, crawl_pause_bound {S(pauseBound)}, cap {capCells.ToString(System.Globalization.CultureInfo.InvariantCulture)} cells";
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CrawlSwitchStateLog()
		{
#if CAMEO_DEV_LOGGING
			var now = world.WorldTick;
			if (now < nextCrawlSwitchPollTick)
				return;

			nextCrawlSwitchPollTick = now + 25;
			var state = CrawlSwitchStateText(LawActive, CrawlAdvanceOnlyOn, CrawlAllyAnchorOn, CrawlTargetStickyOn, CrawlStickyExpiryOn, CrawlPauseBoundOn, CrawlMaxDistanceCells());
			if (state == lastCrawlSwitchState)
				return;

			lastCrawlSwitchState = state;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-SWITCHES {state}, tick {now}");
#endif
		}

		/// <summary>
		/// REF-1: a pending anchor commit clears on expiry or the moment its refinery landed (the anchor is
		/// served). Pure, for the tests.
		/// </summary>
		public static bool PendingCommitCleared(int tick, int until, bool served) => tick >= until || served;

		/// <summary>
		/// REF-1: a refinery is wanted only while claimable anchors outnumber refineries already in production —
		/// never by comparing totals (a duplicate stacked at home must not spend a forward anchor's quota).
		/// Pure, for the tests.
		/// </summary>
		public static bool AnchorRefineryWanted(int claimable, int queued) => claimable > queued;

		/// <summary>
		/// REF-1 loop guard: the same anchor wanted replan after replan with no refinery gained and none in
		/// production counts a stuck re-plan; anything else restarts the count. `max` of 0 disables parking.
		/// Pure, for the tests.
		/// </summary>
		public static (int Replans, bool Park) AnchorStuckNext(bool sameAnchor, int refineryCount,
			int previousRefineries, int queued, int previousReplans, int maxReplans)
		{
			var replans = sameAnchor && refineryCount <= previousRefineries && queued == 0 ? previousReplans + 1 : 0;
			return (replans, maxReplans > 0 && replans >= maxReplans);
		}

		/// <summary>
		/// ref_park_evaluated_only: <see cref="AnchorStuckNext"/>, except that with <paramref name="evaluatedOnly"/> a re-plan in which the building queue did not offer the refinery
		/// (<paramref name="offered"/> false) is not a failed claim: the count stands (restarts when a refinery was gained, one is in production or the anchor changed) and the anchor is never parked by it.
		/// Off = AnchorStuckNext exactly. Pure, for the tests.
		/// </summary>
		public static (int Replans, bool Park) AnchorStuckEvaluated(bool evaluatedOnly, bool offered, bool sameAnchor, int refineryCount,
			int previousRefineries, int queued, int previousReplans, int maxReplans)
		{
			if (!evaluatedOnly || offered)
				return AnchorStuckNext(sameAnchor, refineryCount, previousRefineries, queued, previousReplans, maxReplans);

			var progress = refineryCount > previousRefineries || queued > 0;
			return (sameAnchor && !progress ? previousReplans : 0, false);
		}

		/// <summary>
		/// R7: under the anchor law the field claim is always null and the law's want carries through; classic
		/// claims the best in-reach field and wants a refinery exactly when one exists. Pure, for the tests.
		/// </summary>
		public static (FieldScore? Claim, bool Want) ClaimSelection(bool lawActive, bool lawWanted, FieldScore? bestClaim) =>
			lawActive ? (null, lawWanted) : (bestClaim, bestClaim.HasValue);

		void UpdateCrawlWant((ActorInfo Info, int Cost, int BuildTicks) link, (ActorInfo Info, int Cost, int BuildTicks) defence,
			List<CPos> buildingTiles, List<CPos> buildingCells, List<(CPos Cell, int Value)> guards, List<(CPos Cell, int Value)> defences)
		{
			// crawl_pause_bound (CM FIX of 792de339): the pause clock is carried only through a plan that reaches the pause block at the end of this method; every earlier return
			// (no link wanted, beyond the crawl cap, ...) leaves it reset, so a pause is always one unbroken run of threat refusals.
			var pauseCarry = crawlPauseSince;
			crawlPauseSince = -1;
			crawlWantBypassedRefineryGate = false;
			wantedLinkBuilding = null;
			crawlRefusalRunsClock = false;
			crawlOwnQueueRefused = false;
			safetyParityRefused = false;
			wantWasMandatory = false;
			crawlTargetEdge = null;
			crawlFrontierAnchor = null;
			wantedFrontDefence = null;
			frontDefenceCell = null;
			expansionDefenceSelected = null;
			protectionRequests.Clear();
			scoutInterestCells.Clear();

			// crawl_goal_scout (F6c): the committed goal's field that has not been in our vision for the learned time is published as scout interest (the existing seam), before any gate can end the plan.
			AddCrawlGoalScoutInterest();

			// One queue scan serves the claim reconciles below (TF-1's and the front defence's).
			IReadOnlyDictionary<object, HashSet<string>> inflightByOwner = null;
			if ((Info.BoundCrawlLinkSupply && crawlAllowance.HasClaims) || frontDefenceClaim != null)
				inflightByOwner = QueuedItemNamesByProducer();

			if (Info.BoundCrawlLinkSupply && crawlAllowance.HasClaims)
			{
				// TF-1: reconcile outstanding claims against the real queues every re-plan — a pending
				// intent that entered production becomes paid; one that never arrived drops uncharged.
				// CRAWL-LINK-01 F2: the claims that become paid queue for the per-bot ledger, which takes them at the TF-1 measure below (a plan that ends at an earlier gate keeps them queued).
				crawlAllowance.Reconcile(inflightByOwner, Info.OptionalLinkPendingReplans, crawlLinkPaidPending);
			}

			// CRAWL-SAFETY: the front-defence claim frees the moment its item leaves the claimant's
			// queue — it landed (cover decides next plan) or was cancelled (the want re-admits).
			if (!expansionDefenceClaim.Active && frontDefenceClaim is { } claimedDefence
				&& !(inflightByOwner.TryGetValue(claimedDefence.Owner, out var claimedItems) && claimedItems.Contains(claimedDefence.Item)))
			{
				frontDefenceClaim = null;
			}

			// A general opportunity may still be useful to MCV and assist consumers.
			// It is not permission to spend on crawl links outside our crawl domain.
			if (CrawlFieldLookaheadOn && Target is FieldScore proposed && !CrawlLookaheadEligible(proposed))
			{
#if CAMEO_DEV_LOGGING
				LogCrawlStartRefusal(proposed, buildingCells);
#endif
				// crawl_goal_commit: the goal is split from the link; a goal inside the crawl cap passes even outside the start hop window (the DEV line above states the window numbers either way;
				// the refusal below is for every other target).
				if (!CrawlGoalAdmits(proposed))
				{
					if (CrawlDecisionLogOn)
						RecordCrawlRefusal(CrawlStartRefusalReason(proposed), proposed);

					frontSafety.ResetCorridor();
					return;
				}
			}

			var crawlRefineryBlocks = CrawlRefineryBlockCount(claimableAnchorsInReach,
				CrawlAdvanceOnlyOn && Info.CrawlUnbuildableRefineryDoesNotBlock && Target?.Hops > 0 && link.Info != null,
				HasRefineryWorkOrOption);

			// crawl_forward (F6a): a committed goal that still needs links is crawled toward whether or not a refinery anchor is claimable in reach; the refinery keeps its place in the queue.
			var blocksBeforeForward = crawlRefineryBlocks;
			crawlRefineryBlocks = CrawlForwardBlocks(crawlRefineryBlocks, link.Info != null);
			crawlWantForward = crawlRefineryBlocks != blocksBeforeForward;
			if (crawlWantForward)
				RecordCrawlForward(claimableAnchorsInReach, link.Info?.Name);

			if (!LinkBuildingWanted(Info.DriveBaseCrawl, Target?.Hops, crawlRefineryBlocks, link.Info != null))
			{
				LinkWantOffLog(Target?.Hops, crawlRefineryBlocks, link.Info?.Name);
				if (CrawlDecisionLogOn)
					RecordCrawlRefusal(LinkWantOffReason(Info.DriveBaseCrawl, Target?.Hops, crawlRefineryBlocks, link.Info != null), Target);

				// TF-1: the ledger survives a want that blinks off — only a different target field
				// opens a fresh episode, so an off/on flap can never re-open the allowance.
				frontSafety.ResetCorridor();
				return;
			}

			crawlWantBypassedRefineryGate = claimableAnchorsInReach > 0 && crawlRefineryBlocks == 0 && !crawlWantForward;

			// crawl_advance_only: a crawl whose target lies beyond the crawl cap of every own yard is not started (a committed crawl was admitted when it began).
			if (CrawlAdvanceOnlyOn && !(CrawlTargetStickyOn && crawlCommitIndex == Target.Value.Index)
				&& CrawlBeyondCap(Target.Value.Center, CrawlAnchorCells(), CrawlMaxDistanceCells()))
			{
				frontSafety.ResetCorridor();
				RecordCrawlRefusal("beyond_crawl_cap", Target);
				if (lastCrawlRefusal != "beyond crawl cap")
				{
					lastCrawlRefusal = "beyond crawl cap";
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-ADVANCE not started toward field {Target.Value.Index} at {Target.Value.Center}: beyond the crawl cap {CrawlMaxDistanceCells()} of every own yard, at tick {world.WorldTick}");
#endif
				}

				return;
			}

			crawlTargetEdge = LinkTargetEdge(fields, Target.Value, buildingTiles);

			// CRAWL-LINK-01 F3 (row crawl_link_in_reach): the frontier already has the field's edge in the claim reach, so a link cannot bring the refinery closer: no want, the target parks
			// (in_reach_no_link). Before the route search and every gate, so nothing is searched, charged or claimed for it.
			if (CrawlLinkInReachParks(buildingTiles))
			{
				frontSafety.ResetCorridor();
				return;
			}

			// crawl_route (CRAWL-LEARN-01 L2): the aim is the next waypoint of a path of buildable cells to the goal, so the chain goes around a cliff instead of aiming straight at it. No path = the goal is parked
			// and the reason logged; a search still running = no link yet (a few plans at most). The straight edge above stands only when the field is already in reach of the built route.
			if (ApplyCrawlRoute(buildingTiles, link.Info))
			{
				frontSafety.ResetCorridor();
				return;
			}

			// Mandatory power never consults a gate: a real deficit admits the (power-first) link
			// outright; under TF-1 its paid admission still charges the episode.
			var mandatoryPower = player.PlayerActor.TraitOrDefault<PowerManager>()?.ExcessPower < 0;
			// Only the new bypass path changes role classification. The ordinary
			// power/crawl policy and OFF path retain their existing semantics.
			if (crawlWantBypassedRefineryGate)
				mandatoryPower = CrawlBypassMandatoryPower(mandatoryPower, HasPositiveDefaultPower(link.Info));

			// CRAWL-FRONT-01 F1 fix-forward (Fable 57553252): under crawl_link_need the link can be a barracks or a scored producer, which must never ride the deficit bypass of the safety and admission gates.
			if (CrawlLinkNeedOn)
				mandatoryPower = CrawlBypassMandatoryPower(mandatoryPower, HasPositiveDefaultPower(link.Info));

			// CRAWL-SAFETY (S3): the front ledger evaluates the corridor — a farmed route parks the
			// target, the parity/scout/cover/escort gates may refuse the optional want; the published
			// escort request, scout cell and front-defence want ride as side effects either way.
			var frontier = FrontierAnchor(buildingTiles, crawlTargetEdge);
			var safetyAdmits = !Info.UseCrawlSafety
				|| UpdateCrawlSafety(link, defence, frontier, buildingCells, guards, defences);
			NoteCrawlAdmission(safetyAdmits, mandatoryPower, frontier, guards, defences); // CRAWL FULL COMMIT S1 row crawl_admission, DEV log only

			// crawl_pause_bound (Opus V08G ruling b): a crawl the safety gate keeps refusing for enemy value at the frontier or aim is paused for at most CrawlMaxPauseTicks, then the target
			// is parked and the commit released. Mandatory power never pauses (the link is wanted anyway); a crawl that is admitted, or refused for another reason, resets the pause.
			if (CrawlPauseBoundOn)
			{
				var pauseTick = world.WorldTick;
				if (crawlPauseField != Target.Value.Index)
				{
					crawlPauseField = Target.Value.Index;
					pauseCarry = -1;
				}

				// CRAWL-FIX-E X2 change 4: a parity refusal (hold row on) starts the same pause clock and ends at the same bound; its pause asks no escort (gate (c) alone does).
				crawlPauseSince = CrawlPauseStart(!mandatoryPower && !safetyAdmits && (safetyThreatRefused || safetyParityRefused), pauseCarry, pauseTick);
				if (CrawlPauseExpired(crawlPauseSince, pauseTick, CrawlMaxPauseTicks()))
				{
#if CAMEO_DEV_LOGGING
					if (safetyParityRefused)
						NoteParityPauseBound(crawlPauseSince);
#endif
					crawlParkedUntil[Target.Value.Index] = pauseTick + Info.CrawlPauseParkTicks;
					crawlParkWhy.Remove(Target.Value.Index);
					RecordCrawlRefusal("pause_bound_parked", Target);
					RecordCrawlGoalReleased("pause_bound_parked");
					crawlCommitIndex = -1;
					crawlPauseSince = -1;
					wantedLinkBuilding = null;
					frontSafety.ResetCorridor();
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): CRAWL-PAUSE ended: target field {Target.Value.Index} parked for {Info.CrawlPauseParkTicks} ticks after a pause of {CrawlMaxPauseTicks()} ticks ({safetyRefusal}), at tick {pauseTick}");
#endif
					return;
				}
			}

			if (!Info.BoundCrawlLinkSupply)
			{
				// REF-1 B1 legacy path: the want rides unbounded (switch-off keeps the traced behaviour);
				// CRAWL-SAFETY still gates it when armed, mandatory power aside.
				if (OptionalLinkAdmitted(mandatoryPower, safetyAdmits))
				{
					wantedLinkBuilding = link.Info.Name;
					wantWasMandatory = crawlWantBypassedRefineryGate && mandatoryPower;
					OpenCrawlAdmission();
				}
				else
				{
					// A refusal of the safety gate or the route budget is not a hold on something else the bot is building: the stall clock runs (crawl_goal_commit).
					// F3: a pure pace wait is a deliberate wait that decays on its own (the lead grows): the clock holds.
					crawlRefusalRunsClock = !crawlFrontPaceRefused;
					RecordCrawlRefusal(safetyRefusal ?? "optional_link_refused", Target);
				}

				return;
			}

			// TF-1: the episode keys on the target field's centre; the frontier→aim distance is the
			// route-progress measure (the same argmin LinkTargetEdge uses, summed over building tiles).
			crawlAllowance.ForTarget(Target.Value.Center);
			var distanceSq = crawlTargetEdge.HasValue && buildingTiles.Count > 0
				? buildingTiles.Min(b => (b - crawlTargetEdge.Value).LengthSquared) : -1;
			// CRAWL-LINK-01 F2 (row crawl_link_commitment; Fable N1): the ledger ages only at a plan that reaches this measure, as TF-1 counts its stall only here, so a link is never written off
			// on plans that could not see its progress. The queued paid links join after the aging (a link is not aged on the plan it joins). Progress below settles them.
			CrawlLinkCommitmentReplan(crawlLinkPaidPending);
			crawlLinkPaidPending.Clear();

			// F5 (Fable N2): the route progress is consumed only with a measured distance, so a measure that cannot count it keeps it for the next plan.
			if (crawlAllowance.NoteDistance(distanceSq, crawlTargetEdge, Info.OptionalLinkNonprogressReplans, CrawlGoalCommitOn, distanceSq >= 0 && ConsumeCrawlRouteProgress()))
				CrawlLinkCommitmentProgress(); // CRAWL-LINK-01 F2: frontier progress settles the per-bot ledger, whatever field the links were paid for

			// Mandatory power never consults the allowance: a real deficit admits the (power-first)
			// link outright; its paid admission still charges the episode.
			var allowanceAdmits = crawlAllowance.OptionalLinkAdmissible(link.Cost,
				Info.OptionalLinkCostAllowance, Info.OptionalLinkCountAllowance, distanceSq);

			// CRAWL-LINK-01 F2 (row crawl_link_commitment): the per-bot outstanding commitment over every field, on top of the per-target allowance (row off = always admits; nothing outstanding = admits).
			var commitAdmits = CrawlLinkCommitmentAdmits(link.Cost);
			var admissible = allowanceAdmits && commitAdmits && safetyAdmits;
			if (!OptionalLinkAdmitted(mandatoryPower, admissible))
			{
				var reason = !safetyAdmits ? safetyRefusal
					: allowanceAdmits ? "outstanding commitment"
					: crawlAllowance.Parked ? "route parked"
					: distanceSq < 0 ? "no frontier evidence"
					: crawlAllowance.AwaitingProgress > 0 ? "awaiting frontier progress"
					: "allowance spent";
				// The TF-1 allowance, the route park and the safety gate are budget refusals: the stall clock runs (crawl_goal_commit), so a spent allowance ends in a logged park of the goal, never in a dead crawl.
				// F3: a refusal that is only the pace (allowance and commitment admit) is a deliberate wait that decays on its own: the clock holds.
				crawlRefusalRunsClock = !(crawlFrontPaceRefused && allowanceAdmits && commitAdmits);
				RecordCrawlRefusal(reason ?? "safety_refused", Target);
				if (lastCrawlRefusal != reason)
				{
					lastCrawlRefusal = reason;
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					{
						var refusal = string.Format(
							"AI ({0}): TF-1 crawl link {1} REFUSED ({2}) target {3} aim {4} distSq {5} paid {6}/{7} count {8}/{9} stall {10} at tick {11}",
							player.ClientIndex, link.Info.Name, reason, Target.Value.Center, crawlTargetEdge, distanceSq,
							crawlAllowance.PaidCost, Info.OptionalLinkCostAllowance, crawlAllowance.PaidCount,
							Info.OptionalLinkCountAllowance, crawlAllowance.NonprogressReplans, world.WorldTick);
						Log.Write("debug", refusal);
						OpenRA.Mods.CA.AIUtils.BotDebug(refusal);
					}
#endif
				}

				return;
			}

			lastCrawlRefusal = null;
			wantedLinkBuilding = link.Info.Name;
			wantWasMandatory = mandatoryPower;
			OpenCrawlAdmission();
			crawlFrontierAnchor = FrontierAnchor(buildingTiles, crawlTargetEdge);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
			{
				var admitted = string.Format(
					"AI ({0}): TF-1 crawl link {1} ADMITTED{2} target {3} aim {4} distSq {5} paid {6}/{7} count {8}/{9} at tick {10}",
					player.ClientIndex, link.Info.Name, mandatoryPower ? " (mandatory power)" : "",
					Target.Value.Center, crawlTargetEdge, distanceSq, crawlAllowance.PaidCost,
					Info.OptionalLinkCostAllowance, crawlAllowance.PaidCount, Info.OptionalLinkCountAllowance, world.WorldTick);
				Log.Write("debug", admitted);
				OpenRA.Mods.CA.AIUtils.BotDebug(admitted);
			}
#endif
		}

		void UpdateExpansionRefineryDefence(List<ExpansionRefineryDefence.Refinery> refineries,
			(ActorInfo Info, int Cost, int BuildTicks) defence, List<(CPos Cell, int Value)> defences)
		{
			if (expansionDefenceClaim.Active)
			{
				var id = expansionDefenceClaim.RefineryId;
				var site = expansionDefenceClaim.Cell;
				var item = expansionDefenceClaim.Item;
				var operational = refineries != null && refineries.Any(r => r.Id == id && r.Approach == site && r.Operational);
				var covered = operational && defences != null && ExpansionRefineryDefence.Covered(site,
					FrontCoverRadiusLearned, Info.FrontCoverMinValue, defences);
				var wait = (int)Math.Min(int.MaxValue, Math.Max(1L, (long)Info.ReplanTicks * 2));
				var result = expansionDefenceClaim.Reconcile(world.WorldTick, wait, operational, covered, ExpansionDefenceQueueVerdict(item).SuppressCurrent);
				if (result == ExpansionDefenceClaim.Result.Hold)
				{
					wantedFrontDefence = item;
					frontDefenceCell = site;
					return;
				}
				if (result == ExpansionDefenceClaim.Result.Failed)
					expansionRefineryDefence.Failed(id, world.WorldTick, wait);
				frontDefenceClaim = null;
			}

			if (!ExpansionRefineryDefenceOn || refineries == null || defences == null)
				return;
			var pick = expansionRefineryDefence.Select(refineries, world.WorldTick, Info.CrawlNoAdvanceParkTicks,
				FrontCoverRadiusLearned, Info.FrontCoverMinValue, defences,
				c => txnDefenceYardCells != null && txnDefenceYardCells.Contains(c) ? Math.Max(1, threatProviders.MergedThreatAt(c)) : threatProviders.MergedThreatAt(c));
			if (wantedFrontDefence != null || frontDefenceClaim != null || defence.Info == null || pick == null)
				return;

			expansionDefenceSelected = pick.Value.Id;
			wantedFrontDefence = defence.Info.Name;
			frontDefenceCell = pick.Value.Cell;
		}

		/// <summary>
		/// CRAWL-SAFETY (FINDINGS_2026-10-12 S3): the per-replan front evaluation for the live corridor.
		/// Counts lost links near the frontier->aim segment (a farmed cell parks this target's route),
		/// applies the fog-fair army-parity gate, demands a scouted aim (bounded hold, the cell rides to
		/// the scout module as interest), and on a contested front demands defence cover then an escort
		/// before the optional link may be wanted. Publishes the escort request, the scout cell and the
		/// front-defence want as side effects; returns whether the OPTIONAL link admits — mandatory
		/// power bypasses every gate at the caller.
		/// </summary>
		bool UpdateCrawlSafety((ActorInfo Info, int Cost, int BuildTicks) link,
			(ActorInfo Info, int Cost, int BuildTicks) defence, CPos? frontier,
			List<CPos> buildingCells, List<(CPos Cell, int Value)> guards, List<(CPos Cell, int Value)> defences)
		{
			var tick = world.WorldTick;
			safetyRefusal = null;
			safetyThreatRefused = false;
			safetyParityRefused = false;
			crawlFrontPaceRefused = false;
			NoteCrawlAdmissionSource(CrawlAdmissionRule.SourceNone, 0);

			// (d) the corridor watch — own buildable-area cells near the frontier->aim segment whose
			// disappearance since the last re-plan is a lost link; a farmed cell parks this target's
			// route so another frontier gets the crawl (S3's rebuilt-15x farm).
			if (frontier.HasValue && crawlTargetEdge.HasValue)
			{
				var radiusSq = (long)Info.LossWatchRadiusCells * Info.LossWatchRadiusCells;
				var watch = new List<CPos>();
				foreach (var c in buildingCells)
					if (CrawlFrontSafety.PointToSegmentDistanceSq(c, frontier.Value, crawlTargetEdge.Value) <= radiusSq)
						watch.Add(c);

				var bound = Info.LossesToParkEasy <= 0 ? 0
					: BotDifficultyLadder.Scale(Info.LossesToParkEasy, Info.LossesToParkHard, player, Info.LossesToParkHard);
				var worst = frontSafety.NoteWatch(watch, Info.LossCellRadiusCells, out var hottest,
					c => CrawlFrontSafety.PointToSegmentDistanceSq(c, frontier.Value, crawlTargetEdge.Value) <= radiusSq);
#if CAMEO_DEV_LOGGING
				if (worst > 0)
					NoteParityCorridorLoss(tick);
#endif
				if (bound > 0 && worst >= bound)
				{
					crawlParkedUntil[Target.Value.Index] = tick + Info.LossParkTicks;
					crawlParkWhy.Remove(Target.Value.Index);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					{
						var parked = string.Format(
							"AI ({0}): CRAWL-SAFETY parked target field {1} for {2} ticks — {3} links lost near {4} at tick {5}",
							player.ClientIndex, Target.Value.Index, Info.LossParkTicks, worst, hottest, tick);
						Log.Write("debug", parked);
						OpenRA.Mods.CA.AIUtils.BotDebug(parked);
					}
#endif
					return RefuseSafety("route farmed");
				}
			}
			else
				frontSafety.ResetCorridor();

			// (e) the army-parity gate — remembered own army vs the enemy army as this bot has SEEN it:
			// while the predicted combat ratio sits under the difficulty-scaled floor a crawl starves
			// the army it needs to survive, so no optional link is wanted and unit production keeps
			// priority. A missing snapshot or a floor of 0 never blocks.
			var situation = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation;
			var parityFloor = BotDifficultyLadder.Scale(Info.ArmyParityPctEasy, Info.ArmyParityPctHard, player, Info.ArmyParityPctHard);
			// MIDDLE-01: inside the own defence cover the parity gate does not apply (floor 0 never blocks, on both paths below); the contested-front gates (b)+(c) still run.
			var parityCover = frontier.HasValue ? FrontCoverValue(frontier.Value, defences) : 0;
			parityCoverExempt = !CrawlParityTeam.GateApplies(Info.CrawlParityCoverExempt, frontier.HasValue, parityCover, Info.FrontCoverMinValue);

			// CRAWL FULL COMMIT S3 (row crawl_cover_aim, D5 iv): the exemption is read at the aim; a tower at the crawl's own head does not exempt the next link beyond it.
			if (CrawlCoverAimOn)
				parityCoverExempt = ParityCoverExemptAtAim(defences);

			if (parityCoverExempt)
				parityFloor = 0;

			// CRAWL-REACH-03 (row crawl_parity_production_exempt): a link that adds production is not held by gate (e). Flagged like the cover exemption: the floor is not credited with a pass it did not decide.
			parityClassExempt = false;
			if (!parityCoverExempt && ParityExemptsLink(CrawlParityProductionExemptOn, LinkAddsProduction(link.Info)))
			{
				parityClassExempt = true;
				parityCoverExempt = true;
				parityFloor = 0;
			}

			// CRAWL-FIX-E X1 (row crawl_parity_team): the team ratio against the learned floor; off = the master gate below, unchanged.
			if (CrawlParityTeamOn)
			{
				var teamRefusal = situation == null ? null : CrawlParityTeamRefusal(situation, parityFloor);
				if (teamRefusal != null)
					return RefuseSafety(teamRefusal, parity: true);
			}
			else if (situation != null && !ArmyParityAdmits(situation.CombatRatioPct, parityFloor))
				return RefuseSafety($"army parity {situation.CombatRatioPct}<{parityFloor}", parity: true);

			// CRAWL-FIX-E X2 change 4: gate (e) admitted this plan (a long enough admit ends the parity hold).
			NoteParityAdmit();

			// (a) the aim must be explored ground — while it isn't, the want waits the bounded hold
			// and the aim cell rides to the scout module as interest (scouting first, then the link).
			if (crawlTargetEdge.HasValue && player.Shroud != null && !player.Shroud.IsExplored(crawlTargetEdge.Value))
			{
				scoutInterestCells.Add(crawlTargetEdge.Value);
				if (frontSafety.ScoutHolds(Info.ScoutWaitReplans))
					return RefuseSafety("aim unscouted");
			}
			else
				frontSafety.ResetScoutWait();

			// (b)+(c) the contested front — remembered enemy value at the aim or frontier means the
			// next link waits for defence cover, then for an escort that outweighs the threat.
			if (frontier.HasValue)
			{
				var threat = threatProviders.MergedThreatAt(frontier.Value);
				if (crawlTargetEdge.HasValue)
					threat = Math.Max(threat, threatProviders.MergedThreatAt(crawlTargetEdge.Value));

				// CRAWL FULL COMMIT S3 (row crawl_admission_corridor, D5 ii; review ruling B1 a): only the threat at these two ends can hold the link. The route reading is taken
				// after they admit it and only ever asks for an escort.
				var corridorOn = CrawlAdmissionCorridorOn;
				if (threat > 0)
				{
					NoteCrawlAdmissionSource(CrawlAdmissionRule.SourceEnds, 0);
					var cover = FrontCoverValue(frontier.Value, defences);
					if (Info.FrontCoverMinValue > 0 && cover < Info.FrontCoverMinValue && defence.Info != null)
					{
						wantedFrontDefence = defence.Info.Name;
						frontDefenceCell = frontier.Value;
						safetyThreatRefused = true;
						return RefuseSafety($"front uncovered ({cover}<{Info.FrontCoverMinValue})");
					}

					// D5 (ii): a link that lands inside existing cover is not held by the guard test (row crawl_cover_aim reads the cover at the aim).
					if (corridorOn && CrawlCorridorCoverLifts(threat, defences))
					{
						NoteCrawlAdmissionSource(CrawlAdmissionRule.SourceAimCover, 0);
						return true;
					}

					var guardRadiusSq = (long)Info.GuardRadiusCells * Info.GuardRadiusCells;
					var guard = guards.Where(g => (g.Cell - frontier.Value).LengthSquared <= guardRadiusSq).Sum(g => g.Value);
					if (!FrontGuardAdmits(guard, threat, Info.FrontGuardPercent))
					{
						protectionRequests.Add(new BotProtectionRequest(frontier.Value,
							EscortRequestValue(CrawlPauseBoundOn, threat, link.Cost, CrawlPauseBoundOn ? CrawlEscortValue() : 0), tick + Info.EscortRequestTicks));
						safetyThreatRefused = true;
						return RefuseSafety($"front contested (guard {guard} vs {threat})");
					}
				}

				// D5 (ii), ruling B1 (a): recent remembered threat on the route beyond the two ends asks for an escort. It never refuses, demands a tower or starts the pause clock.
				if (corridorOn)
					RequestCrawlCorridorEscort(frontier.Value, threat, link.Cost, guards, tick);
			}

			// CRAWL-FRONT-01 F3 (row crawl_front_pace): the last input. Only WHEN; the lead grows while it waits, so it is its own exit and starts no pause clock.
			if (!CrawlFrontPaceAdmits(guards, defences, out var paceReason))
				return RefuseSafety(paceReason);

			return true;
		}

		/// <summary>CS: the own armed-building value within FrontCoverRadiusCells of the frontier. One reading for the contested-front gate (b) and the parity cover exemption (MIDDLE-01).</summary>
		int FrontCoverValue(CPos frontier, List<(CPos Cell, int Value)> defences)
		{
			var coverRadius = FrontCoverRadiusLearned; // knob crawl.front_cover_radius_cells; the one cover radius every reader of this module uses
			var coverRadiusSq = (long)coverRadius * coverRadius;
			return defences.Where(d => (d.Cell - frontier).LengthSquared <= coverRadiusSq).Sum(d => d.Value);
		}

		// parity = the refusal of the army-parity gate (e) (CRAWL-FIX-E X2 change 4: with the hold row on it starts the pause clock and holds the stall clock, bounded); every other refusal runs the clock.
		bool RefuseSafety(string reason, bool parity = false)
		{
			safetyRefusal = reason;
			if (parity)
				NoteParityRefusal();

			return false;
		}

		/// <summary>
		/// CRAWL-SAFETY: the army-parity gate — a missing floor never blocks; the remembered
		/// own-vs-enemy ratio must reach it (an unseen enemy scores MaxRatio and passes).
		/// Pure, for the tests.
		/// </summary>
		public static bool ArmyParityAdmits(int combatRatioPct, int floorPct) =>
			floorPct <= 0 || combatRatioPct >= floorPct;

		/// <summary>
		/// CRAWL-SAFETY: the contested-front escort gate — an uncontested front always admits;
		/// contested ground admits only while our guard reaches the required percent of the
		/// remembered threat (a stronger local force still crawls; a weaker one waits for escort).
		/// Pure, for the tests.
		/// </summary>
		public static bool FrontGuardAdmits(int guardValue, int threat, int percent) =>
			threat <= 0 || guardValue * 100L >= threat * (long)percent;

		/// <summary>
		/// TF-1: the bound publishes the want when mandatory power (a real deficit) or the episode
		/// admits it — the only two reasons an optional link may be supplied. Pure, for the tests.
		/// </summary>
		public static bool OptionalLinkAdmitted(bool mandatoryPower, bool admissible) => mandatoryPower || admissible;

		// Match the queue manager's default-enabled net power test, not the
		// broader IsPowerPlant selection heuristic. This is a rule-level estimate.
		internal static bool HasPositiveDefaultPower(ActorInfo info) =>
			info.TraitInfos<PowerInfo>().Where(p => p.EnabledByDefault).Sum(p => (long)p.Amount) > 0;

		public static bool CrawlBypassMandatoryPower(bool deficit, bool positiveDefaultPower) => deficit && positiveDefaultPower;

		public static bool CrawlBypassAdmissionAllowed(bool publishedMandatory, bool currentlyMandatory, Func<bool> hasRefineryWorkOrOption)
		{
			// A formerly mandatory publication may have skipped safety/allowance.
			// Do not downgrade it to optional without a new plan.
			if (publishedMandatory && !currentlyMandatory)
				return false;

			// A genuinely essential power candidate does not need a second census.
			return currentlyMandatory || !hasRefineryWorkOrOption();
		}

		/// <summary>
		/// TF-1: what each building-queue producer actually has in production right now — the
		/// reconcile evidence. Claims key on the queue's actor, so a pending intent is "accepted"
		/// only when its item is seen in that actor's queue.
		/// </summary>
		Dictionary<object, HashSet<string>> QueuedItemNamesByProducer()
		{
			var inFlight = new Dictionary<object, HashSet<string>>();
			foreach (var queue in CrawlQueueTypes().SelectMany(t => CAAIUtils.FindQueues(player, t)).Distinct())
			{
				if (!inFlight.TryGetValue(queue.Actor, out var items))
					inFlight[queue.Actor] = items = new HashSet<string>(StringComparer.Ordinal);
				items.UnionWith(queue.AllQueued().Select(i => i.Item));
			}

			return inFlight;
		}

		/// <summary>
		/// TF-1: the frontier anchor — our own building cell nearest the published aim. A bounded crawl
		/// placement searches its annulus around this cell instead of the yard centre, so an admitted
		/// link must land forward of the frontier. Pure (argmin, ties keep enumeration order), for
		/// the tests.
		/// </summary>
		internal static CPos? FrontierAnchor(IReadOnlyList<CPos> buildingTiles, CPos? aim)
		{
			if (!aim.HasValue || buildingTiles == null || buildingTiles.Count == 0)
				return null;

			var best = buildingTiles[0];
			var bestSq = (best - aim.Value).LengthSquared;
			for (var i = 1; i < buildingTiles.Count; i++)
			{
				var sq = (buildingTiles[i] - aim.Value).LengthSquared;
				if (sq >= bestSq)
					continue;

				best = buildingTiles[i];
				bestSq = sq;
			}

			return best;
		}

		/// <summary>
		/// REF-1 B1: the target field's resource cell nearest our frontier — the aim every crawl placement closes
		/// the gap toward (the maintainer's "every building placed to close the gap"). The field models differ
		/// (ResourceMap field vs the law's map-true component), so the law field nearest the target's centre supplies
		/// the cells; with no usable cells the centre stays the aim.
		/// </summary>
		internal static CPos? LinkTargetEdge(IReadOnlyList<RefineryField> fields, FieldScore target, IReadOnlyList<CPos> buildingTiles)
		{
			if (fields == null || fields.Count == 0 || buildingTiles == null || buildingTiles.Count == 0)
				return null;

			var field = fields.OrderBy(f => (f.Center - target.Center).LengthSquared).First();
			if (field.Cells == null || field.Cells.Count == 0)
				return null;

			CPos? best = null;
			var bestD = int.MaxValue;
			foreach (var c in field.Cells)
			{
				var d = buildingTiles.Min(b => (b - c).LengthSquared);
				if (d < bestD)
				{
					bestD = d;
					best = c;
				}
			}

			return best;
		}

		/// <summary>
		/// REF-1 (§12.24 v2): the field model — the map's valuable resource cells grouped into 8-connected components,
		/// scanned once (public map data: the initial geometry, never re-read for depletion — DESIGN §19.1b).
		/// </summary>
		// The enabled seed-spreading resource actors' cells (neutral map actors placed by the map author: public map data). One site, shared by the anchor model and the load check.
		List<CPos> SpreaderCells() => SpreaderCellsOf(world);

		internal static List<CPos> SpreaderCellsOf(World world)
		{
			var spreaders = new List<CPos>();
			foreach (var tp in world.ActorsWithTrait<ISeedableResource>())
			{
				if (tp.Actor.IsDead || !tp.Actor.IsInWorld || (tp.Trait is IDisabledTrait d && d.IsTraitDisabled))
					continue;

				spreaders.Add(tp.Actor.Location);
			}

			return spreaders;
		}

		void EnsureFieldModel()
		{
			if (fields != null)
			{
				// PERF-EXP-ENG-01 item 4: the model built in the loading screen is used only when the map still reads the same (see ExpansionPlannerBotModule.LoadModels.cs).
				if (loadModelPending)
					CheckLoadModel();

				if (fields != null)
					return;
			}

			fields = new List<RefineryField>();
			var layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			var valuable = resourceMap?.Info.ValuableResourceTypes;
			if (layer == null || valuable == null || valuable.Count == 0)
				return;

			var cells = ValuableCells(layer, valuable, world.Map);
			fields = ResourceFields(cells).Select((component, i) => new RefineryField(i, component)).ToList();
		}

		internal static List<CPos> ValuableCells(IResourceLayer layer, System.Collections.Frozen.FrozenSet<string> valuable, Map map)
		{
			var cells = new List<CPos>();
			foreach (var cell in map.AllCells)
				if (valuable.Contains(layer.GetResource(cell).Type))
					cells.Add(cell);

			return cells;
		}

		/// <summary>
		/// REF-1: the claim a produced refinery must serve, ranked live (pending commits are honoured at once).
		/// <paramref name="near"/> is the MCV-requested refinery's yard: within each tier the anchor nearest it wins.
		/// </summary>
		RefineryAnchorClaim? ComputeClaim(CPos? near, int handoffFieldId = -1, uint producerId = uint.MaxValue)
		{
			if (handoffFieldId >= 0 && ResourceFieldServedOrPending(handoffFieldId))
				return null;

			var tick = world.WorldTick;
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			var order = ClaimOrderCore(claimDistanceMemo, coverageVersion, anchors, anchorFieldIds, fieldCellsById, lastRefineryCells, lastBuildingTiles,
				serve, Info.ReachCells,
				i => AnchorBlockedForClaims(i, tick)
					|| handoffFieldId >= 0 && ResourceFieldIdForAnchor(i) != handoffFieldId
					|| HandoffReservedAgainst(ResourceFieldIdForAnchor(i), producerId),
				i => AnchorCommittedForClaims(i, tick),
				near, out _, out _, out var tiers, out _, out _,
				RouteRank, CoverageUnknown, DemandOverride, FlushNoSite());
			FieldOrderApply(order, tiers, lastBuildingTiles, near, lastRefineryCells.Count > 0, tick); // FIELD-ORDER-VALUE-01
			var oi = 0;
			while (oi < order.Count)
			{
				var best = order[oi];
				var anchor = anchors[best];
				var offers = (anchorOfferStreaks.TryGetValue(anchor, out var s) ? s : 0) + 1;

				// REPAIR-B3: an offer that returns uncommitted is a failed placement attempt. Re-offered
				// past RefineryClaimFailAttempts, the anchor's site search is stuck — park it for the
				// bounded claim-fail cooldown and hand the next claim instead of re-running the same
				// cancel/requeue cycle on it forever.
				if (offers > Info.RefineryClaimFailAttempts)
				{
					ParkFailedClaim(anchor, tick, "offered " + offers + " times uncommitted");
					order.RemoveAt(oi);
					continue;
				}

				anchorOfferStreaks[anchor] = offers;
				var fieldId = anchorFieldIds[best];
				var center = ClaimFieldCenter(fieldId, anchor);
				return new RefineryAnchorClaim(anchor, center, fieldId, tiers[best], fieldCellsById[fieldId]);
			}

			return null;
		}

		void ParkFailedClaim(CPos anchor, int tick, string reason, object owner = null)
		{
			anchorParkedUntil[anchor] = (tick + Info.RefineryClaimFailParkTicks, owner);
			anchorOfferStreaks.Remove(anchor);
			AnchorParkedObserved(anchor, "claim_fail", tick + Info.RefineryClaimFailParkTicks);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
			{
				var parked = $"AI ({player.ClientIndex}): REPAIR-B3 parked claim anchor {anchor} for {Info.RefineryClaimFailParkTicks} ticks ({reason}), at tick {tick}";
				Log.Write("debug", parked);
				OpenRA.Mods.CA.AIUtils.BotDebug(parked);
			}
#endif
		}

		/// <summary>
		/// REF-1: rebuild the per-tick anchor model — the fields (once), the spreader anchors, each
		/// anchor's field, the field cells by id, the field every refinery sits flush to and the anchor
		/// every refinery serves. Runs at most once per world tick: the scores loop's anchor-granular
		/// gate-B test (F1) and the claim update share the same build.
		/// </summary>
		void EnsureAnchorModel(List<CPos> refineryCells, List<IReadOnlyCollection<CPos>> refineryTiles, List<CPos> buildingTiles,
			List<(CPos[] Cells, BitSet<DockType>[] Types, bool[] Enabled)> refineryDocks = null)
		{
			if (anchorModelTick == world.WorldTick)
				return;

			anchorModelTick = world.WorldTick;
			EnsureFieldModel();
			lastRefineryCells = refineryCells;
			AllyHomeModelBuilt(refineryCells.Count); // REF2-LATE-01 fix B
			lastBuildingTiles = buildingTiles;

			// Fog honesty: spreaders are neutral map actors placed by the map author - public map data like the spawn points
			// (DESIGN 19.1b), never an enemy's state. Manifested in tools/audit/fog_honesty_manifest.json.
			var spreaders = SpreaderCells();
			RecheckLoadZones(spreaders);

			// REF-DEMAND-01 (row ref_demand): the zones, built once, are the anchors — each zone its own field id and cell set.
			zonesActive = RefDemandOn && EnsureZoneModel(spreaders);
			if (zonesActive)
			{
				anchors = zoneAnchors;
				spreaderAnchorCount = 0;
				anchorFieldIds = zoneFieldIds;
				fieldCellsById = zoneCellsById;
			}
			else
			{
				anchors = BuildAnchors(spreaders, fields.Select(f => f.Center), Info.SpreaderFieldRadiusCells);
				spreaderAnchorCount = spreaders.Distinct().Count();
				anchorFieldIds = AssignAnchorFields(anchors, spreaderAnchorCount,
					fields.Select(f => (IReadOnlyCollection<CPos>)f.Cells).ToList(),
					fields.Select(f => f.Center).ToList(), Info.SpreaderFieldRadiusCells);

				fieldCellsById = new List<IReadOnlyCollection<CPos>>();
				var maxField = anchorFieldIds.Length == 0 ? -1 : anchorFieldIds.Max();
				for (var f = 0; f <= maxField; f++)
					fieldCellsById.Add(f < fields.Count ? fields[f].Cells : (IReadOnlyCollection<CPos>)Array.Empty<CPos>());
			}

			// R1: the flush-fields pass is gone — spec §30 forbids same-field inheritance beyond the
			// radius, so coverage eligibility is the geometric radius alone. RefineryFlushFields stays
			// a public helper (the placement side may still reason about gap-0/1), but nothing in the
			// coverage model consumes it.
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			lastRefineryDocks = refineryDocks ?? new List<(CPos[] Cells, BitSet<DockType>[] Types, bool[] Enabled)>();
			while (lastRefineryDocks.Count < refineryCells.Count)
				lastRefineryDocks.Add((new[] { refineryCells[lastRefineryDocks.Count] }, null, new[] { true }));

			// REPAIR-B3: the coverage topology version — anchors, refineries (cells+docks) and own
			// blockers (footprint cells + building top-lefts) fold into one order-independent signature.
			// A changed signature re-opens every verdict; a witness survives only when none of its
			// recorded path cells changed. Docks are footprint-adjacent, so buildingTiles already covers
			// the cells a harvester actually enters.
			var blockers = new HashSet<CPos>(buildingTiles);
			foreach (var cells in refineryTiles)
				if (cells != null)
					blockers.UnionWith(cells);
			foreach (var r in lastRefineryDocks)
				if (r.Cells != null)
					blockers.UnionWith(r.Cells);

			var newSignature = anchors.Count * 31 + blockers.Count;
			foreach (var a in anchors)
				newSignature = newSignature * 31 + a.X * 1024 + a.Y;
			foreach (var c in refineryCells)
				newSignature ^= c.X * 32768 + c.Y;

			// The blocker cells themselves, not just their count — a same-count swap must re-open
			// the verdicts. XOR over the set is order-independent (HashSet order is an impl detail).
			foreach (var c in blockers)
				newSignature ^= unchecked(c.X * 73856093 + c.Y * 19349663);

			// R1: dock enabled state is part of the eligibility contract — a dock that wakes or dies
			// must re-open the verdicts it could never satisfy while disabled.
			foreach (var r in lastRefineryDocks)
				if (r.Enabled != null)
					foreach (var e in r.Enabled)
						newSignature = newSignature * 31 + (e ? 1 : 0);

			if (coverageBlockerCells == null || newSignature != coverageModelSignature)
			{
				// First build, or the model changed: every verdict re-opens and the cursor restarts.
				// Witnesses keep only when their recorded route avoids every changed blocker cell.
				var changed = coverageBlockerCells == null
					? null
					: new HashSet<CPos>(blockers.Where(c => !coverageBlockerCells.Contains(c))
						.Concat(coverageBlockerCells.Where(c => !blockers.Contains(c))));
				coverageVersion++;
#if CAMEO_DEV_LOGGING
				ResetCutAssociationsDev();
#endif
				coverageModelSignature = newSignature;
				coverageBlockerCells = blockers;
				anchorCoverageVerdict = new byte[anchors.Count];
				coverageRanks.Clear();
				patchProbeProgress.Clear();
				// P1 D2: patchCellsCache stays - PatchCells is keyed on the anchor and its field cells, not on the blockers.
				evaluatedSites.Clear();
				coverageCursor = 0;
				coveragePendingAnchors = anchors.Count;
				coverageSweepScanned = 0;
				coverageFirstBudgetDeferred = -1;
				coverageBudget = new RefineryProbeBudget(Info.CoverageSiteLimit, Info.CoverageProbeLimit, Info.CoverageProbesPerTick);

				// REF2-LATE-01 fix C (row coverage_far_fields_01): the fields far from every own refinery get the sweep's answer now. Cursor, budget and pending count stay as set above;
				// CoverageTick evaluates in this same visit and counts again. With no refinery that sweep answers every field at once, so there is nothing to do.
				if (Info.CoverageFarFields && refineryCells.Count > 0)
					RefineryCoverageOracle.AnswerFarAnchors(anchorCoverageVerdict, anchors, refineryCells, serve);

				CovDevReopened();
				CovDevStart(CovSlotReopen);
				if (changed != null && routeWitnesses.Count > 0)
				{
					var removed = new HashSet<CPos>(changed.Where(c => !blockers.Contains(c)));
					foreach (var kv in routeWitnesses.ToList())
					{
						// A stored path survives only when it avoids every changed cell. An
						// unreachable verdict stores no cells at all, so it can never observe a
						// REMOVED blocker — it must re-probe on any blocker change.
						if (!routeWitnessPaths.TryGetValue(kv.Key, out var path)
							|| !RefineryCoverageOracle.WitnessSurvives(kv.Value, path, kv.Key.Dock, kv.Key.Patch, Info.CoverageRouteLimitCells * RefineryCoverageOracle.MilliPerCell, changed, removed, world.WorldTick))
#if CAMEO_DEV_LOGGING
						{
							RetireLegDev(kv.Key, kv.Value);
#endif
							routeWitnesses.Remove(kv.Key);
#if CAMEO_DEV_LOGGING
						}
#endif
						else
							routeWitnesses[kv.Key] = new RefineryRouteWitness(kv.Value.Reachable, kv.Value.RouteMilli, kv.Value.TravelMilli, coverageVersion, kv.Value.CutOffUntil);
					}

					foreach (var kv in routeWitnessPaths.ToList())
						if (!routeWitnesses.ContainsKey(kv.Key))
							routeWitnessPaths.Remove(kv.Key);
				}
				else if (routeWitnesses.Count > 0)
				{
					// Witnesses exist but nothing changed for them — adopt them under the new version.
					foreach (var kv in routeWitnesses.ToList())
						routeWitnesses[kv.Key] = new RefineryRouteWitness(kv.Value.Reachable, kv.Value.RouteMilli, kv.Value.TravelMilli, coverageVersion, kv.Value.CutOffUntil);
				}

				// A dock that no longer exists can never be probed again — drop its stale keys so the
				// cache stays bounded by the live refinery set.
				var liveDocks = new HashSet<CPos>();
				foreach (var r in lastRefineryDocks)
					if (r.Cells != null)
						liveDocks.UnionWith(r.Cells);

				if (routeWitnesses.Count > 0)
				{
					foreach (var kv in routeWitnesses.ToList())
						if (!liveDocks.Contains(kv.Key.Dock))
#if CAMEO_DEV_LOGGING
						{
							RetireLegDev(kv.Key, kv.Value);
#endif
							routeWitnesses.Remove(kv.Key);
#if CAMEO_DEV_LOGGING
						}
#endif
					foreach (var kv in routeWitnessPaths.ToList())
						if (!liveDocks.Contains(kv.Key.Dock) || !routeWitnesses.ContainsKey(kv.Key))
							routeWitnessPaths.Remove(kv.Key);
				}

				CovDevStop(CovSlotReopen);
			}

			CovDevStart(CovSlotAssign);
			lastAssigned = AssignRefineries(anchors, refineryCells, serve, RouteRank);
			CovDevStop(CovSlotAssign);
		}

		/// <summary>REPAIR-B3: the route-verified pair rank for <see cref="AssignRefineries"/> — null while
		/// the oracle has not proven the pair (the anchor then reads as UNKNOWN, not unserved).</summary>
		long? RouteRank(int a, int r) =>
			coverageRanks.TryGetValue((a, r), out var rank) ? rank : (long?)null;

		bool CoverageUnknown(int a) =>
			a < anchorCoverageVerdict.Length && anchorCoverageVerdict[a] == (byte)RefineryCoverageVerdict.Unknown;

		/// <summary>
		/// REPAIR-B3: a refinery's dock geometry — every DockHost's dock cell (the trait's own
		/// DockPosition, never a geometric guess), its type set, and whether it can actually serve
		/// clients right now (R1: enabled+in-world is part of the entry/exit contract — a disabled
		/// or selling dock cannot unload a harvester). A refinery without a dock trait keeps its
		/// top-left as the route origin with wildcard compatibility (exotic mod).
		/// </summary>
		static (CPos[] Cells, BitSet<DockType>[] Types, bool[] Enabled) RefineryDockGeometry(Actor a)
		{
			var docks = a.TraitsImplementing<DockHost>().ToArray();
			if (docks.Length == 0)
				return (new[] { a.Location }, null, new[] { true });

			return (docks.Select(d => a.World.Map.CellContaining(d.DockPosition)).ToArray(),
				docks.Select(d => d.Info.Type).ToArray(),
				docks.Select(d => d.IsEnabledAndInWorld).ToArray());
		}

		/// <summary>
		/// REPAIR-B3: the faction's harvester locomotors and dock types, resolved once from the resource
		/// map's HarvesterTypes (the role rollout's name list). Empty list — a mod that never lists them —
		/// falls back to every rules-listed harvester so the probe still has a vehicle to measure with.
		/// Deterministic: names sorted, locomotors deduped, rules immutable per match.
		/// </summary>
		(Locomotor Locomotor, BitSet<DockType> DockType, MobileInfo Mobile)[] HarvesterSpecs()
		{
			if (harvesterSpecs != null)
				return harvesterSpecs;

			var names = resourceMap?.Info.HarvesterTypes;
			var infos = (names == null || names.Count == 0
					? world.Map.Rules.Actors.Values.Where(ai => ai.HasTraitInfo<HarvesterInfo>())
					: names.Where(n => world.Map.Rules.Actors.TryGetValue(n, out var ai) && ai.HasTraitInfo<HarvesterInfo>())
						.Select(n => world.Map.Rules.Actors[n]))
				.OrderBy(ai => ai.Name, StringComparer.Ordinal);

			var locos = world.WorldActor.TraitsImplementing<Locomotor>().ToArray();
			var list = new List<(Locomotor Locomotor, BitSet<DockType> DockType, MobileInfo Mobile)>();
			foreach (var ai in infos)
			{
				var mobile = ai.TraitInfoOrDefault<MobileInfo>();
				if (mobile?.Locomotor == null)
					continue;

				var loco = locos.FirstOrDefault(l => l.Info.Name == mobile.Locomotor);
				if (loco == null || list.Any(s => ReferenceEquals(s.Locomotor, loco)))
					continue;

				list.Add((loco, ai.TraitInfoOrDefault<HarvesterInfo>()?.Type ?? default, mobile));
			}

			return harvesterSpecs = list.ToArray();
		}

		/// <summary>
		/// REPAIR-B3: the patch cells a harvester would mine at anchor <paramref name="a"/>, ordered
		/// nearest-first — the anchor cell itself when the field records none. R2: the FULL candidate
		/// set, not just the nearest CoveragePatchCellSample — a pair's walk advances only the knob's
		/// window per refresh and resumes where it stopped, so a refinery is never declared unserving
		/// while unexamined cells could still prove coverage. Deterministic order: distance, then X,
		/// then Y. R4b: the sorted list is cached per (anchor, model version) — the ordering is
		/// fixed while the topology is, so a field is sorted at most once per refresh generation
		/// rather than once per pass (the VP's materialization-profile note).
		/// </summary>
		IReadOnlyList<CPos> PatchCells(int a)
		{
			var anchor = anchors[a];
			var fieldId = a < anchorFieldIds.Length ? anchorFieldIds[a] : -1;
			var cells = fieldId >= 0 && fieldId < fieldCellsById.Count ? fieldCellsById[fieldId] : null;
			if (patchCellsCache.TryGetValue(a, out var cached)
				&& cached.Anchor == anchor && cached.FieldId == fieldId && ReferenceEquals(cached.Cells, cells))
				return cached.Ordered;

			var ordered = cells == null || cells.Count == 0
				? new[] { anchor }
				: cells.OrderBy(c => (c - anchor).LengthSquared).ThenBy(c => c.X).ThenBy(c => c.Y).ToArray();
			patchCellsCache[a] = (fieldId, cells, anchor, ordered);
			return ordered;
		}

		/// <summary>
		/// REPAIR-B3: the witness cache — a stored verdict under the current topology version is free
		/// evidence; anything else costs probe budget. Returns null when the budget refused the probe —
		/// the pair is then deferred (UNKNOWN), never counted as failure. R1: the witness also carries
		/// the estimated simulation travel time — the harvester spec's MobileInfo.Speed adjusted by the
		/// locomotor's terrain speed percentage, the same product Mobile.MovementSpeedForCell computes
		/// minus actor-bound modifiers (those are transient by design exclusion).
		/// </summary>
		RefineryRouteWitness? WitnessOrProbe(CPos dock, CPos patch,
			(Locomotor Locomotor, BitSet<DockType> DockType, MobileInfo Mobile) spec, bool outbound)
		{
			var key = (dock, patch, spec.Locomotor.Info.Name, outbound);
			if (routeWitnesses.TryGetValue(key, out var w))
			{
				if (w.Version == coverageVersion)
				{
					coverageBudget.CacheHits++;
#if CAMEO_DEV_LOGGING
					RememberCutDev(w.CutOffUntil);
					if (world.WorldTick > 10)
						plannerWindow.Hits++;
#endif
					return w;
				}

#if CAMEO_DEV_LOGGING
				RetireLegDev(key, w);
#endif
				routeWitnesses.Remove(key);
				routeWitnessPaths.Remove(key);
			}

			if (!coverageBudget.TryConsumeProbe())
				return null;

#if CAMEO_DEV_LOGGING
			var probeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var path = RefineryRouteProbe.ProbeLeg(world, spec.Locomotor, outbound ? dock : patch, outbound ? patch : dock, Info.CoverageRouteLimitCells, out var cutOff);
#if CAMEO_DEV_LOGGING
			SafeRouteCA.RecordSince(player, "refinery_probe", probeStart);
#endif
			var speedModifier = new int[1];
			var travel = RefineryCoverageOracle.RouteTravelMilli(path,
				c =>
				{
					speedModifier[0] = spec.Locomotor.MovementSpeedForCell(c);
					return Util.ApplyPercentageModifiers(spec.Mobile.Speed, speedModifier);
				});
			w = new RefineryRouteWitness(path.Count > 0, RefineryCoverageOracle.RouteLengthMilli(path), travel, coverageVersion,
				cutOff ? RefineryCoverageOracle.CutOffUntil(world.WorldTick, dock, patch, outbound) : 0);
#if CAMEO_DEV_LOGGING
			RecordLegDev(key, w, probeStart);
#endif
			routeWitnesses[key] = w;
			routeWitnessPaths[key] = path;
			return w;
		}

		/// <summary>
		/// REPAIR-B3: the per-tick coverage step — rebuilds the anchor/refinery model inputs from the
		/// trait-indexed actor sets (same predicates as the replan's own-actor pass, so whichever ran
		/// first this tick wins) and resumes the persistent-cursor refresh under the probe budget.
		/// </summary>
		void CoverageTick()
		{
			var epochOn = Info.CoverageInputEpoch;
			CovDevVisit();
			CovDevStart(CovSlotInputs);
			if (epochOn)
			{
				CovHook();

				// P1 D1: nothing the model reads has changed since the last full build, so the rebuild below would produce the same model.
				var anyGone = CovPoll(out var poll);
				if (CoverageInputEpoch.CanSkip(covBuilt, coverageInputEpoch, covLastEpoch, poll, covLastPoll, anyGone))
				{
					// F1: the replan and UpdateAnchorClaim call EnsureAnchorModel later in this visit; they stay no-ops only because the model counts as built this tick.
					anchorModelTick = world.WorldTick;
					CovDevStop(CovSlotInputs);
					CovDevSkipped(true);
					CovDevVerify();
					CoverageEvaluate();
					return;
				}
			}

			CovDevSkipped(false);
			var willBuild = anchorModelTick != world.WorldTick;
			covRefineryBuf.Clear();
			covDockBuf.Clear();
			covAreaBuf.Clear();
			var refineryCells = new List<CPos>();
			var refineryTiles = new List<IReadOnlyCollection<CPos>>();
			var refineryDocks = new List<(CPos[] Cells, BitSet<DockType>[] Types, bool[] Enabled)>();
			var buildingTiles = new List<CPos>();
			foreach (var tp in world.ActorsWithTrait<Refinery>())
			{
				var a = tp.Actor;
				if (a.Owner != player || a.IsDead || !a.IsInWorld || !CountsAsFieldRefinery(a.Info))
					continue;

				refineryCells.Add(a.Location);
				refineryTiles.Add(a.Info.TraitInfos<BuildingInfo>().FirstOrDefault()?.Tiles(a.Location).ToList());
				refineryDocks.Add(RefineryDockGeometry(a));
				if (epochOn)
				{
					covRefineryBuf.Add(a);
					covDockBuf.Add(a.TraitsImplementing<DockHost>().ToArray());
				}
			}

			foreach (var tp in world.ActorsWithTrait<GivesBuildableArea>())
			{
				var a = tp.Actor;
				if (a.Owner != player || a.IsDead || !a.IsInWorld)
					continue;

				var bi = a.Info.TraitInfos<BuildingInfo>().FirstOrDefault();
				if (bi != null)
					buildingTiles.AddRange(bi.Tiles(a.Location));

				if (epochOn)
					covAreaBuf.Add(a);
			}

			CovDevStop(CovSlotInputs);
			CovDevStart(CovSlotModel);
			EnsureAnchorModel(refineryCells, refineryTiles, buildingTiles, refineryDocks);
			CovDevStop(CovSlotModel);
			if (epochOn)
				CovCommit(willBuild);

			CoverageEvaluate();
		}

		// P1 D0: the evaluation step with its DEV timing and probe counts (the stamps and counters vanish from a release build).
		void CoverageEvaluate()
		{
			CovDevEvalBegin();
			CovDevStart(CovSlotEval);
			EvaluateCoverageTick();
			CovDevStop(CovSlotEval);
			CovDevEvalEnd();
		}

		/// <summary>
		/// REPAIR-B3 (SPEC §4, R1+R2): the bounded refresh sweep — anchors resume at the persistent
		/// cursor, each (anchor, refinery) candidate pair is gated by the geometric radius alone (R1:
		/// no same-field inheritance — a far flush refinery does not serve), then requires a DockHost
		/// that is enabled, in-world, and type-compatible (the loaded-return contract), then probes
		/// both directed legs under the stationary-obstacle model. R2: a pair walks its anchor's whole
		/// field in CoveragePatchCellSample-cell windows across refreshes (per-pair cursor persisted
		/// under the model version) — Unserved is only ever declared after every patch candidate was
		/// examined, and a window- or budget-deferred pair keeps the anchor UNKNOWN. Site/probe
		/// counters cap one PASS over the anchors; a ceiling-cut pass re-arms at the boundary so
		/// deferred work resumes instead of starving. The per-tick probe limit only paces the spend
		/// (a tick-stopped anchor rewinds one cursor step and resumes next tick — paid witnesses
		/// persist). An anchor with any verified pair is Covered at the best pair's travel-time rank.
		/// </summary>
		void EvaluateCoverageTick()
		{
			var verdictsReset = false;
			if (anchorCoverageVerdict.Length != anchors.Count)
			{
				// Defensive: the signature block normally reallocates verdicts and clears ranks
				// together; a stray length mismatch clears all index-keyed state.
				verdictsReset = true;
#if CAMEO_DEV_LOGGING
				ResetCutAssociationsDev();
#endif
				anchorCoverageVerdict = new byte[anchors.Count];
				coverageRanks.Clear();
				patchProbeProgress.Clear();
				patchCellsCache.Clear();
				evaluatedSites.Clear();
			}

			if (anchors.Count == 0)
			{
				coveragePendingAnchors = 0;
				return;
			}

			// P1 D2: nothing pending and no deferred pair. Today's walk then visits every anchor, skips each known verdict, spends nothing,
			// re-arms nothing (no first-deferred anchor) and ends with the same assignment, so the cursor and the scan count move by exactly n.
			// A zero per-tick limit never enters the walk, so it keeps the full path.
			if (!verdictsReset && coveragePendingAnchors == 0 && coverageFirstBudgetDeferred < 0 && coverageBudget.TickProbeLimit > 0)
			{
				coverageBudget.NewTick();
#if CAMEO_DEV_LOGGING
				if (world.WorldTick > 10 && coverageBudget.TickProbesOpen)
				{
					plannerWindow.Idle++;
					plannerWindow.IdleSlots += Math.Min(coverageBudget.TickProbeLimit, Math.Max(0, coverageBudget.ProbeLimit - coverageBudget.ProbesUsed));
					if (plannerEarliest > 0 && world.WorldTick >= plannerEarliest)
					{
						plannerWindow.DueIdle++;
						if (coverageBudget.ProbeCapSpent)
							plannerWindow.DueCapped++;
					}
				}
#endif
				coverageCursor += anchors.Count;
				coverageSweepScanned += anchors.Count;
				return;
			}

			var specs = HarvesterSpecs();
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			var legLimit = Info.CoverageRouteLimitCells * RefineryCoverageOracle.MilliPerCell;
			var hadFirstBudgetDeferred = coverageFirstBudgetDeferred;
			coverageBudget.NewTick();

			var n = anchors.Count;
			var scanned = 0;
			var rearmCoverageBudget = false;
			while (scanned < n && coverageBudget.TickProbesOpen)
			{
				var a = coverageCursor % n;
				coverageCursor++;
				scanned++;
				coverageSweepScanned++;
				if (coverageCursor % n == 0 && coverageFirstBudgetDeferred >= 0)
					rearmCoverageBudget = true;
				if (anchorCoverageVerdict[a] != (byte)RefineryCoverageVerdict.Unknown)
					continue;

#if CAMEO_DEV_LOGGING
				plannerAnchor = a;
#endif
				var anyCovered = false;
				var anyDeferred = false;
				var tickCapHit = false;
				var patches = PatchCells(a);
				for (var r = 0; r < lastRefineryCells.Count && r < lastRefineryDocks.Count; r++)
				{
					if (!RefineryCoverageOracle.WithinServeRadius(anchors[a], lastRefineryCells[r], serve))
						continue;

					// Whole-refresh ceiling (R1): the site cap charges a pair once per refresh —
					// a pair already admitted stays free to re-derive from cached witnesses on a
					// tick-paced revisit, so pacing can never drain the site budget twice.
					if (!evaluatedSites.Contains((a, r)))
					{
						if (!coverageBudget.TryConsumeSite())
						{
							anyDeferred = true;
							if (coverageFirstBudgetDeferred < 0)
								coverageFirstBudgetDeferred = a;

							break;
						}

						evaluatedSites.Add((a, r));
					}

					var pairCovered = false;
					var pairRank = long.MaxValue;
					var (cells, types, enabled) = lastRefineryDocks[r];

					// R2+R3: patch-outer walk with a persisted per-pair cursor — the cell index may
					// only advance after every eligible (dock, spec) examined it, and the window
					// moves at most CoveragePatchCellSample cells per refresh. Any interruption —
					// tick pacing or a probe-cap refusal — leaves the cursor ON the unexamined cell
					// (R3: an unconditional for-update would skip it into a false Unserved). A pair
					// whose window ends before the field does stays UNKNOWN; only a fully-walked
					// field contributes to Unserved.
					var pi = patchProbeProgress.TryGetValue((a, r), out var progress) && progress.Version == coverageVersion
						? progress.Index : 0;
					var walk = new PatchWalk(pi, patches.Count, Info.CoveragePatchCellSample);
					while (walk.HasCell && !pairCovered && !tickCapHit && !coverageBudget.ProbeCapSpent)
					{
						var patch = patches[walk.Index];
						var cellExamined = true;
						for (var di = 0; cells != null && di < cells.Length && !pairCovered && !tickCapHit && cellExamined; di++)
						{
							// R1: real DockHost eligibility — enabled and in-world, type-overlapping.
							// A null Types array (no DockHost — exotic mod) is wildcard-compatible with
							// the synthetic "enabled" flag RefineryDockGeometry fills for it.
							var dockEnabled = enabled != null && di < enabled.Length && enabled[di];
							BitSet<DockType>? dockType = types != null && di < types.Length ? types[di] : (BitSet<DockType>?)null;
							foreach (var spec in specs)
							{
								if (pairCovered || tickCapHit)
									break;

								if (!RefineryCoverageOracle.DockEligible(dockEnabled, spec.DockType, dockType))
									continue;

								var outbound = WitnessOrProbe(cells[di], patch, spec, true);
								var inbound = outbound == null ? null : WitnessOrProbe(cells[di], patch, spec, false);
								if (outbound == null || inbound == null)
								{
									// Probe-cap refusal = deferred for this refresh; tick-cap
									// refusal = pacing — rewind so this anchor resumes next tick
									// (paid witnesses persist across both). The cell stays
									// unexamined either way: pi must NOT advance (R3).
									anyDeferred = true;
									cellExamined = false;
									if (coverageBudget.ProbeCapSpent)
									{
										if (coverageFirstBudgetDeferred < 0)
											coverageFirstBudgetDeferred = a;
									}
									else
										tickCapHit = true;

									break;
								}

								if (!RefineryCoverageOracle.BothLegsCover(outbound.Value, inbound.Value, legLimit))
									continue;

								pairCovered = true;
								pairRank = RefineryCoverageOracle.LegPairRank(outbound.Value, inbound.Value);
								break;
							}
						}

						if (!cellExamined)
							break;

						walk.CompleteCell();
					}

					patchProbeProgress[(a, r)] = (coverageVersion, walk.Index);
					if (RefineryCoverageOracle.PairDeferredAfterWalk(pairCovered, walk, patches.Count))
					{
						// R4: unexamined cells defer the pair no matter WHAT stopped the walk —
						// window end, tick pacing (already marked above, idempotent), or a probe
						// ceiling the final SUCCESSFUL probe landed exactly on. The R3 form also
						// required !ProbeCapSpent, so a clean cap exit suppressed the defer →
						// false Unserved that cascaded: every later anchor exited its walk at
						// entry, aggregated Unserved, and no deferred marker meant no re-arm.
						anyDeferred = true;
						if (coverageBudget.ProbeCapSpent && coverageFirstBudgetDeferred < 0)
							coverageFirstBudgetDeferred = a;
					}

					if (pairCovered)
					{
						anyCovered = true;
						coverageRanks[(a, r)] = pairRank;
					}
					else
						coverageRanks.Remove((a, r));

					if (tickCapHit)
						break;
				}

				anchorCoverageVerdict[a] = (byte)RefineryCoverageOracle.Aggregate(anyCovered, anyDeferred);
				if (tickCapHit)
				{
					coverageCursor--;
					break;
				}
#if CAMEO_DEV_LOGGING
				if (anchorCoverageVerdict[a] == (byte)RefineryCoverageVerdict.Unserved)
					RecordUnservedDev(a);
#endif
			}

			// One pass = one refresh (SPEC §54): the site/probe ceilings bound each pass, so a pass
			// the ceiling cut short re-arms at the boundary — deferred anchors resume in the next
			// pass instead of starving UNKNOWN on a permanently spent budget. The per-tick pace is
			// untouched (NewTick runs at sweep start; this budget starts clean for next tick).
			if (rearmCoverageBudget)
			{
#if CAMEO_DEV_LOGGING
				if (world.WorldTick > 10)
					plannerWindow.BudgetStops++;
#endif
				coverageBudget = new RefineryProbeBudget(Info.CoverageSiteLimit, Info.CoverageProbeLimit, Info.CoverageProbesPerTick);
				evaluatedSites.Clear();
				coverageFirstBudgetDeferred = -1;
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): REPAIR-B3 coverage pass ceiling hit at tick {world.WorldTick}: refresh budget re-armed for the next pass");
#endif
			}

			var hadPending = coveragePendingAnchors;
			coveragePendingAnchors = anchorCoverageVerdict.Count(v => v == (byte)RefineryCoverageVerdict.Unknown);

			// SPEC §56 (R1): the refresh telemetry now carries what a reviewer needs to audit the
			// spend — candidate sites evaluated, directed probes consumed, deferred candidates,
			// witness cache hits — plus the first anchor a refresh ceiling refused. Logged on the
			// transition to fully resolved, once when a refresh ceiling first defers an anchor,
			// and whenever the per-tick pacing stops the sweep (a deferred anchor is retried,
			// never folded into Unserved).
			if (coveragePendingAnchors == 0 && hadPending > 0)
			{
				CovDevSweepDone();
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				{
					var line = $"AI ({player.ClientIndex}): REPAIR-B3 coverage refresh complete at tick {world.WorldTick}: {anchors.Count} anchors, {coverageSweepScanned} anchor-scans, {coverageBudget.SitesEvaluated} sites, {coverageBudget.ProbesUsed} probes, {coverageBudget.DeferredCandidates} deferred candidates, {coverageBudget.CacheHits} witness cache hits";
					Log.Write("debug", line);
					OpenRA.Mods.CA.AIUtils.BotDebug(line);
				}
#endif
			}

			if (coverageFirstBudgetDeferred >= 0 && hadFirstBudgetDeferred < 0)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				{
					var line = $"AI ({player.ClientIndex}): REPAIR-B3 coverage refresh ceiling reached at tick {world.WorldTick}: anchor {coverageFirstBudgetDeferred} first deferred, {coverageBudget.SitesEvaluated}/{coverageBudget.SiteLimit} sites, {coverageBudget.ProbesUsed}/{coverageBudget.ProbeLimit} probes spent; {coveragePendingAnchors} anchors stay Unknown until the next refresh";
					Log.Write("debug", line);
					OpenRA.Mods.CA.AIUtils.BotDebug(line);
				}
#endif
			}
			else if (!coverageBudget.TickProbesOpen && coveragePendingAnchors > 0)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): REPAIR-B3 coverage tick pacing at tick {world.WorldTick}: {coveragePendingAnchors} anchors pending, resume at cursor {coverageCursor}");
#endif
			}

			// Verified pairs may have moved the assignment since the model build — recompute so served
			// and the pending-commit clears read the live verdict, not this morning's.
			var serveR = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			CovDevStart(CovSlotAssign);
			lastAssigned = AssignRefineries(anchors, lastRefineryCells, serveR, RouteRank);
			CovDevStop(CovSlotAssign);
		}

		/// <summary>
		/// REF-1 (§12.24 v2): rebuild the anchors (spreaders are public map data, like the spawn points, plus the centres of
		/// spreaderless fields), attach each to its resource field, and publish the claim order — tier 1: every unserved
		/// field's best spreader in reach, home first; tier 2: covered fields' extra spreaders. A claim that keeps failing
		/// is parked; a committed one is pending until its refinery lands.
		/// </summary>
		void UpdateAnchorClaim(List<CPos> refineryCells, List<IReadOnlyCollection<CPos>> refineryTiles, List<CPos> buildingTiles,
			List<(CPos[] Cells, BitSet<DockType>[] Types, bool[] Enabled)> refineryDocks = null)
		{
#if CAMEO_DEV_LOGGING
			expPhases.Next("anchor_model");
#endif
			EnsureAnchorModel(refineryCells, refineryTiles, buildingTiles, refineryDocks);
			yardRefineryHandoff.RemoveServedFields(ResourceFieldServed);
			FieldGateTrackLosses(refineryCells, world.WorldTick);

			// G-REF-2: the flush owner steps its scans before the claim order is rebuilt (it reads the last kept order for its scan order).
#if CAMEO_DEV_LOGGING
			expPhases.Next("anchor_flush");
#endif
			RefineryFlushReplan(buildingTiles);

#if CAMEO_DEV_LOGGING
			expPhases.Next("anchor_pending");
#endif
			anchorClaim = null;
			anchorClaimFieldCenter = null;
			wantsRefinery = false;
			unservedInReach = 0;
			unservedFieldsInReach = 0;
			unclaimedAnchorsInReach = 0;
			keptClaimOrder.Clear();
			refineryFirstAnchors.Clear();
			claimableAnchorsInReach = 0;
			unservedBeyondReach = 0;
			if (anchors.Count == 0)
				return;

			var tick = world.WorldTick;
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;

			// Pending commits clear when their refinery landed (the anchor is served) or the commit expired.
			foreach (var kv in anchorPendingUntil.ToList())
			{
				var index = anchors.IndexOf(kv.Key);
				if (PendingCommitCleared(tick, kv.Value, index >= 0 && (RefDemandZones ? ZonePendingLanded(index, kv.Key) : lastAssigned[index] >= 0)))
					anchorPendingUntil.Remove(kv.Key);
			}

			// ECON-A-FIX (R6): the same sweep retires demand reservations — expired holds, and holds whose
			// anchor got served or pending-committed under them. A park no longer retires a live hold
			// (lead ruling 2026-10-10): the failing owner's holds are released at the failure point, and
			// a foreign hold on a parked anchor stays valid so the anchor recycles to its owner.
			anchorReservations.Prune(tick, a => AnchorServedOrPending(a, tick));

#if CAMEO_DEV_LOGGING
			expPhases.Next("anchor_queue");
#endif
			var queued = 0;
			var builder = baseBuilders.FirstOrDefault(t => t.IsTraitEnabled());
			if (builder != null && builder.Info.RefInFlightUnbound)
			{
				// G-REF-1 (design 02): the planner's own in-flight number is the same unbound count the law reads (flag off = the head-only recount below, unchanged).
				queued = builder.RefineryUnboundInFlight();
			}
			else if (builder?.BuildingsBeingProduced != null)
				foreach (var r in builder.Info.RefineryTypes)
					if (builder.BuildingsBeingProduced.TryGetValue(r, out var n))
						queued += n;

#if CAMEO_DEV_LOGGING
			expPhases.Next("anchor_order");
			claimDistanceMemo.Cost.Begin(world.WorldTick > 10 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world));
#endif
			var order = ClaimOrderCore(claimDistanceMemo, coverageVersion, anchors, anchorFieldIds, fieldCellsById, refineryCells, buildingTiles,
				serve, Info.ReachCells,
				i => AnchorBlockedForClaims(i, tick),
				i => AnchorCommittedForClaims(i, tick),
				null, out unservedInReach, out unservedFieldsInReach, out _,
				out claimableAnchorsInReach, out unservedBeyondReach,
				RouteRank, CoverageUnknown, DemandOverride, FlushNoSite());
			FieldOrderApply(order, null, buildingTiles, null, refineryCells.Count > 0, tick, true); // FIELD-ORDER-VALUE-01: before the order is kept and published
#if CAMEO_DEV_LOGGING
			expPhases.Next("anchor_publish");
			FinishOrderDev();
#endif
			unclaimedAnchorsInReach = order.Count;
			RefDemandObserved(tick);
			keptClaimOrder.AddRange(order);
			RefineryFirstReplan(order, buildingTiles, tick); // REFINERY-FIRST-01: reads the order, changes nothing in it

			// A refinery is wanted only while more anchors are claimable than refineries already in flight — never by
			// comparing totals (a duplicate stacked at home must not spend a forward anchor's quota).
			wantsRefinery = AnchorRefineryWanted(order.Count, queued);
			RecordRefineryWant(order.Count, queued, tick);
			if (order.Count == 0)
			{
				AllyHomeOpenIfStarved(order.Count, refineryCells.Count, queued, tick); // REF2-LATE-01 fix B: no other field left
				anchorStuck = (null, 0, refineryCells.Count);
				return;
			}

			var anchor = anchors[order[0]];

			// Loop guard: the same anchor wanted replan after replan with no refinery gained and none in production.
			var offered = refineryOfferedSinceReplan;
			refineryOfferedSinceReplan = false;
			var (replans, parkAnchor) = AnchorStuckEvaluated(ParkEvaluatedOnlyOn, offered, anchorStuck.Anchor == anchor, refineryCells.Count,
				anchorStuck.Refineries, queued, anchorStuck.Replans, Info.AnchorStuckReplans);
			anchorStuck = (anchor, replans, refineryCells.Count);
			if (parkAnchor)
			{
				anchorParkedUntil[anchor] = (tick + Info.ParkTicks, null);
				anchorStuck = (null, 0, refineryCells.Count);
				AnchorParkedObserved(anchor, "stuck", tick + Info.ParkTicks);
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				{
					var parked = $"AI ({player.ClientIndex}): REF-1 parked anchor {anchor} for {Info.ParkTicks} ticks: wanted {replans} re-plans with no refinery placed, at tick {tick}";
					Log.Write("debug", parked);
					OpenRA.Mods.CA.AIUtils.BotDebug(parked);
				}
#endif
				return;
			}

			anchorClaim = anchor;
			var claimFieldId = anchorFieldIds[order[0]];
			anchorClaimFieldCenter = ClaimFieldCenter(claimFieldId, anchor);
		}

		void Idle(string reason)
		{
			if (reason == lastIdleReason)
				return;

			lastIdleReason = reason;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
			{
				var line = $"AI ({player.ClientIndex}): EX-0 no target at tick {world.WorldTick}: {reason}";
				Log.Write("debug", line);
				OpenRA.Mods.CA.AIUtils.BotDebug(line);
			}
#endif
		}

		/// <summary>The planner's building-queue types, resolved per call: the base builder's condition may
		/// switch on after ours.</summary>
		IEnumerable<string> BuildingQueueTypes() =>
			Info.BuildingQueues.Count > 0 ? Info.BuildingQueues
				: baseBuilders.FirstOrDefault(t => t.IsTraitEnabled())?.Info.BuildingQueues ?? (IEnumerable<string>)new[] { "Building" };

		/// <summary>
		/// REF-1 B3: the refinery estimate for field scoring — the live buildable, else the remembered one, else the
		/// rules-listed fallback (evaluated lazily). A tuple with a null Info marks "none". Pure, for the tests.
		/// </summary>
		public static (ActorInfo Info, int Cost, int BuildTicks) RefineryEstimateOrFallback(
			(ActorInfo Info, int Cost, int BuildTicks) buildable, (ActorInfo Info, int Cost, int BuildTicks) remembered,
			Func<(ActorInfo Info, int Cost, int BuildTicks)> rulesFallback) =>
			buildable.Info != null ? buildable : remembered.Info != null ? remembered : rulesFallback();

		/// <summary>
		/// REF-1 B3: a refinery the faction could field once its prerequisites are met — the estimate only feeds
		/// field scoring's payback term, never a build decision. Cheapest rules-listed refinery wins; ties by name
		/// keep it deterministic.
		/// </summary>
		(ActorInfo Info, int Cost, int BuildTicks) RulesRefineryEstimate()
		{
			var cheapest = world.Map.Rules.Actors.Values
				.Where(a => a.HasTraitInfo<RefineryInfo>() && a.HasTraitInfo<BuildableInfo>() && a.HasTraitInfo<BuildingInfo>())
				.OrderBy(a => a.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? int.MaxValue)
				.ThenBy(a => a.Name, StringComparer.Ordinal)
				.FirstOrDefault();
			if (cheapest == null)
				return default;

			return (cheapest, cheapest.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? 0,
				Math.Max(0, cheapest.TraitInfos<BuildableInfo>().FirstOrDefault()?.BuildDuration ?? 0));
		}

		/// <summary>
		/// REF-1 B1 (maintainer ruling): a crawl link must EXTEND the buildable area (GivesBuildableArea — a silo or
		/// other non-provider placed forward closes no gap) and should be useful — power plants are preferred since
		/// they also feed defences. No cost cap: the advanced plant is still a valid link when it is the only one.
		/// </summary>
		// FRAGILE-TEMPLATE-01 (S23 item 6): a fragile template (tech centre, superweapon) is never a crawl link.
		public static bool IsCrawlLink(ActorInfo a, bool managedBunker = false, bool matchArea = false) =>
			BaseBuilderQueueEvalCA.IsCrawlLinkType(a, managedBunker, matchArea);

		// DOCTRINE-FINISH-01: nor is the only producer of a tier doctrine that is still open.
		bool TierProducerRear(ActorInfo a)
		{
			foreach (var b in baseBuilders)
				if (!b.IsTraitDisabled && b.IsTierProducerRear(a.Name))
					return true;

			return false;
		}

		public static bool IsPowerPlant(ActorInfo a) => a.TraitInfos<PowerInfo>().Any(p => p.Amount > 0);

		public static (ActorInfo Info, int Cost, int BuildTicks) PickCrawlLink(
			(ActorInfo Info, int Cost, int BuildTicks) power, (ActorInfo Info, int Cost, int BuildTicks) other) =>
			power.Info != null ? power : other;

		readonly HashSet<ActorInfo> crawlLinkSeen = new();

		BaseBuilderBotModuleCA colonyBuilder;
		bool colonyQueues;

		IEnumerable<string> CrawlQueueTypes() => colonyQueues
			? BuildingQueueTypes().Concat(colonyBuilder.Info.DefenseQueues).Distinct()
			: BuildingQueueTypes();

		(ActorInfo Info, int Cost, int BuildTicks) ColonyLink(bool air)
		{
			// Only the extra defence lanes supply additional colony candidates.
			crawlLinkLegal.RemoveAll(e => !CreepLinkCA.Colony(e.Info));
			foreach (var queue in colonyBuilder.Info.DefenseQueues.Except(BuildingQueueTypes())
				.SelectMany(t => CAAIUtils.FindQueues(player, t)).Distinct())
				foreach (var a in queue.BuildableItems())
				{
					if (!CreepLinkCA.Colony(a) || !IsCrawlLink(a, BotBunkerRule.Managed(player, a), true)
						|| TierProducerRear(a) || !crawlLinkSeen.Add(a))
						continue;
					var cost = a.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? 0;
					if (cost > 0)
						crawlLinkLegal.Add((a, cost, queue.GetBuildTime(a, a.TraitInfos<BuildableInfo>().First())));
				}

			if (air)
			{
				var candidate = crawlLinkLegal.FirstOrDefault(e => CreepLinkCA.Weapon(e.Info) == CreepLinkCA.Role.Air);
				air = candidate.Info != null && colonyBuilder.ColonyAirOpen(candidate.Info.Name);
			}

			var threat = player.PlayerActor.TraitsImplementing<IBotThreatAnalysis>().FirstOrDefault();
			var saturation = Math.Max(100, colonyBuilder.Info.DefenceThreatSaturationPercent) / 100f;
			var ground = threat != null && (threat.GetThreatIntensity(BotThreatRoles.AntiArmour, saturation) > 0
				|| threat.GetThreatIntensity(BotThreatRoles.AntiInfantry, saturation) > 0);
			(ActorInfo Info, int Cost, int BuildTicks) best = default;
			var preferred = false;
			foreach (var entry in crawlLinkLegal)
			{
				var role = CreepLinkCA.Weapon(entry.Info);
				if ((role == CreepLinkCA.Role.Air && !air) || (role == CreepLinkCA.Role.Ground && !ground))
					continue;
				var match = CreepLinkCA.Preferred(role, air, ground);
				if (best.Info == null || (match && !preferred) || (match == preferred && entry.Cost < best.Cost))
				{
					best = entry;
					preferred = match;
				}
			}

			// The ordinary power, commitment and expense checks still own the offered item.
			crawlLinkLegal.Clear();
			if (best.Info != null)
				crawlLinkLegal.Add(best);
			return best;
		}

		bool IBotExpansionTargetProvider.OrderedColonyLink(ProductionQueue queue, string item) =>
			crawlOrderQueues != null && CreepLinkCA.Ordered(crawlOrderItem == item && Array.IndexOf(crawlOrderQueues, queue) >= 0,
				((IBotFrontDefenseObjectiveProvider)this).TryGetClaimedFrontDefense(queue.Actor, item, out _));


		((ActorInfo Info, int Cost, int BuildTicks) Refinery, (ActorInfo Info, int Cost, int BuildTicks) Link,
			(ActorInfo Info, int Cost, int BuildTicks) CrawlLink, (ActorInfo Info, int Cost, int BuildTicks) Defence,
			int Queues) CheapestBuildables()
		{
			// E1 bypass fix (lead ruling 2026-10-12): the front-defence pick rides the same
			// AA intel gate as the base builder — dedicated-AA candidates are only eligible
			// while the gate is open; closed means the cheapest anti-ground defence instead.
			// No provider (classic) or a non-observing provider keeps the ungated pick.
			var airIntel = player.PlayerActor.TraitsImplementing<IBotEnemyAirIntelProvider>().FirstEnabledTraitOrDefault();
			var aaBuilder = player.PlayerActor.TraitsImplementing<BaseBuilderBotModuleCA>().FirstEnabledTraitOrDefault();
			var scopedAa = aaBuilder?.AaNeedSeenArmed == true;
			var dedicatedAntiAirAllowed = scopedAa || airIntel == null || !airIntel.TryGetEnemyAirIntel(out var airObserved) || airObserved;
			(ActorInfo Info, int Cost, int BuildTicks) refinery = default, link = default, linkPower = default, linkOther = default, defence = default;
			var queues = 0;
			crawlLinkLegal.Clear();
			crawlLinkSeen.Clear();
			colonyBuilder = baseBuilders?.FirstOrDefault(b => b.IsTraitEnabled() && b.CreepCrawlOn);
			colonyQueues = false;
			foreach (var queue in BuildingQueueTypes().SelectMany(type => CAAIUtils.FindQueues(player, type)).Distinct())
			{
				queues++;
				foreach (var item in queue.BuildableItems())
				{
					var bi = item.TraitInfos<BuildableInfo>().FirstOrDefault();
					if (bi == null || !item.HasTraitInfo<BuildingInfo>())
						continue;

					if (colonyBuilder != null && CreepLinkCA.NeedsCreep(item))
						colonyQueues = true;

					var cost = item.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? 0;
					// Classic queues may walk every producer to price time. Do it once,
					// and only if this exact queue/item wins a slot or enters the legal list.
					int? ticks = null;
					(ActorInfo, int, int) Entry() => (item, cost, ticks ??= queue.GetBuildTime(item, bi));

					// The Refinery trait, from rules: the by-name lists were emptied by the role rollout (§2.8).
					if (item.HasTraitInfo<RefineryInfo>())
					{
						if (refinery.Info == null || cost < refinery.Cost)
							refinery = Entry();
					}
					else
					{
						if (cost > 0 && (link.Info == null || cost < link.Cost))
							link = Entry();

						// REF-1 B1: the law's crawl link is the cheapest GBA structure, power plants first.
						if (IsCrawlLink(item, BotBunkerRule.Managed(player, item), colonyBuilder != null) && !TierProducerRear(item))
						{
							if (cost > 0 && crawlLinkSeen.Add(item))
								crawlLinkLegal.Add(Entry());

							if (IsPowerPlant(item))
							{
								if (linkPower.Info == null || cost < linkPower.Cost)
									linkPower = Entry();
							}
							else if (linkOther.Info == null || cost < linkOther.Cost)
								linkOther = Entry();
						}

						// CRAWL-SAFETY: the front defence is the cheapest armed structure — a turret
						// standing at the frontier, not a wall (walls carry no AttackBase). E1: a
						// dedicated-AA pick additionally needs the air-intel gate open.
						if (cost > 0 && item.HasTraitInfo<AttackBaseInfo>()
							&& BaseBuilderQueueEvalCA.AirDefenceAdmits(BaseBuilderQueueEvalCA.IsDedicatedAntiAir(item), dedicatedAntiAirAllowed)
							&& (!scopedAa || aaBuilder.AaNeedSeenCanStart(item))
							&& (defence.Info == null || cost < defence.Cost))
							defence = Entry();

					}
				}
			}

			colonyQueues = CreepLinkCA.ColonyOnly(colonyQueues, colonyQueues && crawlLinkLegal.Any(e => !CreepLinkCA.Colony(e.Info)));
			if (colonyQueues)
			{
				var air = airIntel != null && airIntel.TryGetEnemyAirIntel(out var observed) && observed;
				return (refinery, link, ColonyLink(air), defence, queues);
			}

			return (refinery, link, PickCrawlLink(linkPower, linkOther), defence, queues);
		}
	}
}
