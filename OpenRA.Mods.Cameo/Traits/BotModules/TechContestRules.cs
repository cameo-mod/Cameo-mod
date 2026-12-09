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

		/// <summary>S4b-1 (Leader ruling 12-09, GivesTech basis): a tech site must also carry the GivesTech marker, the engine's
		/// tech-granting building. Oil derricks are income buildings, so under this basis they are not tech sites.</summary>
		public static bool IsTechSiteGivesTech(bool building, bool capturable, bool buildableByAnyone, bool givesTech) =>
			IsTechSite(building, capturable, buildableByAnyone) && givesTech;

		/// <summary>Enemy-held sites (USER 12-09): attack and send an engineer at the same time. The attack runs even when the
		/// route is refused, because a destroyed site turns neutral and the engineer then captures it. Other states get no
		/// enemy-held plan: neutral sites are a plain engineer capture, and own sites need nothing.</summary>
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
	}
}
