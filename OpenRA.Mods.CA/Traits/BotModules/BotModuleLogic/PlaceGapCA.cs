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

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	// PLACE-ANYWHERE-GAP-01 (PT1213-PLACE, Orchestrator ruling 12-14): the 1-cell gap between buildings is part of placement LEGALITY, whoever owns the neighbour.
	// Min gap 1 is a safety clamp, never learned and never relaxed; a wider spread (the advisor's own gap of 2 on the preferred path, the re-ranking) stays what it was.
	// Walls and gates are exempt on both sides. Pure rules, so the ring walk and the no-space dominance can be pinned without a world.
	public static class PlaceGapCA
	{
		public const int MinGapCells = 1;

		/// <summary>True when no cell of the ring (Chebyshev distance 1..gap outside the footprint) holds a gap-blocking building.</summary>
		public static bool RingFree(IEnumerable<CPos> footprint, int gap, Func<CPos, bool> blocksGap)
		{
			if (gap <= 0)
				return true;

			var own = new HashSet<CPos>(footprint);
			var seen = new HashSet<CPos>();
			foreach (var tile in own)
				for (var dx = -gap; dx <= gap; dx++)
					for (var dy = -gap; dy <= gap; dy++)
					{
						var cell = new CPos(tile.X + dx, tile.Y + dy);
						if (own.Contains(cell) || !seen.Add(cell))
							continue;

						if (blocksGap(cell))
							return false;
					}

			return true;
		}

		/// <summary>
		/// The no-space precheck: a building whose footprint is a full rectangle at least as large as a rectangle that just had no gap-legal cell anywhere cannot have one either
		/// (same buildable-area rule and terrain). A footprint with empty tiles is never judged by its bounding box.
		/// </summary>
		public static bool NoSpaceDominates(int failedW, int failedH, int w, int h, bool bothFullRectangles, bool sameLegalityClass) =>
			bothFullRectangles && sameLegalityClass && w >= failedW && h >= failedH;

		/// <summary>
		/// The protected rear: a cell no nearer to the known enemy than the base centre is. No known enemy anchor = every cell is rear. A classification, not a number: the fragile
		/// rule (USER 12-14) keeps fragile buildings here, and only here may one skip the gap.
		/// </summary>
		public static bool IsRear(CPos cell, CPos baseCenter, CPos? enemyAnchor) =>
			enemyAnchor == null || (cell - enemyAnchor.Value).LengthSquared >= (baseCenter - enemyAnchor.Value).LengthSquared;
	}
}
