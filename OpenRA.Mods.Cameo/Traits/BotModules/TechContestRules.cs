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

using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// TECH-CONTEST-01 (design DESIGN_03, S1 and S4 amend): the pure decisions for capturing neutral tech sites, attacking
	/// and capturing enemy-held sites together, and denying enemy engineers by camping. World-free and fog-honest: every
	/// input is something a human player also sees, never enemy internal state. Learned values arrive as parameters in
	/// permille, so the learner stays in LearnAllBotModule (S6), not here.
	/// </summary>
	public static class TechContestRules
	{
		/// <summary>The bot's current picture of one tech site.</summary>
		public enum TechSiteState
		{
			Neutral,
			Contested,
			EnemyHeld,
			Own,
		}

		/// <summary>A tech site is a pre-placed, capturable building that no player can build (USER 12-09: tech buildings
		/// are only pre-placed; buildable structures such as the Tech Center are not tech sites).</summary>
		public static bool IsTechSite(bool building, bool capturable, bool buildableByAnyone) =>
			building && capturable && !buildableByAnyone;

		/// <summary>A tech site is a capture candidate when it is a tech site, it is not ours, and its owner is capturable by
		/// relationship. Sight is not a gate: tech-site locations are visible to every player (USER 12-09), so every tech site
		/// on the map is a candidate from tick 0. The owner read is the owner a human sees (the frozen actor when fogged),
		/// never enemy internal state.</summary>
		public static bool IsTechCandidate(bool techSite, bool ownBuilding, bool capturableRelationship) =>
			techSite && !ownBuilding && capturableRelationship;

		/// <summary>S4b-1 (USER ruling 12-09, via the Leader; supersedes the GivesTech basis): a tech site is any building placed on the map
		/// that a player can capture: oil derricks, communications center, forward command center, hospital, and similar. Excluded: the
		/// engine's decor marker (MapEditorData Categories: Decoration) and anything buildable by anyone (placed, not built: S4 amend).
		/// Husks are not excluded by name. Pure: the caller reads the engine marker. TECH-CONTEST-01 (c) family clause: the family marker inherited from ^TechBuilding (TechSiteMarkerInfo) is required, so wrecks and defences never qualify.</summary>
		public static bool IsTechSitePlaced(bool familyMarker, bool building, bool capturable, bool buildableByAnyone, bool decoration) =>
			familyMarker && IsTechSite(building, capturable, buildableByAnyone) && !decoration;

		/// <summary>TECH-CONTEST-01 (c), fail-closed read (design 97587070, Sonnet PASS e2cc3829, condition 4). A tech site is a target
		/// only when the bot reads it through the fog-honest path: live in view (CanBeViewedByPlayer), or a fogged ghost that is shown
		/// and valid. Hidden, shrouded, unknown info, a frozen entry with no owner, or a ghost that is not shown is never a target.
		/// Neutral is never inferred here: an unseen site is not readable, so neutral-if-never-seen cannot drive targeting.</summary>
		public static bool IsReadableTechSite(bool infoKnown, bool hidden, bool shrouded, bool liveInView, bool frozenPresent, bool frozenShown, bool frozenValid) =>
			infoKnown && !hidden && !shrouded && (!frozenPresent || frozenValid) && (liveInView || (frozenPresent && frozenShown));

		/// <summary>TECH-CONTEST-01 (c) live scan cadence. The engineer module looks for tech sites at most once per interval, at a
		/// fixed per-bot offset. Ticks 0-10 are skipped (PERF rule: the opening is excluded from every gate). Pure, so the cadence is pinned.</summary>
		public const int ScanSkipTicks = 10;
		public const int ScanIntervalTicks = 100;
		public const int ScanJitterTicks = 50;

		/// <summary>A scan is due once the opening is past and the scheduled tick has been reached.</summary>
		public static bool ScanDue(int tick, int nextScanTick) => tick > ScanSkipTicks && tick >= nextScanTick;

		/// <summary>The next scan tick: the interval plus this bot's offset, clamped to 0..ScanJitterTicks-1 (so 100..149 ticks).</summary>
		public static int NextScanTick(int tick, int offset) => tick + ScanIntervalTicks + Math.Clamp(offset, 0, ScanJitterTicks - 1);

		/// <summary>Enemy-held sites (USER 12-09): attack and send an engineer at the same time. The attack runs even when the
		/// route is refused, because a destroyed site turns neutral and the engineer then captures it. Other states get no
		/// enemy-held plan: neutral sites are a plain engineer capture, and own sites need nothing.</summary>
		/// <summary>ENG-HANDOFF (design 05 section 4.6.3, F4): true when the site's plan would send an engineer if it could reach it: a neutral site, or
		/// an enemy-held one whose plan with a reachable route says SendEngineer. Only such a site may be offered to the transport.</summary>
		public static bool WantsEngineer(TechSiteState state) =>
			state == TechSiteState.Neutral || PlanEnemyHeld(state, true).SendEngineer;

		public static (bool Attack, bool SendEngineer) PlanEnemyHeld(TechSiteState state, bool reachable) =>
			state == TechSiteState.EnemyHeld ? (true, reachable) : (false, false);

		/// <summary>Engineer demand from the open tech candidates: the ceiling of count x learned weight (permille).
		/// There is no count cap: any number of open candidates is demanded. No candidates or a zero weight demand nothing.</summary>
		public static int TechEngineerDemand(int openTechCandidates, int perOpenTechPermille)
		{
			if (openTechCandidates <= 0 || perOpenTechPermille <= 0)
				return 0;

			var demand = ((long)openTechCandidates * perOpenTechPermille + 999) / 1000;
			return demand > int.MaxValue ? int.MaxValue : (int)demand;
		}

		/// <summary>A fast anti-infantry unit: role AntiInfantry and a speed inside the learned band (both ends inclusive).
		/// The escort is picked this way, by role and speed from the faction's buildable list, never by unit name.</summary>
		public static bool IsFastAntiInfantry(bool antiInfantryRole, int speed, int minSpeed, int maxSpeed) =>
			antiInfantryRole && speed >= minSpeed && speed <= maxSpeed;

		/// <summary>A camp may go to a neutral or contested site near the enemy when a fast anti-infantry unit is free.
		/// Enemy-held and own sites are never camped; enemy-held sites take the attack and engineer plan.</summary>
		public static bool CampEligible(TechSiteState state, bool nearEnemy, bool fastAntiInfantryFree) =>
			(state == TechSiteState.Neutral || state == TechSiteState.Contested) && nearEnemy && fastAntiInfantryFree;

		/// <summary>One camp per site: a site that already has a camper takes no second one.</summary>
		public static bool CampSlotFree(int campersAtSite) => campersAtSite <= 0;

		/// <summary>A camp shoots an enemy engineer only when it is visible, carries a capture trait, and belongs to an enemy.</summary>
		public static bool IsEnemyEngineerTarget(bool visible, bool hasCaptureTrait, bool enemyOwned) =>
			visible && hasCaptureTrait && enemyOwned;

		/// <summary>Learned knob for the escort speed floor: the registry row key tech_contest.escort_speed_floor (rank 100). The prior is 100,
		/// so the dog qualifies on RA1 and RA2 Soviets. The clamp is the registry bounds (0..200 speed units).</summary>
		public const string EscortSpeedFloorKnob = "tech_contest.escort_speed_floor";
		public const int EscortSpeedFloorPrior = 100;
		public const int MinEscortSpeedFloor = 0;
		public const int MaxEscortSpeedFloor = 200;
		public static int ClampEscortSpeedFloor(int speed) => Math.Clamp(speed, MinEscortSpeedFloor, MaxEscortSpeedFloor);

		/// <summary>One buildable unit's facts for the contest group. Caller-derived and world-free.</summary>
		public readonly record struct ContestUnit(string Name, int Cost, int Speed, bool Aircraft, bool AttacksInfantry, bool DamagesBuilding);

		/// <summary>The contest group: a fast anti-infantry escort plus at least one building-killer. Never escort-only.</summary>
		public readonly record struct ContestGroup(string Escort, string Breaker);

		/// <summary>S4c selection (Leader ruling 12-09). Escort = the cheapest buildable ground unit that attacks infantry and meets the
		/// learned speed floor, then faster, then by name. Breaker = the cheapest buildable ground unit that damages buildings and is not
		/// the escort, then by name. No escort or no breaker means no group, so a dog is never sent to a site alone. buildable is read twice (escort, then breaker), so the caller passes a materialized list.</summary>
		public static ContestGroup? PickContestGroup(IReadOnlyList<ContestUnit> buildable, int escortSpeedFloor)
		{
			var escort = buildable
				.Where(u => !u.Aircraft && u.AttacksInfantry && u.Speed >= escortSpeedFloor)
				.OrderBy(u => u.Cost).ThenByDescending(u => u.Speed).ThenBy(u => u.Name, StringComparer.Ordinal)
				.Cast<ContestUnit?>().FirstOrDefault();
			if (escort == null)
				return null;

			var breaker = buildable
				.Where(u => !u.Aircraft && u.DamagesBuilding && u.Name != escort.Value.Name)
				.OrderBy(u => u.Cost).ThenBy(u => u.Name, StringComparer.Ordinal)
				.Cast<ContestUnit?>().FirstOrDefault();
			if (breaker == null)
				return null;

			return new ContestGroup(escort.Value.Name, breaker.Value.Name);
		}
	}
}

