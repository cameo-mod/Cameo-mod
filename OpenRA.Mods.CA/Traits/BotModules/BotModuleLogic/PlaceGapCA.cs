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
	// Walls and gates are exempt on both sides. Pure rules, so the ring walk and the rear test can be pinned without a world.
	public static class PlaceGapCA
	{
		public const int MinGapCells = 1;

		/// <summary>True when no cell of the ring (Chebyshev distance 1..gap outside the footprint) holds a gap-blocking building.</summary>
		public static bool RingFree(IEnumerable<CPos> footprint, int gap, Func<CPos, bool> blocksGap)
		{
			if (gap <= 0)
				return true;

			// No sets: the footprint is a handful of tiles, so a linear scan per ring cell beats hashing. Each cell of the box is asked at most once.
			var tiles = footprint as CPos[] ?? System.Linq.Enumerable.ToArray(footprint);
			if (tiles.Length == 0)
				return true;

			int minX = tiles[0].X, maxX = tiles[0].X, minY = tiles[0].Y, maxY = tiles[0].Y;
			foreach (var t in tiles)
			{
				minX = Math.Min(minX, t.X);
				maxX = Math.Max(maxX, t.X);
				minY = Math.Min(minY, t.Y);
				maxY = Math.Max(maxY, t.Y);
			}

			for (var x = minX - gap; x <= maxX + gap; x++)
				for (var y = minY - gap; y <= maxY + gap; y++)
				{
					var own = false;
					var near = false;
					foreach (var t in tiles)
					{
						var dx = Math.Abs(t.X - x);
						var dy = Math.Abs(t.Y - y);
						if (dx == 0 && dy == 0)
						{
							own = true;
							break;
						}

						if (dx <= gap && dy <= gap)
							near = true;
					}

					if (!own && near && blocksGap(new CPos(x, y)))
						return false;
				}

			return true;
		}

		/// <summary>Geometry of a ring for a footprint whose origin is zero. No occupancy is cached.</summary>
		public static CPos[] RingOffsets(IEnumerable<CPos> footprint, int gap)
		{
			var ring = new List<CPos>();
			RingFree(footprint, gap, cell =>
			{
				ring.Add(cell);
				return false;
			});
			return ring.ToArray();
		}

		/// <summary>Test the cached ring at a position, preserving the original traversal and live blocker checks.</summary>
		public static bool RingFree(CPos origin, CPos[] ring, Func<CPos, bool> blocksGap)
		{
			foreach (var offset in ring)
				if (blocksGap(new CPos(origin.X + offset.X, origin.Y + offset.Y)))
					return false;

			return true;
		}

		/// <summary>
		/// The protected rear: a cell no nearer to the known enemy than the base centre is. No known enemy anchor = every cell is rear. A classification, not a number: the fragile
		/// rule (USER 12-14) keeps fragile buildings here, and only here may one skip the gap.
		/// </summary>
		public static bool IsRear(CPos cell, CPos baseCenter, CPos? enemyAnchor) =>
			enemyAnchor == null || (cell - enemyAnchor.Value).LengthSquared >= (baseCenter - enemyAnchor.Value).LengthSquared;
	}
}
