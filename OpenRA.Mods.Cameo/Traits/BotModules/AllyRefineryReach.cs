#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public enum AllyReachVerdict { Unreached, Reached, OutOfBudget }

	// CRAWL-ALLYREF-01 (ablation row crawl_allyref_01). An allied refinery serves a crawl field only when a harvester can walk from the field to it within a path bound.
	// The walk is a bounded breadth-first search over harvester-passable cells (8-neighbour steps). The goal is any cell within two cells of the refinery (its dock approach).
	// Every passable() test spends one probe from a count budget the caller owns (ProbeCap per AllyRefineryServes call). A walk that still needs a probe at zero stops with
	// OutOfBudget: the caller counts that refinery as not serving this pass and does not cache the verdict. Only a walk that finished decides.
	public static class AllyRefineryReach
	{
		// RefineryKnobs key of the learned path bound (learnables.yaml rank 313, prior 8, bounds 1..64).
		public const string PathBoundKnob = "crawl.allyref_path_bound";

		// Fixed probe budget of one AllyRefineryServes call: a count of passable() tests, not time. Not learned: a perf bound.
		public const int ProbeCap = 512;

		public static AllyReachVerdict Reaches(CPos from, CPos refinery, int bound, Func<CPos, bool> passable, ref int probesLeft)
		{
			if (bound < 0 || passable == null)
				return AllyReachVerdict.Unreached;

			var seen = new HashSet<CPos> { from };
			var frontier = new List<CPos> { from };
			for (var depth = 0; ; depth++)
			{
				foreach (var c in frontier)
					if (Math.Max(Math.Abs(c.X - refinery.X), Math.Abs(c.Y - refinery.Y)) <= 2)
						return AllyReachVerdict.Reached;

				if (depth >= bound || frontier.Count == 0)
					return AllyReachVerdict.Unreached;

				var next = new List<CPos>();
				foreach (var c in frontier)
					for (var dy = -1; dy <= 1; dy++)
						for (var dx = -1; dx <= 1; dx++)
						{
							if (dx == 0 && dy == 0)
								continue;

							var n = new CPos(c.X + dx, c.Y + dy);
							if (!seen.Add(n))
								continue;

							if (probesLeft <= 0)
								return AllyReachVerdict.OutOfBudget;

							probesLeft--;
							if (passable(n))
								next.Add(n);
						}

				frontier = next;
			}
		}
	}
}
