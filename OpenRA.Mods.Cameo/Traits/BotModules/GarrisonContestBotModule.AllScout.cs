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

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// GARRISON-ALL slice 2 (row gc_scout_01): discovery. A house can only be claimed once it was seen, so the module tells the scout where unexplored ground lies on the crawl corridor
	// and at the middle (the IBotScoutInterestProvider seam, the same one the crawl safety uses). Publishing grants no vision: the scout still has to go. Owner: Sonnet.
	public partial class GarrisonContestBotModuleInfo
	{
		[Desc("GARRISON-ALL slice 2 (release switch; the DEV row is gc_scout_01): publish up to GarrisonAllScoutCells unexplored probe cells (crawl corridor ahead, beside it, and the middle) to the scout.")]
		public readonly bool GarrisonAllScout = false;

		[Desc("GARRISON-ALL slice 2: most probe cells published at once.")]
		public readonly int GarrisonAllScoutCells = 6;
	}

	public partial class GarrisonContestBotModule : IBotScoutInterestProvider
	{
		AblationLatch ablateAllScout; // GARRISON-ALL row gc_scout_01 (DEV provider only; release = on)
		readonly List<CPos> scoutCells = new();

		bool AllScoutOn => Info.GarrisonAllScout && !ablateAllScout.Off(player, AblationIds.GarrisonScout);

		IReadOnlyList<CPos> IBotScoutInterestProvider.ScoutInterestCells => scoutCells;

		bool Unexplored(CPos c) => world.Map.Contains(c) && !player.Shroud.IsExplored(c);

		void AddProbe(CPos c)
		{
			if (scoutCells.Count < Info.GarrisonAllScoutCells && Unexplored(c) && !scoutCells.Contains(c))
				scoutCells.Add(c);
		}

		// Per scan: the list is rebuilt in place (no allocation). Order: the corridor lead on the axis, then the lead beside it, then further along, then the middle.
		void RefreshScoutCells()
		{
			scoutCells.Clear();
			if (!AllScoutOn)
				return;

			if (FlankAxis(out var from, out var to))
			{
				var lead = FlankKnob(FlankLeadKnob, Info.GarrisonFlankLeadCells, 8, 48);
				var window = FlankKnob(FlankWindowKnob, Info.GarrisonFlankWindowCells, 6, 40);
				var half = FlankKnob(FlankSideKnob, Info.GarrisonFlankSideCells, 4, 30) / 2;
				for (var a = 0; a < 3; a++)
				{
					var ahead = a == 0 ? lead : a == 1 ? lead + window : lead - window;
					for (var s = 0; s < 3; s++)
						if (GarrisonAllRules.ProbeCell(from.X, from.Y, to.X, to.Y, ahead, s == 0 ? 0 : s == 1 ? half : -half, out var x, out var y))
							AddProbe(new CPos(x, y));
				}
			}

			if (Middle(out var mid, out _))
				AddProbe(mid);
		}
	}
}
