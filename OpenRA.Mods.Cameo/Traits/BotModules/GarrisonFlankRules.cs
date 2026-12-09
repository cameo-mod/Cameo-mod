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
	/// GARRISON-FLANK-01 (USER_GARRISON_ANALYSIS_01): pure scoring of a neutral garrisonable against the crawl axis. All integers, cells. The USER garrisoned the houses
	/// 22-30 cells ahead of the base edge and 0-10 cells beside the crawl axis, before the crawl reached them. Order only: a score of 0 never removes a candidate.
	/// </summary>
	public static class GarrisonFlankRules
	{
		/// <summary>Integer square root (floor), for the axis length; no floating point in the sim.</summary>
		public static int ISqrt(long v)
		{
			if (v <= 0)
				return 0;

			long x = v, y = (x + 1) / 2;
			while (y < x)
			{
				x = y;
				y = (x + v / x) / 2;
			}

			return (int)x;
		}

		/// <summary>
		/// The house's position along the axis <paramref name="from"/> to <paramref name="to"/> (ahead, negative = behind <paramref name="from"/>) and its distance from the axis line
		/// (side, >= 0), in cells. A zero-length axis answers (0, 0) with ok = false.
		/// </summary>
		public static bool AheadSide(int fromX, int fromY, int toX, int toY, int houseX, int houseY, out int ahead, out int side)
		{
			long ax = toX - fromX, ay = toY - fromY;
			var len = ISqrt(ax * ax + ay * ay);
			if (len <= 0)
			{
				ahead = 0;
				side = 0;
				return false;
			}

			long rx = houseX - fromX, ry = houseY - fromY;
			ahead = (int)((rx * ax + ry * ay) / len);
			side = (int)(Math.Abs(rx * ay - ry * ax) / len);
			return true;
		}

		/// <summary>
		/// capacity x f(ahead) x g(side): f falls linearly from 1 at <paramref name="lead"/> cells ahead to 0 at <paramref name="window"/> cells either side, g from 1 on the axis to 0 at
		/// <paramref name="sideTol"/> cells. 0 outside either window or with a bad window.
		/// </summary>
		public static long Score(int maxWeight, int ahead, int side, int lead, int window, int sideTol)
		{
			if (maxWeight <= 0 || window <= 0 || sideTol <= 0)
				return 0;

			var f = Math.Max(0, 1000 - Math.Abs(ahead - lead) * 1000 / window);
			var g = Math.Max(0, 1000 - side * 1000 / sideTol);
			return (long)maxWeight * f * g / 1000;
		}
	}
}
