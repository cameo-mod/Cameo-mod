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
	/// TECH-CONTEST-01 (design DESIGN_02, S1 and S4a): the pure decisions for capturing every tech building, denying
	/// enemy engineers by camping, and recapturing or destroying enemy-held sites. World-free and fog-honest: every input
	/// is something a human player also sees, never enemy internal state. Learned values arrive as parameters in permille,
	/// so the learner stays in LearnAllBotModule (S6), not here.
	/// </summary>
	public static class TechContestRules
	{
		/// <summary>The bot's current picture of one tech building's site.</summary>
		public enum TechSiteState
		{
			Neutral,
			Contested,
			EnemyHeld,
			Own,
		}

		/// <summary>What the bot does with an enemy-held site this evaluation.</summary>
		public enum EnemyHeldAction
		{
			None,
			RecaptureWithEngineer,
			WaitForRoute,
			AttackToDestroy,
		}

		/// <summary>A building is a capture candidate when its type is a tech type, it is not ours, and its owner is
		/// capturable by relationship. Sight is not a gate: tech-building locations are visible to every player
		/// (USER 12-09), so every tech building on the map is a candidate from tick 0. The owner read is the owner a
		/// human sees (the frozen actor when fogged), never enemy internal state.</summary>
		public static bool IsTechCandidate(bool techType, bool ownBuilding, bool capturableRelationship) =>
			techType && !ownBuilding && capturableRelationship;

		/// <summary>Engineer demand from the open tech candidates: the ceiling of count x learned weight (permille).
		/// There is no count cap: any number of open candidates is demanded. No candidates or a zero weight demand nothing.</summary>
		public static int TechEngineerDemand(int openTechCandidates, int perOpenTechPermille)
		{
			if (openTechCandidates <= 0 || perOpenTechPermille <= 0)
				return 0;

			var demand = ((long)openTechCandidates * perOpenTechPermille + 999) / 1000;
			return demand > int.MaxValue ? int.MaxValue : (int)demand;
		}

		/// <summary>A fast anti-infantry unit: role AntiInfantry and a speed inside the learned band (both ends inclusive).</summary>
		public static bool IsFastAntiInfantry(bool antiInfantryRole, int speed, int minSpeed, int maxSpeed) =>
			antiInfantryRole && speed >= minSpeed && speed <= maxSpeed;

		/// <summary>A camp may go to a neutral or contested site near the enemy when a fast anti-infantry unit is free.
		/// Enemy-held and own sites are never camped; those take the recapture or destroy path.</summary>
		public static bool CampEligible(TechSiteState state, bool nearEnemy, bool fastAntiInfantryFree) =>
			(state == TechSiteState.Neutral || state == TechSiteState.Contested) && nearEnemy && fastAntiInfantryFree;

		/// <summary>One camp per site: a site that already has a camper takes no second one.</summary>
		public static bool CampSlotFree(int campersAtSite) => campersAtSite <= 0;

		/// <summary>A camp shoots an enemy engineer only when it is visible, carries a capture trait, and belongs to an enemy.</summary>
		public static bool IsEnemyEngineerTarget(bool visible, bool hasCaptureTrait, bool enemyOwned) =>
			visible && hasCaptureTrait && enemyOwned;

		/// <summary>Enemy-held sites, capture first (the Leader's reading of the USER 12-09 rule): capture with an engineer
		/// whenever the site is not blocked. Destroy only when capture is blocked (a garrison or enemy campers deny it now)
		/// or has failed the learned number of times, with the threshold clamped to at least one attempt. A route refusal
		/// alone waits and never destroys. A destroyed site becomes a free build site for normal placement, not a capture,
		/// so this decision is never asked about a destroyed site. Other states get no action.</summary>
		public static EnemyHeldAction DecideEnemyHeld(TechSiteState state, bool reachable, bool captureBlocked, int failedCaptures, int destroyAfterFailures)
		{
			if (state != TechSiteState.EnemyHeld)
				return EnemyHeldAction.None;

			var threshold = destroyAfterFailures < 1 ? 1 : destroyAfterFailures;
			if (captureBlocked || failedCaptures >= threshold)
				return EnemyHeldAction.AttackToDestroy;

			return reachable ? EnemyHeldAction.RecaptureWithEngineer : EnemyHeldAction.WaitForRoute;
		}
	}
}
