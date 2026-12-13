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
	// CRAWL-ALLYREF-01 (ablation row crawl_allyref_01). An allied refinery serves a crawl field only when a harvester can walk from the field to it within a path bound.
	// The walk is a bounded breadth-first search over harvester-passable cells (8-neighbour steps). The goal is any cell within two cells of the refinery (its dock approach).
	// Pure, so the cliff and the bound can be pinned without a world. Work per call: at most (2 * bound + 1)^2 cells.
	public static class AllyRefineryReach
	{
		// RefineryKnobs key of the learned path bound. Unregistered in learnables.yaml: the prior applies until a manifest row is added.
		public const string PathBoundKnob = "crawl.allyref_path_bound";

		public static bool Reaches(CPos from, CPos refinery, int bound, Func<CPos, bool> passable)
		{
			if (bound < 0 || passable == null)
				return false;

			var seen = new HashSet<CPos> { from };
			var frontier = new List<CPos> { from };
			for (var depth = 0; ; depth++)
			{
				foreach (var c in frontier)
					if (Math.Max(Math.Abs(c.X - refinery.X), Math.Abs(c.Y - refinery.Y)) <= 2)
						return true;

				if (depth >= bound || frontier.Count == 0)
					return false;

				var next = new List<CPos>();
				foreach (var c in frontier)
					for (var dy = -1; dy <= 1; dy++)
						for (var dx = -1; dx <= 1; dx++)
						{
							if (dx == 0 && dy == 0)
								continue;

							var n = new CPos(c.X + dx, c.Y + dy);
							if (seen.Add(n) && passable(n))
								next.Add(n);
						}

				frontier = next;
			}
		}
	}
}
