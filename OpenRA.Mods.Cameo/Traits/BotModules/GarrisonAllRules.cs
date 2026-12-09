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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// GARRISON-ALL (USER 12-09: garrison every civilian building, the strategically most valuable first, cover as much area as possible). Pure integer value of a neutral
	/// garrisonable: a weighted sum of four permille parts (flank, middle, tech, coverage). Order only: nothing is ever removed from the candidate list.
	/// </summary>
	public static class GarrisonAllRules
	{
		/// <summary>Lattice points per side of the coverage square (5 x 5 = 25 sample points, those inside the circle count).</summary>
		public const int LatticeSide = 5;

		/// <summary>Linear closeness: 1000 at the target, 0 at <paramref name="halfSpan"/> cells away or more. A span of 0 or less answers 0.</summary>
		public static int Triangular(int distance, int halfSpan) =>
			halfSpan <= 0 ? 0 : Math.Max(0, 1000 - Math.Max(0, distance) * 1000 / halfSpan);

		/// <summary>The flank score of GarrisonFlankRules (capacity x f x g / 1000, at most capacity x 1000) as permille of the capacity. 0 with no capacity.</summary>
		public static int FlankPermille(long flankScore, int maxWeight) =>
			maxWeight <= 0 || flankScore <= 0 ? 0 : (int)Math.Min(1000, flankScore / maxWeight);

		/// <summary>
		/// Share (permille) of the circle of <paramref name="radius"/> cells around (<paramref name="x"/>, <paramref name="y"/>) that no cover reaches: a 5 x 5 lattice over the circle's
		/// bounding square, the points inside the circle, each counted when it is farther than <paramref name="radius"/> from every one of the first <paramref name="count"/> covers.
		/// 1000 with no cover; 0 when the whole circle is covered. No allocation.
		/// </summary>
		public static int CoverageGain(int x, int y, int radius, int[] coverX, int[] coverY, int count)
		{
			if (radius <= 0)
				return 0;

			long rr = (long)radius * radius;
			var inside = 0;
			var open = 0;
			for (var i = 0; i < LatticeSide; i++)
			{
				for (var j = 0; j < LatticeSide; j++)
				{
					var dx = (i - LatticeSide / 2) * radius / (LatticeSide / 2);
					var dy = (j - LatticeSide / 2) * radius / (LatticeSide / 2);
					if ((long)dx * dx + (long)dy * dy > rr)
						continue;

					inside++;
					var px = x + dx;
					var py = y + dy;
					var covered = false;
					for (var k = 0; k < count && !covered; k++)
					{
						long ex = px - coverX[k], ey = py - coverY[k];
						covered = ex * ex + ey * ey <= rr;
					}

					if (!covered)
						open++;
				}
			}

			return inside == 0 ? 0 : open * 1000 / inside;
		}

		/// <summary>(wFlank x flank + wMiddle x middle + wTech x tech + wCover x cover) / 1000; the weights are the learned ga.w_* values (0..1000), the parts are permille.</summary>
		public static long Value(int wFlank, int flank, int wMiddle, int middle, int wTech, int tech, int wCover, int cover) =>
			((long)wFlank * flank + (long)wMiddle * middle + (long)wTech * tech + (long)wCover * cover) / 1000;

		/// <summary>
		/// A probe cell on the crawl corridor: <paramref name="ahead"/> cells along the axis from (<paramref name="fromX"/>, <paramref name="fromY"/>) to (<paramref name="toX"/>, <paramref name="toY"/>)
		/// and <paramref name="side"/> cells to its left (negative = right). False with a zero-length axis. Integer only.
		/// </summary>
		public static bool ProbeCell(int fromX, int fromY, int toX, int toY, int ahead, int side, out int x, out int y)
		{
			long ax = toX - fromX, ay = toY - fromY;
			var len = GarrisonFlankRules.ISqrt(ax * ax + ay * ay);
			if (len <= 0)
			{
				x = fromX;
				y = fromY;
				return false;
			}

			x = (int)(fromX + (ax * ahead - ay * side) / len);
			y = (int)(fromY + (ay * ahead + ax * side) / len);
			return true;
		}
	}
}
