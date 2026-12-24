#region Copyright & License Information
/*
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// Deterministic next-larger stable-ID cursor over a strictly increasing snapshot.
	/// Owner resets it when the index space changes; a new evaluation begins on any candidate-set change.
	/// Budget exhaustion is not a verdict about any unvisited sector.
	/// </summary>
	public sealed class BotSectorCursor
	{
		bool hasLast;
		int last;
		int left;

		public void Reset() { hasLast = false; left = 0; }

		public void BeginEvaluation(int candidateCount, int budget)
		{
			left = Math.Min(Math.Max(0, candidateCount), Math.Max(0, budget));
		}

		public bool TryNext(IReadOnlyList<int> sortedIds, out int sectorId)
		{
			sectorId = default;
			if (left == 0 || sortedIds == null || sortedIds.Count == 0)
				return false;

			var lo = 0;
			var hi = sortedIds.Count;
			if (hasLast)
			{
				while (lo < hi)
				{
					var mid = lo + (hi - lo) / 2;
					if (sortedIds[mid] <= last)
						lo = mid + 1;
					else
						hi = mid;
				}
			}

			sectorId = sortedIds[lo == sortedIds.Count ? 0 : lo];
			last = sectorId;
			hasLast = true;
			left--;
			return true;
		}
	}
}
