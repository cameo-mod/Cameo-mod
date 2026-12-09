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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TARGET-PRIO TP-3: the per-unit eDPS kernel (design TARGET_PRIO_01 section 3.4, 02 F8). Each unit fires at the
	/// candidate it damages most. Order: highest effective damage per tick, then least overkill on the next volley,
	/// then nearest, then lowest actor id. Pure. With the allocator on it is only the fallback for a shooter the plan
	/// leaves without a target (06 4.5); with the allocator off it replaces the old time-to-kill pick (row tp_edps_kernel).
	/// </summary>
	public static class TargetPrioKernel
	{
		/// <summary>
		/// Index of the pick, or -1 when the unit damages none of the candidates (an eDPS of 0 or less = cannot hit or
		/// cannot reach). <paramref name="overkill"/> is max(0, volley damage - shown health) per candidate.
		/// </summary>
		public static int Pick(int count, ReadOnlySpan<long> edps, ReadOnlySpan<long> overkill, ReadOnlySpan<long> distSq, ReadOnlySpan<uint> ids)
		{
			var best = -1;
			for (var k = 0; k < count; k++)
			{
				if (edps[k] <= 0)
					continue;

				if (best < 0 || Before(k, best, edps, overkill, distSq, ids))
					best = k;
			}

			return best;
		}

		static bool Before(int x, int y, ReadOnlySpan<long> edps, ReadOnlySpan<long> overkill, ReadOnlySpan<long> distSq, ReadOnlySpan<uint> ids)
		{
			if (edps[x] != edps[y])
				return edps[x] > edps[y];

			if (overkill[x] != overkill[y])
				return overkill[x] < overkill[y];

			if (distSq[x] != distSq[y])
				return distSq[x] < distSq[y];

			return ids[x] < ids[y];
		}
	}
}
