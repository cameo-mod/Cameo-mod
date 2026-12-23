#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	// DEPLOY-AHEAD-01 (USER 12-22: deploy before the fight starts; row deploy_ahead_01): the pure rules.
	public static class DeployAheadCA
	{
		public const int MinRangePct = 70;
		public const int MaxRangePct = 130;

		public enum Step { None, Deploy, Keep, Release, Undeploy }

		// targetInReach: a seen enemy the deployed weapon can fire at is inside the set-up distance. tooClose: one is inside the deployed minimum range.
		// waiting: the unit was freed, ordered back or ordered to set up a moment ago.
		public static Step Decide(bool held, bool deployed, bool retreating, bool targetInReach, bool tooClose, bool waiting)
		{
			if (retreating)
				return held ? Step.Release : Step.None;

			// An enemy under the minimum range: the unit fights mobile and is not set up.
			if (tooClose)
				return deployed ? Step.Undeploy : held ? Step.Release : Step.None;

			if (targetInReach)
				return deployed ? Step.Keep : waiting ? Step.None : Step.Deploy;

			return held ? Step.Release : Step.None;
		}

		public static int Reach(int deployedMaxRange, int percent)
		{
			var pct = percent < MinRangePct ? MinRangePct : percent > MaxRangePct ? MaxRangePct : percent;
			return (int)((long)deployedMaxRange * pct / 100);
		}

		// Orders that take a unit forward or off its cell without being a retreat: held units are left out of them.
		public static bool Advances(string order) => order == "AttackMove" || order == "AssaultMove" || order == "Scatter";

		// A line-build node without a weapon is a wall segment or its like; an armed node is a defense and stays a target.
		public static bool IsWallPiece(bool lineBuildNode, bool armed) => lineBuildNode && !armed;
	}
}
