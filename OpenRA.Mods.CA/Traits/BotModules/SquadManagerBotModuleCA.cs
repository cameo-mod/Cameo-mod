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
using System.Globalization;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.AS.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using static OpenRA.GameInformation;

namespace OpenRA.Mods.CA.Traits
{
	[Desc("Manages AI squads.")]
	public partial class SquadManagerBotModuleCAInfo : ConditionalTraitInfo
	{
		[Desc("Actor types that are valid for naval squads.")]
		public readonly HashSet<string> NavalUnitsTypes = new HashSet<string>();

		[Desc("Artillery squad members by ROLE: BotRoleSets fills this from the actor-declared",
			"`artillery` role (the ^ArtilleryTemplate/^ArtilleryTankTemplate actors). AI_ARCHITECTURE.md",
			"12.4a: artillery squads are these units ONLY - not any unit that reaches a range threshold.")]
		public readonly HashSet<string> ArtilleryTypes = new HashSet<string>();

		[Desc("Fire-support escort members by ROLE: BotRoleSets fills this from the actor-declared",
			"`firesupport` role (the ^FireSupportTemplate actors). 12.4a: they form their own squads",
			"with tanks and protect the artillery - never assault or raid units.")]
		public readonly HashSet<string> FireSupportTypes = new HashSet<string>();

		[Desc("Frontline escorts a fire-support squad pulls per artillery unit it protects.")]
		public readonly int FireSupportEscortPerArtillery = 2;

		[Desc("Actor types that are excluded from ground attacks.")]
		public readonly HashSet<string> AirUnitsTypes = new HashSet<string>();

		[Desc("Actor types that should generally be excluded from attack squads.")]
		public readonly HashSet<string> ExcludeFromSquadsTypes = new HashSet<string>();

		[Desc("Actor types that are considered construction yards (base builders).")]
		public readonly HashSet<string> ConstructionYardTypes = new HashSet<string>();

		[Desc("Enemy building types around which to scan for targets for naval squads.")]
		public readonly HashSet<string> NavalProductionTypes = new HashSet<string>();

		/*
		[Desc("Own actor types that are prioritized when defending.")]
		public readonly HashSet<string> ProtectionTypes = new HashSet<string>();
		*/

		[Desc("Minimum number of units AI must have before attacking.")]
		public readonly int SquadSize = 8;

		[Desc("Random number of up to this many units is added to squad size when creating an attack squad.")]
		public readonly int SquadSizeRandomBonus = 30;

		[Desc("Maximum number of units AI can have idle.")]
		public readonly int MaxIdleUnits = 36;

		[Desc("CONSOLIDATE-03 P7 (a) (DEV only, record only): write army_duty_trace.csv, one row per claim and release of units by a squad-manager duty (the write-only army duty ledger) plus a counters row every 5000 ticks.",
			"The calls are compiled out of release builds; nothing reads the ledger and no decision, random draw or order changes. Off in classic.")]
		public readonly bool ArmyDutyTrace = false;

		[Desc("CONSOLIDATE-03 P7 (b) (row sq_defend_one; needs DefendAllyEnabled and TeamLeadDefendTeamEnabled): ONE ally-defend rule. The team alarm drafts only the pool units inside the DefendAllyRadiusCells of the attacked friendly (nearest first, the",
			"DEFEND-ALLY draft limit) and shares the response cooldown with the local scan, so one attack is answered by one draft. Off in code and classic.")]
		public readonly bool DefendOneEnabled = false;

		[Desc("M13 bounded team-response and attack-liveness consumer. Default off; classic excluded by the increment applier.")]
		public readonly bool AttackLivenessEnabled = false;

		[Desc("Default-off BOTPASSIVE concentrated-wave behavior; classic must remain off.")]
		public readonly bool StalemateBreakerEnabled = false;

		[Desc("Static profile marker; only consulted while StalemateBreakerEnabled is true.")]
		public readonly bool StalemateSteamrollerProfile = false;

		[Desc("BOTPASSIVE telemetry flag (design _09 LE): one botpassive-diagnostic/1 file per seat. Independent of ",
			"StalemateBreakerEnabled and never read by a decision, so orders, RNG draws and save bytes match on and off.")]
		public readonly bool StalemateDiagnosticsEnabled = false;

		[ActorReference]
		[Desc("Units that form a guerrilla squad.")]
		public readonly HashSet<string> GuerrillaTypes = new();

		[Desc("Percent chance (0-100) that a pass of new guerrilla raiders (derived Skirmisher units, see IsGuerrillaRaider) joins the guerrilla squad. " +
			"Cameo: the engine this came from compared the other way round (join chance = 100 - value); flipped 2026-09-27.")]
		public readonly int JoinGuerrilla = 50;

		[Desc("Max number of units AI has in guerrilla squad")]
		public readonly int MaxGuerrillaSize = 10;

		[Desc("Cameo (maintainer 2026-09-28): how many guerrilla squads may exist at once. New guerrilla units fill the",
			"smallest open squad and a full set opens another, so several small raiding parties work at the same time.",
			"1 keeps the single guerrilla squad of the classic bot.")]
		public readonly int MaxGuerrillaSquads = 1;

		[Desc("Cameo (maintainer 2026-09-28): the guerrilla squad cap grows with game time from MaxGuerrillaSquads to",
			"this value over GuerrillaSquadRampTicks — the later the game, the more fast squads. Below",
			"MaxGuerrillaSquads means no ramp.")]
		public readonly int MaxGuerrillaSquadsLate = 0;

		[Desc("Ticks over which the guerrilla squad cap ramps from MaxGuerrillaSquads to MaxGuerrillaSquadsLate.")]
		public readonly int GuerrillaSquadRampTicks = 30000;

		[Desc("Cameo (AI_DEEP_RESEARCH.md §2.3, CP): ground squads decide to engage and to retreat with the Lanchester",
			"combat predictor over the enemies they can SEE, instead of the fuzzy health/count rule. They retreat when the",
			"predicted ratio drops below the tier's BotLimits.RetreatRatioPct and engage only at EngageMarginPct of it.")]
		public readonly bool UseCombatPredictor = false;

		[Desc("Engage threshold as a percent of the retreat threshold (hysteresis, so a squad does not dither at the line).")]
		public readonly int EngageMarginPct = 150;

		[Desc("Retreat threshold when no BotLimits trait is enabled (percent of predicted strength ratio).")]
		public readonly int DefaultRetreatRatioPct = 50;

		// ---- IMPL02-AGG-CORE (AGGRESSION_PLAN_01 A1-A3, A4 no-abandonment part). Switch-ON only: every field below is read
		// only while StalemateBreakerEnabled (group CD), AggressionEnabled (group CF) and UseCombatPredictor are all true. ----

		[Desc("IMPL02-AGG-CORE switch, group CF_agg_core (Opus S4): set by the ON arm, never in the base yaml. It takes effect",
			"only with StalemateBreakerEnabled (group CD) and UseCombatPredictor; false keeps the FREEZE8 idle/attack decisions.")]
		public readonly bool AggressionEnabled = false;

		[Desc("A1/A2: an idle ground squad attacks when the coalition ratio (own squad + own/allied-bot units near it or its",
			"target + own defences there) is at least this percent. The attacker bias: below 100 means engage an even fight. Range 1-300.")]
		public readonly int AggressionEngageRatioPct = 80;

		[Desc("A2: below this coalition ratio percent the squad retreats; between this and AggressionEngageRatioPct it",
			"regroups forward. A committed squad never retreats while its coalition ratio is at or above it. Range 0-300, and at most AggressionEngageRatioPct.")]
		public readonly int AggressionFleeRatioPct = 50;

		[Desc("A1: own and allied-bot armed units within this many cells of the squad count in its coalition. Range 1-64.")]
		public readonly int AggressionCoalitionCells = 12;

		[Desc("A4: a committed squad does not abandon an engaged own or allied-bot squad within this many cells while the",
			"ratio counting that squad is at or above AggressionFleeRatioPct. Range 1-64.")]
		public readonly int AggressionAllyEngagedCells = 20;

		[Desc("A2: the forward regroup point lies IdleScanRadius plus this many cells from the target, toward the squad. Range 0-32.")]
		public readonly int AggressionRegroupMarginCells = 4;

		[Desc("A2: a squad that has regrouped this many ticks without reaching the attack band falls back to the legacy retreat. Range 0-6000.")]
		public readonly int AggressionRegroupMaxTicks = 750;

		[Desc("A2: once committed, the squad does not flee for this many ticks unless it lost AggressionCommitBreakLossPct. Range 0-3000.")]
		public readonly int AggressionMinCommitTicks = 250;

		[Desc("A2: own committed value lost (percent) that breaks the commit window early. Range 0-100.")]
		public readonly int AggressionCommitBreakLossPct = 50;

		[Desc("A3: squads with fewer units than this never run the flee loop and never regroup; they attack only in the",
			"attack band and otherwise hold. Range 0-20.")]
		public readonly int AggressionMinDispatchUnits = 3;

		[Desc("A3: squads below this total unit value are treated like AggressionMinDispatchUnits squads. Range 0-20000.")]
		public readonly int AggressionMinDispatchValue = 1000;

		[Desc("Cameo DF-2 (AI_DEEP_RESEARCH.md §14): when the master predicts an enemy group heading for an own asset,",
			"draft the idle pool into the protection squad and send it to the own defence nearest that asset BEFORE the",
			"enemy arrives; the squad holds there instead of wandering home, and falls back to it (the lure) when the",
			"combat predictor says it loses alone. False = classic behaviour.")]
		public readonly bool PrepositionDefence = false;

		[Desc("DF-2: only threats predicted to arrive within this many ticks are met in advance.")]
		public readonly int PrepositionMaxEtaTicks = 1500;

		[Desc("DF-2: only threats worth at least this much (cost of the group) are met in advance.")]
		public readonly int PrepositionMinThreatValue = 1500;

		[Desc("DF-2: the rally point is the own armed building within this many cells of the predicted target.")]
		public readonly int PrepositionDefenceSearchCells = 12;

		[Desc("DF-2: a protection squad farther than this from its rally point falls back when it would lose alone.")]
		public readonly int LureRallyRadiusCells = 5;

		[Desc("Cameo DF-3/4 (AI_DEEP_RESEARCH.md §14, maintainer 2026-09-28): when a predicted attack is met, each fast",
			"(guerrilla / harass) squad that can reach the rally point before the enemy JOINS the defence; one that cannot",
			"PUNISHES instead — it strikes a remembered enemy building (its priority tags first: harvesters, production)",
			"while the enemy army is away. Needs PrepositionDefence.")]
		public readonly bool FastSquadsReactToThreats = false;

		[Desc("DF-3/4: a squad reacts to one predicted attack at most once per this many ticks.")]
		public readonly int FastSquadReactionCooldownTicks = 1500;

		[Desc("Protection release: after this many ticks with no enemy in range, no valid or visible target, no",
			"perceived threat to the base (pressure at home, master Pressured/Emergency) and no predicted attack on an",
			"own asset, the protection squad is released — raiders back to guerrilla squads, spec ops to harass",
			"squads, the rest to the attack pool. 0 = classic behaviour (the squad never releases).")]
		public readonly int ProtectionIdleDissolveTicks = 0;

		[Desc("Escort requests (EX): consume IBotProtectionRequestProvider jobs - a module asking for a guard",
			"(e.g. an MCV driving to an expansion site) drafts the same idle pool into the protection squad, which",
			"rallies AT the guarded point. Live requests count as a task against ProtectionIdleDissolveTicks;",
			"a real predicted threat outranks any request. False = classic behaviour (the",
			"frankenstein instances flip it on for the A/B).")]
		public readonly bool UseProtectionRequests = false;

		[Desc("Anti-air escort (CA-3): every assault force must field at least",
			"AntiAirEscortMinUnits AA-capable units AND enough AA value to cover the",
			"share ramp (AntiAirEscortMinSharePct early up to AntiAirEscortMaxSharePct",
			"late, over AntiAirEscortRampTicks) - the longer the game, the more air the",
			"enemy fields. A shortfall is requested from unit production (cheapest",
			"buildable AA-capable unit). False = classic behaviour.")]
		public readonly bool EnsureAntiAirEscort = false;

		[Desc("Anti-air escort: flat floor - an assault never fields fewer AA-capable",
			"units than this.")]
		public readonly int AntiAirEscortMinUnits = 3;

		[Desc("Anti-air escort: required share of the assault's value in AA-capable",
			"units at game start, percent.")]
		public readonly int AntiAirEscortMinSharePct = 20;

		[Desc("Anti-air escort: required share of assault value at ramp end, percent -",
			"the late-game floor (a third of the force must answer air).")]
		public readonly int AntiAirEscortMaxSharePct = 33;

		[Desc("Anti-air escort: game ticks over which the required share ramps from",
			"min to max.")]
		public readonly int AntiAirEscortRampTicks = 60000;

		[Desc("Anti-air escort: the share the requirement falls to when a confident",
			"enemy-army read shows NO air units - token cover against unseen tech.")]
		public readonly int AntiAirEscortRelaxedSharePct = 10;

		[Desc("Anti-air escort: respond to observed enemy air at this percent of the",
			"enemy's air share of their army value (150 = answer 30% air with a 45%",
			"AA share).")]
		public readonly int AntiAirEscortResponsePct = 150;

		[Desc("Anti-air escort: absolute cap on the required AA share, percent - the",
			"assault still needs a ground punch.")]
		public readonly int AntiAirEscortCapSharePct = 60;

		[Desc("Anti-air escort: observed enemy army value at which the air read is",
			"trusted - below this the mixed-army time ramp stays the prior.")]
		public readonly int AntiAirEscortMinArmySample = 3000;

		[Desc("Siege artillery (CA-3): the main army always fields guns that outrange",
			"base defences - at least ArtillerySiegeMinUnits pieces plus artillery worth",
			"ArtillerySiegeSharePct of the assault's value. A shortfall is requested from",
			"unit production (cheapest buildable artillery). False = classic behaviour.")]
		public readonly bool EnsureArtillerySiege = false;

		[Desc("Siege artillery: flat floor - the main army never fields fewer pieces.")]
		public readonly int ArtillerySiegeMinUnits = 2;

		[Desc("Siege artillery: required share of the assault's value in artillery, percent.")]
		public readonly int ArtillerySiegeSharePct = 15;

		[Desc("Units that form harasser squads — high-value-target raids that launch once a",
			"quorum gathers (upstream CA harasser port; empty = off). Shares the guerrilla",
			"hit/run-adjacent routing exemption but fights with ordinary attack states.")]
		public readonly HashSet<string> HarasserTypes = new HashSet<string>();

		[Desc("Harasser squads wait for at least this many units before launching.")]
		public readonly int HarassMinLaunchSize = 3;

		[Desc("Distinct route candidates a harasser squad requests — the flanking breadth.",
			"It then picks randomly from the last (least direct) routes.")]
		public readonly int HarassRouteCount = 12;

		[Desc("Delay (in ticks) between giving out orders to units.")]
		public readonly int AssignRolesInterval = 50;

		[Desc("Delay (in ticks) between issuing a protection order.")]
		public readonly int ProtectInterval = 50;

		[Desc("Delay (in ticks) between updating squads.")]
		public readonly int AttackForceInterval = 75;

		[Desc("Minimum delay (in ticks) between creating squads.")]
		public readonly int MinimumAttackForceDelay = 0;

		[Desc("DI-2 (12.16): the assault dispatch bar scales with the pacing Director's wave phase —",
			"Climax releases on a smaller pool, Relief holds for a rebuild. The bar is re-targeted",
			"every dispatch check so a phase change mid-wait takes effect immediately.",
			"False = the Director publishes telemetry only, bit-identical.")]
		public readonly bool UseDirectorPacing = false;

		[Desc("TC-2 (12.17): an allied bot's Director Climax also opens this bot's launch window —",
			"team waves surge together. Applies DirectorClimaxForceScalePercent as a cap on the",
			"effective scale even when own pacing is off (scale 100). Reads the TC-1 ally",
			"blackboard (ally-published data only); a 1v1 or absent ally provider is bit-identical.")]
		public readonly bool UseTeamSyncAttacks = false;

		[Desc("TC-2b (12.17): answer an allied bot's broadcast defend request — a protect squad",
			"rallies at the ally's published defend position, below own threat and own escort",
			"requests in priority. The draft still honours the CA-2 reserve (the ally's position",
			"is outside our base radius, so it is never treated as an emergency).",
			"False = allies are never answered, bit-identical.")]
		public readonly bool UseTeamDefendAnswers = false;

		[Desc("Minimum idle units at home before an ally defend request is answered — a thin",
			"pool stays home regardless of how loud the request is.")]
		public readonly int TeamDefendAnswerMinPoolUnits = 8;

		[Desc("Ticks a released defend_answer/assist_answer id stays unanswerable — a standing",
			"request the squad kept getting pulled off otherwise re-drafts every pass (observed",
			"16 commit/release cycles on one requester+cell). 0 = off, bit-identical.")]
		public readonly int AllyAnswerCooldownTicks = 0;

		[Desc("TC-3 (12.18): the coalition fold elects exactly one allied responder per defend",
			"request (nearest ArmyCentroid to the defend position) — answer only our own",
			"assignment; the unelected allies stand down. Needs UseTeamDefendAnswers. A missing",
			"provider or an empty election keeps today's TopDefendRequest pick, bit-identical.")]
		public readonly bool UseCoalitionRescue = false;

		[Desc("TC-3 (12.18): the squad's main-target preference folds to the coalition's voted",
			"MainTarget while one is published — the merged-army effect under one directive.",
			"A null coalition target keeps today's provider pick, bit-identical.")]
		public readonly bool UseCoalitionTarget = false;

		[Desc("TC-3 (12.18, assist pass 12.28): answer our own elected expansion-assist",
			"assignment — a protect squad rallies at the ally's published ExpansionAssist",
			"field, strictly below a defend answer (the fold drains the rescue pool first,",
			"and this channel never overrides an own threat or escort). Same pool floor as",
			"UseTeamDefendAnswers. False = assist requests are never answered, bit-identical.")]
		public readonly bool UseCoalitionAssist = false;

		[Desc("Percent of the desired attack force bar required while the Director is in BuildUp.",
			"A disabled/absent Director also reads BuildUp — 100 keeps the baseline bar.")]
		public readonly int DirectorBuildUpForceScalePercent = 100;

		[Desc("Percent of the desired attack force bar required while the Director is in Pressure.")]
		public readonly int DirectorPressureForceScalePercent = 85;

		[Desc("Percent of the desired attack force bar required while the Director is in Climax —",
			"the wave's release: launch with less than the baseline bar demands.")]
		public readonly int DirectorClimaxForceScalePercent = 55;

		[Desc("Percent of the desired attack force bar required while the Director is in Relief —",
			"the wave broke; rebuild above the baseline bar before committing again.")]
		public readonly int DirectorReliefForceScalePercent = 150;

		[Desc("Radius in cells around the base that should be scanned for units to be protected.")]
		public readonly int ProtectUnitScanRadius = 15;

		[Desc("Maximum distance in cells from center of the base when checking for MCV deployment location.",
			"Only applies if RestrictMCVDeploymentFallbackToBase is enabled and there's at least one construction yard.")]
		public readonly int MaxBaseRadius = 20;

		[Desc("Radius in cells that squads should scan for enemies around their position while idle.")]
		public readonly int IdleScanRadius = 10;

		[Desc("Radius in cells that squads should scan for danger around their position to make flee decisions.")]
		public readonly int DangerScanRadius = 10;

		[Desc("Radius in cells that attack squads should scan for enemies around their position when trying to attack.")]
		public readonly int AttackScanRadius = 12;

		[Desc("Radius in cells that protecting squads should scan for enemies around their position.")]
		public readonly int ProtectionScanRadius = 8;

		[Desc("CA-2 (§12.6, Fransbot donor port): the defend draft keeps a reserve instead of",
			"committing the whole idle pool on every attack ping. Waived when the attacker is",
			"already inside MaxBaseRadius of the base centre (the donor's short-ETA emergency).",
			"False = draft everything, bit-identical.")]
		public readonly bool UseDefendPreservation = false;

		[Desc("Idle units the defend draft refuses to commit below (DefendPreservationReservePercent",
			"raises the floor for bigger pools).")]
		public readonly int DefendPreservationMinReserveUnits = 4;

		[Desc("Percent of the draftable idle pool kept in reserve when the preservation guard engages.")]
		public readonly int DefendPreservationReservePercent = 25;

		[Desc("Pools smaller than this always commit fully — a reserve only exists once the",
			"idle force is large enough to split.")]
		public readonly int DefendPreservationTriggerUnits = 6;

		[Desc("UT-3 (§5.1 'defence share'): the TurtleRush axis scales the CA-2 reserve — turtles dig",
			"in deeper, rushers strip the pool for the wave. Only modulates the reserve when",
			"UseDefendPreservation also engages; never creates one on its own. False = yaml",
			"percent verbatim, bit-identical.")]
		public readonly bool UseUtilityDefendReserve = false;

		[Desc("Reserve scale at the Turtle pole (axis 0), percent of the CA-2 reserve.",
			"Interpolates linearly to 100 at neutral.")]
		public readonly int DefendReserveTurtleFactorPercent = 200;

		[Desc("Reserve scale at the Rush pole (axis 100), percent of the CA-2 reserve.",
			"Interpolates linearly to 100 at neutral.")]
		public readonly int DefendReserveRushFactorPercent = 50;

		[Desc("Radius in cells that naval squads should scan for targets.")]
		public readonly int NavalScanRadius = 8;

		[Desc("Enemy target types to never target.")]
		public readonly BitSet<TargetableType> IgnoredEnemyTargetTypes = default(BitSet<TargetableType>);

		// CA additions
		[Desc("Minimum value of units AI must have before attacking.")]
		public readonly int SquadValue = 0;

		[Desc("Random number of up to this value units is added to squad valuee when creating an attack squad.")]
		public readonly int SquadValueRandomBonus = 0;

		[Desc("Maximum random bonus added to squad value at the start of the match.")]
		public readonly int SquadValueMaxEarlyBonus = 0;

		[Desc("Minimum random bonus added to squad value at the end of the ramp.")]
		public readonly int SquadValueMinLateBonus = 0;

		[Desc("Maximum random bonus added to squad value at the end of the ramp.")]
		public readonly int SquadValueMaxLateBonus = 0;

		[Desc("Percent change for ground squads to attack a random priority target rather than the closest enemy.")]
		public readonly int HighValueTargetPriority = 0;

		[Desc("CA-3 (AI_ARCHITECTURE.md 12.5): target army composition by role, percent of own mobile combat units.",
			"Production fills the largest deficit against this mix; absent or empty keeps the proportional pick.",
			"Keys must be combat roles (BotUnitRole.PrimaryRoleOrder); classic carries no mix on purpose -",
			"verbatim upstream behaviour.")]
		public readonly Dictionary<string, int> RoleMix = null;

		[Desc("CA-3 (12.5): arm this personality's RoleMix — production deficit-fills toward it.",
			"Off until the increment A/B (switch group J_rolemix_production); a mix without the flag is inert data.")]
		public readonly bool UseRoleMix = false;

		[Desc("UNIT-MIX-01 (USER 11-24): the minimum percent of the army VALUE this personality keeps in infantry once a barracks exists (the unit builder serves the infantry queue first below it).",
			"Used only with UnitMixCategoryFloor on the unit builder; row um_category_floor.")]
		public readonly int UnitMixInfantryFloorPct = 20;

		[Desc("UNIT-MIX-01: the minimum percent of the army VALUE this personality keeps in aircraft once an airfield exists.")]
		public readonly int UnitMixAircraftFloorPct = 10;

		[Desc("CA-3 (12.5): max ticks a ready attack force waits for the idle pool to cover every role in StageRequiredRoles before launching anyway. 0 disables the composition gate.")]
		public readonly int StageCompositionTicks = 0;

		[Desc("CA-3 (12.5): roles a staged assault must contain at least one pool member of (e.g. frontline, anti_air). Empty disables the stage gate.")]
		public readonly HashSet<string> StageRequiredRoles = new HashSet<string>();

		[Desc("CA-4 (12.7): assault (Rush) squads move in formation - frontline leads at its slowest member's pace, anti-air sits inside, other ground trails behind the frontline centroid, scouts run free.")]
		public readonly bool FormationMovement = false;

		[Desc("CA-4 (12.7): cells behind the frontline centroid that trailing members aim for.")]
		public readonly int FormationTrailCells = 3;

		[Desc("CA-4 (12.7): cells a frontline member may outrun the slowest frontline member before it holds.")]
		public readonly int FormationMaxLeadCells = 6;

		[Desc("Dead band added on top of FormationMaxLeadCells before a leading frontline member is ordered to hold, so members hovering at the threshold do not flip between hold and advance every squad tick (2026-10-04 stutter fix). Only read while UseFormationHysteresis is armed.")]
		public readonly int FormationHoldHysteresisCells = 2;

		[Desc("AR-S (switch group BJ_squad_hysteresis): dead-band formation holds, transition-only squad orders and the latched leader wait — the per-tick identical Stop/AttackMove re-issues cancelled every MoveTo. Off keeps the classic per-tick order stream bit-identical.")]
		public readonly bool UseFormationHysteresis = false;

		[Desc("Fixes two squad-pool accounting defects: retain idle leftovers after attack dispatch and gate allied answer requests on draftable units. False preserves legacy behavior.")]
		public readonly bool UseSquadPoolFixes = false;

		[Desc("CA-4 (12.7, fransbot donor): temporary lead cells granted when the rear frontline member has not moved for a while (chokepoint stall). Reverts to FormationMaxLeadCells the moment the rear moves again.")]
		public readonly int FormationMaxStalledLeadCells = 12;

		[Desc("Contact-first all-in (§12.7b, maintainer 2026-10-02): a Rush squad with a visible enemy inside AttackScanRadius of ANY member",
			"commits wholesale through the attack state (no staging mid-fight). False keeps the leader-scan engage only (classic, the A/B reference).")]
		public readonly bool ContactFirstAllIn = true;

		[Desc("Assault fan (Rush, inside FormationMovement): radius in cells around the squad target at which the approach arc slots sit.")]
		public readonly int AssaultFanRadiusCells = 10;

		[Desc("Assault fan: minimum number of distinct approach headings (arc slots) a Rush squad spreads across for the final approach.")]
		public readonly int AssaultFanMinSlots = 3;

		[Desc("Assault fan: maximum number of distinct approach headings (arc slots) a Rush squad spreads across for the final approach.")]
		public readonly int AssaultFanMaxSlots = 8;

		[Desc("Assault fan: distance in cells to the squad target at which a Rush squad breaks column into the arc fan instead of marching on.")]
		public readonly int AssaultEngageRadiusCells = 18;

		[Desc("Assault fan: ticks early arrivers hold at their arc slot while another prong is still inbound, before the synchronized push anyway.")]
		public readonly int AssaultSyncHoldTicks = 125;

		[Desc("MI: Rush squads micro inside a fight - focus-fire the fastest-kill observed target, damaged members pull back behind the formation anchor, outranging members hold a kite standoff. Micro orders spend IBotActionBudget actions when a producer is present. Own cell, independent of FormationMovement.")]
		public readonly bool SquadMicroEnabled = false;

		[Desc("MI: percent of max HP at or below which a squad member pulls back (at the threshold pulls back).")]
		public readonly int SquadMicroRetreatPct = 35;

		[Desc("MI: cells beyond the target's own range that a kiting member keeps as standoff margin.")]
		public readonly int SquadMicroKiteMarginCells = 2;

		[Desc("6f: Rush squads gather at the own building nearest the target before committing, so the wave arrives together.")]
		public readonly bool StageBeforeAssault = false;

		[Desc("Percent of squad units that must reach the staging point before the assault proceeds.")]
		public readonly int StageAssemblePercent = 60;

		[Desc("Cells around the staging point within which a unit counts as assembled.")]
		public readonly int StageRadiusCells = 8;

		[Desc("Ticks a staging squad waits before committing regardless of assembly.")]
		public readonly int StageTimeoutTicks = 750;

		[Desc("Extra units to treat as heal/repair support squads, beyond the derived set. " +
			"Derived at rules load: every armament must carry a negative-damage, ally-valid " +
			"warhead for the carrier to count as support — no central ids.")]
		public readonly HashSet<string> SupportUnitTypes = [];

		[Desc("Cells a support squad may trail behind its assault squad before catching up.")]
		public readonly int SupportFollowRangeCells = 6;

		[Desc("Prefer actors owned by the bot's main target player when picking a proactive attack target. Falls back to the nearest enemy when that player has no valid candidates.")]
		public readonly bool PreferMainTarget = false;
		[Desc("Allow published master-AI missions to defer or focus newly formed attack forces.")]
		public readonly bool UseMissions = true;
		[Desc("Maximum number of ticks a Defend mission may hold an otherwise ready attack force.")]
		public readonly int MissionDefendHoldTicks = 1500;

		[Desc("TC-2f (AI_ARCHITECTURE.md 12.27): when no published mission is affordable, a Raid card may still",
			"ride the launching wave up to the overcommit cap - the wave commits anyway, steering changes where,",
			"not whether. Off = unchanged classic behaviour.")]
		public readonly bool UseRaidMissionSteering = false;
		[Desc("Percent of the idle force value a steered Raid's RequiredValue may reach (300 = up to 3x overcommit;",
			"RequiredValue is calibrated for a dedicated force).")]
		public readonly int RaidMissionSteerOvercommitPercent = 300;
		[Desc("Floor for the steered-raid cap regardless of the idle pool's value. 0 = ratio only.")]
		public readonly int RaidMissionSteerMinValue = 0;

		[Desc("BM_live_combat_model: run every fight prediction and focus-fire pick on the",
			"balance pipeline's effective-damage model (reliability, falloff, every warhead,",
			"charge-up) instead of the classic main-warhead DPS. False = classic numbers,",
			"bit-identical.")]
		public readonly bool UseEffectiveDamageModel = false;

		[Desc("6g (CN A3): rules-derived BotTargetTags each squad type prefers when choosing targets (artillery, harvester, production, superweapon).")]
		public readonly HashSet<string> AssaultPriorityTags = [];
		public readonly HashSet<string> RushPriorityTags = [];
		public readonly HashSet<string> ArtilleryPriorityTags = [];
		public readonly HashSet<string> AirPriorityTags = [];
		public readonly HashSet<string> NavalPriorityTags = [];
		public readonly HashSet<string> GuerrillaPriorityTags = [];
		public readonly HashSet<string> HarassPriorityTags = [];
		public readonly HashSet<string> ProtectionPriorityTags = [];

		[Desc("Actor tags the support squads prefer to target.")]
		public readonly HashSet<string> SupportPriorityTags = [];

		[Desc("CA-5 (AI_ARCHITECTURE.md 12.8): split air units into fighter/gunship/bomber doctrine squads instead of one generic Air pool per actor type. Off = unchanged classic behaviour.")]
		public readonly bool AirDoctrineEnabled = false;

		[Desc("LC6: log a FOGCANARY-VIOLATION line when a decision consumes an actor this bot cannot observe (unfiltered enumeration or stale target). Diagnostic only - behavior unchanged.")]
		public readonly bool FogCanaryEnabled = false;

		[Desc("12.8: air-superiority role - hunt enemy aircraft, then pick off isolated units. Filled by BotRoleSets.")]
		public readonly HashSet<string> FighterTypes = [];

		[Desc("12.8: close air support role - attach to the main assault and engage what the frontline engages. Filled by BotRoleSets.")]
		public readonly HashSet<string> GunshipTypes = [];

		[Desc("12.8: strike-team role - mass, hit tag-priority targets through the air-threat router, regroup. Filled by BotRoleSets.")]
		public readonly HashSet<string> BomberTypes = [];

		[Desc("Bomber strike teams wait for this many members before flying (12.8: 2-4 aircraft).")]
		public readonly int BomberSquadMinSize = 2;

		[Desc("Bomber strike team cap; further bombers form another team.")]
		public readonly int BomberSquadMaxSize = 4;

		[Desc("Fighters pick off an enemy unit that has at most this many armed allies within DangerScanRadius of it (12.8: isolated targets).")]
		public readonly int FighterPickoffMaxEscorts = 3;

		[Desc("Gunships engage enemies within this many cells of their anchor squad's centre (12.8 CAS radius).")]
		public readonly int GunshipCASRadiusCells = 8;

		[Desc("Priority target tags for fighter pick-offs (e.g. harvester).")]
		public readonly HashSet<string> FighterPriorityTags = [BotTargetTags.Harvester];

		[Desc("Priority target tags for gunship CAS scans near the frontline: kill enemy artillery and straying harvesters first.")]
		public readonly HashSet<string> GunshipPriorityTags = [BotTargetTags.Artillery, BotTargetTags.Harvester];

		[Desc("Priority target tags for bomber strike teams (12.8 strike list: superweapon, conyard, production, refinery, power, harvester, artillery). 'defence' exists in BotTargetTags but is siege-conditional and stays off.")]
		public readonly HashSet<string> BomberPriorityTags = [BotTargetTags.Superweapon, BotTargetTags.Conyard, BotTargetTags.Production, BotTargetTags.Refinery, BotTargetTags.Power, BotTargetTags.Harvester, BotTargetTags.Artillery];

		[Desc("CN3: members per stealth squad - a full squad makes the next cloak-capable unit start another one.")]
		public readonly int StealthSquadMaxSize = 3;

		[Desc("CN3: stealth squads ambush soft high-value targets first (harvesters, then artillery).")]
		public readonly HashSet<string> StealthPriorityTags = [BotTargetTags.Harvester, BotTargetTags.Artillery];

		[Desc("Pre-commit risk gate (AI_FRANSBOT_RESEARCH.md 6c): a proactive ground squad only commits to a target when its unit value beats the remembered enemy threat at that region by this percent margin. Negative disables the gate.")]
		public readonly int AttackRiskMargin = 25;

		[Desc("Actor types to prioritise based on HighValueTargetPriority.")]
		public readonly HashSet<string> HighValueTargetTypes = new HashSet<string>();

		[Desc("Percent change for air squads (that can attack aircraft) to prioritise enemy aircraft.")]
		public readonly int AirToAirPriority = 85;

		[Desc("Limit target types for specific air unit squads.")]
		public readonly Dictionary<string, BitSet<TargetableType>> AirSquadTargetTypes = null;

		[Desc("CA F2p2 (162f00bb6): limit the targets of specific air unit squads by the ARMOR type of the target (key: air unit actor type,",
			"value: armor type names, matched against the target's Armor traits). Squads whose unit type has no entry are unaffected.",
			"Empty (the default) keeps the targetable-type behaviour of AirSquadTargetTypes.")]
		public readonly Dictionary<string, HashSet<string>> AirSquadTargetArmorTypes = null;

		[Desc("CA F2p2 (upstream 'Prioritize buildings over other enemy units', maintainer ruling 2026-10-01): the general squad target search picks the",
			"closest VISIBLE enemy building before other enemy units. Candidates stay the observed, fog-honest ones.")]
		public readonly bool PreferBuildingTargets = false;

		[Desc("CA F2p2 (upstream value-only attack force, maintainer ruling 2026-10-01): launch an attack squad on idle unit value alone (SquadValue > 0),",
			"without the SquadSize unit-count gate. MaxIdleUnits still forces a launch.")]
		public readonly bool ValueOnlyAttackLaunch = false;

		[Desc("CA F2p2 (2bad89a77): harass / indirect routes start from the own base building closest to the target (or the squad leader when closer)",
			"instead of from the squad leader. Falls back to the leader when no route is found from the building.")]
		public readonly bool RouteFromNearestOwnBuilding = false;

		[Desc("CA F2p2 (2bad89a77, 9a68fea15, b831676de): upstream squad state tweaks.",
			"Idle squads return to base with AttackMove instead of Move; an attacking ground squad that loses its target picks an opportunity target",
			"in AttackScanRadius or resumes AttackMove instead of fleeing; its stuck-drop-to-idle delay is 100 ticks instead of 63;",
			"buildings are recognised by RepairableBuilding instead of Building (walls and some defences stop counting as buildings).")]
		public readonly bool UseUpstreamStateTweaks = false;

		[Desc("Enemy building types around which to scan for targets for naval squads.")]
		public readonly HashSet<string> StaticAntiAirTypes = new HashSet<string>();

		[Desc("Air threats to prioritise above all others.")]
		public readonly HashSet<string> BigAirThreats = new HashSet<string>();

		[Desc("Locomotor used by pathfinding leader for squads")]
		public readonly HashSet<string> SuggestedGroundLeaderLocomotor = new();

		[Desc("Locomotor used by pathfinding leader for squads")]
		public readonly HashSet<string> SuggestedNavyLeaderLocomotor = new();

		[Desc("Percent chance that a regular assault squad will take an indirect (flanking) route instead of the most direct path. 0 to disable.")]
		public readonly int IndirectRouteChance = 0;

		[Desc("Ask region-memory routers (IBotRouteThreatRouter) for waypoints that skirt remembered enemy threat (AI_FRANSBOT_RESEARCH.md 6e). Squads fall back to normal routing when no router answers.")]
		public readonly bool UseRiskRouting = true;

		[Desc("DEPRECATED (AI_ARCHITECTURE.md 12.4a): artillery membership prefers ArtilleryTypes,",
			"the role-derived list; this field is the FALLBACK when that list is empty - @classic",
			"still relies on it. Kept so existing yaml entries load silently.")]
		public readonly int ArtilleryMinRangeCells = 10;

		[Desc("Cells an artillery squad trails its parent assault squad, measured away from the parent's target.")]
		public readonly int ArtilleryHangBackCells = 8;

		[Desc("ARTY-01 (USER P0): artillery micro. Each artillery unit targets defences first, then other structures, then units (a unit only when",
			"no structure is in range or it threatens the artillery); stops at its maximum range minus ArtyRangeMarginCells from the target and",
			"never walks into a known defence's reach; kites back (a Move, not an AttackMove) from hostile units it outranges; and an escort",
			"squad is cut from the assault even when the faction has no FireSupportTypes. Off = the pre-ARTY-01 artillery state, byte for byte.")]
		public readonly bool ArtyMicroEnabled = false;

		[Desc("ARTY-TARGET-01 (USER P0): a sub-switch of ArtyMicroEnabled. Artillery attacks a seen or remembered defence first, then another structure, near its anchor (ArtyAssaultScanCells); a unit is attacked only when it threatens the artillery, or when no structure is known. Row arty_struct_first. Off = the ARTY-01 behaviour.")]
		public readonly bool ArtyStructFirstEnabled = false;

		[Desc("ARTY-TARGET-01 (c2): the radius around an artillery squad's anchor in which the structure-first switch looks for a defence or structure to assault (seen or remembered).")]
		public readonly int ArtyAssaultScanCells = 40;

		[Desc("ARTY-01: cells inside the artillery unit's maximum range it stands off from its target.")]
		public readonly int ArtyRangeMarginCells = 1;

		[Desc("ARTY-01: cells added to a defence's weapon reach that a firing position must keep clear of.")]
		public readonly int ArtyDefenceMarginCells = 2;

		[Desc("ARTY-01: cells added to a hostile unit's weapon reach that a kiting artillery unit keeps (the stand-off).")]
		public readonly int ArtyKiteMarginCells = 2;

		[Desc("ARTY-01: a hostile unit this close (cells) is closing in and counts as a threat to the artillery unit.")]
		public readonly int ArtyThreatRadiusCells = 8;

		[Desc("ARTY-01: the longest single kite or stand-off step (cells) one order moves an artillery unit.")]
		public readonly int ArtyMaxStepCells = 6;

		[Desc("ARTY-01: ticks before the same artillery unit gets another micro order (stops order thrash).")]
		public readonly int ArtyOrderCooldownTicks = 12;

		[Desc("DEFEND-ALLY-01 (USER P0): when an own or allied unit or building within DefendAllyRadiusCells of idle units takes damage, those idle",
			"pool units and idle squads respond to the nearest visible enemy. Leases are respected. Off = no response, byte for byte.")]
		public readonly bool DefendAllyEnabled = false;

		[Desc("DEFEND-ALLY-01: radius (cells) around the responders in which an attacked friendly is noticed, and from which they are drafted.")]
		public readonly int DefendAllyRadiusCells = 25;

		[Desc("DEFEND-ALLY-01: how far (cells) from the attacked friendly the attacker is searched for.")]
		public readonly int DefendAllyAttackerScanCells = 12;

		[Desc("DEFEND-ALLY-01: ticks between scans for attacked friendlies.")]
		public readonly int DefendAllyIntervalTicks = 25;

		[Desc("DEFEND-ALLY-01: ticks after a response before the next one is considered.")]
		public readonly int DefendAllyCooldownTicks = 100;

		[Desc("WAVE-MIN-01 (USER rule, 2026-11-23): an attack wave leaves the base only when the idle pool holds at least BotLimits.WaveMinUnits",
			"units AND at least BotLimits.WaveMinValue summed unit cost (the difficulty line). Applies only to moving out to attack the enemy:",
			"base defence, DEFEND-ALLY responses, harvester retaliation, scouts and engineer drops never pass through it. Default off (Classic).")]
		public readonly bool WaveMinEnabled = false;

		[Desc("WAVE-MIN-01: personality floor for the wave unit count. The applied bar is max(tier line, this): a personality may raise the",
			"minimum, never lower it. 0 = no floor.")]
		public readonly int WaveMinUnits = 0;

		[Desc("WAVE-MIN-01: personality floor for the wave summed unit cost (credits). The applied bar is max(tier line, this). 0 = no floor.")]
		public readonly int WaveMinValue = 0;

		[Desc("ARMY-MIX-01 (USER rule, 2026-11-23): squads mix ALL available unit types, never single-type groups. An attack wave needs at least",
			"WaveMixMinRoles distinct roles in the idle pool (or every available role when fewer exist); the unit builder picks WHAT to build",
			"for a missing role (never whether to build) and a wave that still lacks one waits at most WaveMixWaitTicks. Default off (Classic).")]
		public readonly bool WaveMixEnabled = false;

		[Desc("ARMY-MIX-01: distinct combat roles (frontline, anti_armour, anti_infantry, anti_air, artillery, skirmisher) an attack wave must hold.")]
		public readonly int WaveMixMinRoles = 3;

		[Desc("ARMY-MIX-01: longest a ready wave waits for a missing role before it goes anyway. 0 = never wait.")]
		public readonly int WaveMixWaitTicks = 1500;

		[Desc("ARMY-MIX-01: ticks one unit-builder pick for a missing role counts as covering it, so several queues do not all build the same role.")]
		public readonly int WaveMixPickCoverTicks = 200;

		[Desc("ARTY-02 (USER rule, 2026-11-23), a sub-switch of ArtyMicroEnabled: orphaned artillery (no assault to trail and no escort left)",
			"disengages with Move orders, away from threats, and joins the nearest friendly attack squad that is not retreating and is reachable by a",
			"SAFE route (own first, then allied squads when AggTeamEnabled); with none it takes the safest route home and rejoins the pool. Never",
			"keeps attacking alone. Default off (Classic).")]
		public readonly bool ArtyOrphanEnabled = false;

		[Desc("ARTY-02: cells around the orphaned artillery scanned for known threats when a route is planned or re-checked.")]
		public readonly int ArtyEscapeScanCells = 45;

		[Desc("ARTY-02: margin added to a known enemy's weapon range to get the length out to which a route must keep clear (defence reach = range + margin).")]
		public readonly int ArtyEscapeMarginCells = 2;

		[Desc("ARTY-02: reach of an enemy structure without a weapon (a base counts as a threat zone), in cells.")]
		public readonly int ArtyEscapeBaseReachCells = 10;

		[Desc("ARTY-02: cost in cells added to a route for every threat whose reach it enters, so a safe detour beats a short unsafe line.")]
		public readonly int ArtyEscapePenaltyCells = 40;

		[Desc("ARTY-02: friendly attack squads farther than this (cells) are not considered.")]
		public readonly int ArtyEscapeMaxSquadCells = 60;

		[Desc("ARTY-02: at most this many nearest friendly squads (own, then allied) are costed per plan.")]
		public readonly int ArtyEscapeMaxCandidates = 4;

		[Desc("ARTY-02: waypoints asked from the threat-aware region router per route.")]
		public readonly int ArtyEscapeMaxWaypoints = 4;

		[Desc("ARTY-02: the orphan merges into a friendly squad (or rejoins the pool at home) once within this many cells of it.")]
		public readonly int ArtyEscapeArriveCells = 6;

		[Desc("ARTY-02: ticks between route re-checks on the way (never per tick).")]
		public readonly int ArtyEscapeRecheckTicks = 50;

		[Desc("UT-1 (AI_DEEP_RESEARCH.md §5.1): the MinimumAttackForceDelay reset scales by the",
			"master's Turtle<->Rush utility axis (IBotUtilityAxes) — 100 (Rush) x0.6, 50 x1.0,",
			"0 (Turtle) x1.5. Off, or no enabled provider, keeps the unchanged delay.")]
		public readonly bool UseUtilityAxes = false;

		[Desc("AR-S residual (2026-10-04): squad states only queue an order to a member when the " +
			"(order, quantized target) actually changed — identical per-tick re-issues cancel the " +
			"in-flight activity and read as stop-start stutter. Also latches the protection " +
			"rally/lure mode and the shared Retreat flee-home pick per episode. " +
			"Off = pre-change order stream.")]
		public readonly bool UseSquadOrderDedup = false;

		[Desc("AR-S residual 2 (BL_protection_episode_guard): the protection lure decision gets " +
			"consecutive-eval hysteresis — a lure episode enters on ProtectionLureEnterConfirmTicks " +
			"consecutive losing evals and aborts on ProtectionLureAbortConfirmTicks consecutive " +
			"non-losing evals, so a flickering predictor verdict cannot alternate Move-to-rally and " +
			"engage-AttackMove every squad tick. Engage entry itself is never confirmed. " +
			"Off = the per-eval decision (unchanged stream).")]
		public readonly bool UseProtectionEpisodeGuard = false;

		[Desc("Consecutive losing evals before a lure episode starts (BL_protection_episode_guard). Evals run once per AttackForceInterval, so 2 = engage keeps running one extra round.")]
		public readonly int ProtectionLureEnterConfirmTicks = 2;

		[Desc("Consecutive non-losing evals before an in-flight lure episode aborts back to engage (BL_protection_episode_guard). 2 bounds a real re-engage delay to one eval (~AttackForceInterval ticks) while a single flicker can never abort.")]
		public readonly int ProtectionLureAbortConfirmTicks = 2;

		[Desc("AR-S2 (BO_squad_move_dedup): the defence preposition tick re-pushes " +
			"AttackMove(rally) to every protection member each ProtectInterval — a same-cell " +
			"resend that cancels the in-flight activity (the dominant untagged order-churn " +
			"emitter in the tagged 2026-10-05 attribution). Armed: re-push only when the rally " +
			"moved past ProtectionRallyHysteresisCells or members joined; the state machine keeps " +
			"owning per-tick combat/lure orders. Off = the per-interval group push (unchanged stream).")]
		public readonly bool UseProtectionRallyDedup = false;

		[Desc("Dead band on the protect rally before the manager re-pushes the squad's march order (BO_squad_move_dedup). A threat/request target jittering inside the band keeps the in-flight order; a real redirect beyond it re-orders everyone.")]
		public readonly int ProtectionRallyHysteresisCells = 4;

		[Desc("LEARN-P6 (BP_squad_desire, SPEC 2026-10-05 §11): the enabled IBotSquadDesire provider's " +
			"picked stance drives six distinct ground routes at the regular squad cadence, with " +
			"an independent integer combat safety guard. The provider computes " +
			"desirability from the packaged fog-honest SquadDesireSignals; it is the only owner of " +
			"stance choice (§19.3). Off, or no enabled provider, keeps the unchanged binary call.")]
		public readonly bool UseSquadDesire = false;

		[Desc("UBA-SQUAD-01 S3 (design 9a8956e1): squad membership drives the unit lease. A unit is claimed the moment it " +
			"enters a squad and released the moment it leaves its last one; the heartbeat only renews, hands off a unit " +
			"another module holds, and counts what the door missed (door_bypass). Off, or no lease registry, keeps the " +
			"heartbeat-only claim and release unchanged.")]
		public readonly bool SquadLeaseMembership = false;
		// M2-e S3 (switch SquadDoorRefusedRemoves, restraint row squad_door_refused_removes): a refused lease claim takes the unit out of the squad list that took it, at the end of that write. Off = the heartbeat hands it off as before.
		public readonly bool SquadDoorRefusedRemoves = false;

		/// <summary>A9: the aggression threshold named by its yaml key (the keys of AggressionPolicyCA.Ranges).</summary>
		internal int AggressionValue(string key) => key switch
		{
			nameof(AggressionEngageRatioPct) => AggressionEngageRatioPct,
			nameof(AggressionFleeRatioPct) => AggressionFleeRatioPct,
			nameof(AggressionCoalitionCells) => AggressionCoalitionCells,
			nameof(AggressionAllyEngagedCells) => AggressionAllyEngagedCells,
			nameof(AggressionRegroupMarginCells) => AggressionRegroupMarginCells,
			nameof(AggressionRegroupMaxTicks) => AggressionRegroupMaxTicks,
			nameof(AggressionMinCommitTicks) => AggressionMinCommitTicks,
			nameof(AggressionCommitBreakLossPct) => AggressionCommitBreakLossPct,
			nameof(AggressionMinDispatchUnits) => AggressionMinDispatchUnits,
			nameof(AggressionMinDispatchValue) => AggressionMinDispatchValue,
			_ => throw new ArgumentOutOfRangeException(nameof(key), key, "not an aggression threshold")
		};

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);

			if (DangerScanRadius <= 0)
				throw new YamlException("DangerScanRadius must be greater than zero.");

			// A9: every aggression threshold stays inside its documented range (AggressionPolicyCA.Ranges).
			var aggressionError = AggressionPolicyCA.RangeError(AggressionValue);
			if (aggressionError != null)
				throw new YamlException(aggressionError);

			// A10: every rally parameter stays inside its documented range and the score weights are not all zero.
			var rallyError = RetreatRallyPolicyCA.RangeError(RetreatRallyValue);
			if (rallyError != null)
				throw new YamlException(rallyError);

			if (SquadValueMaxEarlyBonus > SquadValueMaxLateBonus)
				throw new YamlException("SquadValueMaxEarlyBonus cannot be greater than SquadValueMaxLateBonus.");

			if (SquadValueMinLateBonus > SquadValueMaxLateBonus)
				throw new YamlException("SquadValueMinLateBonus cannot be greater than SquadValueMaxLateBonus.");

			if (DirectorBuildUpForceScalePercent < 0 || DirectorPressureForceScalePercent < 0 ||
				DirectorClimaxForceScalePercent < 0 || DirectorReliefForceScalePercent < 0)
				throw new YamlException("Director force scale percents cannot be negative.");

			if (DirectorBuildUpForceScalePercent > 400 || DirectorPressureForceScalePercent > 400 ||
				DirectorClimaxForceScalePercent > 400 || DirectorReliefForceScalePercent > 400)
				throw new YamlException("Director force scale percents above 400 are not supported.");

			if (DefendReserveTurtleFactorPercent < 0 || DefendReserveRushFactorPercent < 0)
				throw new YamlException("Defend-reserve axis factor percents cannot be negative.");

			if (DefendReserveTurtleFactorPercent > 400 || DefendReserveRushFactorPercent > 400)
				throw new YamlException("Defend-reserve axis factor percents above 400 are not supported.");

			if (SquadValueRandomBonus != 0 &&
				(SquadValueMaxEarlyBonus != 0 || SquadValueMinLateBonus != 0 || SquadValueMaxLateBonus != 0))
				throw new YamlException("SquadValueRandomBonus cannot be combined with squad value ramp bonuses.");

			// A RoleMix key outside the combat taxonomy can never be counted or filled —
			// fail at load like a predicate typo instead of silently starving the queue.
			if (RoleMix != null)
				foreach (var role in RoleMix.Keys)
					if (!BotUnitRole.CombatRoles.Contains(role))
						throw new YamlException($"RoleMix key `{role}` is not a combat role (valid: {string.Join(", ", BotUnitRole.PrimaryRoleOrder)}).");

			// Derive support units from weapon metadata: an actor is support only when
			// EVERY armament it carries heals (negative-damage, ally-valid warhead).
			// Requiring all armaments excludes hybrids that also fight — the RA2 IFVs,
			// Tesla Trooper, WC2 knights/paladins and the SCV each carry a heal weapon
			// alongside damage weapons and must not be pulled out of combat squads.
			foreach (var actor in rules.Actors.Values)
			{
				// Support must be mobile to follow a squad — a heal-armament building
				// (repair aura/depot) is not a squad member.
				if (actor.Name.StartsWith('^') ||
					(!actor.HasTraitInfo<MobileInfo>() && !actor.HasTraitInfo<AircraftInfo>()))
					continue;

				var armaments = actor.TraitInfos<ArmamentInfo>()
					.Where(a => !string.IsNullOrEmpty(a.Weapon))
					.ToList();

				if (armaments.Count == 0)
					continue;

				// An unresolvable weapon cannot be proven to heal, so it disqualifies.
				if (AirDropAdmissionCA.Heals(rules, armaments))
				{
					SupportUnitTypes.Add(actor.Name);
				}
			}
		}

		public override object Create(ActorInitializer init) { return new SquadManagerBotModuleCA(init.Self, this); }
	}

	public partial class SquadManagerBotModuleCA : ConditionalTrait<SquadManagerBotModuleCAInfo>, IBotEnabled, IBotTick, IBotRespondToAttack, IBotPositionsUpdated, IGameSaveTraitData, INotifyActorDisposing, IBotMissionAssignmentProvider
	{
		const float SquadValueRampDurationTicks = 20f * 60f * 25f; // Assumes the default 25 ticks per second.

		// CA F2p2 (2bad89a77): own base buildings for route planning, from the construction yard index (no world scan).
		public IEnumerable<Actor> OwnBaseBuildings => constructionYardBuildings.Actors.OrderBy(a => a.ActorID);

		public CPos GetRandomBaseCenter()
		{
			var randomConstructionYard = constructionYardBuildings.Actors.OrderBy(a => a.ActorID).RandomOrDefault(BotRng.For(Player, nameof(SquadManagerBotModuleCA)));

			return randomConstructionYard?.Location ?? initialBaseCenter;
		}

		public readonly World World;
		public readonly Player Player;

		public readonly Predicate<Actor> unitCannotBeOrdered;
		// UBA-SQUAD-01 S2: the membership book of this manager, a shadow of the squad member lists (design 9a8956e1). Nothing reads it for a decision.
		// The idle pool below is not in it: other modules write that list through the engine's IBotNotifyIdleBaseUnits (a plain List).
		internal readonly SquadMembershipBook<Actor, ISquadMemberContainer<Actor>> Members = new();
		readonly List<UnitWposWrapper> unitsHangingAroundTheBase = new();

		// Units that the bot already knows about. Any unit not on this list needs to be given a role.
		readonly List<Actor> activeUnits = new();

		public SquadRoster<SquadCA> Squads = new(s => s.Units.Record(), s => s.Units.Forget());

		// §12.14 PL: attacks-launched telemetry (record-only).
		public int OffensiveSquadsLaunched;

		// Default-off observed-only evidence; construction/admission is not a launch.
		readonly M13PlayerStateCA m13State = new();
		SquadManagerBotModuleCA m13CachedStateOwner;
		SquadManagerBotModuleCA M13StateOwner => m13CachedStateOwner ??= Player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>()
			.FirstOrDefault(m => m.Info.AttackLivenessEnabled) ?? this;
		internal AttackLivenessEvalCA AttackLiveness => Info.AttackLivenessEnabled
			? M13StateOwner.m13State.Liveness : m13State.Liveness;
		readonly Dictionary<Actor, OffensiveActivityObservationCA> livenessActivities = new();
		Actor m13CandidateTarget;

		// M13 bookkeeping lives on the squad records themselves (M13WaveId,
		// M13IntentTick/Wave, M13Response, M13ObservedProgress) so it serializes with
		// the squad. The intent's subject outlives squad removal: keep the reference.
		SquadCA m13IntentSquad;
		SquadCA m13ResponseSquad;
		BotProtectionRequest m13ResponseRequest;
		BotProtectionRequest? yardEscortReceipt;
		PrepositionChannelCA m13ResponseChannel;
		bool m13MembershipPending;
		string M13ManagerIdentity => "m13:" + Array.IndexOf(
			Player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().ToArray(), this);

		readonly ActorIndex.OwnerAndNamesAndTrait<BuildingInfo> constructionYardBuildings;

		IBot bot;
		IBotPositionsUpdated[] notifyPositionsUpdated;
		IBotNotifyIdleBaseUnits[] notifyIdleBaseUnits;
		IBotAircraftBuilder[] aircraftBuilders;
		IBotMainTargetProvider[] mainTargetProviders;
		IBotRegionThreatProvider[] threatProviders;
		IBotFoggedEnemyProvider[] fogProviders;
		IBotRouteThreatRouter[] routeRouters;
		IBotPersonalityLeadProvider[] leadProviders;
		IBotMissionProvider[] missionProviders;
		IBotMissionOutcomeSink[] missionOutcomeSinks;
		IBotSiegeAdvisor[] siegeAdvisors;
		IBotCombatVeto[] combatVetoes;
		IBotFightThresholds[] fightThresholds;
		IBotUnitRoles unitRoles;

		// The merged roles provider (§12.4, Cameo assembly) is a genericbot-gated
		// ConditionalTrait, so resolve lazily — at Created its condition may not be
		// granted yet. Null provider = every roles-driven feature stays off.
		internal IBotUnitRoles UnitRoles =>
			unitRoles ??= Player.PlayerActor.TraitsImplementing<IBotUnitRoles>().FirstEnabledTraitOrDefault();

		// Squad states read the actor->roles map through here (12.7 formation).
		internal IReadOnlyDictionary<string, HashSet<string>> ActorRoles => UnitRoles?.ActorRoles;

		CPos initialBaseCenter;
		Actor airStrikeTarget;
		public CPos[] airStrikeGrid;

		int rushTicks;
		BotPeriod assignRolesTicks; // STAGGER-06 A002 F1
		int rolesPhase = -1; // QW-B phase of the A006 roles snapshot
		BotPeriod attackForceTicks; // STAGGER-06 A004 F1
		int protectionForceTicks;

		// DF-2: where the protection squad waits for a predicted attack, and until when.
		CPos? protectionRally;
		int protectionHoldUntilTick = -1;

		// AR-S2 (BO_squad_move_dedup): which rally cell the protection members
		// were last pushed to, and who carries that push. Only consulted while armed.
		readonly ProtectionRallyDedup<Actor> protectionRallyDedup = new();

		// TC-2b/TC-3 (§12.17/§12.18): the requester whose defend attempt record is open
		// on the ally-answer protect rally — null while the squad serves an own threat or
		// escort. The record lets team_coordination_report count the answers its
		// defend_missions metric exists for.
		// TC-2b/TC-3 (§12.17/§12.18): the mission id of the defend_answer attempt open
		// on the protect rally — null while the squad serves an own threat or escort.
		// One open attempt per id: the rolling hold refresh extends it, a new requester
		// or a new rally cell supersedes it.
		string allyDefendOpen;

		// TC-3 (§12.28): the mission id of the assist_answer attempt open on the same
		// rally — tracked apart from allyDefendOpen so a defend<->assist switch closes
		// the superseded record with its own kind instead of crossing the grammars.
		string allyAssistOpen;

		// The mission id of the open shared-push (secure:<player>) attempt — each
		// Rush launch supersedes the last wave's record; a destroyed wave closes it.
		string securePushOpen;

		// Attempt numbering prefers the per-player BotMissionAttemptTracker: a
		// personality rotation swaps this instance for a sibling with an empty
		// missionAttemptCounters, and attempt 1 re-issued collides the
		// (mission_id, attempt) identity the jsonl schema declares unique.
		int NextMissionAttempt(string id)
		{
			var tracker = Player.PlayerActor.TraitOrDefault<BotMissionAttemptTracker>();
			if (tracker != null)
				return tracker.NextAttemptNumber(id);

			var attempt = missionAttemptCounters.GetValueOrDefault(id) + 1;
			missionAttemptCounters[id] = attempt;
			return attempt;
		}

		int CurrentMissionAttempt(string id)
		{
			return Player.PlayerActor.TraitOrDefault<BotMissionAttemptTracker>()?.CurrentAttemptNumber(id)
				?? missionAttemptCounters.GetValueOrDefault(id);
		}
		Player securePushTarget;

		// Answer ids released while the squad pivoted away — re-picking them inside the
		// cooldown reproduces the commit/release churn the metric flagged (off at 0).
		readonly Dictionary<string, BotCooldown> allyAnswerCooldowns = new();
		int nextPrepositionTick;
		IBotThreatPredictionProvider[] threatPredictionProviders;

		// DESIGN 19.12: the army staging planner, null while no enabled provider exists (classic, switch off = today's behaviour).
		// Looked up once per tick; the planner only plans, this module remains the one that orders the idle pool.
		IBotArmyStaging armyStaging;
		int armyStagingTick = -1;
		IBotInMatchAdaptation inMatchAdaptation;
		int inMatchAdaptationTick = -1;
		BotCooldown nextStagingCooldown;
		readonly Dictionary<Actor, (CPos Cell, int Tick)> stagingOrders = new();

		internal IBotArmyStaging ArmyStaging
		{
			get
			{
				if (armyStagingTick != World.WorldTick)
				{
					armyStagingTick = World.WorldTick;
					armyStaging = Player.PlayerActor.TraitsImplementing<IBotArmyStaging>().FirstEnabledTraitOrDefault();
				}

				return armyStaging;
			}
		}
		// EL-1 (DESIGN 19.13, AI_ARCHITECTURE 12.32): the enabled in-match adaptation provider this tick.
		// Absent (classic, switch off) = RetreatRatioPct runs bit-identical.
		internal IBotInMatchAdaptation InMatchAdaptation
		{
			get
			{
				if (inMatchAdaptationTick != World.WorldTick)
				{
					inMatchAdaptationTick = World.WorldTick;
					inMatchAdaptation = Player.PlayerActor.TraitsImplementing<IBotInMatchAdaptation>().FirstEnabledTraitOrDefault();
				}

				return inMatchAdaptation;
			}
		}
		// LEARN-P6 (SPEC §11): the enabled squad-desire provider this tick. Absent (classic, switch
		// off) SquadCA.Update keeps the legacy state machine and its order calls unchanged.
		IBotSquadDesire squadDesire;
		int squadDesireTick = -1;
		internal IBotSquadDesire SquadDesire
		{
			get
			{
				if (squadDesireTick != World.WorldTick)
				{
					squadDesireTick = World.WorldTick;
					squadDesire = Player.PlayerActor.TraitsImplementing<IBotSquadDesire>().FirstEnabledTraitOrDefault();
				}

				return squadDesire;
			}
		}
		IBotProtectionRequestProvider[] protectionRequestProviders;
		IBotRequestUnitProduction[] unitRequesters;
		IBotUtilityAxes[] utilityAxesProviders;
		IBotScaleTargets[] scaleTargetProviders;

		// CN3: the detector-memory providers the stealth squads read. Conditional
		// (`cn3_stealth_squads`), so enablement is resolved per use, never cached.
		IBotStealthDoctrine[] stealthDoctrines;
		readonly Dictionary<SquadCA, BotCooldown> fastSquadReactedUntil = new();
		int protectionQuietSinceTick = -1;
		int minAttackForceDelayTicks;
		BotMission heldDefendMission;
		int defendMissionHeldSince = -1;
		readonly HashSet<int> defendMissionExhaustedRegions = [];
		public BotMissionAssignment LastMissionAssignment { get; private set; }

		int protectOwnTicks;
		Actor protectOwnFrom;

		// CONSOLIDATE-02 Q3: the own actor whose hit started this ProtectOwn call (null from the timer path).
		Actor protectOwnVictim;

		int desiredAttackForceValue;
		int desiredAttackForceSize;
		int stageSinceTick = -1;
		readonly Dictionary<string, int> cachedUnitValues = new();

		// Loss telemetry (situation log): the role, cost and position each unit held at the last
		// role pass. Squads drop dead units at several sites, so a death is detected here, on the
		// next pass, from this snapshot rather than at any one removal site.
		readonly Dictionary<Actor, (string Role, int Cost, CPos Location)> lastKnownRoles = new();
		readonly Dictionary<string, int> lossesByRole = new();
		readonly Dictionary<string, int> awayLossesByRole = new();

		/// <summary>Cumulative cost of units lost, by the role they held: a squad type or "idle".</summary>
		public IReadOnlyDictionary<string, int> LossesByRole => lossesByRole;

		/// <summary>The part of <see cref="LossesByRole"/> lost outside MaxBaseRadius of the base centre.</summary>
		public IReadOnlyDictionary<string, int> AwayLossesByRole => awayLossesByRole;

		BotLimits botLimits;
		int initialAttackDelay;
		bool limitsRechecked;

		// H1 attention consumer: null when no IBotActionBudget producer is on the
		// player (then squads act unconditionally, as before). squadCursor rotates
		// the per-round pass order so a spent budget staggers rather than starves.
		IBotActionBudget actionBudget;
		int squadCursor;

		// MI order consumer: micro orders (focus-fire, pull-back, kite) spend
		// action budget; a null producer (no HumanPace module) means unlimited,
		// as before. Per-squad attention is already spent by the update loop —
		// callers must not consume TryConsumeAttention again.
		internal bool TryConsumeMicroActions(int count = 1)
		{
			return actionBudget == null || actionBudget.TryConsumeActions(count);
		}

		public SquadManagerBotModuleCA(Actor self, SquadManagerBotModuleCAInfo info)
			: base(info)
		{
			World = self.World;
			Player = self.Owner;

			unitCannotBeOrdered = a => a == null || a.Owner != Player || a.IsDead || !a.IsInWorld || a.CurrentActivity is Enter;
			constructionYardBuildings = new ActorIndex.OwnerAndNamesAndTrait<BuildingInfo>(World, info.ConstructionYardTypes, Player);

			// UBA-SQUAD-01 S3: off = the book has no listener, so not one call is added to a list write.
			if (info.SquadLeaseMembership)
			{
				squadLeaseAdapter = new SquadLeaseAdapter<Actor, IBotUnitLeases>(claimedBySquads, SquadDoorRegistry, SquadDoorClaim, SquadDoorRelease, SquadDoorBegin, SquadDoorRemovesRefused, SquadDrainKeeps);
				squadLeaseDoor = squadLeaseAdapter.Door;
				Members.EnteredIn = squadLeaseAdapter.Entered;
				Members.Left = squadLeaseAdapter.Left;
				Members.RefusedRemoved = RemovedByRefusal;
			}
		}

		IReadOnlyDictionary<string, HashSet<string>> targetTagMap;

		// Lazily built per ruleset: actor name -> rules-derived BotTargetTags.
		internal IReadOnlyDictionary<string, HashSet<string>> TargetTags =>
			targetTagMap ??= BotTargetTags.BuildTagMap(World.Map.Rules);

		internal HashSet<string> PriorityTagsFor(SquadCAType type)
		{
			return type switch
			{
				SquadCAType.Air => Info.AirPriorityTags,
				SquadCAType.Fighter => Info.FighterPriorityTags,
				SquadCAType.Gunship => Info.GunshipPriorityTags,
				SquadCAType.Bomber => Info.BomberPriorityTags,
				SquadCAType.Artillery => Info.ArtilleryPriorityTags,
				SquadCAType.Naval => Info.NavalPriorityTags,
				SquadCAType.Rush => Info.RushPriorityTags,
				SquadCAType.Guerrilla => Info.GuerrillaPriorityTags,
				SquadCAType.Harass => Info.HarassPriorityTags,
				SquadCAType.Protection => Info.ProtectionPriorityTags,
				SquadCAType.Support => Info.SupportPriorityTags,
				SquadCAType.FireSupport => Info.SupportPriorityTags,
				SquadCAType.Stealth => Info.StealthPriorityTags,
				_ => Info.AssaultPriorityTags,
			};
		}

		internal HashSet<string> TagsOf(Actor a)
		{
			return a != null && TargetTags.TryGetValue(a.Info.Name, out var tags) ? tags : null;
		}

		internal HashSet<string> TagsOf(ActorInfo info)
		{
			return info != null && TargetTags.TryGetValue(info.Name, out var tags) ? tags : null;
		}

		internal List<T> PreferSquadTargets<T>(List<T> candidates, SquadCA owner, Func<T, HashSet<string>> tagsOf)
		{
			return owner == null ? candidates : BotTargetTags.PreferTagged(candidates, owner.PriorityTags, tagsOf);
		}

		/// <summary>An enemy that <paramref name="viewer"/> takes for someone else because of its disguise, by the rule AutoTarget uses. Only ever
		/// true for an enemy by its real owner, so asking it can only make a bot leave more alone.</summary>
		public static bool DisguiseFools(Actor target, Actor viewer)
		{
			// while this computer player does not see it, what it last saw of it stands
			if (target != null && LastSeenStands(target, viewer.Owner, out var fooled))
				return fooled;

			return target != null && viewer.Owner.RelationshipWith(target.Owner) == PlayerRelationship.Enemy && !target.AppearsHostileTo(viewer);
		}

		/// <summary>True when the bot's last look stands: an enemy that can wear a disguise and is out of its sight. Never seen: not fooled.</summary>
		static bool LastSeenStands(Actor target, Player player, out bool fooled)
		{
			fooled = false;
			if (target.EffectiveOwner == null || player.RelationshipWith(target.Owner) != PlayerRelationship.Enemy || target.CanBeViewedByPlayer(player))
				return false;

			foreach (var bot in player.PlayerActor.TraitsImplementing<IBotLastSeenDisguise>())
			{
				if (bot.Watching)
				{
					fooled = bot.LastSawFooled(target);
					return true;
				}
			}

			return false;
		}

		bool IsValidEnemyUnit(Actor a)
		{
			if (a == null || a.IsDead || Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || a.Info.HasTraitInfo<HuskInfo>() || a.Info.HasTraitInfo<CarrierSlaveInfo>())
				return false;

			if (DisguiseFools(a, Player.PlayerActor))
				return false;

			var targetTypes = a.GetEnabledTargetTypes();
			return !targetTypes.IsEmpty && !targetTypes.Overlaps(Info.IgnoredEnemyTargetTypes);
		}

		// Use for proactive targeting.
		public bool IsPreferredEnemyUnit(Actor a)
		{
			return IsValidEnemyUnit(a) && !a.Info.HasTraitInfo<AircraftInfo>();
		}

		public bool IsPreferredEnemyBuilding(Actor a)
		{
			return IsValidEnemyUnit(a) && (Info.UseUpstreamStateTweaks
				? a.Info.HasTraitInfo<RepairableBuildingInfo>()
				: a.Info.HasTraitInfo<BuildingInfo>());
		}

		public bool IsPreferredEnemyAircraft(Actor a)
		{
			return IsValidEnemyUnit(a) && a.Info.HasTraitInfo<AircraftInfo>() && a.Info.HasTraitInfo<AttackBaseInfo>();
		}

		public bool IsHighValueTarget(Actor a)
		{
			return IsValidEnemyUnit(a) && Info.HighValueTargetTypes.Contains(a.Info.Name);
		}

		public bool IsAirSquadTargetType(Actor a, SquadCA owner)
		{
			if (a == null || a.IsDead)
				return false;

			var airSquadUnitType = owner.Units[0].Actor.Info.Name;

			// CA F2p2 (162f00bb6): per-type armor filter; only for unit types that have an entry.
			var armorTypes = owner.SquadManager.Info.AirSquadTargetArmorTypes;
			if (armorTypes != null && armorTypes.TryGetValue(airSquadUnitType, out var desiredArmorTypes)
				&& !a.Info.TraitInfos<ArmorInfo>().Any(ai => desiredArmorTypes.Contains(ai.Type)))
				return false;

			if (owner.SquadManager.Info.AirSquadTargetTypes.ContainsKey(airSquadUnitType))
			{
				var targetTypes = a.GetEnabledTargetTypes();

				if (targetTypes.IsEmpty || !targetTypes.Overlaps(owner.SquadManager.Info.AirSquadTargetTypes[airSquadUnitType]))
					return false;
			}

			return true;
		}

		public bool IsNotHiddenUnit(Actor a)
		{
			return a.CanBeViewedByPlayer(Player);
		}

		// 6d fogged observation: when a provider reports fogged scans, squads only
		// pick targets they can see (or remember via FrozenActorLayer). Without a
		// provider the legacy omniscient scans run unchanged — same degradation
		// rule as the risk gate.
		internal bool FoggedScans => FoggedScansActive(IsTraitDisabled, fogProviders);

		// LC6 semantic fog canary: when enabled, every actor a decision consumes must
		// already be observable to this bot — an unfiltered enumeration, a stale
		// remembered target, or a gate counted on an unseen unit all surface as a
		// greppable FOGCANARY-VIOLATION line. Log-only: behavior is unchanged, the
		// line is the evidence the harness greps for.
		internal void CanaryObserved(Actor a, string site)
		{
			if (!Info.FogCanaryEnabled || a == null)
				return;

			FogCanaryViolation(FoggedScans, IsNotHiddenUnit(a), site, a.Info.Name,
				line => AIUtils.BotDebug("AI ({0}): {1}", Player.ClientIndex, line));
		}

		// LC6: same canary over a consumed list — each element is a decision
		// input. Violations stay zero while every upstream filter holds; the
		// list overload keeps per-call-site loops out of the states.
		internal void CanaryObservedAll(IEnumerable<Actor> actors, string site)
		{
			if (!Info.FogCanaryEnabled || actors == null)
				return;

			foreach (var a in actors)
				CanaryObserved(a, site);
		}

		// The pure core so tests can drive it without an Actor/World: a violation is
		// exactly "fog is binding AND the consumed actor was not observable".
		public static bool FogCanaryViolation(bool foggedScans, bool observed, string site, string actorName, Action<string> log)
		{
			if (!foggedScans || observed)
				return false;

			log?.Invoke($"FOGCANARY-VIOLATION site={site} actor={actorName} — decision consumed an unseen actor");
			return true;
		}

		// 6e risk routing: ask region-memory routers for waypoints that skirt
		// remembered threat. Returns null (caller keeps direct routing) when
		// disabled, no router answers, or the router has no useful detour.
		internal List<CPos> RouteAroundThreat(Actor leader, CPos target, int maxWaypoints = 4, CPos? from = null)
		{
			if (!Info.UseRiskRouting || IsTraitDisabled || routeRouters == null)
				return null;

			foreach (var router in routeRouters)
			{
				var route = router.RouteAroundThreat(leader, target, maxWaypoints, from);
				if (route != null && route.Count > 0)
					return route;
			}

			return null;
		}

		public static bool FoggedScansActive(bool traitDisabled, IBotFoggedEnemyProvider[] providers)
		{
			return !traitDisabled && providers != null && providers.Any(p => p.FoggedObservation);
		}

		// 6f + 12.4a: role-derived artillery classification - members of the artillery
		// role (ArtilleryTypes). The range rule this replaced is kept as MaximumEnabledRange
		// for the combat predictor and other callers.
		internal bool IsArtilleryUnit(Actor a)
		{
			if (a == null || a.Info.HasTraitInfo<AircraftInfo>() || a.Info.HasTraitInfo<BuildingInfo>())
				return false;

			// The role list wins when populated; an unapplied instance (e.g. @classic,
			// which stays on its written config) keeps the old range rule so the A/B
			// reference does not move (cameo-mod#633 convention).
			if (Info.ArtilleryTypes.Count > 0)
				return Info.ArtilleryTypes.Contains(a.Info.Name);

			return Info.ArtilleryMinRangeCells >= 0
				&& MaximumEnabledRange(a) >= WDist.FromCells(Info.ArtilleryMinRangeCells);
		}

		// ActorInfo twin of IsArtilleryUnit - the same role-list-first rule applied to a
		// buildable candidate (MaxRange comes from the unit profile, not live traits).
		internal bool IsArtilleryUnit(ActorInfo ai)
		{
			if (ai == null || ai.HasTraitInfo<AircraftInfo>() || ai.HasTraitInfo<BuildingInfo>())
				return false;

			if (Info.ArtilleryTypes.Count > 0)
				return Info.ArtilleryTypes.Contains(ai.Name);

			return Info.ArtilleryMinRangeCells >= 0
				&& BotUnitProfiles.Get(World.Map.Rules, ai).MaxRange >= WDist.FromCells(Info.ArtilleryMinRangeCells);
		}

		// A ship is a `naval` locomotor (the navalunit role's rule); hover and amphibious
		// units move on land and stay ground units (12.4a). NavalUnitsTypes stays as a
		// belt for naval actors carried on other locomotors - a ship must never reach a
		// ground or air squad even when the list misses it.
		internal bool IsNavalUnit(Actor a) =>
			a != null && (a.Info.TraitInfoOrDefault<MobileInfo>()?.Locomotor == "naval" || Info.NavalUnitsTypes.Contains(a.Info.Name));

		// LC5: one defender-draft predicate for every draft site — trait/exclusion checks and the
		// lease check together, so a pool unit another module claims between reconcile passes can
		// never be drafted into a squad behind its owner's back (the `all`-arm double_owner the
		// 10-03 A/B sampled once: squad membership plus a foreign lease).
		bool IsDefenderDraftable(UnitWposWrapper u, IBotUnitLeases leases) =>
			!Info.ExcludeFromSquadsTypes.Contains(u.Actor.Info.Name)
			&& u.Actor.Info.HasTraitInfo<AttackBaseInfo>() && !u.Actor.Info.HasTraitInfo<BuildingInfo>()
			&& !u.Actor.Info.HasTraitInfo<HarvesterInfo>() && !u.Actor.Info.HasTraitInfo<AircraftInfo>()
			&& !IsNavalUnit(u.Actor) && PoolLeaseOk(leases, u.Actor);

		// CA-5 (12.8): air-family squad bookkeeping (NewUnits/Waiting/Rearming) applies
		// to the generic Air squads and the three doctrine types alike.
		internal static bool IsAirFamily(SquadCAType type) =>
			type is SquadCAType.Air or SquadCAType.Fighter or SquadCAType.Gunship or SquadCAType.Bomber;

		// CA-5 (12.8): which squad an air actor joins when AirDoctrineEnabled splits the
		// air pool by role. Unroled air (transports, scouts) stays in generic Air squads.
		// Pure so tests can drive it without a World.
		public static SquadCAType AirSquadTypeFor(
			bool doctrineEnabled, string actorName,
			IReadOnlySet<string> fighterTypes, IReadOnlySet<string> gunshipTypes, IReadOnlySet<string> bomberTypes)
		{
			if (!doctrineEnabled)
				return SquadCAType.Air;

			if (fighterTypes.Contains(actorName))
				return SquadCAType.Fighter;

			if (gunshipTypes.Contains(actorName))
				return SquadCAType.Gunship;

			if (bomberTypes.Contains(actorName))
				return SquadCAType.Bomber;

			return SquadCAType.Air;
		}

		// CA-5 ordering rule (12.8): a guerrilla raider (IsGuerrillaRaider: derived, never a flyer)
		// outranks a derived fighter/gunship/bomber role - but only when the doctrine is on. With the
		// flag off the master order stands (the air branch runs before guerrilla).
		public static bool GuerrillaOutranksAir(bool doctrineEnabled, bool isRaider)
		{
			return doctrineEnabled && isRaider;
		}

		// A member of the written AirUnitsTypes list or - only when the doctrine split is
		// enabled - an actor the role derivation classes as fighter/gunship/bomber. The
		// role lists heal actors the written list misses, but never pull one out of
		// a role squad into generic Air.
		internal bool IsAirUnit(Actor a)
		{
			if (a == null)
				return false;

			if (Info.AirUnitsTypes.Contains(a.Info.Name))
				return true;

			return AirSquadTypeFor(
				Info.AirDoctrineEnabled, a.Info.Name,
				Info.FighterTypes, Info.GunshipTypes, Info.BomberTypes) != SquadCAType.Air;
		}

		internal SquadCAType AirSquadTypeFor(string actorName) =>
			AirSquadTypeFor(Info.AirDoctrineEnabled, actorName, Info.FighterTypes, Info.GunshipTypes, Info.BomberTypes);

		static readonly BitSet<TargetableType> InfantryTargetTypes = new("Infantry");
		static readonly BitSet<TargetableType> GroundTargetTypes = new("Ground");
		static readonly BitSet<TargetableType> AirTargetTypes = new("Air");

		// An artillery escort is the screen's frontline: an armed ground vehicle that
		// can hit ground targets. Infantry cannot keep up, AA-only platforms and
		// support units cannot win the flanker fight, ships cannot screen land guns
		// (12.4a review: the escort pull must pick fighters, not any-kind units).
		internal bool CanEscortArtillery(Actor a) =>
			a.Info.HasTraitInfo<AttackBaseInfo>()
			&& !a.Info.HasTraitInfo<AircraftInfo>()
			&& !a.Info.HasTraitInfo<HarvesterInfo>()
			&& !a.Info.HasTraitInfo<BuildingInfo>()
			&& !IsNavalUnit(a)
			&& !Info.SupportUnitTypes.Contains(a.Info.Name)
			&& !a.GetAllTargetTypes().Overlaps(InfantryTargetTypes)
			&& BotUnitProfiles.Get(World.Map.Rules, a.Info).Weapons.Any(w => w.CanTarget(GroundTargetTypes));

		// A unit covers its squad against air if any of its weapons can hit an air
		// target - the unit-profile weapon table keeps this faction-agnostic (no
		// hard-coded type lists, 12.4a/CA-3).
		internal bool CanHitAir(Actor a) =>
			a.Info.HasTraitInfo<AttackBaseInfo>()
			&& BotUnitProfiles.Get(World.Map.Rules, a.Info).Weapons.Any(w => w.CanTarget(AirTargetTypes));

		// Fog-honest enemy mix read via the canonical composition provider: the
		// master AI's fog memory carries remembered mobile combat value by actor
		// type, buildings already excluded. A caller with no provider (no fog
		// observation) gets (0, 0) - below the sample floor, so the mixed-army
		// prior stands and nothing omniscient leaks in.
		internal (double Air, double Total) ObservedEnemyMix()
		{
			var provider = Player.PlayerActor.TraitsImplementing<IBotEnemyCompositionProvider>().FirstOrDefault();
			if (provider == null || !provider.TryGetEnemyComposition(out var valueByActorType))
				return (0, 0);

			var air = 0.0;
			var total = 0.0;
			foreach (var (name, value) in valueByActorType)
			{
				if (!World.Map.Rules.Actors.TryGetValue(name, out var info))
					continue;

				total += value;
				if (info.HasTraitInfo<AircraftInfo>())
					air += value;
			}

			return (air, total);
		}

		// The required AA share of the assault's value. Base = the time ramp (the
		// mixed-army prior); with a confident enemy read it instead answers the
		// OBSERVED air share at AntiAirEscortResponsePct - or relaxes to the token
		// floor when the enemy provably fields no air.
		internal double RequiredAntiAirShare()
		{
			var baseShare = Info.AntiAirEscortRampTicks <= 0
				? Info.AntiAirEscortMaxSharePct / 100.0
				: (Info.AntiAirEscortMinSharePct
					+ (Info.AntiAirEscortMaxSharePct - Info.AntiAirEscortMinSharePct)
						* Math.Min(1.0, (double)World.WorldTick / Info.AntiAirEscortRampTicks)) / 100.0;

			var (air, total) = ObservedEnemyMix();
			if (total < Info.AntiAirEscortMinArmySample)
				return baseShare;

			if (air <= 0)
				return Math.Min(baseShare, Info.AntiAirEscortRelaxedSharePct / 100.0);

			var respond = air / total * Info.AntiAirEscortResponsePct / 100.0;
			return Math.Min(Info.AntiAirEscortCapSharePct / 100.0, Math.Max(baseShare, respond));
		}

		// The cheapest buildable ground unit that can hit air - it fields fastest and
		// masses easiest. Returns null when no queue can make one (e.g. tech not up).
		ActorInfo PickAntiAirUnit()
		{
			// T7: the census candidates (null on Resume / Defer: no coverage request is made from partial or missing data).
			var rules = World.Map.Rules;
			return CensusCheapest(ai => !ai.HasTraitInfo<BuildingInfo>() && !ai.HasTraitInfo<AircraftInfo>()
					&& ai.HasTraitInfo<MobileInfo>()
					&& ai.TraitInfoOrDefault<MobileInfo>()?.Locomotor != "naval"
					&& BotUnitProfiles.Get(rules, ai).Weapons.Any(w => w.CanTarget(AirTargetTypes)),
				ai => ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? int.MaxValue).Item;
		}

		// The cheapest buildable ground artillery - a siege piece must trail a land
		// assault, so ships are out (same locomotor rule as the AA pick).
		ActorInfo PickArtilleryUnit()
		{
			// T7: the census candidates (null on Resume / Defer).
			return CensusCheapest(ai => ai.HasTraitInfo<MobileInfo>()
					&& ai.TraitInfoOrDefault<MobileInfo>()?.Locomotor != "naval"
					&& IsArtilleryUnit(ai),
				ai => ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? int.MaxValue).Item;
		}

		// CA-3 siege artillery: the main army always carries guns that outrange base
		// defences - at least ArtillerySiegeMinUnits pieces plus ArtillerySiegeSharePct
		// of assault value. Artillery already fielded in squads counts (it is the same
		// siege asset); a shortfall is pushed to production like the AA coverage.
		void RequestSiegeArtillery(IBot bot, SquadCA attackForce, List<UnitWposWrapper> freshArtillery)
		{
			var candidate = PickArtilleryUnit();
			if (candidate == null)
				return;

			var requester = UnitBuilderPick.First(unitRequesters, candidate);
			if (requester == null)
				return;

			var fieldedCount = freshArtillery.Count;
			var fieldedValue = freshArtillery.Sum(u => UnitValue(u.Actor));
			foreach (var sq in Squads.Where(s => s.Type == SquadCAType.Artillery && s.IsValid))
			{
				fieldedCount += sq.Units.Count;
				fieldedValue += sq.Units.Sum(u => UnitValue(u.Actor));
			}

			var forceValue = attackForce.Units.Sum(u => UnitValue(u.Actor)) + fieldedValue;
			var share = Info.ArtillerySiegeSharePct / 100.0;
			var unitCost = candidate.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var neededForShare = unitCost > 0 && share > 0 && share < 1
				? (int)Math.Ceiling(Math.Max(0, share * forceValue - fieldedValue) / (unitCost * (1 - share)))
				: 0;
			var needed = Math.Max(Info.ArtillerySiegeMinUnits - fieldedCount, neededForShare);
			if (needed <= 0)
				return;

			var queued = requester.RequestedProductionCount(bot, candidate.Name);
			for (var i = queued; i < needed; i++)
				requester.RequestUnitProduction(bot, candidate.Name);

			AIUtils.BotDebug("AI ({0}): siege artillery {1} pieces - requested {2}x {3}",
				Player.ClientIndex, fieldedCount, needed - queued, candidate.Name);
		}

		// CA-3 anti-air coverage: an assault without AA dies to the first gunship it
		// cannot shoot back at. Required = the larger of a flat unit floor (never
		// fewer than AntiAirEscortMinUnits) and a share of the force's value ramping
		// 20->33% over the match. The idle pool is already drafted whole, so a
		// shortfall can only be fixed by production - request the missing escorts;
		// produced AA joins the pool and rides the next assault or protection draft.
		void RequestAntiAirCoverage(IBot bot, SquadCA attackForce)
		{
			var candidate = PickAntiAirUnit();
			if (candidate == null)
				return;

			var requester = UnitBuilderPick.First(unitRequesters, candidate);
			if (requester == null)
				return;

			var aaCount = 0;
			var aaValue = 0;
			var forceValue = 0;
			foreach (var u in attackForce.Units)
			{
				var v = UnitValue(u.Actor);
				forceValue += v;
				if (CanHitAir(u.Actor))
				{
					aaCount++;
					aaValue += v;
				}
			}

			// Units needed for the value share - each requested unit also grows the
			// force, so solve the fixpoint: x >= (share*V - aa) / (cost*(1-share)).
			var share = RequiredAntiAirShare();
			var unitCost = candidate.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var neededForShare = unitCost > 0 && share > 0 && share < 1
				? (int)Math.Ceiling(Math.Max(0, share * forceValue - aaValue) / (unitCost * (1 - share)))
				: 0;
			var needed = Math.Max(Info.AntiAirEscortMinUnits - aaCount, neededForShare);
			if (needed <= 0)
				return;

			// Don't stack requests: only ask for what isn't already queued.
			var queued = requester.RequestedProductionCount(bot, candidate.Name);
			for (var i = queued; i < needed; i++)
				requester.RequestUnitProduction(bot, candidate.Name);

			AIUtils.BotDebug("AI ({0}): assault AA coverage {1} units / {2}% of value - requested {3}x {4} (target share {5}%)",
				Player.ClientIndex, aaCount, aaValue * 100 / Math.Max(1, forceValue), needed - queued, candidate.Name, (int)(share * 100));
		}

		// Longest range over the actor's enabled attack traits. Never TraitOrDefault<AttackBase>:
		// 76 mobile ground actors carry two or more (e.g. AttackFrontal + AttackFollow on
		// ts_nod_attackbuggy), and TraitOrDefault throws on the second one.
		internal static WDist MaximumEnabledRange(Actor a)
		{
			var range = WDist.Zero;
			foreach (var attack in a.TraitsImplementing<AttackBase>())
			{
				if (attack.IsTraitDisabled)
					continue;

				var r = attack.GetMaximumRange();
				if (r > range)
					range = r;
			}

			return range;
		}

		// The assault squad an artillery squad trails: nearest living Rush squad.
		internal SquadCA FindAttachableAssault(SquadCA artillery)
		{
			if (!artillery.IsValid)
				return null;

			var from = artillery.Units[0].Actor.CenterPosition;
			SquadCA best = null;
			var bestDistance = long.MaxValue;
			foreach (var squad in Squads)
			{
				if (squad == artillery || !squad.IsValid || squad.Type != SquadCAType.Rush)
					continue;

				var distance = (squad.CenterPosition - from).HorizontalLengthSquared;
				if (distance < bestDistance)
				{
					bestDistance = distance;
					best = squad;
				}
			}

			return best;
		}

		// Point hangBackLength behind the parent's position, away from the target.
		public static WPos HangBackAnchor(WPos parentPos, WPos targetPos, int hangBackLength)
		{
			var offset = parentPos - targetPos;
			var distance = offset.HorizontalLength;
			if (distance <= 0)
				return parentPos;

			return parentPos + new WVec(
				(int)((long)offset.X * hangBackLength / distance),
				(int)((long)offset.Y * hangBackLength / distance),
				0);
		}

		// IsPreferredEnemyUnit restricted to what the bot can currently observe.
		internal bool IsPreferredObservedEnemyUnit(Actor a)
		{
			return IsPreferredEnemyUnit(a) && (!FoggedScans || IsNotHiddenUnit(a));
		}

		// Fogged fallback target: an enemy building the engine's FrozenActorLayer
		// remembers under shroud. The layer invalidates the record when the cell
		// is re-observed empty, so a stale frozen target drops out on its own.
		internal FrozenActor FindFrozenEnemyTarget(WPos from, int attackerValue, SquadCA owner = null, Player targetPlayer = null)
		{
			var layer = Player.FrozenActorLayer;
			if (layer == null)
				return null;

			var map = World.Map;
			// Mirrors Target.IsValidFor's FrozenActor predicate: only rendered
			// ghosts count — hidden (revealed-empty) and invalid records drop out.
			var candidates = layer.FrozenActorsInRegion(map.AllCells)
				.Where(fa => fa.IsValid && fa.Visible && !fa.Hidden && fa.Owner != null
					&& Player.RelationshipWith(fa.Owner) == PlayerRelationship.Enemy
					&& (targetPlayer == null || fa.Owner == targetPlayer)
					&& !fa.TargetTypes.IsEmpty && !fa.TargetTypes.Overlaps(Info.IgnoredEnemyTargetTypes)
					&& !TlCivilianSkipped(fa))
				.ToList();

			var mainTarget = EffectiveMainTarget();
			candidates = PreferOwned(candidates, mainTarget == null ? null : fa => fa.Owner == mainTarget);
			candidates = PreferSquadTargets(candidates, owner, fa => TagsOf(fa.Info));

			if (attackerValue >= 0)
				candidates.RemoveAll(fa => !PassesRiskGate(map.CellContaining(fa.CenterPosition), attackerValue));

			candidates = PowerTargetsOnly(candidates, owner, fa => fa.Info, fa => fa.Owner);

			FrozenActor closest = null;
			var closestDistance = long.MaxValue;
			foreach (var fa in candidates)
			{
				var delta = fa.CenterPosition - from;
				var distance = (long)delta.LengthSquared;
				if (distance < closestDistance)
				{
					closestDistance = distance;
					closest = fa;
				}
			}

			return closest;
		}

		public bool IsValidAllyUnit(Actor a)
		{
			if (a == null || a.IsDead || Player.RelationshipWith(a.Owner) != PlayerRelationship.Ally || a.Info.HasTraitInfo<HuskInfo>() || a.Info.HasTraitInfo<CarrierSlaveInfo>())
				return false;

			return true;
		}

		public CPos[] AirstrikeGrid(Actor self)
		{
			var map = self.World.Map;
			var dangerRadius = Info.DangerScanRadius;

			var columnCount = (map.MapSize.Width + dangerRadius - 1) / dangerRadius;
			var rowCount = (map.MapSize.Height + dangerRadius - 1) / dangerRadius;

			var checkIndices = Exts.MakeArray(columnCount * rowCount, i => new MPos((i % columnCount) * dangerRadius + dangerRadius / 2, (i / columnCount) * dangerRadius + dangerRadius / 2).ToCPos(map));

			return checkIndices;
		}

		protected override void Created(Actor self)
		{
			RegisterDecisionLog();
			notifyPositionsUpdated = self.Owner.PlayerActor.TraitsImplementing<IBotPositionsUpdated>().ToArray();
			notifyIdleBaseUnits = self.Owner.PlayerActor.TraitsImplementing<IBotNotifyIdleBaseUnits>().ToArray();
			aircraftBuilders = self.Owner.PlayerActor.TraitsImplementing<IBotAircraftBuilder>().ToArray();
			mainTargetProviders = self.Owner.PlayerActor.TraitsImplementing<IBotMainTargetProvider>().ToArray();
			threatProviders = self.Owner.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			defenceProviders = self.Owner.PlayerActor.TraitsImplementing<IBotRememberedDefenceProvider>().ToArray();
			mobileStatic = self.Owner.PlayerActor.TraitsImplementing<IBotMobileStaticValues>().FirstOrDefault();
			enemyEstimates = self.Owner.PlayerActor.TraitsImplementing<IBotEnemyStrengthEstimate>().ToArray();
			threatPredictionProviders = self.Owner.PlayerActor.TraitsImplementing<IBotThreatPredictionProvider>().ToArray();
			protectionRequestProviders = self.Owner.PlayerActor.TraitsImplementing<IBotProtectionRequestProvider>().ToArray();
			DropProviders(self);
			unitRequesters = self.Owner.PlayerActor.TraitsImplementing<IBotRequestUnitProduction>().ToArray();
			fogProviders = self.Owner.PlayerActor.TraitsImplementing<IBotFoggedEnemyProvider>().ToArray();
			routeRouters = self.Owner.PlayerActor.TraitsImplementing<IBotRouteThreatRouter>().ToArray();
			leadProviders = self.Owner.PlayerActor.TraitsImplementing<IBotPersonalityLeadProvider>().ToArray();
			missionProviders = self.Owner.PlayerActor.TraitsImplementing<IBotMissionProvider>().ToArray();
			missionOutcomeSinks = self.Owner.PlayerActor.TraitsImplementing<IBotMissionOutcomeSink>().ToArray();
			siegeAdvisors = self.Owner.PlayerActor.TraitsImplementing<IBotSiegeAdvisor>().ToArray();
			combatVetoes = self.Owner.PlayerActor.TraitsImplementing<IBotCombatVeto>().ToArray();
			fightThresholds = self.Owner.PlayerActor.TraitsImplementing<IBotFightThresholds>().ToArray();
			utilityAxesProviders = self.Owner.PlayerActor.TraitsImplementing<IBotUtilityAxes>().ToArray();
			scaleTargetProviders = self.Owner.PlayerActor.TraitsImplementing<IBotScaleTargets>().ToArray();
			stealthDoctrines = self.Owner.PlayerActor.TraitsImplementing<IBotStealthDoctrine>().ToArray();
			airStrikeGrid = AirstrikeGrid(self);

			// LAG-RCA-02: the effective weapon models and unit profiles are built at load, enabled or not (no first-plan spike).
			TargetPrioWarmModels();
		}

		protected override void TraitEnabled(Actor self)
		{
			botLimits = self.Owner.PlayerActor.TraitsImplementing<BotLimits>().FirstEnabledTraitOrDefault();
			actionBudget = self.Owner.PlayerActor.TraitsImplementing<IBotActionBudget>().FirstEnabledTraitOrDefault();

			// INFANTRY-RUSH-01: the public starts are read at load, never at the first target pick (PERF RULE: no first-use spike after tick 10).
			if (Info.InfantryRush || Info.AirScoutOn)
				InfantryRushStarts();

			// TANK-SNEAK-01: the play registers with the pressure director (only with its own switch).
			TankSneakRegister();

			if (botLimits != null)
				initialAttackDelay = botLimits.Info.InitialAttackDelay;

			limitsRechecked = false;

			// Avoid all AIs reevaluating assignments on the same tick, randomize their initial evaluation delay.
			assignRolesTicks = BotPeriod.F1(World.WorldTick, BotRng.For(Player, nameof(SquadManagerBotModuleCA)).Next(0, Info.AssignRolesInterval), Info.AssignRolesInterval);
			attackForceTicks = BotPeriod.F1(World.WorldTick, BotRng.For(Player, nameof(SquadManagerBotModuleCA)).Next(0, Info.AttackForceInterval), Info.AttackForceInterval);
			protectionForceTicks = BotRng.For(Player, nameof(SquadManagerBotModuleCA)).Next(0, Info.ProtectInterval);
			minAttackForceDelayTicks = BotRng.For(Player, nameof(SquadManagerBotModuleCA)).Next(0, Info.MinimumAttackForceDelay) +
				RemainingInitialAttackDelay(initialAttackDelay, World.WorldTick);

			TeamLeadSwitchTakeover();

			// TARGET-PRIO S1: tag map, tech buildings and weapon table at load (PERF RULE), only when a TARGET-PRIO switch is armed.
			TargetPrioWarmUp();

			// Without this the desired force stays 0/0 and the very first
			// `idleUnits >= desired` check passes unconditionally — an empty Rush
			// squad on the first tick the module runs (and after every load).
			SetNextDesiredAttackForce();
		}

		protected override void TraitDisabled(Actor self)
		{
			if (Info.AttackLivenessEnabled && m13ResponseSquad != null)
				ReleaseM13Response(bot, TeamResponseReleaseCA.Stale);
			heldDefendMission = null;
			defendMissionHeldSince = -1;
			defendMissionExhaustedRegions.Clear();

			// LATEPUSH-01 P2 (row lp_handover): before the squads go, the open pushed order learns which units were part of it (no-op with the row off).
			LatePushHandoverRecord();

			// BOTPASSIVE: a live breaker wave outlives the manager; the next enabled manager re-forms its squad.
			stalemateSquad = null;
			foreach (var squad in Squads)
				DismissSquad(squad);

			Squads.Clear();
			activeUnits.Clear();
			unitsHangingAroundTheBase.Clear();

			// The next personality's manager takes these units over; counting their deaths here too
			// when this one is re-enabled would book them twice.
			lastKnownRoles.Clear();
			foreach (var n in notifyIdleBaseUnits)
				n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);
		}

		public static int RemainingInitialAttackDelay(int initialAttackDelay, int worldTick)
		{
			return Math.Max(0, initialAttackDelay - worldTick);
		}

		void IBotEnabled.BotEnabled(IBot bot)
		{
			this.bot = bot;
		}

		void IBotTick.BotTick(IBot bot)
		{
			// PERF-F1: the shared enemy lists live for exactly this call.
			BeginEnemyScanPass();
			try
			{
				DropVisit(bot);
				// REPAIR-USE-01: heavily damaged squad members are sent to repair, one squad per tick.
				RepairSquadPass();

				// DEPLOY-AHEAD-01 (row deploy_ahead_01): before the squads give their orders, so a unit that sets up now is left out of them.
				DeployAheadPass(bot);
				BotTickBody(bot);
			}
			finally
			{
				EndEnemyScanPass();
			}
		}

		void BotTickBody(IBot bot)
		{
			// FOCUS-FIRE P0 (A): the tp_visit rows (observation only; nothing happens without the decision sink).
			TpVisitFlush();
			FireResponseTick(bot);
			TerrainStepOffTick(bot);

			// HARASS-LANES S1 (row raid_lanes_pick; switch ON only): the static raid lane sets are built at the first bot ticks, spread before tick 8
			// (PERF RULE: no spike after tick 10), before any squad of this tick asks for a lane. Returns at once once built.
			if ((raidLaneBook == null || !raidLaneBook.Warmed) && RaidLanesOn)
				RaidLanesWarm();

#if CAMEO_DEV_LOGGING
			// RAID-HARV-01 P3 (DEV only): the post-release raid watches, once per 25 ticks and only while one is open.
			RaidLogPass();
#endif

			// LC4: the BotLimits cached in TraitEnabled can predate the tier condition (BotLimitsResolver). A corrected
			// tier also corrects the initial attack delay; it only ever lengthens the wait already scheduled.
			if (!limitsRechecked)
			{
				limitsRechecked = true;
				var limits = BotLimitsResolver.Recheck(Player, botLimits, nameof(SquadManagerBotModuleCA));
				if (limits != botLimits)
				{
					botLimits = limits;
					initialAttackDelay = botLimits?.Info.InitialAttackDelay ?? 0;
					minAttackForceDelayTicks = Math.Max(minAttackForceDelayTicks, RemainingInitialAttackDelay(initialAttackDelay, World.WorldTick));
				}

				actionBudget ??= Player.PlayerActor.TraitsImplementing<IBotActionBudget>().FirstEnabledTraitOrDefault();
			}

			// A secure push resolves when its named enemy is decided — the wave's objective
			// is gone either way, so the open attempt books done rather than dangle to
			// supersede or match_end. WinState is scoreboard state, not a fog peek.
			if (securePushTarget != null && securePushTarget.WinState != WinState.Undefined)
				CloseSecurePush(BotMissionAttemptState.Success, BotMissionReasons.Done);

			// BOTPASSIVE (switch ON only; returns at once while off): the breaker wave is driven before role assignment.
			// ARMY-ONE-ISSUER-01 B1 (sq_rank_enforce; returns at once while off): a lend whose order closed goes back to the guard before any pool take of this tick.
			DutyMapSweep();
			StalemateTick(bot);
			AssignRolesToIdleUnits(bot);
			// TEAM-LEAD-01 (switch ON only): election, order upkeep and the own pool, once per TeamLeadCheckTicks.
			if (Info.TeamLeadEnabled)
				TeamLeadTick(bot);
			// IMPL02-AGG-TEAM (A5; switch ON only): the home-reserve cap launches what the pool holds above the reserve.
			if (Info.AggTeamEnabled)
				AggTeamTick(bot);
			StageIdlePool(bot);

			// BOTPASSIVE telemetry (telemetry flag only; observation only).
			DiagnosticTick();
		}

		// DESIGN 19.12: the idle pool waits at the front. The provider says which group each unit joins and where that group stands;
		// this module (the pool's one owner) issues the AttackMove, at most once per StagingInterval per unit and only to units
		// that are far from their point. Units another module holds a lease on are left alone (DESIGN 19.6).
		void StageIdlePool(IBot bot)
		{
			var staging = ArmyStaging;
			var now = World.WorldTick;
			if (staging == null || !nextStagingCooldown.Ready(now))
				return;

			var interval = Math.Max(1, staging.StagingIntervalTicks);
			nextStagingCooldown.Start(now, interval);

			var leases = BotUnitLeases.Of(Player);
			var pool = new List<ArmyStagingUnit>();
			foreach (var u in unitsHangingAroundTheBase)
			{
				var a = u.Actor;
				if (unitCannotBeOrdered(a) || FireTakeBlocks(a, ArmyDuty.Idle, false)
					|| Info.ExcludeFromSquadsTypes.Contains(a.Info.Name)
					|| !a.Info.HasTraitInfo<AttackBaseInfo>() || a.Info.HasTraitInfo<BuildingInfo>()
					|| a.Info.HasTraitInfo<HarvesterInfo>() || a.Info.HasTraitInfo<AircraftInfo>() || IsNavalUnit(a)
					|| !PoolLeaseOk(leases, a))
					continue;

				pool.Add(new ArmyStagingUnit(a, UnitValue(a)));
			}

			var assigned = new List<ArmyStagingOrder>();
			staging.AssignIdlePool(pool, assigned);

			var radius = (long)staging.StagingRadiusCells * staging.StagingRadiusCells;
			var byCell = new Dictionary<CPos, List<Actor>>();
			foreach (var o in assigned)
			{
				if ((o.Actor.Location - o.Cell).LengthSquared <= radius)
				{
					stagingOrders.Remove(o.Actor);
					continue;
				}

				// A unit already walking to this very cell keeps walking; an idle one (or one sent elsewhere) is re-ordered.
				if (stagingOrders.TryGetValue(o.Actor, out var last) && last.Cell == o.Cell && !o.Actor.IsIdle
					&& World.WorldTick - last.Tick < interval * 4)
					continue;

				if (!byCell.TryGetValue(o.Cell, out var list))
					byCell[o.Cell] = list = new List<Actor>();

				list.Add(o.Actor);
				stagingOrders[o.Actor] = (o.Cell, World.WorldTick);
			}

			foreach (var kv in byCell)
				SquadOrderDoor.Issue(bot, new Order("AttackMove", null, Target.FromCell(World, kv.Key), false, groupedActors: kv.Value.ToArray()));

			if (stagingOrders.Count > 256)
				foreach (var dead in stagingOrders.Keys.Where(a => a.IsDead || !a.IsInWorld).ToList())
					stagingOrders.Remove(dead);
		}

		// Q6 (sq_target_pick): preferStructures asks for the visible buildings first for this pick (an artillery squad), as the PreferBuildingTargets option does for every pick.
		internal Actor FindClosestEnemy(Actor sourceActor, SquadCA owner = null, bool preferStructures = false)
		{
			// PERF-F1: the world scan, fog filter and main-target preference come from the per-tick shared list (read only here).
			var mainTarget = EffectiveMainTarget();
			var units = EnemyCandidates(mainTarget);
			units = PreferSquadTargets(units, owner, TagsOf);

			// ARMY-BLOB-01 F1a: only inside the first pass of a team pick (a new list; the shared one is never modified).
			if (tlCivilianSkip)
				units = units.Where(a => !TlCivilianSkipped(a)).ToList();

			var visible = VisibleOfCandidates(units);

			// CA F2p2 (A5-1): visible enemy buildings first; only the already-observed candidates are re-ordered.
			if (Info.PreferBuildingTargets || preferStructures)
			{
				var visibleBuildings = visible.Where(IsPreferredEnemyBuilding).ToList();
				if (visibleBuildings.Count > 0)
					visible = visibleBuildings;
			}

			visible = PowerTargetsOnly(visible, owner, a => a.Info, a => a.Owner);

			// Fogged scans never fall back to actors the bot cannot see; remembered
			// enemy buildings are offered separately as FrozenActor targets.
			var picked = FoggedScans
				? AggTeamPickVisible(visible, sourceActor, owner)
				: AggTeamPickVisible(visible, sourceActor, owner) ?? units.Where(IsPreferredEnemyBuilding).ClosestToIgnoringPath(sourceActor.CenterPosition) ?? units.ClosestToIgnoringPath(sourceActor.CenterPosition);
			CanaryObserved(picked, "find-closest-enemy");
			return picked;
		}

		// 6c pre-commit risk gate: as FindClosestEnemy, but candidates whose region's
		// remembered enemy threat exceeds attackerValue by more than AttackRiskMargin
		// are skipped — an unknown region (threat 0) never blocks. When every
		// candidate fails the gate the squad holds instead of suiciding.
		internal Actor FindClosestEnemy(Actor sourceActor, int attackerValue, SquadCA owner = null, bool preferStructures = false)
		{
			var mainTarget = EffectiveMainTarget();
			var units = EnemyCandidates(mainTarget);
			units = PreferSquadTargets(units, owner, TagsOf);

			// PERF-F1: a new list; the shared one is never modified in place.
			units = WithoutRiskyTargets(units, attackerValue);
			var visible = units.Where(IsNotHiddenUnit).ToList();

			// Q6 (sq_target_pick): only a pick that asks for it (default false = the old risk-gated pick); the already-observed candidates are re-ordered, nothing new is read.
			if (preferStructures)
			{
				var visibleBuildings = visible.Where(IsPreferredEnemyBuilding).ToList();
				if (visibleBuildings.Count > 0)
					visible = visibleBuildings;
			}

			visible = PowerTargetsOnly(visible, owner, a => a.Info, a => a.Owner);
			var picked = FoggedScans
				? AggTeamPickVisible(visible, sourceActor, owner)
				: AggTeamPickVisible(visible, sourceActor, owner) ?? units.Where(IsPreferredEnemyBuilding).ClosestToIgnoringPath(sourceActor.CenterPosition) ?? units.ClosestToIgnoringPath(sourceActor.CenterPosition);
			CanaryObserved(picked, "find-closest-enemy");
			return picked;
		}

		// Fogged scans require a currently visible actor; mission consumers add remembered
		// FrozenActor targets separately. With FoggedScans disabled, the fallback may
		// select an unseen actor, inheriting the existing omniscient behavior of that
		// mode rather than introducing a mission-layer cheat.
		internal Actor FindClosestEnemy(CPos location, int attackerValue, Player targetPlayer, SquadCA owner = null)
		{
			if (targetPlayer == null)
				return null;

			var units = EnemyUnitsOf(targetPlayer);

			units = FilterHiddenUnderFog(units, FoggedScans, IsNotHiddenUnit);

			// ARMY-BLOB-01 F1a: only inside the first pass of a team pick.
			if (tlCivilianSkip)
				units = units.Where(a => !TlCivilianSkipped(a)).ToList();

			units = PreferSquadTargets(units, owner, TagsOf);
			units.RemoveAll(u => !PassesRiskGate(u.Location, attackerValue));
			var visible = units.Where(IsNotHiddenUnit).ToList();
			visible = PowerTargetsOnly(visible, owner, a => a.Info, a => a.Owner);
			var targetPosition = World.Map.CenterOfCell(location);
			var picked = FoggedScans
				? visible.ClosestToIgnoringPath(targetPosition)
				: visible.ClosestToIgnoringPath(targetPosition) ??
					units.Where(IsPreferredEnemyBuilding).ClosestToIgnoringPath(targetPosition) ??
					units.ClosestToIgnoringPath(targetPosition);
			CanaryObserved(picked, "find-closest-enemy-loc");
			return picked;
		}

		internal Actor FindHighValueTarget(WPos pos)
		{
			var units = HighValueCandidates(EffectiveMainTarget());
			var picked = units.RandomOrDefault(BotRng.For(Player, nameof(SquadManagerBotModuleCA)));
			CanaryObserved(picked, "find-hv-target");
			return picked;
		}

		internal Actor FindHighValueTarget(WPos pos, int attackerValue)
		{
			var units = HighValueCandidates(EffectiveMainTarget());
			units = WithoutRiskyTargets(units, attackerValue);
			var picked = units.RandomOrDefault(BotRng.For(Player, nameof(SquadManagerBotModuleCA)));
			CanaryObserved(picked, "find-hv-target");
			return picked;
		}

		internal int SquadValueOf(SquadCA squad)
		{
			var value = 0;
			foreach (var u in squad.Units)
			{
				if (!cachedUnitValues.TryGetValue(u.Actor.Info.Name, out var unitCost))
				{
					unitCost = u.Actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
					cachedUnitValues[u.Actor.Info.Name] = unitCost;
				}

				value += unitCost;
			}

			return value;
		}

		internal bool PassesRiskGate(Actor target, int attackerValue)
		{
			return PassesRiskGate(target.Location, attackerValue);
		}

#if CAMEO_DEV_LOGGING
		// Shadow samples only the existing endpoint gate; it has no route, loss or order provenance.
		long attackOpeningsShadowNextTick;
		long attackOpeningsClear, attackOpeningsThreat, attackOpeningsStale, attackOpeningsUnavailable;
#endif

		internal bool PassesRiskGate(CPos cell, int attackerValue)
		{
#if CAMEO_DEV_LOGGING
			var sample = DecisionLogOn && World.WorldTick >= attackOpeningsShadowNextTick;
			var shadowStart = sample ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
#endif
			var threat = threatProviders.MergedThreatAt(cell);
			var pass = PassesRiskGate(attackerValue, threat, Info.AttackRiskMargin);
#if CAMEO_DEV_LOGGING
			if (sample)
			{
				var elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - shadowStart;
				var context = BotOrderSource.TryKey(out var source, out var detail, out var code, out var tier)
					? BotOrderSource.Describe(source, detail, code, null) : "unavailable";
				threatProviders.TryFirstReportedObservation(cell, out var observation);

				switch (observation.Status)
				{
					case BotRegionObservationStatus.ObservedClear: attackOpeningsClear++; break;
					case BotRegionObservationStatus.RememberedThreat: attackOpeningsThreat++; break;
					case BotRegionObservationStatus.UnexploredOrStale: attackOpeningsStale++; break;
					default: attackOpeningsUnavailable++; break;
				}

				attackOpeningsShadowNextTick = (long)World.WorldTick + 75;
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
					.Int("seat", DecisionSeat).Str("topic", "attack_openings_shadow")
					.Int("cell_x", cell.X).Int("cell_y", cell.Y).Int("attacker_value", attackerValue)
					.Int("endpoint_threat", threat).Int("legacy_margin_percent", Info.AttackRiskMargin)
					.Bool("legacy_pass", pass).Str("route_exposure", "unavailable")
					.Str("predicted_loss", "unavailable").Str("order_provenance", "unavailable")
					.Str("source_context", context).Int("source_tier", tier)
					.Str("observation_scope", "first_reporting_provider").Str("observation_status", observation.Status.ToString())
					.Str("observation_source", observation.Source.ToString())
					.Long("status_clear", attackOpeningsClear).Long("status_threat", attackOpeningsThreat)
					.Long("status_stale", attackOpeningsStale).Long("status_unavailable", attackOpeningsUnavailable)
					.Long("status_samples", attackOpeningsClear + attackOpeningsThreat + attackOpeningsStale + attackOpeningsUnavailable)
					.Long("sample_elapsed_stopwatch_ticks", elapsed)
					.Long("clock_frequency", System.Diagnostics.Stopwatch.Frequency));
			}
#endif
			if (!pass)
				AIUtils.BotDebug("AI ({0}): risk gate held a {1}-value squad off {2} (remembered threat {3}, margin {4}%)",
					Player.ClientIndex, attackerValue, cell, threat, Info.AttackRiskMargin);

			return pass;
		}

		public static bool PassesRiskGate(int attackerValue, int threat, int marginPercent)
		{
			if (marginPercent < 0 || threat <= 0)
				return true;

			return (long)attackerValue * 100 >= (long)threat * (100 + marginPercent);
		}

		// CA-2 siege consult (§12.6): ask the siege advisors what an advancing
		// assault squad should do. No advisor or all advising Advance leaves the
		// state machine's behaviour bit-identical to before.
		internal SiegeVerdict EvaluateSiege(SquadCA squad, out CPos standOffCell)
		{
			if (siegeAdvisors != null)
				foreach (var advisor in siegeAdvisors)
				{
					var verdict = advisor.VerdictFor(squad, out standOffCell);
					if (verdict != SiegeVerdict.Advance)
						return verdict;
				}

			standOffCell = CPos.Zero;
			return SiegeVerdict.Advance;
		}

		/// <summary>S7: an enabled advisor priced remembered defences and served Advance for this squad this pass.</summary>
		internal bool SiegePricedAdvance(SquadCA squad)
		{
			if (siegeAdvisors != null)
				foreach (var advisor in siegeAdvisors)
					if (advisor.PricedAdvance(squad))
						return true;

			return false;
		}

		/// <summary>The siege advisor's hold cap in ticks (the tier's StandOffMaxTicks); 0 = no advisor, uncapped.</summary>
		internal int SiegeHoldCapTicks()
		{
			if (siegeAdvisors != null)
				foreach (var advisor in siegeAdvisors)
					return advisor.StandOffMaxTicks;

			return 0;
		}

		// INC-N combat veto (AI_ARCHITECTURE §12.31): the one provider consulted where a squad commits an
		// attack or a retreat. No enabled provider = every consult answers false, today's behaviour bit-identical.
		/// <summary>Enabled combat-veto providers only; a disabled ConditionalTrait must stay completely inert.</summary>
		public static IEnumerable<IBotCombatVeto> EnabledCombatVetoes(IBotCombatVeto[] vetoes)
		{
			if (vetoes == null)
				yield break;

			foreach (var veto in vetoes)
				if (veto.IsTraitEnabled())
					yield return veto;
		}

		internal bool VetoEngage(SquadCA squad, IReadOnlyList<Actor> enemies, bool alreadyCommitted, out string reason)
		{
			reason = null;
			var enabledVetoes = EnabledCombatVetoes(combatVetoes).ToArray();
			if (enabledVetoes.Length == 0)
				return false;

			CanaryObservedAll(enemies, "combat-veto-engage");
			foreach (var veto in enabledVetoes)
				if (veto.VetoEngage(squad, enemies, alreadyCommitted, out reason))
					return true;

			return false;
		}

		internal bool VetoLaunch(IReadOnlyList<Actor> force, CPos targetCell, out string reason)
		{
			reason = null;
			var enabledVetoes = EnabledCombatVetoes(combatVetoes).ToArray();
			if (enabledVetoes.Length == 0)
				return false;

			foreach (var veto in enabledVetoes)
				if (veto.VetoLaunch(force, targetCell, out reason))
					return true;

			return false;
		}

		internal bool VetoFlee(SquadCA squad, IReadOnlyList<Actor> pursuers, out string reason)
		{
			reason = null;
			var enabledVetoes = EnabledCombatVetoes(combatVetoes).ToArray();
			if (enabledVetoes.Length == 0)
				return false;

			CanaryObservedAll(pursuers, "combat-veto-flee");
			foreach (var veto in enabledVetoes)
				if (veto.VetoFlee(squad, pursuers, out reason))
					return true;

			return false;
		}

		internal Actor FindClosestEnemy(Actor sourceActor, WDist radius, SquadCA owner = null, Actor excluded = null)
		{
			var candidates = VisibleEnemiesNear(sourceActor.CenterPosition, radius);
			if (excluded != null)
				candidates.Remove(excluded);

			candidates = PreferSquadTargets(candidates, owner, TagsOf);
			return candidates.ClosestToIgnoringPath(sourceActor);
		}

		// Enemies this bot can SEE within `radius` (the one radius scan this file keeps for squad targeting).
		internal List<Actor> VisibleEnemiesNear(WPos center, WDist radius)
		{
			var enemies = World.FindActorsInCircle(center, radius)
				.Where(a => IsPreferredEnemyUnit(a) && IsNotHiddenUnit(a)).ToList();
			CanaryObservedAll(enemies, "visible-enemies-near");
			return enemies;
		}

		/// <summary>DF-2: the protection squad's rally point while a predicted attack is pending.</summary>
		internal bool TryGetProtectionRally(out CPos rally)
		{
			rally = protectionRally ?? CPos.Zero;
			return protectionRally.HasValue && World.WorldTick <= protectionHoldUntilTick;
		}

		/// <summary>DF-2: the most valuable predicted attack that arrives soon enough and is big enough to meet, or null.</summary>
		public static BotPredictedThreat? SelectPrepositionThreat(IEnumerable<BotPredictedThreat> threats, int maxEtaTicks, int minValue) =>
			threats.Where(t => t.EtaTicks <= maxEtaTicks && t.Value >= minValue)
				.OrderByDescending(t => t.Value).ThenBy(t => t.EtaTicks).Cast<BotPredictedThreat?>().FirstOrDefault();

		// DF-2: meet the most valuable predicted attack at the own defence nearest its target.
		void PrepositionDefenceTick(IBot bot)
		{
			var prepositionOn = Info.PrepositionDefence && threatPredictionProviders is { Length: > 0 };
			var requestsOn = Info.UseProtectionRequests && protectionRequestProviders is { Length: > 0 };
			var teamAnswersOn = Info.UseTeamDefendAnswers;
			var assistAnswersOn = Info.UseCoalitionAssist;
			if ((!prepositionOn && !requestsOn && !teamAnswersOn && !assistAnswersOn) || !BotPeriod.CarryDue(ref nextPrepositionTick, World.WorldTick, Info.ProtectInterval))
				return;

			var scopedGuard = GuardReleaseScopeOn ? GetSquadOfType(SquadCAType.Protection) : null;
			var scopeActive = GuardReleaseScopeApplies(scopedGuard);
			BotPredictedThreat? threat = null;
			if (prepositionOn)
			{
				var predictions = threatPredictionProviders.SelectMany(p => p.PredictedThreats);
				if (scopeActive && !CoreUnderAttackNow)
				{
					bool? mayRetask = null;
					predictions = predictions.Where(t => GuardScopedPrepositionThreat(t, scopedGuard, ref mayRetask));
				}

				threat = SelectPrepositionThreat(predictions, Info.PrepositionMaxEtaTicks, Info.PrepositionMinThreatValue);
			}

			// DESIGN 19.12: with a staging provider the live-reaction assignment decides which idle units answer an attack that
			// aims inside the base, so DF-2's prediction there is an input of that plan (it feeds the provider) and not a second
			// owner of the same pool. A threat aimed at a forward asset outside the ring keeps the draft below.
			var staging = ArmyStaging;
			if (threat != null && staging != null && staging.Covers(threat.Value.Target))
				threat = null;

			// An eligible prediction outranks a standing request. A scoped guard in
			// contact or on a live escort keeps its task unless the core is under attack.
			var request = threat == null ? SelectGuardScopedRequest(scopedGuard) : null;
#if CAMEO_DEV_LOGGING
			var captureEscort = CaptureEscortDev.Active(Player, World.WorldTick);
			var ownsCaptureRally = captureEscort != null && request is { } selected && selected.Episode == captureEscort.Episode;
			captureEscort?.Select(World.WorldTick, ownsCaptureRally ? "selected" : threat.HasValue ? "home_threat"
				: request.HasValue ? "other_request" : "not_selected", request?.Location ?? default);
#endif

			// TC-2b: an ally's broadcast defend request is a third channel, below own
			// threat and own escort. Synthesised as a BotProtectionRequest so rally,
			// draft, AttackMove and hold-expiry all reuse the escort path verbatim —
			// the rolling hold lets a retracted request release within one interval.
			// A thin home pool stays home regardless of how loud the request is.
			// The fixed gate and the later protection draft must use the same eligibility predicate.
			// Keep this scan lazy so the default-off path retains its original count-only check.
			IBotUnitLeases answerLeases = null;
			List<UnitWposWrapper> answerDraftable = null;
			if (Info.UseSquadPoolFixes && threat == null && request == null && (teamAnswersOn || assistAnswersOn))
			{
				answerLeases = BotUnitLeases.Of(Player);
				answerDraftable = unitsHangingAroundTheBase.Where(u => IsDefenderDraftable(u, answerLeases)).ToList();
			}

			var enoughAnswerUnits = SquadPoolFixesEvalCA.MeetsAnswerPoolMinimum(
				unitsHangingAroundTheBase.Count, answerDraftable?.Count ?? 0,
				Info.TeamDefendAnswerMinPoolUnits, Info.UseSquadPoolFixes);
			TeamBroadcast allyDefendAnswer = null;
			if (threat == null && request == null && teamAnswersOn && enoughAnswerUnits)
			{
				// TC-3 (§12.18): the coalition fold elects exactly one responder per defend
				// request — the nearest free ally by ArmyCentroid. A published election is
				// binding: we answer only our own assignment, and not being elected is a
				// stand-down, not a fallback. No provider or an empty election keeps today's
				// TopDefendRequest pick verbatim.
				var election = Info.UseCoalitionRescue
					? Player.PlayerActor.TraitsImplementing<IBotCoalition>().FirstEnabledTraitOrDefault()?.Coalition?.RescueAssignments
					: null;
				TeamBroadcast answered = null;
				if (election is { Count: > 0 })
				{
					// Participant identity is InternalName (map-side bots can share a
					// ClientIndex); a null id on the assignment is the pre-id broadcast,
					// matched by the marked ClientIndex fallback.
					var myId = Player.InternalName ?? "#" + Player.ClientIndex;
					var elected = election.FirstOrDefault(a =>
						PrepositionDecisionEvalCA.IsElectedResponder(a.ResponderId, a.ResponderClientIndex, myId, Player.ClientIndex));
					if (elected != null)
					{
						var broadcasts = TeamBlackboard.CollectBroadcasts(Player);
						var rallyCell = World.Map.CellContaining(elected.DefendPosition);
						if (!AnswerOnCooldown("defend_answer",
							elected.RequesterId ?? "#" + elected.RequesterClientIndex, rallyCell))
						{
							answered = broadcasts.FirstOrDefault(b => b != null
								&& (CoalitionFold.ParticipantKey(b) == elected.RequesterId
									|| (elected.RequesterId == null && b.ClientIndex == elected.RequesterClientIndex)));
							var armyValue = answered?.OwnArmyValue
								?? broadcasts.Where(b => b != null).Select(b => b.OwnArmyValue).DefaultIfEmpty().Max();
							request = M13ResponseClaimCA.Synthesize(rallyCell,
								armyValue, World.WorldTick + Info.ProtectInterval * 10,
								answered == null ? null : CoalitionFold.ParticipantKey(answered),
								answered?.DefenceEpisode ?? default, elected.Episode, electionRequired: true);
						}
					}
				}
				else
				{
					answered = TeamBlackboard.TopDefendRequest(TeamBlackboard.CollectBroadcasts(Player)
						.Where(b => b == null || b.DefendPosition == WPos.Zero
							|| !AnswerOnCooldown("defend_answer", CoalitionFold.ParticipantKey(b),
								World.Map.CellContaining(b.DefendPosition))));
					if (answered != null)
						request = M13ResponseClaimCA.Synthesize(World.Map.CellContaining(answered.DefendPosition),
							answered.OwnArmyValue, World.WorldTick + Info.ProtectInterval * 10,
							CoalitionFold.ParticipantKey(answered), answered.DefenceEpisode);
				}

				allyDefendAnswer = answered;
			}

			// TC-3 (§12.28): the fold's second election pass — an ally's contested
			// expansion claim elects the nearest free army as its escort. Strictly
			// below a defend answer: a defend pick above already claimed `request`,
			// and the fold itself drained the rescue pool before electing assists.
			// Election-only, no fallback — the assist field exists only through the
			// coalition fold, so there is no pre-fold pick to preserve. Same thin-pool
			// floor; the answer holds while the requester's assist broadcast stays
			// live (CollectBroadcasts freshness + the next refold retracting it).
			CoalitionAssistAssignment allyAssistAssignment = null;
			TeamBroadcast allyAssistAnswer = null;
			if (threat == null && request == null && assistAnswersOn && enoughAnswerUnits)
			{
				var assistElection = Player.PlayerActor.TraitsImplementing<IBotCoalition>()
					.FirstEnabledTraitOrDefault()?.Coalition?.AssistAssignments;
				if (assistElection is { Count: > 0 })
				{
					var myId = Player.InternalName ?? "#" + Player.ClientIndex;
					var elected = assistElection.FirstOrDefault(a =>
						PrepositionDecisionEvalCA.IsElectedResponder(a.ResponderId, a.ResponderClientIndex, myId, Player.ClientIndex));
					if (elected != null)
					{
						var broadcasts = TeamBlackboard.CollectBroadcasts(Player);
						var rallyCell = World.Map.CellContaining(elected.AssistPosition);
						if (!AnswerOnCooldown("assist_answer",
							elected.RequesterId ?? "#" + elected.RequesterClientIndex, rallyCell))
						{
							var requester = broadcasts.FirstOrDefault(b => b != null
								&& (CoalitionFold.ParticipantKey(b) == elected.RequesterId
									|| (elected.RequesterId == null && b.ClientIndex == elected.RequesterClientIndex)));
							var armyValue = requester?.OwnArmyValue
								?? broadcasts.Where(b => b != null).Select(b => b.OwnArmyValue).DefaultIfEmpty().Max();
							request = M13ResponseClaimCA.Synthesize(rallyCell,
								armyValue, World.WorldTick + Info.ProtectInterval * 10,
								requester == null ? null : CoalitionFold.ParticipantKey(requester),
								requester?.ExpansionAssistEpisode ?? default, elected.Episode, electionRequired: true);
							allyAssistAssignment = elected;
							allyAssistAnswer = requester;
						}
					}
				}
			}

			// The precedence ladder, evaluated after the lazy cascade resolves:
			// SelectProtectionRequest above only ran when threat == null, the
			// ally-answer blocks only when both were null. An own-pool request is
			// the Request channel only when no ally answer produced it.
			var channel = PrepositionDecisionEvalCA.SelectChannel(threat != null,
				request != null && allyDefendAnswer == null && allyAssistAssignment == null,
				allyDefendAnswer != null, allyAssistAssignment != null);
			if (channel == PrepositionChannelCA.None)
				return;

			// Escorts go TO the guarded point - no defensive-building snap:
			// the MCV/outpost is usually nowhere near a building.
			var nearestOrTarget = CPos.Zero;
			if (!request.HasValue)
			{
				var target = threat.Value.Target;
				var searchSquared = Info.PrepositionDefenceSearchCells * Info.PrepositionDefenceSearchCells;
				nearestOrTarget = World.ActorsHavingTrait<AttackBase>()
					.Where(a => a.Owner == Player && !a.IsDead && a.Info.HasTraitInfo<BuildingInfo>()
						&& (a.Location - target).LengthSquared <= searchSquared)
					.OrderBy(a => (a.Location - target).LengthSquared)
					.Select(a => (CPos?)a.Location).FirstOrDefault() ?? target;
			}

			var rally = PrepositionDecisionEvalCA.RallyFor(request, nearestOrTarget);

			var protectSq = Info.AttackLivenessEnabled ? GetSquadOfType(SquadCAType.Protection)
				: GetSquadOfType(SquadCAType.Protection) ?? RegisterNewSquad(bot, SquadCAType.Protection);
			var leases = answerLeases ?? BotUnitLeases.Of(Player);
			var draftable = answerDraftable ?? unitsHangingAroundTheBase.Where(u => IsDefenderDraftable(u, leases)).ToList();

			// CA-2: forward defence keeps a reserve too — the rally outside the base
			// radius is the donor's non-emergency case; a rally inside it means the
			// threat is at the doorstep and gets the full pool.
			var emergency = PrepositionDecisionEvalCA.IsEmergencyRally(rally, initialBaseCenter, Info.MaxBaseRadius);
			if (Info.AttackLivenessEnabled && !request.HasValue && m13ResponseSquad != null)
				ReleaseM13Response(bot, emergency ? TeamResponseReleaseCA.Emergency : TeamResponseReleaseCA.Stale);
			var toDraft = DefendDraftLimit(draftable.Count, emergency, Info, utilityAxesProviders);
			if (Info.AttackLivenessEnabled && !request.HasValue && !emergency)
			{
				draftable = draftable.Where(u => IsM13AssaultDraftable(u, leases)).OrderBy(u => u.Actor.ActorID).ToList();
				toDraft = Math.Min(toDraft, draftable.Count);
				while (toDraft > 0 && !M13ReserveIntact(draftable.Take(toDraft).Select(u => u.Actor).ToHashSet()))
					toDraft--;
			}
			if (Info.AttackLivenessEnabled && request.HasValue)
			{
				var participant = request.Value.Episode.ParticipantId;
				if (!M13StateOwner.m13State.EvidenceComplete || botLimits?.Info.TeamResponseLeaseLimit != 1
					|| !M13ResponseClaimCA.TryKey(channel, request.Value, participant, out var key))
					return;
				var budget = M13StateOwner.m13State.Responses;
				if (budget.ActiveKey != null)
				{
					if (budget.Owner != M13ManagerIdentity || budget.ActiveKey != key || m13ResponseSquad == null)
						return;
					// Refresh evidence and destination, never expiry or membership.
					m13ResponseRequest = request.Value;
					toDraft = 0;
				}
				else
				{
					if (protectSq?.IsValid == true || !M13ResponseFresh(channel, request.Value)
						|| !M13ResponseContested(request.Value))
						return;
					draftable = draftable.Where(u => IsM13AssaultDraftable(u, leases)).OrderBy(u => u.Actor.ActorID).ToList();
					toDraft = Math.Min(toDraft, draftable.Count);
					while (toDraft > 0 && !M13ReserveIntact(draftable.Take(toDraft).Select(u => u.Actor).ToHashSet()))
						toDraft--;
					if (toDraft == 0 || !budget.TryAcquire(World.WorldTick, M13ManagerIdentity, key,
						botLimits.Info.TeamResponseMaxLeaseTicks, true))
						return;
					m13ResponseRequest = request.Value;
					m13ResponseChannel = channel;
					m13ResponseSquad = protectSq ??= RegisterNewSquad(bot, SquadCAType.Protection);
					m13ResponseSquad.M13Response = true;
					AIUtils.BotDebug("M13_RESPONSE_ADMIT seat={0} owner={1} claim={2} start={3} expiry={4} drafted={5}",
						Player.InternalName, M13ManagerIdentity, key, budget.StartedTick, budget.ExpiresTick, toDraft);
				}
			}
			// TEAM-REPUSH-01 (row guard_draft_sized_01): the draft stops when the guard covers what the channel asks for, times the learned margin (GuardDraft.cs).
			// Off = every draftable unit of the pool on every pass, as before.
			toDraft = GuardDraftSized(channel, threat, request, protectSq, draftable, toDraft, emergency);
			protectSq ??= RegisterNewSquad(bot, SquadCAType.Protection);
			for (var i = 0; i < toDraft; i++)
			{
				var u = draftable[i];
				protectSq.Units.Add(u);
				unitsHangingAroundTheBase.Remove(u);
				LedgerClaim(ArmyDuty.OwnBaseDefend, nameof(PrepositionDefenceTick), m13ResponseSquad == protectSq ? "m13_response" : "protect_request", new[] { u });
				DutyMapClaim(ArmyDuty.OwnBaseDefend, DutyHold.NoSeq, false, u);
			}

#if CAMEO_DEV_LOGGING
			if (ownsCaptureRally)
			{
				captureEscort.Draftable = draftable.Count;
				captureEscort.Drafted = toDraft;
				if (toDraft == 0 && protectSq?.IsValid != true)
					captureEscort.Selection = "no_draftable_guard";
			}
#endif

			// DEV only: one row per pass that took units, with the channel, its publisher and the value it carried (the claim rows say "protect_request" on every channel).
			LedgerDraft(channel.ToString(), threat, request, allyDefendAnswer == null ? null : CoalitionFold.ParticipantKey(allyDefendAnswer),
				allyAssistAssignment == null ? null : allyAssistAssignment.RequesterId ?? "#" + allyAssistAssignment.RequesterClientIndex, protectSq.Units.Count, draftable.Take(toDraft));

			if (!protectSq.IsValid)
				return;

			if (GuardReleaseScopeOn)
			{
				if (channel is PrepositionChannelCA.Threat or PrepositionChannelCA.Request)
					NoteGuardReleasePreposition(protectSq, threat, request);
				else if (HasGuardReleaseScope(protectSq))
					ClearGuardReleaseScope();
			}

			yardEscortReceipt = channel == PrepositionChannelCA.Request && request is { } yardOrder
				&& yardOrder.Episode.ProviderId == YardEscortChannel.Provider ? request : null;
			protectionRally = rally;

			// Threat path: hold for the attack's ETA plus grace. Request path: the
			// publisher refreshes its request every ProtectInterval, so the hold is a
			// rolling window - a retracted request lets the escort release within one
			// interval, and ExpiresTick is the failsafe bound for a dead publisher.
			protectionHoldUntilTick = PrepositionDecisionEvalCA.HoldUntilTick(request, threat, World.WorldTick, Info.ProtectInterval);
			if (Info.AttackLivenessEnabled && m13ResponseSquad == protectSq)
				protectionHoldUntilTick = (int)Math.Min(protectionHoldUntilTick, M13StateOwner.m13State.Responses.ExpiresTick);
			if (Info.UseProtectionRallyDedup)
			{
				// AR-S2: the every-interval re-push cancels each defender's in-flight order —
				// re-push only on a real rally move or for freshly joined members.
				var emit = protectionRallyDedup.EmitSet(protectSq.Units.Select(u => u.Actor).ToArray(), rally, Info.ProtectionRallyHysteresisCells);
				if (emit != null)
					SquadOrderDoor.Issue(bot, new Order("AttackMove", null, Target.FromCell(World, rally), false,
						groupedActors: emit));
			}
			else
			{
				SquadOrderDoor.Issue(bot, new Order("AttackMove", null, Target.FromCell(World, rally), false,
					groupedActors: protectSq.Units.Select(u => u.Actor).ToArray()));
			}

			if (allyDefendAnswer != null)
				CommitAllyDefend(allyDefendAnswer, rally, protectSq.Units.Count);
			else
				CloseAllyDefend(BotMissionAttemptState.Released, BotMissionReasons.Superseded);

			if (allyAssistAssignment != null)
				CommitAllyAssist(allyAssistAssignment, allyAssistAnswer, rally, protectSq.Units.Count);
			else
				CloseAllyAssist(BotMissionAttemptState.Released, BotMissionReasons.Superseded);

			// CONSOLIDATE-02 Q3 (sq_defend_arbiter) + Q4b: an escort/preposition answer (P5) is a pool share; the raid squads keep their job (no DF-3 fold, no DF-4 retarget) - once the
			// one launcher owns the breaker too (ArmyDefendOwnsRecall); with the launcher off the old fast-squad fold stays.
			if (request == null && Info.FastSquadsReactToThreats && !ArmyDefendOwnsRecall)
				ReactWithFastSquads(bot, protectSq, rally, threat.Value.EtaTicks);
		}

		// The ally-answer protect squad is a defend action the mission-card grammar
		// can't see through providers — the answer writes a `defend_answer` record so
		// the team report can count it (without it this channel is invisible in
		// cameo-ai-missions.jsonl by construction). Written at the confirmed rally, not
		// the synthesis — a rally the squad can't take commits nothing. One open attempt
		// per requester+rally id: the rolling hold refresh extends it, a new requester
		// or a new rally cell supersedes it.
		void CommitAllyDefend(TeamBroadcast answered, CPos rally, int units)
		{
			var id = $"defend_answer:{CoalitionFold.ParticipantKey(answered)}:{rally}";
			if (allyDefendOpen == id)
				return;

			if (allyDefendOpen != null)
				CloseAllyDefend(BotMissionAttemptState.Released, BotMissionReasons.Superseded);

			var attempt = NextMissionAttempt(id);
			allyDefendOpen = id;
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = Player,
				MissionId = id,
				Attempt = attempt,
				State = BotMissionAttemptState.Committed,
				Executor = "Squads",
				MissionType = "defend_answer",
				TargetCell = rally,
				Units = units,
				Value = answered.OwnArmyValue
			});
		}

		void CloseAllyDefend(BotMissionAttemptState state, string reason)
		{
			if (allyDefendOpen == null)
				return;

			BotMissionLog.Write(new BotMissionRecord
			{
				Player = Player,
				MissionId = allyDefendOpen,
				Attempt = CurrentMissionAttempt(allyDefendOpen),
				State = state,
				Reason = reason,
				Executor = "Squads",
				MissionType = "defend_answer"
			});
			if (state == BotMissionAttemptState.Released && reason == BotMissionReasons.Superseded
				&& Info.AllyAnswerCooldownTicks > 0)
			{
				var cooldown = new BotCooldown();
				cooldown.Start(World.WorldTick, Info.AllyAnswerCooldownTicks);
				allyAnswerCooldowns[allyDefendOpen] = cooldown;
				Player.PlayerActor.TraitOrDefault<BotMissionAttemptTracker>()?.CoolAnswer(allyDefendOpen, cooldown.Due);
			}
			allyDefendOpen = null;
		}

		// The elected assist answer is the same grammar gap as the defend answer: the
		// record is `assist_answer:<requesterKey>:<rallyCell>` so the team report can
		// count escorts separately from rescues. The requester broadcast can be null
		// (stale between the fold and this tick) — the assignment still carries the
		// requester's participant key, so the record never goes anonymous.
		void CommitAllyAssist(CoalitionAssistAssignment assignment, TeamBroadcast requester, CPos rally, int units)
		{
			var id = $"assist_answer:{assignment.RequesterId ?? "#" + assignment.RequesterClientIndex}:{rally}";
			if (allyAssistOpen == id)
				return;

			if (allyAssistOpen != null)
				CloseAllyAssist(BotMissionAttemptState.Released, BotMissionReasons.Superseded);

			var attempt = NextMissionAttempt(id);
			allyAssistOpen = id;
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = Player,
				MissionId = id,
				Attempt = attempt,
				State = BotMissionAttemptState.Committed,
				Executor = "Squads",
				MissionType = "assist_answer",
				TargetCell = rally,
				Units = units,
				Value = requester?.OwnArmyValue ?? 0
			});
		}

		bool AnswerOnCooldown(string kind, string requesterKey, CPos rally)
		{
			if (Info.AllyAnswerCooldownTicks <= 0)
				return false;

			var id = $"{kind}:{requesterKey}:{rally}";
			if (allyAnswerCooldowns.TryGetValue(id, out var cooldown) && !cooldown.Ready(World.WorldTick))
				return true;

			return Player.PlayerActor.TraitOrDefault<BotMissionAttemptTracker>()?.AnswerCooling(id, World.WorldTick) ?? false;
		}

		void CloseAllyAssist(BotMissionAttemptState state, string reason)
		{
			if (allyAssistOpen == null)
				return;

			BotMissionLog.Write(new BotMissionRecord
			{
				Player = Player,
				MissionId = allyAssistOpen,
				Attempt = CurrentMissionAttempt(allyAssistOpen),
				State = state,
				Reason = reason,
				Executor = "Squads",
				MissionType = "assist_answer"
			});
			if (state == BotMissionAttemptState.Released && reason == BotMissionReasons.Superseded
				&& Info.AllyAnswerCooldownTicks > 0)
			{
				var cooldown = new BotCooldown();
				cooldown.Start(World.WorldTick, Info.AllyAnswerCooldownTicks);
				allyAnswerCooldowns[allyAssistOpen] = cooldown;
				Player.PlayerActor.TraitOrDefault<BotMissionAttemptTracker>()?.CoolAnswer(allyAssistOpen, cooldown.Due);
			}
			allyAssistOpen = null;
		}

		// The cardless assault wave still needs a record for the shared-push metric:
		// one attempt per launch, superseded by the next wave, failed with the squad.
		void CommitSecurePush(Player target, int units)
		{
			CloseSecurePush(BotMissionAttemptState.Released, BotMissionReasons.Superseded);
			var id = $"secure:{target.InternalName}";
			var attempt = NextMissionAttempt(id);
			securePushOpen = id;
			securePushTarget = target;
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = Player,
				MissionId = id,
				Attempt = attempt,
				State = BotMissionAttemptState.Committed,
				Executor = "Squads",
				MissionType = "secure",
				Units = units
			});
		}

		void CloseSecurePush(BotMissionAttemptState state, string reason)
		{
			if (securePushOpen == null)
				return;

			BotMissionLog.Write(new BotMissionRecord
			{
				Player = Player,
				MissionId = securePushOpen,
				Attempt = CurrentMissionAttempt(securePushOpen),
				State = state,
				Reason = reason,
				Executor = "Squads",
				MissionType = "secure"
			});
			securePushOpen = null;
			securePushTarget = null;
		}

		/// <summary>The most valuable live protection request, or null. Requests refresh
		/// every tick from their publishers; expired or retracted ones are skipped.</summary>
		public static BotProtectionRequest? SelectProtectionRequest(
			IEnumerable<BotProtectionRequest> requests, int now, int minValue)
		{
			return requests
				.Where(r => r.ExpiresTick > now && r.Value >= minValue)
				.OrderByDescending(r => r.Value).ThenBy(r => r.ExpiresTick)
				.Cast<BotProtectionRequest?>().FirstOrDefault();
		}

		BotProtectionRequest? SelectProtectionRequest()
		{
			if (!Info.UseProtectionRequests || protectionRequestProviders == null || protectionRequestProviders.Length == 0)
				return null;

			return SelectProtectionRequest(
				protectionRequestProviders.SelectMany(p => p.ProtectionRequests ?? []),
				World.WorldTick, Info.PrepositionMinThreatValue);
		}

		// A harasser joins the harass squad of its own type, or starts one.
		void AddToHarassSquad(IBot bot, UnitWposWrapper unit)
		{
			var squad = Squads.FirstOrDefault(s => s.Type == SquadCAType.Harass && s.Units.Any(u => u.Actor.Info.Name == unit.Actor.Info.Name))
				?? RegisterNewSquad(bot, SquadCAType.Harass);
			if (HitAndRun02On)
				squad = HitRaidFill(Squads.Where(s => s.Type == SquadCAType.Harass && s.Units.Any(u => u.Actor.Info.Name == unit.Actor.Info.Name)), squad);

			squad.Units.Add(unit);
			LedgerClaim(ArmyDuty.Raid, nameof(AddToHarassSquad), "harass_squad", new[] { unit });
			DutyMapClaim(ArmyDuty.Raid, DutyHold.NoSeq, false, unit);
		}

		/// <summary>
		/// DF release (maintainer 2026-09-28): after a successful defence every defender goes back to its job — raider
		/// types re-form guerrilla squads (within MaxGuerrillaSquads), spec-ops types their harass squads, the rest the
		/// idle pool, from which attack forces form and take the open missions. The one release path for protection squads.
		/// </summary>
		internal void ReleaseDefenders(IBot bot, SquadCA protectSq)
		{
			if (Info.AttackLivenessEnabled && protectSq == m13ResponseSquad)
			{
				ReleaseM13Response(bot, TeamResponseReleaseCA.Cleared);
				return;
			}
			// CONSOLIDATE-02 Q4b (sq_defend_arbiter): a defender released far from home (it answered an ally or a distant hit) walks back to the base before it counts as pool.
			List<UnitWposWrapper> farFromHome = null;
			var homePos = default(WPos);
			long homeRadiusSquared = 0;
			if (DefendArbiterOn)
			{
				farFromHome = new List<UnitWposWrapper>();
				homePos = AggTeamHomePos();
				var homeRadius = (long)AggS(nameof(SquadManagerBotModuleCAInfo.AggTeamDefenceHomeRadiusCells)) * AggTeamPolicyCA.CellUnits;
				homeRadiusSquared = homeRadius * homeRadius;
			}

			foreach (var u in protectSq.Units.ToList())
			{
				if (unitCannotBeOrdered(u.Actor))
					continue;

				var name = u.Actor.Info.Name;
				LedgerRelease(nameof(ReleaseDefenders), "defence_over", new[] { u });
				DutyMapRelease(u);
				var guerrilla = IsRaiderPick(u.Actor.Info) && Info.JoinGuerrilla > 0 && HarassCapAllows(u.Actor, bot) ? OpenGuerrillaSquad(bot) : null;
				// M2-e S3b-2b (C1, row squad_remove_drain): with the row on, a transfer to another squad is one door move (leave protectSq, enter the
				// new squad), so the unit's lease stands and is not dropped and claimed again. Row off: the single add, as before (the unit stays in
				// protectSq until the Clear: a Double, no door call). A unit that goes to the pool leaves with the drain keep (RemoveFromSquad, keepLease: true).
				if (guerrilla != null)
				{
					if (SquadRemoveDrainOn())
					{
						using (SquadLeaseDoor<Actor>.Move(squadLeaseDoor))
						{
							RemoveFromSquad(protectSq, u, keepLease: false);
							guerrilla.Units.Add(u);
						}
					}
					else
						guerrilla.Units.Add(u);
					LedgerClaim(ArmyDuty.Raid, nameof(ReleaseDefenders), "guerrilla_squad", new[] { u });
					DutyMapClaim(ArmyDuty.Raid, DutyHold.NoSeq, false, u);
				}
				else if (Info.HarasserTypes.Contains(name) && HarassCapAllows(u.Actor, bot))
				{
					if (SquadRemoveDrainOn())
					{
						using (SquadLeaseDoor<Actor>.Move(squadLeaseDoor))
						{
							RemoveFromSquad(protectSq, u, keepLease: false);
							AddToHarassSquad(bot, u);
						}
					}
					else
						AddToHarassSquad(bot, u);
				}
				else if (Info.FireSupportTypes.Contains(name) && OpenFireSupportSquad(bot) is { } releasedFs)
				{
					if (SquadRemoveDrainOn())
					{
						using (SquadLeaseDoor<Actor>.Move(squadLeaseDoor))
						{
							RemoveFromSquad(protectSq, u, keepLease: false);
							releasedFs.Units.Add(u);
						}
					}
					else
						releasedFs.Units.Add(u);
				}
				else
				{
					unitsHangingAroundTheBase.Add(u);
					RemoveFromSquad(protectSq, u, keepLease: true);
					LedgerToPool(nameof(ReleaseDefenders), "defender_to_pool", new[] { u });
					DutyMapToPool(u);
					if (farFromHome != null && (long)(u.Actor.CenterPosition - homePos).HorizontalLengthSquared > homeRadiusSquared)
						farFromHome.Add(u);
					else
						AttackNetNoteRelease(World.WorldTick);
				}
			}

			if (farFromHome is { Count: > 0 })
				AggTeamSendHome(bot, farFromHome, World.Map.CellContaining(homePos));

			protectSq.Units.Clear();
			protectSq.ProtectAnchor = null;
			protectSq.ProtectAnchorIsField = false;
			ClearGuardReleaseScope();
			AttackNetGatherRelease(protectSq);
			protectionRally = null;
			protectionHoldUntilTick = -1;
			protectionQuietSinceTick = -1;
			protectionRallyDedup.Reset();
			CloseAllyDefend(BotMissionAttemptState.Released, BotMissionReasons.Done);
			CloseAllyAssist(BotMissionAttemptState.Released, BotMissionReasons.Done);
			foreach (var n in notifyIdleBaseUnits)
				n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);
		}

		// Protection release trigger (maintainer 2026-09-28: "only disband defense squads if there is no more
		// perceived and predicted threat to the base"): the squad's own threat-free test reports quiet (no enemy
		// in range, no valid or visible target) plus no PERCEIVED threat (pressure at home, Pressured/Emergency)
		// and no PREDICTED attack on an own asset — all of it for ProtectionIdleDissolveTicks. This is the ONE
		// release trigger (§10.1); it calls ReleaseDefenders.
		internal bool ShouldReleaseDefenders(bool quiet)
		{
			// Live escort requests are a standing task: the escort must survive the
			// quiet-dissolve while a publisher still wants the guard (12.4a review).
			var threatened = (threatPredictionProviders != null && threatPredictionProviders.Any(p =>
				p.PerceivedBaseThreat || p.PredictedThreats.Count > 0))
				|| SelectProtectionRequest() != null;
			if (Info.ProtectionIdleDissolveTicks <= 0 || !quiet || threatened)
			{
				protectionQuietSinceTick = -1;
				return false;
			}

			if (protectionQuietSinceTick < 0)
				protectionQuietSinceTick = World.WorldTick;

			return World.WorldTick - protectionQuietSinceTick >= Info.ProtectionIdleDissolveTicks;
		}

		/// <summary>DF-3/4: can this squad be at `rally` before the enemy? Travel time at its slowest unit's speed.</summary>
		public static bool ArrivesInTime(double distanceCells, double slowestSpeedCellsPerTick, int etaTicks) =>
			slowestSpeedCellsPerTick > 0 && distanceCells / slowestSpeedCellsPerTick <= etaTicks;

		// DF-3 join the defence if in reach; DF-4 punish the enemy base if not.
		void ReactWithFastSquads(IBot bot, SquadCA protectSq, CPos rally, int etaTicks)
		{
			foreach (var sq in Squads.Where(s => (s.Type == SquadCAType.Guerrilla || s.Type == SquadCAType.Harass) && s.IsValid && !s.PressureHeld).ToList())
			{
				if (fastSquadReactedUntil.TryGetValue(sq, out var cooldown) && !cooldown.Ready(World.WorldTick))
					continue;

				var reactionCooldown = new BotCooldown();
				reactionCooldown.Start(World.WorldTick, Math.Max(1, Info.FastSquadReactionCooldownTicks));
				fastSquadReactedUntil[sq] = reactionCooldown;
				var leader = sq.Units[0].Actor;
				var slowest = sq.Units.Min(u => (u.Actor.Info.TraitInfoOrDefault<MobileInfo>()?.Speed ?? 0) / 1024.0);
				var distance = (leader.Location - rally).Length;
				if (ArrivesInTime(distance, slowest, etaTicks))
				{
					// DF-3: join the defence for this attack; protection release returns them to the pool afterwards.
					protectSq.Units.AddRange(sq.Units);
					sq.Units.Clear();
					if (Info.UseProtectionRallyDedup)
					{
						// Same dedup as the main push: the folded members are joiners and
						// get their first order; members already marching are not re-pushed.
						var emit = protectionRallyDedup.EmitSet(protectSq.Units.Select(u => u.Actor).ToArray(), rally, Info.ProtectionRallyHysteresisCells);
						if (emit != null)
							SquadOrderDoor.Issue(bot, new Order("AttackMove", null, Target.FromCell(World, rally), false,
								groupedActors: emit));
					}
					else
					{
						SquadOrderDoor.Issue(bot, new Order("AttackMove", null, Target.FromCell(World, rally), false,
							groupedActors: protectSq.Units.Select(u => u.Actor).ToArray()));
					}

					continue;
				}

				// DF-4: too far to help — hit the enemy's base while its army is out.
				// CONSOLIDATE-02 Q6 (sq_target_pick, X14): the raid joins the team's live harass target first, else the remembered building below (the HARASS order, shared target
				// then remembered); with the row off every far raid went for its own building.
				if (ArmyTargetPickOn)
					PickSquadTarget(sq, false, true, TargetTier.SharedHarass | TargetTier.Frozen, frozenNeedsFog: false);
				else
				{
					var target = FindFrozenEnemyTarget(leader.CenterPosition, SquadValueOf(sq), sq);
					if (target != null)
						sq.Target = Target.FromFrozenActor(target);
				}
			}

			foreach (var gone in fastSquadReactedUntil.Keys.Where(s => !Squads.Contains(s)).ToList())
				fastSquadReactedUntil.Remove(gone);
		}

		Player EffectiveMainTarget()
		{
			var preferred = Info.PreferMainTarget && mainTargetProviders != null
				? mainTargetProviders
					.Select(p => p.MainTarget)
					.FirstOrDefault(target => target != null && target.WinState == WinState.Undefined)
				: null;

			// TC-3 (§12.18): the coalition's voted MainTarget trumps the provider pick —
			// the whole team folds onto one enemy. Only a non-null published target binds;
			// a missing provider or an Empty directive keeps today's result, bit-identical.
			if (Info.UseCoalitionTarget)
			{
				var coalitionTarget = Player.PlayerActor.TraitsImplementing<IBotCoalition>()
					.FirstEnabledTraitOrDefault()?.Coalition?.MainTarget;
				if (coalitionTarget != null)
					return coalitionTarget;
			}

			return preferred;
		}

		public static List<T> PreferOwned<T>(List<T> candidates, Func<T, bool> ownedByMainTarget)
		{
			if (ownedByMainTarget == null)
				return candidates;

			var preferred = candidates.Where(ownedByMainTarget).ToList();
			return preferred.Count > 0 ? preferred : candidates;
		}

		// A2 (REVIEW_2026-10-17_ai_architecture_opus): under fogged scans the visibility
		// filter runs BEFORE PreferOwned/PreferSquadTargets — a hidden main-target-owned
		// or tag-matching unit can never suppress or reorder the visible set. With
		// FoggedScans off the list passes through unchanged (master order preserved).
		public static List<T> FilterHiddenUnderFog<T>(List<T> candidates, bool foggedScans, Func<T, bool> isVisible)
		{
			return foggedScans ? candidates.Where(isVisible).ToList() : candidates;
		}

		// The declared multi-provider merge (AR-7; ai_arch_audit R7): every enabled
		// provider's cards compete on one ordering — Priority desc, RequiredValue
		// asc, publish order on a full tie — identical to BestRaidForSteering's.
		// Before this, a provider's yaml position silently outranked every mission
		// another provider published.
		public static BotMission BestAffordableMission(IEnumerable<IBotMissionProvider> providers, int idleForceValue,
			Func<BotMission, bool> exclude = null)
		{
			if (providers == null)
				return null;

			return providers
				.Where(provider => provider != null && provider.IsTraitEnabled())
				.SelectMany(provider => provider.Missions ?? Array.Empty<BotMission>())
				.Where(mission => mission != null && mission.RequiredValue <= idleForceValue
					&& (exclude == null || !exclude(mission)))
				.OrderByDescending(mission => mission.Priority)
				.ThenBy(mission => mission.RequiredValue)
				.FirstOrDefault();
		}

		// TC-2f (§12.27): the affordability gate leaves Raid cards published but
		// never taken - their RequiredValue is sized for a dedicated force, the
		// launch bar is not. Steering re-picks among Raids alone under a relaxed
		// cap; deterministic: Priority desc, RequiredValue asc, publish order.
		// No exclude: the only filter in the launch path is Defend-hold
		// exhaustion, which can never match a Raid.
		public static BotMission BestRaidForSteering(IEnumerable<IBotMissionProvider> providers, int valueCap)
		{
			if (providers == null)
				return null;

			return providers
				.Where(provider => provider != null && provider.IsTraitEnabled())
				.SelectMany(provider => provider.Missions ?? Array.Empty<BotMission>())
				.Where(mission => mission != null && mission.Type == BotMissionType.Raid && mission.RequiredValue <= valueCap)
				.OrderByDescending(mission => mission.Priority)
				.ThenBy(mission => mission.RequiredValue)
				.FirstOrDefault();
		}

		// MissionCard lineage (fransotto's model): a MissionId identifies the
		// strategic reason; every take is a numbered attempt carried by the squad
		// for its lifetime, so "General -> commander -> actors -> result" resolves
		// as one grep-able chain in the debug log. Counters persist per match, so
		// a mission that dies and re-publishes continues the lineage (Attempt 2+).
		readonly Dictionary<string, int> missionAttemptCounters = new();
		readonly Dictionary<SquadCA, MissionAttempt> squadMissions = new();

		sealed class MissionAttempt
		{
			public BotMission Mission;
			public int Number;

			// The mission's own objective: the actor the squad was aimed at when the
			// attempt opened (MissionTaken runs after SelectMission set the target).
			// Null for a remembered (frozen) target — then only the squad's fate
			// decides, never whatever unit it happens to shoot next.
			public Actor CommittedTarget;
		}

		// The verdict on an open attempt from state the squad already holds. World-free so
		// it is testable: null = still running, otherwise the state and reason to book.
		public static (BotMissionAttemptState State, string Reason)? AttemptVerdict(
			bool targetGone, bool targetOursOrAllied, bool retargeted, bool squadEmpty, bool anyMemberDied)
		{
			if (squadEmpty && anyMemberDied)
				return (BotMissionAttemptState.Failed, BotMissionReasons.LostUnits);
			if (targetGone || targetOursOrAllied)
				return (BotMissionAttemptState.Success, BotMissionReasons.Done);
			if (squadEmpty)
				return (BotMissionAttemptState.Released, BotMissionReasons.Reserved);
			if (retargeted)
				return (BotMissionAttemptState.Released, BotMissionReasons.Superseded);
			return null;
		}

		void CheckAttemptVerdict(SquadCA squad)
		{
			if (!squadMissions.TryGetValue(squad, out var attempt))
				return;

			// Only the objective's fate decides. A squad switching to the enemy in front
			// of it is not a new mission (attack squads retarget constantly), so the
			// retarget clause stays false here; DismissSquad books the real supersede.
			var committed = attempt.CommittedTarget;
			if (committed == null)
				return;

			var gone = committed.IsDead;
			var oursOrAllied = !gone && committed.Owner != null && committed.Owner.RelationshipWith(Player) != PlayerRelationship.Enemy;
			var verdict = AttemptVerdict(gone, oursOrAllied, false, !squad.IsValid, false);
			if (verdict != null)
				ResolveMissionAttempt(squad, verdict.Value.State, verdict.Value.Reason);
		}

		// LC1 (AI_ARCHITECTURE 10.1): squad membership is a lease. The pool stays
		// unclaimed so engineers/scouts/collectors can borrow it; squad members are
		// claimed with a heartbeat so nothing else can take them mid-job, and a
		// member another module holds is handed off, never fought over. Null
		// service = no contract, which keeps classic byte-identical.
		const string LeaseOwner = nameof(SquadManagerBotModuleCA);
		readonly HashSet<Actor> claimedBySquads = new();
		readonly HashSet<Actor> heldBySquadsScratch = new();
		readonly List<UnitWposWrapper> squadUnitsScratch = new();
		bool reconcilingSquadLeases;

		int LeaseHeartbeatTicks() => Math.Max(200, Info.AttackForceInterval * 4);

		// UBA-SQUAD-01 S3 (switch SquadLeaseMembership, ablation row squad_lease_membership). Both null when the switch is off.
		// The membership book calls the adapter from every squad list write; it does no list write and no squad logic, one
		// registry call each. A refused unit stays in its list and the heartbeat below hands it off as before.
		// The adapter resolves the registry itself whenever it needs it (also for a release made when a move ends), never from a field of this class.
		readonly SquadLeaseAdapter<Actor, IBotUnitLeases> squadLeaseAdapter;
		internal readonly SquadLeaseDoor<Actor> squadLeaseDoor;
		AblationLatch ablateSquadLeaseDoor;
		AblationLatch ablateSquadDoorRefusedRemoves;

		// The registry, or null when the door is closed: switch off, row ablated, or no registry (classic). Resolved per call, never cached (LC4).
		IBotUnitLeases SquadDoorRegistry()
		{
			if (squadLeaseDoor == null || ablateSquadLeaseDoor.Off(Player, AblationIds.SquadLeaseMembership))
				return null;

			return BotUnitLeases.Of(Player);
		}

		bool SquadDoorClaim(IBotUnitLeases leases, Actor actor) => leases.TryClaim(actor, LeaseOwner, BotLeasePurpose.Squad, LeaseHeartbeatTicks());
		// CONSOLIDATE-FINISH slice R4 (row lease_exact_releases): the door ends the lease this module holds on the unit, by its token. EndHeld, not EndExact(Squad): the module is
		// also an emergency module, so a unit it took over at the order gate is held for Emergency until the next heartbeat makes it a Squad lease; the door must end that one too,
		// as the owner-only release did. Row off = the legacy Release.
		static void SquadDoorRelease(IBotUnitLeases leases, Actor actor) => BotMissionLease.EndHeld(leases, actor, LeaseOwner);

		// UBA-LEASE-MIGRATE (row lease_mission_callers): a unit that moved to another squad inside one move keeps its lease and token; it is a new mission, so the revision goes up.
		bool SquadDoorBegin(IBotUnitLeases leases, Actor actor) => BotMissionLease.Begin(leases, actor, LeaseOwner, BotLeasePurpose.Squad, LeaseHeartbeatTicks());

		// M2-e S3 (restraint row squad_door_refused_removes): the door drops a refused unit from the list that took it, at the end of that write. Off = the heartbeat hands it off as before.
		bool SquadDoorRemovesRefused() => Info.SquadDoorRefusedRemoves && !ablateSquadDoorRefusedRemoves.Off(Player, AblationIds.SquadDoorRefusedRemoves);

		// M2-e S3 must-fix M1: the hand-off the heartbeat makes for a refused member, done for a unit the list dropped at the end of its write
		// (the heartbeat never sees such a unit). Out of activeUnits so FindNewUnits re-adopts it once the other module releases it; the ledger
		// line; the duty-map entry. Called only for a unit no squad list holds any more (SquadMemberList.FlushRemovals).
		void RemovedByRefusal(Actor a)
		{
			activeUnits.Remove(a);
			LedgerHeartbeat("squad_refused_removed", a);
			DutyMapRelease(a);
		}

		void ReconcileSquadLeases()
		{
			// Lease callbacks may re-enter reconciliation. Preserve the old nested-call
			// isolation in that rare case; the common non-nested path reuses both buffers.
			if (reconcilingSquadLeases)
			{
				ReconcileSquadLeasesCore(new HashSet<Actor>(), new List<UnitWposWrapper>());
				return;
			}

			reconcilingSquadLeases = true;
			try
			{
				ReconcileSquadLeasesCore(heldBySquadsScratch, squadUnitsScratch);
			}
			finally
			{
				heldBySquadsScratch.Clear();
				squadUnitsScratch.Clear();
				reconcilingSquadLeases = false;
			}
		}

		void ReconcileSquadLeasesCore(HashSet<Actor> held, List<UnitWposWrapper> squadUnitSnapshot)
		{
			held.Clear();
			squadUnitSnapshot.Clear();
			var leases = BotUnitLeases.Of(Player);
			if (leases == null)
			{
				claimedBySquads.Clear();
				return;
			}

			// S3: with the door on, the claims and releases below are the safety net and each one the door missed is counted.
			var door = SquadDoorRegistry() != null ? squadLeaseDoor : null;

			// The pool is unowned: drop entries another module claimed since they
			// entered, before any draft site can pull them this pass. They leave
			// activeUnits too, so FindNewUnits re-adopts them once released.
			PoolReap(leases);

			foreach (var squad in Squads)
			{
				if (!squad.IsValid)
					continue;

				var handedOff = false;
				squadUnitSnapshot.Clear();
				squadUnitSnapshot.AddRange(squad.Units);
				foreach (var u in squadUnitSnapshot)
				{
					var a = u.Actor;
					if (a == null)
						continue;

					if (BotMissionLease.Renew(leases, a, LeaseOwner, BotLeasePurpose.Squad, LeaseHeartbeatTicks()))
					{
						door?.HeartbeatClaimed(a);
						held.Add(a);
					}
					else
					{
						door?.HeartbeatHandedOff(a);

						// Another owner holds it — hand the unit off cleanly: out of the
						// squad and out of activeUnits, so FindNewUnits re-adopts it once
						// the other module releases.
						RemoveFromSquad(squad, u, keepLease: false);
						activeUnits.Remove(a);
						LedgerHeartbeat("squad_handed_off", a);
						DutyMapRelease(a);
						handedOff = true;
					}
				}

				// A hand-off is not a loss: a squad emptied by it is released as reserved,
				// so CleanSquads never books it as lost_units.
				if (handedOff && !squad.IsValid)
				{
					var verdict = AttemptVerdict(false, false, false, true, false);
					ResolveMissionAttempt(squad, verdict.Value.State, verdict.Value.Reason);
				}
			}

			claimedBySquads.RemoveWhere(a =>
			{
				if (held.Contains(a))
					return false;

				BotMissionLease.EndOwned(leases, a, LeaseOwner, BotLeasePurpose.Squad);
				door?.HeartbeatReleased();
				return true;
			});
			claimedBySquads.UnionWith(held);
		}

		void MissionTaken(BotMission mission, SquadCA taker)
		{
			foreach (var provider in missionProviders ?? Array.Empty<IBotMissionProvider>())
				if ((provider.Missions ?? Array.Empty<BotMission>()).Any(candidate => ReferenceEquals(candidate, mission)))
				{
					provider.MissionTaken(mission);
					var id = mission.EffectiveMissionId;
					var attempt = NextMissionAttempt(id);
					squadMissions[taker] = new MissionAttempt
					{
						Mission = mission,
						Number = attempt,
						CommittedTarget = taker.Target.Type == TargetType.Actor ? taker.Target.Actor : null
					};
					ReportMissionAttempt(mission, attempt, BotMissionAttemptState.Committed, null);
					return;
				}
		}

		void ReportMissionAttempt(BotMission mission, int attempt, BotMissionAttemptState state, string reason)
		{
			BotMissionLog.Write(new BotMissionRecord
			{
				Player = Player,
				MissionId = mission.EffectiveMissionId,
				Attempt = attempt,
				State = state,
				Reason = reason,
				Executor = "Squads",
				MissionType = mission.Type.ToString().ToLowerInvariant(),
				RegionIndex = mission.RegionIndex,
				Tick = World.WorldTick
			});
			foreach (var sink in missionOutcomeSinks ?? Array.Empty<IBotMissionOutcomeSink>())
				sink.Report(mission.EffectiveMissionId, attempt, state, reason, World.WorldTick);
		}

		void ResolveMissionAttempt(SquadCA squad, BotMissionAttemptState state, string reason)
		{
			if (squadMissions.TryGetValue(squad, out var attempt) && squadMissions.Remove(squad))
				ReportMissionAttempt(attempt.Mission, attempt.Number, state, reason);
		}

		void CleanSquads()
		{
			foreach (var s in Squads.Where(s => !s.IsValid))
			{
				ResolveMissionAttempt(s, BotMissionAttemptState.Failed, BotMissionReasons.LostUnits);
				if (s.Type == SquadCAType.Protection && !ReferenceEquals(s, farGuardSquad))
				{
					CloseAllyDefend(BotMissionAttemptState.Failed, BotMissionReasons.LostUnits);
					CloseAllyAssist(BotMissionAttemptState.Failed, BotMissionReasons.LostUnits);
				}
				else if (s.Type == SquadCAType.Rush)
					CloseSecurePush(BotMissionAttemptState.Failed, BotMissionReasons.LostUnits);
			}
			Squads.RemoveAll(s => !s.IsValid);
			foreach (var s in Squads)
			{
				s.Units.RemoveAll(u => unitCannotBeOrdered(u.Actor));

				if (IsAirFamily(s.Type))
				{
					s.NewUnits.RemoveWhere(unitCannotBeOrdered);
					s.RearmingUnits.RemoveWhere(unitCannotBeOrdered);
					s.WaitingUnits.RemoveWhere(unitCannotBeOrdered);
				}
			}
		}

		// HACK: Use of this function requires that there is one squad of this type.
		SquadCA GetSquadOfType(SquadCAType type)
		{
			return Squads.FirstOrDefault(s => s.Type == type && !ReferenceEquals(s, farGuardSquad));
		}

		IEnumerable<SquadCA> GetSquadsOfType(SquadCAType type)
		{
			return Squads.Where(s => s.Type == type);
		}

		SquadCA RegisterNewSquad(IBot bot, SquadCAType type, Actor target = null, bool noteLaunch = true)
		{
			var ret = new SquadCA(bot, this, type, target);
			ret.PriorityTags = PriorityTagsFor(type);
			ret.FormedTick = World.WorldTick;
			Squads.Add(ret);
			if (noteLaunch)
				NoteSquadLaunch(ret);
			return ret;
		}

		/// <summary>The launch side effects of an offensive squad: the launch count, the M13 liveness wave and the launch diagnostic. A pressure play notes them when it goes underway (PRESSURE-02 R6), not when it claims.</summary>
		void NoteSquadLaunch(SquadCA ret)
		{
			if (ret.Type is SquadCAType.Rush or SquadCAType.Harass or SquadCAType.Guerrilla
				or SquadCAType.Air or SquadCAType.Naval or SquadCAType.Fighter
				or SquadCAType.Gunship or SquadCAType.Bomber or SquadCAType.Stealth)
			{
				OffensiveSquadsLaunched++;
				if (Info.AttackLivenessEnabled)
					ret.M13WaveId = M13StateOwner.m13State.AllocateWave();
				DiagnosticNoteLaunch(ret);
			}
		}

		public void DismissSquad(SquadCA squad)
		{
			TpRecall(squad);
			RetreatRallyDetach(squad);
			DiagnosticSquadEvent(squad, "disband");
			var leases = BotUnitLeases.Of(Player);
			// S3b-2 (SQUAD-REMOVE-DRAIN, disband): with the row on, a unit still held by this squad keeps its lease through the drain window;
			// DisbandRemove ends it only when the keep does not take.
			var drainHeld = leases != null && squadLeaseDoor != null && SquadRemoveDrainOn();
			if (leases != null)
				foreach (var u in squad.Units)
				{
					if (drainHeld && u.Actor != null && claimedBySquads.Contains(u.Actor))
						continue;
					if (u.Actor != null && (claimedBySquads.Remove(u.Actor) | BotMissionLease.ReleasesUnlisted(leases))) // S1 (SQUAD-END-HELD): row on = every unit of the disbanded squad
						BotMissionLease.EndOwned(leases, u.Actor, LeaseOwner, BotLeasePurpose.Squad);
				}

			ResolveMissionAttempt(squad, BotMissionAttemptState.Released, BotMissionReasons.Superseded);

			// An intact stand-down is not a wipe: close the squad's open telemetry here or
			// CleanSquads sees the empty Units list and books it Failed/LostUnits.
			if (squad.Type == SquadCAType.Protection && !ReferenceEquals(squad, farGuardSquad))
			{
				CloseAllyDefend(BotMissionAttemptState.Released, BotMissionReasons.Superseded);
				CloseAllyAssist(BotMissionAttemptState.Released, BotMissionReasons.Superseded);
			}
			else if (squad.Type == SquadCAType.Rush)
				CloseSecurePush(BotMissionAttemptState.Released, BotMissionReasons.Superseded);

			unitsHangingAroundTheBase.AddRange(squad.Units);
			LedgerToPool(nameof(DismissSquad), "squad_dismissed_" + squad.Type, squad.Units);
			DutyMapToPool(squad.Units);

			// S3b-2 (review N1): the pool add above runs first, so a held unit's release, when the keep does not take, comes after it (in DisbandRemove).
			if (drainHeld)
				foreach (var u in squad.Units.ToArray())
					DisbandRemove(squad, u);
			else
				squad.Units.Clear();
		}

		// Squads kick stuck/blocked units out of their Units list; without a route
		// back those actors stay in activeUnits but in no squad and no pool — the
		// manager never touches them again. Return them to the idle pool so
		// FindNewUnits can reclassify them.
		internal void ReturnToIdlePool(Actor actor)
		{
			if (actor == null || unitCannotBeOrdered(actor))
				return;

			// L5 K2: the callers queue a Stop on the kicked unit right after this returns, and the order gate judges it when it is drained. Adopt (pool lease on) NOW, before that
			// Stop is queued. L5 K3: the unit is pooled either way (a kicked unit must not end in no squad and no pool); one another module holds is skipped by the pool reads
			// and its Stop is the gate's to refuse. Off: nothing changes.
			var leases = BotUnitLeases.Of(Player);
			if (IdlePoolOn(leases))
				PoolLeaseOk(leases, actor);

			unitsHangingAroundTheBase.Add(new UnitWposWrapper(actor));
			LedgerToPool(nameof(ReturnToIdlePool), "squad_kicked_unit", new[] { actor });
			DutyMapToPool(actor);
		}

		int UnitValue(Actor actor)
		{
			if (!cachedUnitValues.TryGetValue(actor.Info.Name, out var cost))
			{
				cost = actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				cachedUnitValues[actor.Info.Name] = cost;
			}

			return cost;
		}

		void TrackRoleLosses()
		{
			var maxRadiusSquared = Info.MaxBaseRadius * Info.MaxBaseRadius;
			foreach (var (actor, known) in lastKnownRoles)
			{
				if (!actor.IsDead)
					continue;

				lossesByRole[known.Role] = lossesByRole.GetValueOrDefault(known.Role) + known.Cost;
				if ((known.Location - initialBaseCenter).LengthSquared > maxRadiusSquared)
					awayLossesByRole[known.Role] = awayLossesByRole.GetValueOrDefault(known.Role) + known.Cost;
			}

			lastKnownRoles.Clear();
			foreach (var squad in Squads)
			{
				var role = squad.Type.ToString().ToLowerInvariant();
				foreach (var unit in squad.Units)
					if (unit.Actor != null && !unit.Actor.IsDead && unit.Actor.IsInWorld)
						lastKnownRoles[unit.Actor] = (role, UnitValue(unit.Actor), unit.Actor.Location);
			}

			foreach (var unit in unitsHangingAroundTheBase)
				if (unit.Actor != null && !unit.Actor.IsDead && unit.Actor.IsInWorld)
					lastKnownRoles.TryAdd(unit.Actor, ("idle", UnitValue(unit.Actor), unit.Actor.Location));
		}

		void AssignRolesToIdleUnits(IBot bot)
		{
			// Restored M13 membership must validate before any armed liveness use.
			if (m13MembershipPending)
			{
				m13MembershipPending = false;
				if (Info.AttackLivenessEnabled)
					ValidateM13RestoredMembership();
			}

			// Telemetry only: a snapshot every role pass is fresh enough for a death's position.
			// QW-B: the snapshot tick is the bot's phase of the interval (0, the old absolute modulo, unless the bot phase-offsets its timers);
			// STAGGER-06 A006: tested against the visit window, so the phase is the residue.
			var roleClock = BotVisitClock.Of(bot);
			var rolesInterval = Math.Max(1, Info.AssignRolesInterval);
			if (rolesPhase < 0)
				rolesPhase = BotSlotPhases.Resolve(bot, rolesInterval, 0);

			if (BotPeriod.ResidueHit(roleClock.VisitTick, roleClock.Elapsed, rolesInterval, rolesPhase))
				TrackRoleLosses();

			CleanSquads();
			ReconcileSquadLeases();
			LedgerCensus(); // DEV only: joins and leaves per squad type that no ledger hook saw, deaths included (DutyLedger.cs)

			activeUnits.RemoveAll(unitCannotBeOrdered);
			unitsHangingAroundTheBase.RemoveAll(u => unitCannotBeOrdered(u.Actor));
			foreach (var n in notifyIdleBaseUnits)
				n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);

			if (attackForceTicks.TryFire(BotVisitClock.Of(bot)))
			{
				foreach (var s in Squads)
					s.Units.RemoveAll(u => unitCannotBeOrdered(u.Actor));

				if (Info.AttackLivenessEnabled)
					ObserveOffensiveWaveActivity();

				// H1: squads consult the attention budget before acting. The cursor
				// rotates the pass order so a spent budget staggers squads instead of
				// starving the tail of the list.
				if (Squads.Count > 0)
				{
					var start = squadCursor % Squads.Count;
					for (var i = 0; i < Squads.Count; i++)
					{
						var index = (start + i) % Squads.Count;
						var s = Squads[index];

						// The Units pruning above can empty a squad after CleanSquads ran —
						// a corpse must not burn an attention slot on a no-op Update.
						if (!s.IsValid)
							continue;

						// A fire response already ran through the per-visit queue without taking an attention slot.
						if (FireSquadHeld(s))
							continue;

						// BOTPASSIVE: the breaker squad is held back from the ordinary state machine during its rally.
						if (StalemateSkipsUpdate(s))
							continue;

						// HARV-HIT-FAR-GUARD-01 part B: the far-guard detachment keeps its own order and runs no squad states.
						if (ReferenceEquals(s, farGuardSquad))
							continue;
						if (actionBudget != null && !actionBudget.TryConsumeAttention(s))
							continue;

						// HARASS-CAP-01 (tl_harass_min): a quiet raid squad below the minimum raid holds, merges or goes to the pool.
						if (HarassMinHolds(s))
						{
							squadCursor = index + 1;
							continue;
						}

						// CONSOLIDATE-02 Q4 (sq_launch_arbiter): before the first team check a quiet Rush squad waits; it never launches from its Idle state.
						if (ArmyLaunchArbiterOn && !TeamLeadOn && s.Type == SquadCAType.Rush && AggTeamIsQuietState(s.FuzzyStateMachine?.CurrentState))
						{
							squadCursor = index + 1;
							continue;
						}

						// TEAM-LEAD-01 (switch ON, team engaged): the squad joins the leader's order, or - a follower with no order - stands down.
						if (TeamLeadOn)
						{
							if (TeamLeadPrepare(s))
							{
								squadCursor = index + 1;
								continue;
							}
						}
						// IMPL02-AGG-TEAM (A4; switch ON only): an idle squad in range joins an allied or own attack intent.
						else if (Info.AggTeamEnabled)
							AggTeamPrepare(s);

						CheckAttemptVerdict(s);
						s.Update();
						squadCursor = index + 1;
					}
				}
			}

			if (assignRolesTicks.TryFire(BotVisitClock.Of(bot)))
			{
				unitsHangingAroundTheBase.RemoveAll(u => unitCannotBeOrdered(u.Actor));
				activeUnits.RemoveAll(unitCannotBeOrdered);
				FindNewUnits(bot);
			}

			// CONSOLIDATE-02 Q2 (switch ON only; returns at once while off): the army plan's Step 1 roles, once per ArmyPlanTicks.
			ArmyPlanTick();

			if (Info.AttackLivenessEnabled)
			{
				MaintainM13Response(bot);
				if (m13IntentSquad != null && (m13IntentSquad.M13ObservedProgress
					|| !Squads.Contains(m13IntentSquad)
					|| (long)World.WorldTick - m13IntentSquad.M13IntentTick >= Math.Max(150L, 2L * Info.AttackForceInterval + 1)))
				{
					// Failure/timeout does not renew eligibility. This reports no
					// resolved-order fact and never interrupts a live offensive activity.
					AttackLiveness.NoteDispatchFailed(m13IntentSquad.M13IntentWave);
					m13IntentSquad.M13IntentTick = -1;
					m13IntentSquad = null;
				}
			}
			// DEFEND-ALLY-01 (switch ON only): idle, staging and gathering units answer an own or allied actor that is under attack nearby.
			// It runs BEFORE any attack launch (USER 2026-11-23: helping own or allied units always comes first, and ignores the wave minimum).
			DefendAllyTick(bot);

			// V07 tl_defend_team: every teammate answers the team alarm of an attacked ally (free of work with the switch off).
			TeamDefendTick(bot);

			// SMART-B1-DEFENCE-WON-01: the leader watches the alarm in hand (free of work with the switch off).
			DefenceWonWatch();

			var urgentDispatched = Info.AttackLivenessEnabled && TryM13UrgentAttack(bot);
			if (!urgentDispatched && --minAttackForceDelayTicks <= 0)
			{
				// §12.14 PL-1 lead lean composed with the UT-1 TurtleRush axis scale —
				// two independent multipliers on the same reset; each is neutral (x1.0)
				// while its own flag is off or its provider absent.
				// STALEMATE-01 late escalation (switch ON only): from the start tick the reset shrinks, so waves leave more often.
				minAttackForceDelayTicks = LateDelay(BotPersonalityLeads.Scaled(
					MinAttackDelayResetTicks(Info, utilityAxesProviders),
					BotPersonalityLeads.Lean(leadProviders, "rush")));
				unitsHangingAroundTheBase.RemoveAll(u => unitCannotBeOrdered(u.Actor));
				CreateAttackForce(bot);
			}

			if (--protectOwnTicks <= 0 && protectOwnFrom != null)
				ProtectOwn(protectOwnFrom);

			PrepositionDefenceTick(bot);
			FarGuardTick();

			// LC5: claim fresh squad members before returning — a member still unclaimed when a
			// foreign module ticks next is a free lease target (the admit→claim window the 10-03
			// A/B `all` arm sampled as double_owner=1). The per-path claim above renews holds;
			// this pass picks up everyone FindNewUnits/CreateAttackForce/drafts just admitted.
			ReconcileSquadLeases();
		}

		internal static bool IsRetreatingForLiveness(SquadCA squad) =>
			squad.FuzzyStateMachine?.CurrentState is GroundUnitsFleeStateCA or NavyUnitsFleeStateCA
				or AirFleeStateCA or StealthFleeStateCA or UnitsForProtectionFleeState or GroundUnitsRallyStateCA
				or GroundUnitsSiegeRetreatStateCA;

		bool IsM13AssaultDraftable(UnitWposWrapper u, IBotUnitLeases leases) =>
			!unitCannotBeOrdered(u.Actor) && IsDefenderDraftable(u, leases)
			&& !IsArtilleryUnit(u.Actor) && !Info.FireSupportTypes.Contains(u.Actor.Info.Name)
			&& !u.Actor.Info.HasTraitInfo<CargoInfo>() && u.Actor.TraitsImplementing<IMove>().Any();

		bool M13LegalTarget(Actor target) => target != null && !target.IsDead && target.IsInWorld
			&& target.CanBeViewedByPlayer(Player) && IsPreferredEnemyUnit(target);

		List<UnitWposWrapper> M13EligibilityRoster(IBotUnitLeases leases)
		{
			var managers = Player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().ToArray();
			var managed = managers.SelectMany(m => m.activeUnits).ToHashSet();
			// A soft role diversion or a registration with no observed progress cannot
			// end an interval. Genuine casualties/orderability/foreign leases still can.
			return managers.SelectMany(m => m.unitsHangingAroundTheBase
				.Concat((IEnumerable<UnitWposWrapper>)m.m13ResponseSquad?.Units ?? [])
				.Concat(m.Squads.Where(s => s.M13WaveId > 0 && !s.M13ObservedProgress).SelectMany(s => s.Units)))
				.Concat(World.ActorsHavingTrait<IPositionable>().Where(a => a.Owner == Player && !managed.Contains(a))
					.Select(a => new UnitWposWrapper(a)))
				.Where(u => IsM13AssaultDraftable(u, leases)).GroupBy(u => u.Actor.ActorID)
				.Select(g => g.First()).OrderBy(u => u.Actor.ActorID).ToList();
		}

		bool M13ResponseFresh(PrepositionChannelCA channel, BotProtectionRequest request)
		{
			if (Player.WinState != WinState.Undefined)
				return false;
			var requester = World.Players.FirstOrDefault(p => p.InternalName == request.Episode.ParticipantId);
			if (requester == null || requester.WinState != WinState.Undefined || request.ExpiresTick < World.WorldTick)
				return false;
			if (channel == PrepositionChannelCA.Request)
				return requester == Player && (protectionRequestProviders ?? [])
					.SelectMany(p => p.ProtectionRequests ?? []).Any(r => r.Episode == request.Episode && r.ExpiresTick >= World.WorldTick);
			if (channel == PrepositionChannelCA.DefendAnswer)
				return TeamBlackboard.CollectBroadcasts(Player).Any(b => b != null
					&& b.DefenceEpisode == request.Episode && b.DefendPosition != WPos.Zero);
			// Expansion assist provenance remains explicitly UNKNOWN, never invented.
			return false;
		}

		bool M13ResponseContested(BotProtectionRequest request) => VisibleEnemiesNear(
			World.Map.CenterOfCell(request.Location), WDist.FromCells(Info.PrepositionDefenceSearchCells)).Count > 0;

		bool M13ReserveIntact(HashSet<Actor> draft)
		{
			var leases = BotUnitLeases.Of(Player);
			var pool = unitsHangingAroundTheBase.Where(u => IsM13AssaultDraftable(u, leases) && !draft.Contains(u.Actor)).ToList();
			var desiredValue = desiredAttackForceValue;
			if (Info.SquadValue > 0 && scaleTargetProviders.TryArmyValue(Info.SquadValue, out var armyTarget))
				desiredValue = armyTarget;
			var scale = 100;
			if (Info.UseDirectorPacing && Player.PlayerActor.TraitsImplementing<IBotDirector>().FirstOrDefault() is { } director)
				scale = DirectorForceScalePercent(director.DirectorPhase, Info);
			if (Info.UseTeamSyncAttacks && TeamBlackboard.Collect(Player).AnyClimax)
				scale = TeamSyncForceScale(scale, true, Info.DirectorClimaxForceScalePercent);
			var requiredSize = Info.ValueOnlyAttackLaunch && Info.SquadValue > 0 ? 0 : ApplyForceScale(desiredAttackForceSize, scale);
			if (pool.Count < requiredSize || pool.Sum(u => (long)UnitValue(u.Actor)) < ApplyForceScale(desiredValue, scale))
				return false;
			if (Info.StageCompositionTicks <= 0 || Info.StageRequiredRoles.Count == 0)
				return true;
			var roles = UnitRoles;
			if (roles == null)
				return false;
			var needed = new HashSet<string>(Info.StageRequiredRoles);
			foreach (var u in pool)
				if (roles.ActorRoles.TryGetValue(u.Actor.Info.Name, out var actorRoles))
					needed.ExceptWith(actorRoles);
			return needed.Count == 0;
		}

		void MaintainM13Response(IBot bot)
		{
			if (m13ResponseSquad == null || FireSquadHeld(m13ResponseSquad, ArmyDuty.AttackLiveness))
				return;
			var budget = M13StateOwner.m13State.Responses;
			var requester = World.Players.FirstOrDefault(p => p.InternalName == m13ResponseRequest.Episode.ParticipantId);
			var reason = budget.Evaluate(World.WorldTick,
				M13StateOwner.m13State.EvidenceComplete && M13ResponseFresh(m13ResponseChannel, m13ResponseRequest),
				M13ResponseContested(m13ResponseRequest), requester?.WinState == WinState.Undefined,
				M13ReserveIntact([]), World.WorldTick <= M13StateOwner.m13State.BaseDangerUntilTick);
			if (reason != TeamResponseReleaseCA.None || !m13ResponseSquad.IsValid)
				ReleaseM13Response(bot, reason == TeamResponseReleaseCA.None ? TeamResponseReleaseCA.Cleared : reason);
		}

		void ReleaseM13Response(IBot bot, TeamResponseReleaseCA reason)
		{
			if (m13ResponseSquad == null)
				return;
			var leases = BotUnitLeases.Of(Player);
			foreach (var u in m13ResponseSquad.Units.Where(u => u.Actor != null).OrderBy(u => u.Actor.ActorID).ToArray())
			{
				// L5 K1 (release, adopt Idle, THEN order): the order gate judges a Stop when it is drained, up to ~24 ticks later, so the Squad lease ends and the Idle claim is taken first.
				var orderable = !unitCannotBeOrdered(u.Actor) && !BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner);
				BotMissionLease.EndOwned(leases, u.Actor, LeaseOwner, BotLeasePurpose.Squad);
				claimedBySquads.Remove(u.Actor);
				if (orderable && PoolLeaseOk(leases, u.Actor))
				{
					if (bot != null)
						SquadOrderDoor.Issue(bot, new Order("Stop", u.Actor, false));
					if (!unitsHangingAroundTheBase.Any(p => p.Actor == u.Actor))
					{
						unitsHangingAroundTheBase.Add(u);
						LedgerToPool(nameof(ReleaseM13Response), "m13_response_released", new[] { u });
						DutyMapToPool(u);
					}
				}
			}
			m13ResponseSquad.Units.Clear();
			m13ResponseSquad.M13Response = false;
			M13StateOwner.m13State.Responses.Release(World.WorldTick, M13ManagerIdentity,
				botLimits?.Info.TeamResponseRearmCooldownTicks ?? 0);
			m13ResponseSquad = null;
			protectionRally = null;
			protectionHoldUntilTick = -1;
			protectionRallyDedup.Reset();
			CloseAllyDefend(BotMissionAttemptState.Released, BotMissionReasons.Superseded);
			CloseAllyAssist(BotMissionAttemptState.Released, BotMissionReasons.Superseded);
			foreach (var n in notifyIdleBaseUnits)
				n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);
			AIUtils.BotDebug("M13_RESPONSE_RELEASE seat={0} reason={1}", Player.InternalName, reason);
		}

		// Separate urgent admission: none of the normal force/value/composition/mission
		// holds owns this path. Live combat/retreat safety remains in the ordinary FSM.
		bool TryM13UrgentAttack(IBot bot)
		{
			var leases = BotUnitLeases.Of(Player);
			var eligibility = M13EligibilityRoster(leases);
			// B1 (sq_rank_enforce): the liveness wave does not take a guard-lent unit (it serves its order or goes back to the guard).
			var roster = unitsHangingAroundTheBase.Where(u => IsM13AssaultDraftable(u, leases)
					&& DutyMayTake(DutyTakeSite.Pool, ArmyDuty.AttackLiveness, false, DutyHold.NoSeq, u.Actor, nameof(TryM13UrgentAttack)))
				.GroupBy(u => u.Actor.ActorID).Select(g => g.First()).OrderBy(u => u.Actor.ActorID).ToList();
			var value = roster.Sum(u => (long)UnitValue(u.Actor));
			if (!M13LegalTarget(m13CandidateTarget) || !eligibility.Any(u => u.Actor.TraitsImplementing<AttackBase>()
				.Any(a => !a.IsTraitDisabled && a.HasAnyValidWeapons(Target.FromActor(m13CandidateTarget)))))
				m13CandidateTarget = null;
			if (eligibility.Count > 0 && m13CandidateTarget == null)
			{
				var source = eligibility[0].Actor.CenterPosition;
				// BOT-WORLD-MODEL-01 step 4 (row team_visible_m13_scan): M13LegalTarget is unconditional own visibility plus IsPreferredEnemyUnit, so the team scan with this bot's overlay yields the same set (the ordering below is by distance then actor id, independent of walk order).
				var m13Obs = ArmedTeamObservation(Info.UseTeamVisibleM13Scan, false);
				IEnumerable<Actor> m13Pool = m13Obs != null
					? m13Obs.VisibleEnemies.Where(a => TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && m13Obs.IsVisibleTo(a, Player) && IsPreferredEnemyUnit(a))
					: World.Actors.Where(M13LegalTarget);
				m13CandidateTarget = m13Pool
					.OrderBy(a => (a.CenterPosition - source).LengthSquared).ThenBy(a => a.ActorID)
					.FirstOrDefault(a => eligibility.Any(u => u.Actor.TraitsImplementing<AttackBase>()
						.Any(attack => !attack.IsTraitDisabled && attack.HasAnyValidWeapons(Target.FromActor(a)))));
			}
			var legal = M13LegalTarget(m13CandidateTarget);
			// Frozen memory is a legal knowledge source, but this visible-only
			// progress producer cannot certify it. Preserve the original interval
			// as Unsupported instead of pretending visibility loss removes all targets.
			var frozenOnly = !legal && eligibility.Count > 0 && FoggedScans
				&& FindFrozenEnemyTarget(eligibility[0].Actor.CenterPosition, -1) != null;
			var target = legal ? Target.FromActor(m13CandidateTarget) : Target.Invalid;
			if (legal)
			{
				roster.RemoveAll(u => !target.IsValidFor(u.Actor)
					|| !u.Actor.TraitsImplementing<AttackBase>().Any(a => !a.IsTraitDisabled && a.HasAnyValidWeapons(target)));
				eligibility.RemoveAll(u => !target.IsValidFor(u.Actor)
					|| !u.Actor.TraitsImplementing<AttackBase>().Any(a => !a.IsTraitDisabled && a.HasAnyValidWeapons(target)));
			}
			value = eligibility.Sum(u => (long)UnitValue(u.Actor));
			AttackLiveness.Observe(World.WorldTick, M13StateOwner.m13State.EvidenceComplete && !frozenOnly, Player.WinState == WinState.Undefined,
				legal, eligibility.Count > 0, value, Info.SquadValue,
				botLimits?.Info.AttackLivenessMaxNoLaunchTicks ?? 0,
				(int)Math.Min(int.MaxValue, Math.Max(150L, 2L * Info.AttackForceInterval + 1)), AttackSoftRestraintCA.None,
				botLimits?.Info.AttackLivenessFirstWaveMaxTicks ?? 0);
			if (Player.WinState != WinState.Undefined || World.WorldTick <= M13StateOwner.m13State.BaseDangerUntilTick
				|| !M13LaunchPolicyCA.Urgent(true, roster.Count,
				Info.MaxIdleUnits, legal, AttackLiveness.Phase))
				return false;

			// A target can be visible yet not attackable by this roster. Keep capability,
			// path and lease checks hard; an unsupported draft creates no empty squad.
			var targetCell = m13CandidateTarget.OccupiesSpace != null ? m13CandidateTarget.Location
				: World.Map.CellContaining(m13CandidateTarget.CenterPosition);
			roster.RemoveAll(u => !AIUtils.PathExist(u.Actor, targetCell,
				m13CandidateTarget, BlockedByActor.Immovable));

			// TEAM-GATHER-01 (tl_route_all): with a team order open the liveness wave does not launch alone; its units stay in the pool and join the order
			// (CreateAttackForce, which the caller runs next when nothing was dispatched, forms their squad for it).
			if (TeamLeadRoutesLaunch())
				return false;

			// BLOB-LAUNCH-01 attack gate (USER 11-24: no attack below WAVE-MIN): the liveness wave holds below BlobLaunch01CA.MinUnits.
			if (BlobAttackGateHolds(roster.Count))
				return false;

			return M13LaunchPolicyCA.TryCommit(true, roster.Count, roster.Sum(u => (long)UnitValue(u.Actor)),
				Info.MaxIdleUnits, legal, AttackLiveness, () =>
				{
					var wave = RegisterNewSquad(bot, SquadCAType.Rush, m13CandidateTarget);
					LaunchSourceRecord(wave, "L13", "Rush", unitsHangingAroundTheBase.Count);
					wave.Units.AddRange(roster);
					foreach (var u in roster)
						unitsHangingAroundTheBase.Remove(u);
					LedgerClaim(ArmyDuty.AttackLiveness, nameof(TryM13UrgentAttack), "m13_urgent_wave", roster);
					DutyMapClaim(ArmyDuty.AttackLiveness, DutyHold.NoSeq, false, roster);
					wave.FuzzyStateMachine.ChangeState(wave, new GroundUnitsAttackMoveStateCA(), false);
					if (M13LaunchPolicyCA.TryMarkDispatchIntent(AttackLiveness, wave.M13WaveId))
					{
						m13IntentSquad = wave;
						wave.M13IntentTick = World.WorldTick;
						wave.M13IntentWave = wave.M13WaveId;
						AIUtils.BotDebug("M13_INTENT seat={0} wave={1} members={2} deadline={3} dispatch_causality=UNKNOWN",
							Player.InternalName, wave.M13WaveId, roster.Count, AttackLiveness.DeadlineTick);
					}

					SquadOrderDoor.Issue(bot, new Order("AttackMove", null, Target.FromCell(World, targetCell), false,
						groupedActors: roster.Select(u => u.Actor).ToArray()));
					foreach (var n in notifyIdleBaseUnits)
						n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);
				});
		}

		void ObserveOffensiveWaveActivity()
		{
			var tick = World.WorldTick;
			var retained = new HashSet<Actor>();
			var leases = BotUnitLeases.Of(Player);
			foreach (var squad in Squads.Where(s => s.M13WaveId > 0).ToArray())
			{
				if (!squad.IsValid)
				{
					// A dead wave can no longer prove progress; its observed flag is
					// banked in the clock. The intent's own reference still resolves.
					squad.M13WaveId = 0;
					squad.M13ObservedProgress = false;
					continue;
				}
				if (IsRetreatingForLiveness(squad))
					continue;
				var enemy = squad.Target.Actor;
				// No hidden position read: visibility precedes position or target matching.
				if (enemy == null || enemy.IsDead || !enemy.IsInWorld
					|| !enemy.CanBeViewedByPlayer(Player) || Player.RelationshipWith(enemy.Owner) != PlayerRelationship.Enemy)
					continue;

				if (DisguiseFools(enemy, Player.PlayerActor))
					continue;
				var members = 0;
				foreach (var unit in squad.Units)
				{
					var actor = unit.Actor;
					if (unitCannotBeOrdered(actor) || leases?.IsClaimedByOther(actor, LeaseOwner) == true
						|| !squad.Target.IsValidFor(actor))
						continue;
					retained.Add(actor);
					if (!livenessActivities.TryGetValue(actor, out var observation))
						livenessActivities.Add(actor, observation = new());
					if (observation.Observe(tick, actor.CurrentActivity, actor, actor.CenterPosition,
						true, actor.IsIdle, target => target.Type == TargetType.Actor
							? target.Actor == enemy && target.IsValidFor(actor)
							: target.Type == TargetType.Terrain
								&& World.Map.CellContaining(target.CenterPosition) == enemy.Location))
						members++;
				}
				if (AttackLiveness.ObserveOffensiveActivity(tick, squad.M13WaveId, members, true, members > 0, true,
					M13StateOwner.m13State.EvidenceComplete,
					out var progress))
				{
					squad.M13ObservedProgress = true;
					AIUtils.BotDebug("M13_PROGRESS seat={0} manager={1} tick={2} wave={3} offensive_members={4} observed_count={5} prior_eligible_since={6} prior_deadline={7} dispatch_causality=UNKNOWN",
						Player.InternalName, Array.IndexOf(Player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().ToArray(), this),
						progress.Tick, progress.WaveId, progress.OffensiveMembers, progress.ObservedCount,
						progress.PriorEligibleSinceTick, progress.PriorDeadlineTick);
				}
			}
			foreach (var stale in livenessActivities.Keys.Where(a => !retained.Contains(a)).ToArray())
				livenessActivities.Remove(stale);
		}

		public void SetAirStrikeTarget(Actor target)
		{
			airStrikeTarget = target;
		}

		public Actor PopAirStrikeTarget()
		{
			var target = airStrikeTarget;
			airStrikeTarget = null;
			return target;
		}

		// The smallest guerrilla squad with room, or a new one while fewer than MaxGuerrillaSquads exist; null when all are full.
		SquadCA OpenGuerrillaSquad(IBot bot)
		{
			// RL_launch_gate (row raid_launch_gate; switch ON only): after a held launch no Guerrilla squad forms or grows for the learned cooldown, so the
			// dissolved units are not re-formed and re-gated every tick; the caller's next branch takes the unit (the pool for a plain combat unit). Off: the
			// cooldown tick is never written and this is false before the switch is read.
			if (RaidLaunchGateCoolingDown)
				return null;

			var guerrillas = Squads.Where(s => s.Type == SquadCAType.Guerrilla && !s.PressureHeld).ToList();
			var openSquads = guerrillas.Where(s => s.Units.Count < Info.MaxGuerrillaSize);
			// HARASS-CAP-01 (tl_harass_min): fill the biggest open squad first so a raid reaches its minimum sooner (off = the smallest first, as before).
			var open = HarassMinOn ? openSquads.MaxByOrDefault(s => s.Units.Count) : openSquads.MinByOrDefault(s => s.Units.Count);
			if (HitAndRun02On)
				open = HitRaidFill(openSquads, open);

			if (open != null)
				return open;

			return guerrillas.Count < GuerrillaSquadCap(Info, World.WorldTick, utilityAxesProviders) ? RegisterNewSquad(bot, SquadCAType.Guerrilla) : null;
		}

		// 12.4a: one fire-support squad is enough - the role's members plus their tank
		// escorts trail the artillery squad and fight whatever threatens it.
		SquadCA OpenFireSupportSquad(IBot bot)
		{
			var open = Squads.FirstOrDefault(s => s.Type == SquadCAType.FireSupport && s.IsValid);
			return open ?? RegisterNewSquad(bot, SquadCAType.FireSupport);
		}

		/// <summary>The guerrilla squad cap at `tick`: MaxGuerrillaSquads, ramping linearly to MaxGuerrillaSquadsLate.</summary>
		public static int GuerrillaSquadCap(SquadManagerBotModuleCAInfo info, int tick)
		{
			var early = Math.Max(1, info.MaxGuerrillaSquads);
			if (info.MaxGuerrillaSquadsLate <= early || info.GuerrillaSquadRampTicks <= 0)
				return early;

			var t = Math.Min(1.0, (double)tick / info.GuerrillaSquadRampTicks);
			return early + (int)Math.Round((info.MaxGuerrillaSquadsLate - early) * t);
		}

		// UT-2: the time-ramped cap above scales by the Steamroller<->Guerrilla utility axis —
		// 100 (Guerrilla) x1.5, 50 x1.0, 0 (Steamroller) x0.5 — same lean shape as the attack
		// delay. UseUtilityAxes off or no provider: the yaml ramp unchanged.
		public static int GuerrillaSquadCap(SquadManagerBotModuleCAInfo info, int tick, IBotUtilityAxes[] providers)
		{
			var cap = GuerrillaSquadCap(info, tick);
			if (!info.UseUtilityAxes)
				return cap;

			var axis = providers?.FirstEnabledTraitOrDefault()?.UtilitySteamrollerGuerrilla ?? IBotUtilityAxes.Neutral;
			return (int)Math.Round(cap * (50 + axis) / 100.0);
		}

		// UT-1 (AI_DEEP_RESEARCH.md §5.1): the MinimumAttackForceDelay reset in percent of the
		// yaml value, piecewise-linear on the TurtleRush axis — 100 (Rush) -> 60, 50 -> 100,
		// 0 (Turtle) -> 150. Axis input is clamped to [0,100].
		public static int UtilityAttackDelayPercent(int turtleRushAxis)
		{
			var axis = Math.Clamp(turtleRushAxis, 0, 100);
			return axis >= 50 ? 100 - (axis - 50) * 40 / 50 : 150 - axis;
		}

		/// <summary>The MinimumAttackForceDelay reset: the plain yaml value unless UseUtilityAxes
		/// is on, in which case it scales by the first enabled provider's TurtleRush axis.</summary>
		public static int MinAttackDelayResetTicks(SquadManagerBotModuleCAInfo info, IBotUtilityAxes[] providers)
		{
			if (!info.UseUtilityAxes)
				return info.MinimumAttackForceDelay;

			var axis = providers?.FirstEnabledTraitOrDefault()?.UtilityTurtleRush ?? IBotUtilityAxes.Neutral;
			return info.MinimumAttackForceDelay * UtilityAttackDelayPercent(axis) / 100;
		}

		/// <summary>PL-2 (§12.14): while the guerrilla lead trails, the join chance rises toward 100,
		/// linear in the deficit (lean is (0,1] — the lead's multiplier). A configured 0 stays 0:
		/// personalities that never form guerrilla squads are not revived by the lean.</summary>
		public static int EffectiveJoinGuerrilla(int basePct, double lean) =>
			basePct <= 0 ? 0 : basePct + (int)Math.Round((1 - Math.Clamp(lean, 0.0, 1.0)) * (100 - basePct));

		// E1-d (FOG-PREDICT, PT1218 finding 2; Fable F1, R1, R2): the foe side is priced at the enemy strength AT THE PLACE of the visible foes (BotFightQuote.EnemyAt
		// through FightQuoteAt, at their centre: where the fight is). The scale is applied to the uncapped ratio (R1), so a large place strength still reads as a win.
		// The place can only hold more than the seen, so the ratio can only fall: a restraint. The reader has its own ablation.
		AblationLatch ablateEnemyEstimatePredict;

		internal bool EnemyEstimatePredictOn => Info.EnemyEstimatePredict && !ablateEnemyEstimatePredict.Off(Player, AblationIds.EnemyEstimatePredict);

		// The seen value (armed buildings in the static part, the rest in the mobile part) and the enemy strength at the centre of the seen foes.
		// False when no foe that can fight is in view.
		bool SeenAndPlace(SquadCA squad, IReadOnlyList<Actor> enemyList, out long seen, out long atPlace)
		{
			seen = 0;
			atPlace = 0;
			if (!squad.Units.Any())
				return false;

			long seenMobile = 0, seenStatic = 0, sumX = 0, sumY = 0, sumZ = 0;
			var count = 0;
			foreach (var e in enemyList)
			{
				if (!e.Info.HasTraitInfo<AttackBaseInfo>())
					continue;

				var value = e.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				if (SeenIsDefence(e))
					seenStatic += value;
				else
					seenMobile += value;

				var p = e.CenterPosition;
				sumX += p.X;
				sumY += p.Y;
				sumZ += p.Z;
				count++;
			}

			seen = seenMobile + seenStatic;
			if (seen <= 0)
				return false;

			var centre = new WPos((int)(sumX / count), (int)(sumY / count), (int)(sumZ / count));
			atPlace = FightQuoteAt(centre, seenMobile, seenStatic);
			return true;
		}

		internal double FogAdjustedRatio(double uncapped, double capped, SquadCA squad, IReadOnlyList<Actor> enemyList)
		{
			if (!SeenAndPlace(squad, enemyList, out var seen, out var atPlace) || atPlace <= seen)
				return capped;

			return Math.Min(BotCombatPredictor.MaxRatio, BotFightQuote.ScaleAtPlace(uncapped, seen, atPlace));
		}

#if CAMEO_DEV_LOGGING
		int enemyEstimateRowsSeen;
		int enemyEstimateRowsWritten;

		// E1-d (DEV only, never a decision input): one row in 64 predictor calls, at most 2000 a game. Written whether or not the reader is on.
		// N2: seat, seen, place, own value, the reader's own microseconds.
		void EnemyEstimatePredictRow(SquadCA squad, double uncapped, double capped, IReadOnlyList<Actor> enemyList)
		{
			if ((++enemyEstimateRowsSeen & 63) != 0 || enemyEstimateRowsWritten >= 2000)
				return;

			enemyEstimateRowsWritten++;
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			var scaled = FogAdjustedRatio(uncapped, capped, squad, enemyList);
			var us = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000000L / System.Diagnostics.Stopwatch.Frequency;
			SeenAndPlace(squad, enemyList, out var seen, out var atPlace);
			var own = squad.Units.Sum(u => u.Actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(World))
				Log.Write("debug", $"ESTIMATE-PREDICT tick={World.WorldTick} seat={Array.IndexOf(World.Players, Player)} seen={seen} place={atPlace} own={own} foes={enemyList.Count} ratio_visible={capped:F4} ratio_place={scaled:F4} us={us} on={(EnemyEstimatePredictOn ? 1 : 0)}");
		}
#endif

		// CP (AI_DEEP_RESEARCH.md §2.3): the square-law ratio of this squad against the enemies it can see that can fight.
		internal double PredictedRatio(SquadCA squad, IEnumerable<Actor> enemies)
		{
			var enemyList = enemies as IReadOnlyList<Actor> ?? enemies.ToList();
			CanaryObservedAll(enemyList, "predicted-ratio");

			var rules = World.Map.Rules;
			var eff = Info.UseEffectiveDamageModel;
			var own = squad.Units.Where(u => !unitCannotBeOrdered(u.Actor)).GroupBy(u => u.Actor.Info)
				.SelectMany(g => eff
					? g.Select(u => (BotUnitProfiles.Get(u.Actor, Player, true), 1))
					: new[] { (BotUnitProfiles.Get(rules, g.Key, false), g.Count()) })
				.ToList();
			var foes = enemyList.Where(e => e.Info.HasTraitInfo<AttackBaseInfo>()).GroupBy(e => e.Info)
				.SelectMany(g => eff
					? g.Select(e => (BotUnitProfiles.Get(e, Player, true), 1))
					: new[] { (BotUnitProfiles.Get(rules, g.Key, false), g.Count()) })
				.ToList();
			var uncapped = BotCombatPredictor.UncappedRatio(own, foes, eff);
			var ratio = Math.Min(BotCombatPredictor.MaxRatio, uncapped);
#if CAMEO_DEV_LOGGING
			EnemyEstimatePredictRow(squad, uncapped, ratio, enemyList);
#endif
			return EnemyEstimatePredictOn ? FogAdjustedRatio(uncapped, ratio, squad, enemyList) : ratio;
		}

		// This shared CA assembly cannot determine a lobby-public faction without
		// depending on Cameo policy. Passing an empty enemy scope keeps random and
		// unseen opponents at the own/family/global prior instead of reading their
		// private resolved Faction value. Cameo consumers use BotFactionView.
		string EnemyFaction(IEnumerable<Actor> enemies) => "";

		// TIER-01 D1: effective retreat = (tier value + in-match delta) x the learned multiplier / 100, clamped 0..100. Without a
		// provider or a row the multiplier is 1.00, so the three cases agree; the in-match delta now also applies under a row.
		int RetreatRatioPct(IEnumerable<Actor> enemies)
		{
			var basePct = RetreatBasePct(botLimits?.Info.RetreatRatioPct ?? Info.DefaultRetreatRatioPct, InMatchAdaptation?.RetreatRatioDeltaPct ?? 0);
			var provider = fightThresholds?.FirstEnabledTraitOrDefault();
			return Math.Clamp(provider == null ? basePct : provider.RetreatRatioPct(Player.Faction.InternalName, EnemyFaction(enemies), basePct), 0, 100);
		}

		/// <summary>TIER-01 D1 (user ruling: noob NEVER retreats): a tier value of 0 or less stays 0, so no in-match delta lifts
		/// it (and 0 x any learned multiplier is 0); any other tier value takes the delta.</summary>
		internal static int RetreatBasePct(int tierPct, int deltaPct) => tierPct <= 0 ? 0 : tierPct + deltaPct;

		int EngageMarginPct(IEnumerable<Actor> enemies)
		{
			var provider = fightThresholds?.FirstEnabledTraitOrDefault();
			return provider == null ? Info.EngageMarginPct : provider.EngageMarginPct(Player.Faction.InternalName, EnemyFaction(enemies), Info.EngageMarginPct);
		}

		internal bool PredictsLoss(SquadCA squad, IEnumerable<Actor> enemies)
		{
			var ratio = PredictedRatio(squad, enemies);
			var threshold = RetreatRatioPct(enemies);
#if CAMEO_DEV_LOGGING
			JoinRecorder?.Loss(squad, ratio, threshold);
			RushFleeGateNote(squad, ratio, threshold);
#endif
			return ratio * 100 < threshold;
		}

		internal bool PredictsWin(SquadCA squad, IEnumerable<Actor> enemies)
		{
			var provider = fightThresholds?.FirstEnabledTraitOrDefault();
			if (provider != null)
				return SquadDesireOrders.CanEngage(DesireRatioMilli(squad, enemies), RetreatRatioPct(enemies), EngageMarginPct(enemies));

			// Preserve the legacy floating point predictor and expression exactly for
			// switch-off order-stream compatibility. The armed learning path above is
			// integer-only and shares its thresholds with squad-desire.
			return PredictedRatio(squad, enemies) * 100 >= (double)RetreatRatioPct(enemies) * Info.EngageMarginPct / 100;
		}

		internal CPos DesireHome => initialBaseCenter;
		List<Actor> desireEnemies;
		int desireEnemiesTick = -1;

		internal List<Actor> DesireObservedEnemies()
		{
			if (desireEnemiesTick != World.WorldTick)
			{
				desireEnemiesTick = World.WorldTick;
				// Visibility is unconditional here, even with the classic manager's fog switch off.
				// BOT-WORLD-MODEL-01 step 4 (row team_visible_desire_scan): the team's one scan, narrowed by this bot's own overlay (actor-id order, as the OrderBy gave).
				var obs = ArmedTeamObservation(Info.UseTeamVisibleDesireScan, false);
				if (obs != null)
				{
					desireEnemies = new List<Actor>();
					foreach (var a in obs.VisibleEnemies)
						if (TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) && IsPreferredEnemyUnit(a) && obs.IsVisibleTo(a, Player))
							desireEnemies.Add(a);
#if CAMEO_DEV_LOGGING
					if (Info.VerifySharedEnemyScan)
						VerifyEnemyScan(desireEnemies, DesireEnemiesFresh(), "desire-team (known class: overlay as of the pass)");
#endif
				}
				else
					desireEnemies = DesireEnemiesFresh();

				CanaryObservedAll(desireEnemies, "squad-desire-visible-targets");
			}
			return desireEnemies;
		}

		List<Actor> DesireEnemiesFresh() => World.Actors.Where(a => a.IsInWorld && !a.IsDead
			&& a.CanBeViewedByPlayer(Player) && IsPreferredEnemyUnit(a))
			.OrderBy(a => a.ActorID).ToList();

		internal int DesireRatioMilli(SquadCA squad, IEnumerable<Actor> enemies)
		{
			var rules = World.Map.Rules;
			IntegerCombatPredictor.Unit Profile(Actor actor)
			{
				var profile = IntegerCombatPredictor.Profile(rules, actor.Info);
				return profile with { Hp = actor.TraitOrDefault<IHealth>()?.HP ?? profile.Hp };
			}
			var own = squad.Units.Where(u => !unitCannotBeOrdered(u.Actor))
				.Select(u => (Profile(u.Actor), 1)).ToArray();
			var foes = enemies.Where(a => a.CanBeViewedByPlayer(Player) && a.Info.HasTraitInfo<AttackBaseInfo>())
				.Select(a => (Profile(a), 1)).ToArray();
			CanaryObservedAll(enemies.Where(a => a.CanBeViewedByPlayer(Player)), "squad-desire-integer-ratio");
			return IntegerCombatPredictor.RatioMilli(own, foes);
		}

		internal bool DesireCanEngage(SquadCA squad, IEnumerable<Actor> enemies) =>
			SquadDesireOrders.CanEngage(DesireRatioMilli(squad, enemies), RetreatRatioPct(enemies), EngageMarginPct(enemies));

		// LEARN-P6 (SPEC §11): the scatter normaliser — a member this far from the squad centre
		// counts as fully scattered (ScatterMilli = mean member distance vs this, clamped to 1000).
		static readonly long ScatterReferenceLength = WDist.FromCells(16).Length;

		// LEARN-P6 (SPEC §11): the fog-honest fact pack the desire provider consumes each eval —
		// provider assemblies never read squad internals, so everything it needs is collected here.
		// SeenEnemyValue reuses the enemy list the caller already gathered; BaseEnemyValue reuses the
		// same observed-enemy scan around the base centre. All strengths are ValuedInfo cost sums.
		internal SquadDesireSignals SquadDesireSignalsFor(SquadCA squad, List<Actor> enemyUnits)
		{
			long enemyValue = 0;
			foreach (var e in enemyUnits)
				if (e.CanBeViewedByPlayer(Player))
					enemyValue += Math.Max(0, UnitValue(e));

			long baseValue = 0;
			foreach (var e in VisibleEnemiesNear(World.Map.CenterOfCell(initialBaseCenter), WDist.FromCells(Info.MaxBaseRadius)))
				baseValue += Math.Max(0, UnitValue(e));

			var count = 0;
			long ownValue = 0;
			long healthSum = 0;
			long scatterSum = 0;
			var centre = squad.CenterPosition;
			foreach (var u in squad.Units)
			{
				if (unitCannotBeOrdered(u.Actor))
					continue;

				count++;
				ownValue += Math.Max(0, UnitValue(u.Actor));
				var h = u.Actor.TraitOrDefault<IHealth>();
				healthSum += h == null || h.MaxHP <= 0 ? SquadDesireEval.Scale : (int)((long)h.HP * SquadDesireEval.Scale / h.MaxHP);
				scatterSum += Math.Min(ScatterReferenceLength, (u.Actor.CenterPosition - centre).Length);
			}

			var healthMilli = count > 0 ? (int)Math.Clamp(healthSum / count, 0, SquadDesireEval.Scale) : SquadDesireEval.Scale;
			var scatterMilli = count > 0
				? (int)Math.Min(SquadDesireEval.Scale, scatterSum / count * SquadDesireEval.Scale / ScatterReferenceLength)
				: 0;
			var ratioMilli = Math.Min(SquadDesireEval.MaxRatioMilli, DesireRatioMilli(squad, enemyUnits));

			return new SquadDesireSignals(
				(int)Math.Min(int.MaxValue, ownValue), (int)Math.Min(int.MaxValue, enemyValue),
				(int)Math.Min(int.MaxValue, baseValue), ratioMilli, healthMilli, scatterMilli,
				squad.IsTargetValid, squad.Type is SquadCAType.Guerrilla or SquadCAType.Harass, World.WorldTick);
		}

		// CN3: remembered DetectCloaked coverage, aggregated across the enabled
		// stealth-doctrine providers. Empty when `cn3_stealth_squads` arms no
		// provider or nothing was observed - "none seen", never "none exist".
		internal IEnumerable<BotKnownDetector> RememberedDetectors()
		{
			if (stealthDoctrines == null)
				yield break;

			foreach (var doctrine in stealthDoctrines)
				if (doctrine.IsTraitEnabled())
					foreach (var detector in doctrine.RememberedDetectors())
						yield return detector;
		}

		// CN3: dedicated stealth squads draft armed cloak-capable ground units -
		// an unarmed infiltrator kills nothing, naval and air units never reach
		// this branch anyway (they are claimed above), and a cloak that is not
		// enabled by default may never come online.
		public static bool IsStealthDraftable(bool hasCloakTrait, bool hasAttackTrait, bool isNaval, bool isAir)
			=> hasCloakTrait && hasAttackTrait && !isNaval && !isAir;

		void FindNewUnits(IBot bot)
		{
			var leases = BotUnitLeases.Of(Player);
			var newUnits = World.ActorsHavingTrait<IPositionable>()
				.Where(a => a.Owner == Player &&
					!DropReserved(a) &&
					!Info.ExcludeFromSquadsTypes.Contains(a.Info.Name) &&
					!activeUnits.Contains(a) && a.IsInWorld && !FireUnitsOwn(a) &&
					!BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner));

			// JoinGuerrilla gates creation too: 0 means this personality never forms
			// guerrilla squads, not "the first unit always joins". The size cap is
			// evaluated per actor — a single pass may add a whole production wave.
			// PL-2 (§12.14): a guerrilla personality trailing its map-control lead fills
			// raider squads faster — raiders crossing the map ARE incidental scouts, they
			// feed the same regions_fresh the lead measures. lean >= 1 keeps the roll exact.
			var joinGuerrilla = EffectiveJoinGuerrilla(Info.JoinGuerrilla,
				BotPersonalityLeads.Lean(leadProviders, "guerrilla"));
			var guerrillaRoll = joinGuerrilla > 0 && BotRng.For(Player, nameof(SquadManagerBotModuleCA)).Next(100) < joinGuerrilla;

			// INFANTRY-RUSH-01 (row ir_infantry_rush): ask the unit builder for the early infantry raid BEFORE any unit is admitted.
			InfantryRushDemand(bot);

			// PRESSURE-02 D0b (row pd_director): the early-pressure director (budget, registered plays); a no-op with no play registered.
			PressureDirectorScan(bot);

			foreach (var a in newUnits)
			{
				// RAID-LOG-01: a guerrilla-type unit that did not win the JoinGuerrilla roll (logging only; the roll is unchanged).
				if (DecisionLogOn && !guerrillaRoll && joinGuerrilla > 0 && IsGuerrillaRaider(a.Info))
					NoteRaidRefusal("guerrilla_roll_miss", -1, -1, -1);

				// 12.4a naval guard FIRST: an armed `naval` locomotor ships off to a Naval
				// squad before any other branch - a ship missing from NavalUnitsTypes
				// can never land in a guerrilla/ground squad or the idle pool. Unarmed
				// ships (wc2 oil tankers, transports) are not squad material: they fall
				// through to the armed-only idle gate below and stay unmanaged.
				if (IsNavalUnit(a) && a.Info.HasTraitInfo<AttackBaseInfo>())
				{
					var navalSquads = Squads.Where(s => s.Type == SquadCAType.Naval);
					var matchingNavalSquadFound = false;

					foreach (var navalSquad in navalSquads)
					{
						if (navalSquad.Units.Any(u => u.Actor.Info.Name == a.Info.Name))
						{
							navalSquad.Units.Add(new UnitWposWrapper(a));
							matchingNavalSquadFound = true;
							break;
						}
					}

					if (!matchingNavalSquadFound)
					{
						var newNavalSquad = RegisterNewSquad(bot, SquadCAType.Naval);
						LaunchSourceRecord(newNavalSquad, "L16", "Naval", newNavalSquad.Units.Count);
						newNavalSquad.Units.Add(new UnitWposWrapper(a));
					}
				}
				else if (IsAirUnit(a) && !(dropBuyer?.AirDropOn == true && dropBuyer.DropTypes.ContainsKey(a.Info.Name) && Info.SupportUnitTypes.Contains(a.Info.Name)))
				{
					// CA-5 (12.8): with the doctrine split on, fighter/gunship/bomber
					// members form role squads; unroled air keeps generic Air squads.
					// Bomber teams are capped (a full team becomes its own strike team);
					// role squads merge across actor types - the doctrine is the
					// formation, not the chassis - but a same-name squad is preferred.
					{
						var squadType = AirSquadTypeFor(a.Info.Name);
						var openSquads = Squads.Where(s => s.Type == squadType &&
							(squadType != SquadCAType.Bomber || s.Units.Count < Info.BomberSquadMaxSize)).ToList();

						var airSquad = openSquads.FirstOrDefault(s => s.Units.Any(u => u.Actor.Info.Name == a.Info.Name));
						if (airSquad == null && squadType != SquadCAType.Air)
							airSquad = openSquads.MinByOrDefault(s => s.Units.Count);

						if (airSquad != null)
						{
							airSquad.Units.Add(new UnitWposWrapper(a));
							airSquad.NewUnits.Add(a);
						}
						else
						{
							var newAirSquad = RegisterNewSquad(bot, squadType);
							LaunchSourceRecord(newAirSquad, "L16", squadType.ToString(), newAirSquad.Units.Count);
							newAirSquad.Units.Add(new UnitWposWrapper(a));
							newAirSquad.NewUnits.Add(a);
						}
					}
				}
				else if (stealthDoctrines?.FirstEnabledTraitOrDefault() != null
					&& IsStealthDraftable(a.Info.TraitInfos<CloakInfo>().Any(c => c.EnabledByDefault),
						a.Info.HasTraitInfo<AttackBaseInfo>(), IsNavalUnit(a), IsAirUnit(a)))
				{
					// CN3: cloak-capable armed ground forms a stealth squad - out of
					// guerrilla, so a stealth tank never raids half-decloaked. Same-type
					// squads are preferred (one chassis per ambush), then the smallest
					// squad with room.
					var stealthSquads = Squads.Where(s => s.Type == SquadCAType.Stealth && s.Units.Count < Info.StealthSquadMaxSize).ToList();
					var stealthSquad = stealthSquads.FirstOrDefault(s => s.Units.Any(u => u.Actor.Info.Name == a.Info.Name))
						?? stealthSquads.MinByOrDefault(s => s.Units.Count)
						?? RegisterNewSquad(bot, SquadCAType.Stealth);
					stealthSquad.Units.Add(new UnitWposWrapper(a));
					AIUtils.BotDebug("AI ({0}): Added {1} to squad {2}", Player.ClientIndex, a, stealthSquad.Type);
				}
				else if (Info.FireSupportTypes.Contains(a.Info.Name) && OpenFireSupportSquad(bot) is { } fsSquad)
				{
					// 12.4a: fire-support units form their own squads and never raid.
					fsSquad.Units.Add(new UnitWposWrapper(a));
					AIUtils.BotDebug("AI ({0}): Added {1} to squad {2}", Player.ClientIndex, a, fsSquad.Type);
				}
				else if (InfantryRushAdmit(bot, a) is { } rushSquad)
				{
					// INFANTRY-RUSH-01: the early infantry raid takes armed infantry while it forms (its own package, not the HarassCap share).
					rushSquad.Units.Add(new UnitWposWrapper(a));
					AIUtils.BotDebug("AI ({0}): Added {1} to squad {2} (infantry rush)", Player.ClientIndex, a, rushSquad.Type);
				}
				else if (IsRaiderPick(a.Info) && guerrillaRoll && HarassCapAllows(a, bot) && OpenGuerrillaSquad(bot) is { } guerrillaForce)
				{
					guerrillaForce.Units.Add(new UnitWposWrapper(a));
					AIUtils.BotDebug("AI ({0}): Added {1} to squad {2}", Player.ClientIndex, a, guerrillaForce.Type);
				}
				else if (Info.HarasserTypes.Contains(a.Info.Name) && HarassCapAllows(a, bot))
					AddToHarassSquad(bot, new UnitWposWrapper(a));
				else if (Info.SupportUnitTypes.Contains(a.Info.Name))
				{
					var supportSquad = Squads.FirstOrDefault(s => s.Type == SquadCAType.Support);
					if (supportSquad == null)
					{
						supportSquad = RegisterNewSquad(bot, SquadCAType.Support);
						AIUtils.BotDebug("AI ({0}): Created support squad {1}", Player.ClientIndex, supportSquad.Type);
					}

					supportSquad.Units.Add(new UnitWposWrapper(a));
				}
				else if (a.Info.HasTraitInfo<AttackBaseInfo>())
				{
					unitsHangingAroundTheBase.Add(new UnitWposWrapper(a));
					LedgerToPool(nameof(FindNewUnits), "new_unit", new[] { a });
					DutyMapToPool(a);
				}

				activeUnits.Add(a);
			}

			// Notifying here rather than inside the loop, should be fine and saves a bunch of notification calls
			foreach (var n in notifyIdleBaseUnits)
				n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);
		}

		void CreateAttackForce(IBot bot, bool aggForce = false)
		{
			bdlLaunchInputsCurrent = false;
			// TEAM-LEAD-01 (switch ON, team engaged): a follower forms a wave only for the leader's open order, the leader needs a real
			// contribution of its own. Both then measure the launch bars on the combined team pool and skip the per-bot mix/staging holds.
			var teamLaunch = false;
			if (TeamLeadHoldsLaunch(out teamLaunch))
			{
				NoteAttack("team_lead_hold");
				return;
			}

			// BLOB-LAUNCH-01 (USER 11-24, switch ON only): the team leader never forms a wave of its own outside an open team order; it attacks
			// by publishing the order and joining it, so the whole team moves as one blob (V02: the leader sent its own 1-6 units on the team bar).
			if (BlobLeaderHolds(teamLaunch))
			{
				NoteAttack("blob_leader_hold");
				return;
			}

			// Create an attack force when we have enough units around our base.
			// (don't bother leaving any behind for defense)
			var idleUnitsValue = 0;

			if (Info.SquadValue > 0)
			{
				foreach (var a in unitsHangingAroundTheBase)
				{
					if (!cachedUnitValues.TryGetValue(a.Actor.Info.Name, out var unitCost))
					{
						unitCost = a.Actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
						cachedUnitValues[a.Actor.Info.Name] = unitCost;
					}

					idleUnitsValue += unitCost;
				}
			}

			// DI-2 (12.16): the Director re-targets the launch bar every dispatch check —
			// Climax releases on a smaller pool, Relief holds for a rebuild. Scaling the
			// bar itself (not the stored desired force) lets a phase change mid-wait
			// take effect immediately; flag-off or no provider = scale 100, identical.
			var forceScale = 100;
			if (Info.UseDirectorPacing)
			{
				var director = Player.PlayerActor.TraitsImplementing<IBotDirector>().FirstOrDefault();
				if (director != null)
					forceScale = DirectorForceScalePercent(director.DirectorPhase, Info);
			}

			// TC-2 (12.17): an allied Director's Climax opens our launch window too —
			// team waves surge together. The min keeps a slacker own phase from
			// skipping a fleeting ally climax; a shredded pool can't launch anyway.
			if (Info.UseTeamSyncAttacks && TeamBlackboard.Collect(Player).AnyClimax)
				forceScale = TeamSyncForceScale(forceScale, true, Info.DirectorClimaxForceScalePercent);

			// Scale targets (DESIGN 19.10): an enabled provider's army value target replaces SquadValue and its fixed time
			// ramp (growth lives in the provider), and MaxIdleUnits scales by the same factor. The Director / team force
			// scale and ValueOnlyAttackLaunch apply on top, exactly as before. No provider: the yaml numbers.
			var desiredValue = desiredAttackForceValue;
			var maxIdleUnits = Info.MaxIdleUnits;
			if (Info.SquadValue > 0 && scaleTargetProviders.TryArmyValue(Info.SquadValue, out var armyTarget))
			{
				desiredValue = armyTarget;
				maxIdleUnits = M13LaunchPolicyCA.MaxIdleUnits(Info.AttackLivenessEnabled, Info.MaxIdleUnits,
					Info.SquadValue, armyTarget);
			}

			var requiredValue = ApplyForceScale(desiredValue, forceScale);
			if (Info.StalemateBreakerEnabled && Info.StalemateSteamrollerProfile)
			{
				requiredValue = StalemateBreakerPolicyCA.SteamrollerValueBar(true, requiredValue);
				maxIdleUnits = StalemateBreakerPolicyCA.SteamrollerOverflow(true, maxIdleUnits);
			}
			var requiredSize = ApplyForceScale(desiredAttackForceSize, forceScale);

			// STALEMATE-01 r5 (USER 11-24, big blob pushes): the late escalation shortens the attack delay only; it never lowers the launch bar.
			if (Info.AttackLivenessEnabled)
				requiredSize = AttackForceEvalCA.RequiredSize(requiredSize, botLimits?.Info.TempoMinWaveUnits ?? 0);

			// CA F2p2 (A5-2): ValueOnlyAttackLaunch drops the unit-count gate when a squad value threshold is configured; MaxIdleUnits still applies.
			// IMPL02-AGG-TEAM (A5): aggForce is true only from AggTeamTick (switch ON) - the pool above the reserve launches regardless of the ordinary bars.
			// TEAM-LEAD-01: the leader measures the whole team's pool; a follower with an open order contributes whatever it holds (>= TeamLeadJoinMinUnits).
			// TEAM-LEAD-02: the leader joins its own open order like a follower (the order, not the bars, decides then).
			var teamFollowerLaunch = teamLaunch && (!TeamLeadIsLeader || (TeamLeadCadenceOn && TeamLeadOpenOrder() != null));
			// CONSOLIDATE-02 Q4 (sq_launch_arbiter): past the hold the wave is part of the open team order (the order, not the per-bot bars, decides).
			if (ArmyLaunchArbiterOn && teamLaunch)
				teamFollowerLaunch = true;
			var (launchUnits, launchValue) = TeamLeadLaunchPool(unitsHangingAroundTheBase.Count, idleUnitsValue);
			bdlPool = launchUnits;
			bdlPoolValue = (int)System.Math.Min(int.MaxValue, launchValue);
			bdlRequiredValue = requiredValue;
			bdlRequiredSize = requiredSize;
			bdlMaxIdle = maxIdleUnits;
			bdlLaunchInputsCurrent = true;
			bdlLaunchInputsTick = World.WorldTick;
			if (aggForce || teamFollowerLaunch || AttackForceEvalCA.ShouldLaunch(launchUnits, maxIdleUnits,
					(int)System.Math.Min(int.MaxValue, launchValue), requiredValue, requiredSize, Info.ValueOnlyAttackLaunch, Info.SquadValue))
			{
				// WAVE-MIN-01 (switch ON only): moving out to attack needs the tier's unit count AND summed cost; below it the wave stays at
				// home and the pool keeps growing. Defence, DEFEND-ALLY, retaliation, scouts and drops never come through here.
				// TEAM-LEAD-01: the leader's tier gate measures the combined team blob; a follower's wave is part of the leader's order.
				if (!teamFollowerLaunch && WaveBelowMinimum())
				{
					NoteAttack("wave_below_minimum");
					return;
				}

				// ARMY-MIX-01 (switch ON only): a ready wave waits, bounded by WaveMixWaitTicks, until the pool holds min(3, available) roles;
				// the unit builder picks the missing role meanwhile. Same exemptions as WAVE-MIN-01 (only moving out to attack comes here).
				if (!teamLaunch && WaveMixHolds())
				{
					NoteAttack("wave_mix_hold");
					return;
				}

				// 12.5: squads form to the same mix production builds - an assault
				// missing a required role stages until the pool covers it, bounded
				// by StageCompositionTicks, instead of trickling out under-strength.
				if (!teamLaunch && !StagedCompositionReady())
				{
					if (stageSinceTick < 0)
						stageSinceTick = World.WorldTick;
					else if (World.WorldTick - stageSinceTick < Info.StageCompositionTicks)
					{
						NoteAttack("stage_composition_hold");
						return;
					}
				}

				stageSinceTick = -1;
				var waveLaunchSummary = WaveLaunchSummary();
				BotMission mission = null;
				Actor missionTarget = null;
				FrozenActor missionFrozenTarget = null;
				if (Info.UseMissions && missionProviders?.Length > 0)
				{
					// A Defend whose hold window already lapsed this cycle is excluded at
					// selection time so it can't shadow a Raid sitting behind it in the
					// published order (Defend has RequiredValue 0 and would always win).
					mission = SelectMission();
					while (mission?.Type == BotMissionType.Defend)
					{
						if (heldDefendMission == null)
						{
							heldDefendMission = mission;
							defendMissionHeldSince = World.WorldTick;
						}
						else
						{
							// A different region re-published as Defend must not inherit the
							// previous region's elapsed hold (it could exhaust instantly).
							if (heldDefendMission.RegionIndex != mission.RegionIndex)
								defendMissionHeldSince = World.WorldTick;
							heldDefendMission = mission;
						}

						var heldTicks = World.WorldTick - defendMissionHeldSince;
						// TEAM-LEAD-02: a wave formed for the team's open order is not held for a Defend card (the card is released like a lapsed hold).
						if (!(teamFollowerLaunch && TeamLeadCadenceOn) && AttackForceEvalCA.DefendHoldActive(heldTicks, Info.MissionDefendHoldTicks))
						{
							AIUtils.BotDebug("AI ({0}): holding {1} idle units for Defend mission in region {2} ({3}/{4} ticks)",
								Player.ClientIndex, unitsHangingAroundTheBase.Count, mission.RegionIndex, heldTicks, Info.MissionDefendHoldTicks);
							NoteAttack("defend_mission_hold");
							return;
						}

						AIUtils.BotDebug("AI ({0}): releasing Defend mission in region {1} after {2} ticks",
							Player.ClientIndex, mission.RegionIndex, heldTicks);
						defendMissionExhaustedRegions.Add(mission.RegionIndex);
						heldDefendMission = null;
						defendMissionHeldSince = -1;
						mission = SelectMission();
					}

					// TC-2f (§12.27): nothing affordable won — a Raid card may still
					// ride this wave at the overcommit cap. It lands above the
					// Defend-clear below on purpose: a steered Raid IS a non-Defend
					// commit, so it releases the hold machinery like any won card.
					mission ??= SelectRaidForSteering();

					// Null is "no mission published this tick", not "a non-Defend won" —
					// clearing here would re-arm an exhausted region between publishes.
					if (mission != null && mission.Type != BotMissionType.Defend)
					{
						heldDefendMission = null;
						defendMissionHeldSince = -1;
						defendMissionExhaustedRegions.Clear();
					}

					if (mission?.Type == BotMissionType.Raid)
					{
						missionTarget = FindClosestEnemy(mission.Location, idleUnitsValue, mission.TargetPlayer);
						if (missionTarget == null && FoggedScans)
							missionFrozenTarget = FindFrozenEnemyTarget(
								World.Map.CenterOfCell(mission.Location), idleUnitsValue, null, mission.TargetPlayer);
					}
				}

				BotMission SelectMission()
				{
					return BestAffordableMission(missionProviders, idleUnitsValue,
						m => m.Type == BotMissionType.Defend
							&& defendMissionExhaustedRegions.Contains(m.RegionIndex));
				}

				// TC-2f (§12.27): the cap is the larger of the overcommit ratio and
				// the flat floor; long math, a deep pool x the percent passes int.
				BotMission SelectRaidForSteering()
				{
					if (!Info.UseRaidMissionSteering)
						return null;

					var cap = AttackForceEvalCA.RaidSteerCap(idleUnitsValue,
						Info.RaidMissionSteerOvercommitPercent, Info.RaidMissionSteerMinValue);
					return BestRaidForSteering(missionProviders, cap);
				}

				// INC-N combat veto (§12.31): a provider can hold the wave when the remembered wall at the
				// mission target provably out-trades the drafted force — the pool stays idle and the next
				// interval re-evaluates. No provider or no mission target = today's path, bit-identical.
				var vetoCell = missionTarget != null
					? (missionTarget.OccupiesSpace != null ? missionTarget.Location : World.Map.CellContaining(missionTarget.CenterPosition))
					: missionFrozenTarget != null ? World.Map.CellContaining(missionFrozenTarget.CenterPosition) : (CPos?)null;
				if (vetoCell is CPos cell)
				{
					var draft = unitsHangingAroundTheBase
						.Where(u => !IsArtilleryUnit(u.Actor) && !Info.FireSupportTypes.Contains(u.Actor.Info.Name)
							&& u.Actor.Info.HasTraitInfo<AttackBaseInfo>())
						.Select(u => u.Actor).ToList();
					if (VetoLaunch(draft, cell, out _))
					{
						AIUtils.BotDebug("AI ({0}): combat veto held the attack wave (predicted loss at {1})", Player.ClientIndex, cell);
						NoteAttack("combat_veto");
						return;
					}
				}

				// IMPL02-AGG-TEAM (A5): the reserve stays home; put back after the wave is formed.
				var aggKeep = aggForce ? AggTeamTakeReserve() : Info.AggTeamEnabled ? AggTeamTakeDetached() : null;

				// ARMY-ONE-ISSUER-01 B1 (sq_rank_enforce, Fable F1): the wave's pool take is judged like every other pool site. A guard-lent unit joins only the wave of its own
				// live order; a lend of an order that closed earlier in this tick (AggTeamTick runs after TeamLeadTick) stays in the pool for the next sweep. Put back below.
				// M2-e E2: the pool take reads the pool as the heartbeat leaves it; with the pool lease on, a unit another module claimed since is dropped first.
				if (IdlePoolOn(BotUnitLeases.Of(Player)))
					PoolReap(BotUnitLeases.Of(Player));
				var dutyKeep = DutyWaveKeep(TeamLeadOpenOrder());
				var attackForce = RegisterNewSquad(bot, SquadCAType.Rush);
				WaveMixLaunched();
				LaunchSourceRecord(attackForce, aggForce ? "L06" : teamFollowerLaunch ? "L07" : "L01", "Rush", unitsHangingAroundTheBase.Count);
				NoteAttack(aggForce ? "launch_agg_team" : teamFollowerLaunch ? "launch_team_order" : "launch");

				// 6f: long-range units peel off into an artillery squad that trails
				// the assault and bombards its target, instead of charging with it.
				// 12.4a: fire-support members never raid either - they route to the
				// screen squad (release/load paths can leave them in the pool).
				var artilleryUnits = unitsHangingAroundTheBase.Where(u => IsArtilleryUnit(u.Actor)).ToList();
				var fireSupportUnits = unitsHangingAroundTheBase.Where(u => !IsArtilleryUnit(u.Actor)
					&& Info.FireSupportTypes.Contains(u.Actor.Info.Name)).ToList();
				var assaultUnits = unitsHangingAroundTheBase.Where(u => !IsArtilleryUnit(u.Actor)
					&& !Info.FireSupportTypes.Contains(u.Actor.Info.Name)
					&& u.Actor.Info.HasTraitInfo<AttackBaseInfo>()).ToList();
				attackForce.Units.AddRange(assaultUnits);
				if (Info.EnsureAntiAirEscort)
					RequestAntiAirCoverage(bot, attackForce);
				if (Info.EnsureArtillerySiege)
					RequestSiegeArtillery(bot, attackForce, artilleryUnits);
				if (missionTarget != null)
					attackForce.Target = Target.FromActor(missionTarget);
				else if (missionFrozenTarget != null)
					attackForce.Target = Target.FromFrozenActor(missionFrozenTarget);

				if (artilleryUnits.Count > 0)
				{
					var artillerySquad = RegisterNewSquad(bot, SquadCAType.Artillery);
					artillerySquad.Units.AddRange(artilleryUnits);
					artillerySquad.Parent = attackForce.IsValid ? attackForce : null;
					AIUtils.BotDebug("AI ({0}): Added {1} units to squad {2} (escorts {3})", Player.ClientIndex, artilleryUnits.Count, artillerySquad.Type, artillerySquad.Parent);
				}

				// Orphaned artillery squads (e.g. after a load) re-attach to the new assault.
				// CONSOLIDATE-02 Q2 (sq_roles): under the squad pipeline they take the seat's main squad, never just the newest one.
				foreach (var squad in Squads.Where(s => s.Type == SquadCAType.Artillery && (s.Parent == null || !s.Parent.IsValid)))
					squad.Parent = ArmyAttachParent(attackForce) ?? squad.Parent;

				// 12.4a: the fire-support squad protects the artillery - it trails the
				// artillery squad and pulls a frontline escort of FireSupportEscortPerArtillery
				// tanks per artillery unit out of the assault.
				var fsSquad = Squads.FirstOrDefault(s => s.Type == SquadCAType.FireSupport && s.IsValid);

				// ARTY-01 (switch ON only): the artillery is always escorted, also when the faction has no FireSupportTypes - the escort is
				// cut from the assault below (a third of it at most, FireSupportEscortPerArtillery per artillery unit).
				var artyEscortFromAssault = ArtyMicroActive && fsSquad == null && artilleryUnits.Count > 0
					&& AttackForceEvalCA.EscortsNeeded(artilleryUnits.Count, attackForce.Units.Count, Info.FireSupportEscortPerArtillery) > 0;
				if ((fireSupportUnits.Count > 0 || artyEscortFromAssault) && fsSquad == null)
					fsSquad = RegisterNewSquad(bot, SquadCAType.FireSupport);
				if (fsSquad != null)
				{
					foreach (var u in fireSupportUnits)
						fsSquad.Units.Add(u);

					var artilleryParent = Squads.Where(s => s.Type == SquadCAType.Artillery && s.IsValid)
						.MaxByOrDefault(s => s.Units.Count);
					if (artilleryParent != null)
					{
						fsSquad.Parent = artilleryParent;
						// Ground vehicles that can hit ground, at most a third of the
						// assault: the screen must win the flanker fight without
						// stripping the raid itself (12.4a review item).
						var escortsNeeded = AttackForceEvalCA.EscortsNeeded(
							artilleryParent.Units.Count, attackForce.Units.Count, Info.FireSupportEscortPerArtillery);
						foreach (var escort in attackForce.Units
							.Where(u => !Info.FireSupportTypes.Contains(u.Actor.Info.Name) && CanEscortArtillery(u.Actor))
							.OrderByDescending(u => UnitValue(u.Actor))
							.Take(escortsNeeded)
							.ToList())
						{
							// S3: remove-then-add between two squads is one membership move (the lease is kept).
							using (SquadLeaseDoor<Actor>.Move(squadLeaseDoor))
							{
								attackForce.Units.Remove(escort);
								fsSquad.Units.Add(escort);
							}
						}
					}
					else if (fsSquad.Parent == null || !fsSquad.Parent.IsValid)
						fsSquad.Parent = attackForce.IsValid ? attackForce : null;
				}

				// 6f: support squads trail the newest assault, healing/repairing in its wake.
				foreach (var squad in Squads.Where(s => s.Type == SquadCAType.Support && (s.Parent == null || !s.Parent.IsValid)))
					squad.Parent = ArmyAttachParent(attackForce) ?? squad.Parent;

				AIUtils.BotDebug("AI ({0}): Added {1} units to squad {2}", Player.ClientIndex, attackForce.Units.Count, attackForce.Type);
				if (waveLaunchSummary != null)
					DiagnosticSquadEvent(attackForce, "wave_launch", waveLaunchSummary);
				if (Info.UseSquadPoolFixes)
				{
					var dispatchedIds = artilleryUnits.Concat(fireSupportUnits).Concat(assaultUnits)
						.Select(u => u.Actor.ActorID);
					var retained = SquadPoolFixesEvalCA.RetainUnassigned(unitsHangingAroundTheBase,
						dispatchedIds, u => u.Actor.ActorID);
					unitsHangingAroundTheBase.Clear();
					unitsHangingAroundTheBase.AddRange(retained);
				}
				else
					unitsHangingAroundTheBase.Clear();
				LedgerClaim(WaveDuty(TeamLeadOpenOrder()), nameof(CreateAttackForce),
					aggForce ? "agg_launch" : teamFollowerLaunch ? "team_follower_wave" : "wave_launch", artilleryUnits.Concat(fireSupportUnits).Concat(assaultUnits));

				// B1 (sq_rank_enforce): the wave holds what it took (the refused lends were set aside above by DutyWaveKeep).
				if (SqRankEnforceOn)
				{
					var waveOrder = TeamLeadOpenOrder();
					var waveDuty = WaveDuty(waveOrder);
					var waveSeq = waveOrder?.Seq ?? DutyHold.NoSeq;
					DutyMapClaim(waveDuty, waveSeq, false, artilleryUnits);
					DutyMapClaim(waveDuty, waveSeq, false, fireSupportUnits);
					DutyMapClaim(waveDuty, waveSeq, false, assaultUnits);
				}
				if (aggKeep != null)
					unitsHangingAroundTheBase.AddRange(aggKeep);
				if (dutyKeep != null)
					unitsHangingAroundTheBase.AddRange(dutyKeep);
				if (aggForce)
				{
					AggLaunches++;
					DiagnosticSquadEvent(attackForce, "agg_launch", reason: AggTeamPushActive(World.WorldTick) ? "push" : "excess");
				}

				// TEAM-GATHER-02 (tl_join_at_form): a wave squad formed while a team order is open joins it now, before ally defence (or anything else) can take it.
				if (TeamLeadJoinAtFormOn && attackForce.IsValid && TeamLeadOpenOrder() != null)
					TeamLeadPrepare(attackForce);

				foreach (var n in notifyIdleBaseUnits)
					n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);

				SetNextDesiredAttackForce();
				if (mission?.Type == BotMissionType.Raid && (missionTarget != null || missionFrozenTarget != null))
				{
					LastMissionAssignment = new BotMissionAssignment
					{
						Type = mission.Type,
						RegionIndex = mission.RegionIndex,
						Frozen = missionFrozenTarget != null
					};
					MissionTaken(mission, attackForce);
				}
				else
				{
					// No provider card rode this wave — the squad still committed against
					// an enemy the bot can name: the card it couldn't afford, else the
					// coalition/provider steering target. secure:<player> is the shared
					// push event the coordination report's grammar was designed for;
					// unarmed games have no main target and emit nothing.
					var pushTarget = mission?.TargetPlayer ?? EffectiveMainTarget();
					if (pushTarget != null && pushTarget != Player && attackForce.IsValid)
						CommitSecurePush(pushTarget, attackForce.Units.Count);
				}
				heldDefendMission = null;
				defendMissionHeldSince = -1;
			}
			else
				NoteAttack("below_launch_bar");
		}

		// 12.5: the staged assault must cover every StageRequiredRoles entry with
		// at least one pool member (any of the unit's roles count). Disabled when
		// unconfigured or when the faction's role map is unavailable.
		bool StagedCompositionReady()
		{
			if (Info.StageCompositionTicks <= 0 || Info.StageRequiredRoles.Count == 0)
				return true;

			var roles = UnitRoles;
			if (roles == null)
				return true;

			var needed = new HashSet<string>(Info.StageRequiredRoles);
			foreach (var u in unitsHangingAroundTheBase)
			{
				if (!roles.ActorRoles.TryGetValue(u.Actor.Info.Name, out var actorRoles))
					continue;

				needed.ExceptWith(actorRoles);
				if (needed.Count == 0)
					return true;
			}

			return false;
		}

		void SetNextDesiredAttackForce()
		{
			desiredAttackForceSize = Info.SquadSize + BotRng.For(Player, nameof(SquadManagerBotModuleCA)).Next(Info.SquadSizeRandomBonus);
			desiredAttackForceValue = 0;

			if (Info.SquadValue > 0)
			{
				if (Info.SquadValueMaxEarlyBonus == 0 &&
					Info.SquadValueMinLateBonus == 0 &&
					Info.SquadValueMaxLateBonus == 0)
					desiredAttackForceValue = Info.SquadValue + BotRng.For(Player, nameof(SquadManagerBotModuleCA)).Next(Info.SquadValueRandomBonus);
				else
				{
					desiredAttackForceValue = Info.SquadValue;
					// Add a random bonus between a min and max that scale over the first 20 minutes.
					// Min scales from 0 to SquadValueMinLateBonus; max scales from SquadValueMaxEarlyBonus to SquadValueMaxLateBonus.
					var t = Math.Min(1f, World.WorldTick / SquadValueRampDurationTicks);
					var minBonus = (int)(Info.SquadValueMinLateBonus * t);
					var maxBonus = (int)(Info.SquadValueMaxEarlyBonus + (Info.SquadValueMaxLateBonus - Info.SquadValueMaxEarlyBonus) * t);

					if (maxBonus <= minBonus)
						desiredAttackForceValue += minBonus;
					else
						desiredAttackForceValue += BotRng.For(Player, nameof(SquadManagerBotModuleCA)).Next(minBonus, maxBonus);
				}
			}
		}

		// DI-2 (12.16): the Director's wave phase scales the assault launch bar — this
		// is the wave's release valve. BuildUp is also what a disabled or absent
		// provider reports, so 100 keeps it neutral by default. Static for tests.
		public static int DirectorForceScalePercent(DirectorPhase phase, SquadManagerBotModuleCAInfo info)
		{
			return phase switch
			{
				DirectorPhase.Pressure => info.DirectorPressureForceScalePercent,
				DirectorPhase.Climax => info.DirectorClimaxForceScalePercent,
				DirectorPhase.Relief => info.DirectorReliefForceScalePercent,
				_ => info.DirectorBuildUpForceScalePercent,
			};
		}

		// TC-2 (12.17): the effective launch-bar scale after an ally's wave is folded in —
		// an allied Climax caps the scale at our own climax scale; no climax = unchanged.
		public static int TeamSyncForceScale(int ownPhaseScale, bool allyClimax, int climaxScale) =>
			allyClimax ? Math.Min(ownPhaseScale, climaxScale) : ownPhaseScale;

		// Zero stays zero: a SquadValue 0 bar trivially passes and must keep passing.
		public static int ApplyForceScale(int threshold, int scalePercent)
		{
			var scaled = (int)((long)threshold * scalePercent / 100);
			return threshold > 0 ? Math.Max(1, scaled) : scaled;
		}

		void ProtectOwn(Actor attacker)
		{
			protectOwnFrom = null;
			protectOwnTicks = Info.ProtectInterval;

			// Fogged scans only chase an attacker the bot can actually see; an
			// unseen attacker still updates the defence center above, and the
			// protection squad's own radius scan picks up anything it can see.
			// S6-4 (row fog_defence_centre): with the row on the protection squad chases the attacker only while it is visible (the same DefenceCentreCA test), whatever FoggedScans says.
			var protectTarget = FogDefenceCentreOn
				? (DefenceCentreCA.AttackerSeen(attacker, Player) ? attacker : null)
				: FoggedScans && !IsNotHiddenUnit(attacker) ? null : attacker;

			var protectSq = GetSquadOfType(SquadCAType.Protection);
			if (protectSq == null)
				protectSq = RegisterNewSquad(bot, SquadCAType.Protection, protectTarget);

			// CONSOLIDATE-02 Q3 (sq_defend_arbiter): the draft is sized by the arbiter (P0/P1) instead of the whole pool (X7).
			var victim = protectOwnVictim;
			protectOwnVictim = null;
			FarGuardNoteTask(protectSq, victim);
			NoteGuardReleaseHit(protectSq, victim, replace: true);
			if (ProtectLeashOn)
				protectSq.ProtectAnchor = ProtectAnchorCell(victim, attacker);

			// PROTECT-LEASH-01: a threatened own field (a harvester raise) counts as core, so the home cap does not pull the squad off the field it was raised for.
			protectSq.ProtectAnchorIsField = ProtectLeashOn && ProtectAnchorIsFieldRaise(victim);

			if (DefendArbiterOn)
				ArbiterProtectOwn(attacker, protectTarget, victim, protectSq);
			else if (!protectSq.IsValid)
			{
				// Draft from the idle pool only. activeUnits contains both squad members
				// and hanging units, so a world scan would draft units already assigned
				// to Rush/Guerrilla/etc. — dual membership and competing orders. The lease
				// check inside IsDefenderDraftable is what this path needs that the pool
				// sweep can't guarantee: RespondToAttack reaches here between reconciles.
				var leases = BotUnitLeases.Of(Player);
				var draftable = unitsHangingAroundTheBase
					.Where(u => IsDefenderDraftable(u, leases))
					.ToList();

				// CA-2 (§12.6): keep a reserve when the response would strip the idle pool —
				// FransGroundDefendForcePreservationGuard's shape ported to the draft site.
				// The donor's short-ETA emergency maps to an attacker already inside the
				// base radius: near threats get the full pool.
				var emergency = attacker == null ||
					(long)(attacker.Location - initialBaseCenter).LengthSquared <=
						(long)Info.MaxBaseRadius * Info.MaxBaseRadius;
				var toDraft = DefendDraftLimit(draftable.Count, emergency, Info, utilityAxesProviders);

				for (var i = 0; i < toDraft; i++)
				{
					var u = draftable[i];
					protectSq.Units.Add(u);
					unitsHangingAroundTheBase.Remove(u);
					LedgerClaim(ArmyDuty.OwnBaseDefend, nameof(ProtectOwn), "own_attacked_pool", new[] { u });
					DutyMapClaim(ArmyDuty.OwnBaseDefend, DutyHold.NoSeq, false, u);
				}
			}

			if (protectSq.IsValid && !protectSq.IsTargetValid)
			{
				// CONSOLIDATE-02 Q6 (sq_target_pick): the nearest armed attacker seen around the victim, else the one that reported the hit if it is seen (row off: the reporter).
				var defenceTarget = ArmyTargetPickOn
					? PickDefenceTarget(protectTarget, victim != null && victim.IsInWorld ? victim.CenterPosition : attacker != null ? attacker.CenterPosition : World.Map.CenterOfCell(initialBaseCenter))
					: protectTarget;
				if (defenceTarget != null)
					protectSq.TargetActor = defenceTarget;
			}

			// LC5: reachable from INotifyDamage between reconcile passes — claim the draft now,
			// not at the next heartbeat, so nobody leases a fresh defender out from under the
			// squad.
			ReconcileSquadLeases();
		}

		// CA-2: how much of the draftable idle pool a protect-squad refill may take.
		// Full commit when the flag is off, the pool is too small to split, or the
		// attacker is already inside the base (emergency — the donor's short-ETA case).
		// UT-3: when UseUtilityDefendReserve is also on, the TurtleRush axis scales the
		// reserve — turtles dig in deeper, rushers strip the pool for the wave. A missing
		// or disabled provider reads neutral = the plain CA-2 reserve.
		public static int DefendDraftLimit(int draftableCount, bool emergency, SquadManagerBotModuleCAInfo info, IBotUtilityAxes[] providers = null)
		{
			if (!info.UseDefendPreservation || emergency || draftableCount < info.DefendPreservationTriggerUnits)
				return draftableCount;
			var reservePercent = info.DefendPreservationReservePercent;
			if (info.UseUtilityDefendReserve)
			{
				var axis = providers?.FirstEnabledTraitOrDefault()?.UtilityTurtleRush ?? IBotUtilityAxes.Neutral;
				reservePercent = reservePercent *
					DefendReserveAxisPercent(axis, info.DefendReserveTurtleFactorPercent, info.DefendReserveRushFactorPercent) / 100;
			}

			var reserve = Math.Max(info.DefendPreservationMinReserveUnits,
				(int)((long)draftableCount * reservePercent / 100));
			return Math.Max(0, draftableCount - reserve);
		}

		/// <summary>Reserve scale in percent: 100 at neutral, the turtle factor at axis 0, the rush
		/// factor at axis 100, interpolated linearly between the poles.</summary>
		public static int DefendReserveAxisPercent(int turtleRushAxis, int turtleFactor, int rushFactor)
		{
			var axis = Math.Max(0, Math.Min(100, turtleRushAxis));
			return axis >= 50
				? 100 + (axis - 50) * (rushFactor - 100) / 50
				: 100 - (50 - axis) * (100 - turtleFactor) / 50;
		}

		void IBotPositionsUpdated.UpdatedBaseCenter(CPos newLocation)
		{
			initialBaseCenter = newLocation;
		}

		void IBotPositionsUpdated.UpdatedDefenseCenter(CPos newLocation) { }

		AblationLatch ablateFogDefenceCentre; // ABLATE-01 hook fog_defence_centre
		bool FogDefenceCentreOn => Info.FogHonestDefenceCentre && !ablateFogDefenceCentre.Off(Player, AblationIds.FogDefenceCentre);

		void IBotRespondToAttack.RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			RespondToAssetAttack(self, e);
			NoteTerrainHurt(self, e);
			AttackNetNoteHit(self, e);

			// REPAIR-USE-01: a hit releases every unit the repair queue holds, harvesters too and with squad fire off as well.
			// A repair is a negative damage event and is not a hit; nor is terrain, own or allied damage. A unit whose health falls still leaves (RepairDispatch.Judge).
			if (e.Damage is { Value: > 0 } && FireEnemyHit(e)
				&& BotUnitLeases.Of(Player)?.LeaseOf(self) is { Purpose: BotLeasePurpose.Repair })
				NoteFireRepairHit(self);

			if (SquadFireOn && !FirePriorityAsset(self))
				RecordFireHit(self, e);
		}

		void RespondToAssetAttack(Actor self, AttackInfo e)
		{
			if (Info.AttackLivenessEnabled && self.Owner == Player && self.OccupiesSpace != null && e.Attacker != null
				&& Player.RelationshipWith(e.Attacker.Owner) == PlayerRelationship.Enemy && e.Damage.Value > 0
				&& !DisguiseFools(e.Attacker, self)
				&& (self.Location - initialBaseCenter).LengthSquared <= (long)Info.MaxBaseRadius * Info.MaxBaseRadius)
				M13StateOwner.m13State.NoteBaseDamage(World.WorldTick, Math.Max(1, Info.ProtectInterval));
			if (!IsPreferredEnemyUnit(e.Attacker))
				return;

			// GUARD-FAR-ASSET-01: a garrisoned civilian house never calls the pool, the guard or the team alarm.
			if (AttackNetNoCall(self))
				return;

			// Protected priority assets, MCVs, harvesters and buildings
			// TODO: Use *CommonNames, instead of hard-coding trait(info)s.
			if (FirePriorityAsset(self))
			{
				// S6-4 (row fog_defence_centre): the damaged actor's position unless the attacker is visible now; off = the attacker's position.
				if (DefenceCentreCA.CentreFor(FogDefenceCentreOn, self, e.Attacker, Player) is { } centre)
					foreach (var n in notifyPositionsUpdated)
						n.UpdatedDefenseCenter(centre);

				defendBuildingHit = self.Owner == Player && e.Damage is { Value: > 0 } && self.Info.HasTraitInfo<BuildingInfo>();
				protectOwnVictim = self;
				ProtectOwn(e.Attacker);

				// V07 tl_defend_team: the victim's own side raises the team alarm even when none of its idle units stands near (throttled; free with the switch off).
				TeamDefendRaiseOwn(self);
			}
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			if (IsTraitDisabled)
			{
				// BOTPASSIVE (switch ON only): the breaker state owner persists its seat state even while disabled.
				if (!Info.StalemateBreakerEnabled)
					return null;
				var breakerOnly = new List<MiniYamlNode>();
				StalemateSave(breakerOnly);
				return breakerOnly.Count > 0 ? breakerOnly : null;
			}

			var data = new List<MiniYamlNode>()
			{
				new("Squads", "", Squads.ConvertAll(s => new MiniYamlNode("Squad", s.Serialize()))),
				new("InitialBaseCenter", FieldSaver.FormatValue(initialBaseCenter)),
				new("UnitsHangingAroundTheBase", FieldSaver.FormatValue(unitsHangingAroundTheBase
					.Where(u => !unitCannotBeOrdered(u.Actor))
					.Select(u => u.Actor.ActorID)
					.ToArray())),
				new("ActiveUnits", FieldSaver.FormatValue(activeUnits
					.Where(a => !unitCannotBeOrdered(a))
					.Select(a => a.ActorID)
					.ToArray())),
				new("RushTicks", FieldSaver.FormatValue(rushTicks)),
				new("TimerFormat", FieldSaver.FormatValue(BotPeriod.TimerFormatVersion)),
				new("AssignRolesTicks", FieldSaver.FormatValue(assignRolesTicks.SavedRemaining(World.WorldTick))),
				new("AssignRolesSeenAge", FieldSaver.FormatValue(assignRolesTicks.SeenAge(World.WorldTick))),
				new("protectionForceTicks", FieldSaver.FormatValue(protectionForceTicks)),
				new("AttackForceTicks", FieldSaver.FormatValue(attackForceTicks.SavedRemaining(World.WorldTick))),
				new("AttackForceSeenAge", FieldSaver.FormatValue(attackForceTicks.SeenAge(World.WorldTick))),
				new("MinAttackForceDelayTicks", FieldSaver.FormatValue(minAttackForceDelayTicks)),
			};

			if (Info.AttackLivenessEnabled)
			{
				// The flagged protection squad's binding must reproduce the budget's
				// claim key after load; nothing may be synthesized from a tick or rally.
				if (m13ResponseSquad != null && m13ResponseSquad.IsValid && Squads.Contains(m13ResponseSquad))
				{
					var ep = m13ResponseRequest.Episode;
					data.Add(new MiniYamlNode("M13ResponseChannel", FieldSaver.FormatValue((int)m13ResponseChannel)));
					data.Add(new MiniYamlNode("M13ResponseRally", FieldSaver.FormatValue(m13ResponseRequest.Location)));
					data.Add(new MiniYamlNode("M13ResponseValue", FieldSaver.FormatValue(m13ResponseRequest.Value)));
					data.Add(new MiniYamlNode("M13ResponseExpires", FieldSaver.FormatValue(m13ResponseRequest.ExpiresTick)));
					data.Add(new MiniYamlNode("M13EpisodeParticipant", FieldSaver.FormatValue(ep.ParticipantId ?? string.Empty)));
					data.Add(new MiniYamlNode("M13EpisodeProvider", FieldSaver.FormatValue(ep.ProviderId ?? string.Empty)));
					data.Add(new MiniYamlNode("M13EpisodeInstance", FieldSaver.FormatValue(ep.ProviderInstance)));
					data.Add(new MiniYamlNode("M13EpisodeSequence", FieldSaver.FormatValue(ep.Sequence)));
				}

				if (this == M13StateOwner && m13State.EvidenceComplete)
					data.Add(new MiniYamlNode("M13Player", "", M13PlayerSnapshotNodes()));
			}

			// BOTPASSIVE (switch ON only): adds no node while off.
			StalemateSave(data);
			return data;
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			if (self.World.IsReplay)
				return;

			defendMissionExhaustedRegions.Clear();

			var nodes = data.ToDictionary();
			var timerNew = BotPeriod.ReadTimerFormat(nameof(SquadManagerBotModuleCA), nodes.TryGetValue("TimerFormat", out var timerFormatNode) ? timerFormatNode.Value : null);

			if (nodes.TryGetValue("InitialBaseCenter", out var initialBaseCenterNode))
				initialBaseCenter = FieldLoader.GetValue<CPos>("InitialBaseCenter", initialBaseCenterNode.Value);

			if (nodes.TryGetValue("UnitsHangingAroundTheBase", out var unitsHangingAroundTheBaseNode))
			{
				unitsHangingAroundTheBase.Clear();
				foreach (var a in FieldLoader.GetValue<uint[]>("UnitsHangingAroundTheBase", unitsHangingAroundTheBaseNode.Value)
					.Select(a => self.World.GetActorById(a)).Where(a => a != null))
				{
					unitsHangingAroundTheBase.Add(new UnitWposWrapper(a));
				}
			}

			if (nodes.TryGetValue("ActiveUnits", out var activeUnitsNode))
			{
				activeUnits.Clear();
				activeUnits.AddRange(FieldLoader.GetValue<uint[]>("ActiveUnits", activeUnitsNode.Value)
					.Select(a => self.World.GetActorById(a)).Where(a => a != null));
			}

			if (nodes.TryGetValue("RushTicks", out var rushTicksNode))
				rushTicks = FieldLoader.GetValue<int>("RushTicks", rushTicksNode.Value);

			if (nodes.TryGetValue("AssignRolesTicks", out var assignRolesTicksNode))
				assignRolesTicks = BotPeriod.Restore(self.World.WorldTick, FieldLoader.GetValue<int>("AssignRolesTicks", assignRolesTicksNode.Value), Info.AssignRolesInterval, timerNew,
					nodes.TryGetValue("AssignRolesSeenAge", out var assignRolesSeenAgeNode) ? FieldLoader.GetValue<int>("AssignRolesSeenAge", assignRolesSeenAgeNode.Value) : 0);

			if (nodes.TryGetValue("protectionForceTicks", out var protectionForceTicksNode))
				protectionForceTicks = FieldLoader.GetValue<int>("protectionForceTicks", protectionForceTicksNode.Value);

			if (nodes.TryGetValue("AttackForceTicks", out var attackForceTicksNode))
				attackForceTicks = BotPeriod.Restore(self.World.WorldTick, FieldLoader.GetValue<int>("AttackForceTicks", attackForceTicksNode.Value), Info.AttackForceInterval, timerNew,
					nodes.TryGetValue("AttackForceSeenAge", out var attackForceSeenAgeNode) ? FieldLoader.GetValue<int>("AttackForceSeenAge", attackForceSeenAgeNode.Value) : 0);

			if (nodes.TryGetValue("MinAttackForceDelayTicks", out var minAttackForceDelayTicksNode))
				minAttackForceDelayTicks = FieldLoader.GetValue<int>("MinAttackForceDelayTicks", minAttackForceDelayTicksNode.Value);

			if (nodes.TryGetValue("Squads", out var squadsNode))
			{
				Squads.Clear();
				foreach (var n in squadsNode.Nodes)
					Squads.Add(SquadCA.Deserialize(bot, this, n.Value));
			}

			// M13 restore: rebuild manager-local bindings from the squad records, then
			// let the state owner replay the shared snapshot. Cross-manager membership
			// can only be checked once every manager has resolved — the first armed
			// tick runs ValidateM13RestoredMembership and anything unresolved or
			// inconsistent leaves the player's evidence UNKNOWN.
			if (Info.AttackLivenessEnabled)
			{
				m13IntentSquad = Squads.FirstOrDefault(s => s.M13IntentTick >= 0);
				m13ResponseSquad = Squads.FirstOrDefault(s => s.M13Response && s.IsValid);
				if (m13ResponseSquad != null)
					RestoreM13ResponseBinding(nodes);

				if (this == M13StateOwner)
				{
					if (nodes.TryGetValue("M13Player", out var playerNode))
						m13State.TryRestore(World.WorldTick, Player.InternalName,
							ParseM13PlayerSnapshot(playerNode), Math.Max(1, Info.ProtectInterval));
					else
						m13State.Invalidate();
				}

				m13MembershipPending = true;
			}
			else
			{
				// An unarmed manager cannot validate or act on M13 flags arriving in a
				// save; scrub them so stale membership cannot ride a future save.
				ClearM13RestoredState();
			}

			// Reconcile stranded units: an actor restored into activeUnits that belongs to
			// no squad and no idle pool would never be managed again — park it in the pool.
			var inSquads = Squads.SelectMany(s => s.Units.Select(u => u.Actor)).ToHashSet();
			var inPool = unitsHangingAroundTheBase.Select(u => u.Actor).ToHashSet();
			foreach (var a in activeUnits.Where(a => !inSquads.Contains(a) && !inPool.Contains(a) && !unitCannotBeOrdered(a)))
				unitsHangingAroundTheBase.Add(new UnitWposWrapper(a));

			// BOTPASSIVE (switch ON only).
			StalemateLoad(nodes);
		}

		List<MiniYamlNode> M13PlayerSnapshotNodes()
		{
			var liveness = m13State.Liveness.Capture();
			var budget = m13State.Responses.Capture(Player.InternalName);
			return new List<MiniYamlNode>
			{
				new("Version", FieldSaver.FormatValue(1)),
				new("PlayerIdentity", FieldSaver.FormatValue(Player.InternalName)),
				new("LastWaveId", FieldSaver.FormatValue(m13State.LastWaveId)),
				new("BaseDangerUntilTick", FieldSaver.FormatValue(m13State.BaseDangerUntilTick)),
				new("L_Version", FieldSaver.FormatValue(liveness.Version)),
				new("L_LastTick", FieldSaver.FormatValue(liveness.LastTick)),
				new("L_Phase", FieldSaver.FormatValue((int)liveness.Phase)),
				new("L_EligibleSinceTick", FieldSaver.FormatValue(liveness.EligibleSinceTick)),
				new("L_ValueFloor", FieldSaver.FormatValue(liveness.ValueFloor)),
				new("L_DeadlineTick", FieldSaver.FormatValue(liveness.DeadlineTick)),
				new("L_DispatchLead", FieldSaver.FormatValue(liveness.DispatchLead)),
				new("L_LastObservedOffensiveTick", FieldSaver.FormatValue(liveness.LastObservedOffensiveTick)),
				new("L_ObservedOffensiveCount", FieldSaver.FormatValue(liveness.ObservedOffensiveCount)),
				new("L_Restraints", FieldSaver.FormatValue((int)liveness.Restraints)),
				new("L_PendingWave", FieldSaver.FormatValue(liveness.PendingWave)),
				new("L_LastObservedWave", FieldSaver.FormatValue(liveness.LastObservedWave)),
				new("L_LastIssuedWave", FieldSaver.FormatValue(liveness.LastIssuedWave)),
				new("R_Version", FieldSaver.FormatValue(budget.Version)),
				new("R_LastTick", FieldSaver.FormatValue(budget.LastTick)),
				new("R_ActiveKey", FieldSaver.FormatValue(budget.ActiveKey ?? string.Empty)),
				new("R_Owner", FieldSaver.FormatValue(budget.Owner ?? string.Empty)),
				new("R_StartedTick", FieldSaver.FormatValue(budget.StartedTick)),
				new("R_ExpiresTick", FieldSaver.FormatValue(budget.ExpiresTick)),
				new("M13Cooldowns", "", budget.Cooldowns.Select(kv => new MiniYamlNode("E",
					kv.Key + " " + kv.Value.ToString(CultureInfo.InvariantCulture))).ToList()),
			};
		}

		M13PlayerSnapshotCA ParseM13PlayerSnapshot(MiniYaml yaml)
		{
			try
			{
				var nodes = yaml.ToDictionary();
				string Required(string key) => nodes.TryGetValue(key, out var n)
					? n.Value : throw new YamlException("missing M13 field " + key);

				var cooldowns = new List<KeyValuePair<string, long>>();
				if (nodes.TryGetValue("M13Cooldowns", out var cooldownsNode))
					foreach (var e in cooldownsNode.Nodes)
					{
						var parts = e.Value?.Value?.Split(' ');
						if (parts is not { Length: 2 } || !long.TryParse(parts[1],
							NumberStyles.Integer, CultureInfo.InvariantCulture, out var until))
							throw new YamlException("malformed M13 cooldown entry");
						cooldowns.Add(new KeyValuePair<string, long>(parts[0], until));
					}

				var identity = FieldLoader.GetValue<string>("PlayerIdentity", Required("PlayerIdentity"));
				var liveness = new AttackLivenessSnapshotCA(
					FieldLoader.GetValue<int>("Version", Required("L_Version")),
					FieldLoader.GetValue<int>("LastTick", Required("L_LastTick")),
					FieldLoader.GetValue<AttackLivenessPhaseCA>("Phase", Required("L_Phase")),
					FieldLoader.GetValue<int>("EligibleSinceTick", Required("L_EligibleSinceTick")),
					FieldLoader.GetValue<long>("ValueFloor", Required("L_ValueFloor")),
					FieldLoader.GetValue<long>("DeadlineTick", Required("L_DeadlineTick")),
					FieldLoader.GetValue<int>("DispatchLead", Required("L_DispatchLead")),
					FieldLoader.GetValue<int>("LastObservedOffensiveTick", Required("L_LastObservedOffensiveTick")),
					FieldLoader.GetValue<int>("ObservedOffensiveCount", Required("L_ObservedOffensiveCount")),
					FieldLoader.GetValue<AttackSoftRestraintCA>("Restraints", Required("L_Restraints")),
					FieldLoader.GetValue<long>("PendingWave", Required("L_PendingWave")),
					FieldLoader.GetValue<long>("LastObservedWave", Required("L_LastObservedWave")),
					FieldLoader.GetValue<long>("LastIssuedWave", Required("L_LastIssuedWave")));
				var activeKey = Required("R_ActiveKey");
				var owner = Required("R_Owner");
				var budget = new TeamResponseBudgetSnapshotCA(
					FieldLoader.GetValue<int>("Version", Required("R_Version")),
					identity,
					FieldLoader.GetValue<int>("LastTick", Required("R_LastTick")),
					string.IsNullOrEmpty(activeKey) ? null : activeKey,
					string.IsNullOrEmpty(owner) ? null : owner,
					FieldLoader.GetValue<int>("StartedTick", Required("R_StartedTick")),
					FieldLoader.GetValue<long>("ExpiresTick", Required("R_ExpiresTick")),
					cooldowns);
				return new M13PlayerSnapshotCA(
					FieldLoader.GetValue<int>("Version", Required("Version")),
					identity,
					FieldLoader.GetValue<long>("LastWaveId", Required("LastWaveId")),
					FieldLoader.GetValue<long>("BaseDangerUntilTick", Required("BaseDangerUntilTick")),
					liveness, budget);
			}
			catch (Exception e) when (e is YamlException or FormatException or InvalidCastException or OverflowException or ArgumentException)
			{
				return null;
			}
		}

		void RestoreM13ResponseBinding(IReadOnlyDictionary<string, MiniYaml> nodes)
		{
			if (!nodes.TryGetValue("M13ResponseChannel", out var channelNode)
				|| !nodes.TryGetValue("M13ResponseRally", out var rallyNode)
				|| !nodes.TryGetValue("M13ResponseValue", out var valueNode)
				|| !nodes.TryGetValue("M13ResponseExpires", out var expiresNode)
				|| !nodes.TryGetValue("M13EpisodeParticipant", out var participantNode)
				|| !nodes.TryGetValue("M13EpisodeProvider", out var providerNode)
				|| !nodes.TryGetValue("M13EpisodeInstance", out var instanceNode)
				|| !nodes.TryGetValue("M13EpisodeSequence", out var sequenceNode))
				return;

			try
			{
				var channel = (PrepositionChannelCA)FieldLoader.GetValue<int>(
					"M13ResponseChannel", channelNode.Value);
				var request = new BotProtectionRequest(
					FieldLoader.GetValue<CPos>("M13ResponseRally", rallyNode.Value),
					FieldLoader.GetValue<int>("M13ResponseValue", valueNode.Value),
					FieldLoader.GetValue<int>("M13ResponseExpires", expiresNode.Value),
					new BotClaimEpisode(
						FieldLoader.GetValue<string>("M13EpisodeParticipant", participantNode.Value),
						FieldLoader.GetValue<string>("M13EpisodeProvider", providerNode.Value),
						FieldLoader.GetValue<int>("M13EpisodeInstance", instanceNode.Value),
						FieldLoader.GetValue<long>("M13EpisodeSequence", sequenceNode.Value)));
				m13ResponseChannel = channel;
				m13ResponseRequest = request;
			}
			catch (Exception e) when (e is YamlException or FormatException or InvalidCastException or OverflowException or ArgumentException)
			{
				// A malformed binding cannot reproduce the claim key; the membership
				// validation below fails closed instead of inventing an episode.
			}
		}

		void ValidateM13RestoredMembership()
		{
			var state = M13StateOwner.m13State;
			var armed = Player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>()
				.Where(m => m.Info.AttackLivenessEnabled).ToArray();
			if (!state.RestoreSeen || !state.EvidenceComplete)
			{
				// Legacy save, missing record or a rejected snapshot: evidence is UNKNOWN.
				state.Invalidate();
				foreach (var m in armed)
					m.ClearM13RestoredState();
				return;
			}

			long maxSquadWave = 0, intentWave = 0;
			var intentFlags = 0;
			var responseFlags = 0;
			var responseSquads = 0;
			var observedNoWave = 0;
			var corrupt = 0;
			SquadManagerBotModuleCA claimant = null;
			foreach (var m in armed)
			{
				foreach (var s in m.Squads)
				{
					if (s.M13Corrupt)
						corrupt++;
					if (s.M13WaveId > maxSquadWave)
						maxSquadWave = s.M13WaveId;
					if (s.M13IntentTick >= 0)
					{
						intentFlags++;
						intentWave = s.M13IntentWave;
					}

					if (s.M13ObservedProgress && s.M13WaveId <= 0)
						observedNoWave++;
					if (s.M13Response)
						responseFlags++;
				}

				if (m.m13ResponseSquad is { IsValid: true, M13Response: true })
				{
					responseSquads++;
					claimant = m;
				}
			}

			var clock = state.Liveness.Capture();
			string responseKey = null;
			if (claimant != null)
				M13ResponseClaimCA.TryKey(claimant.m13ResponseChannel, claimant.m13ResponseRequest,
					claimant.m13ResponseRequest.Episode.ParticipantId, out responseKey);

			var verdict = M13RestoreMembershipCA.Evaluate(new M13MembershipSnapshotCA(
				maxSquadWave, intentFlags, intentWave, clock.PendingWave, clock.LastIssuedWave,
				state.LastWaveId, observedNoWave, corrupt, responseFlags, responseSquads,
				state.Responses.ActiveKey, state.Responses.Owner,
				claimant?.M13ManagerIdentity, responseKey));

			if (verdict == M13MembershipVerdictCA.DeadPendingIntent)
			{
				// The pending wave's intent squad did not survive the save; resolve it as
				// a dispatch failure — no eligibility renewal, no invented membership.
				state.Liveness.NoteDispatchFailed(clock.PendingWave);
				foreach (var m in armed)
					if (m.m13IntentSquad != null)
					{
						m.m13IntentSquad.M13IntentTick = -1;
						m.m13IntentSquad = null;
					}

				return;
			}

			if (verdict != M13MembershipVerdictCA.Consistent)
			{
				state.Invalidate();
				foreach (var m in armed)
					m.ClearM13RestoredState();
			}
		}

		void ClearM13RestoredState()
		{
			m13IntentSquad = null;
			if (m13ResponseSquad != null)
			{
				m13ResponseSquad.M13Response = false;
				m13ResponseSquad = null;
			}

			foreach (var s in Squads)
			{
				s.M13WaveId = 0;
				s.M13IntentTick = -1;
				s.M13IntentWave = 0;
				s.M13ObservedProgress = false;
				s.M13Response = false;
			}
		}

		public bool CanBuildMoreOfAircraft(ActorInfo actorInfo)
		{
			foreach (var aircraftBuilder in aircraftBuilders)
			{
				if (!aircraftBuilder.IsTraitEnabled())
					continue;

				if (aircraftBuilder.CanBuildMoreOfAircraft(actorInfo))
					return true;
			}

			return false;
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			ForgetLanding();
			DiagnosticComplete();
			constructionYardBuildings.Dispose();
		}
	}
}
