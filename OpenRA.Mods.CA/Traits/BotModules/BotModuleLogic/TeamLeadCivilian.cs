#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-BLOB-01 F1a (pure): which garrisoned civilian building blocks a push. Orchestrator ruling 12-09: the USER garrisons
	/// civilian buildings to hold a flank, so such a building is a real enemy position, but it is the team target only when nothing
	/// else is known or when it blocks the push line (home to target) or sits within its garrison's reach of that line.
	/// </summary>
	public static class TeamLeadCivilian
	{
		/// <summary>
		/// Squared horizontal distance from <paramref name="p"/> to the segment <paramref name="a"/>-<paramref name="b"/>, and the position
		/// of the nearest point along it in per-mille (0 = at <paramref name="a"/>, 1000 = at <paramref name="b"/>).
		/// </summary>
		public static long SegmentDistSq(WPos a, WPos b, WPos p, out int alongPermille)
		{
			long dx = b.X - a.X, dy = b.Y - a.Y;
			long px = p.X - a.X, py = p.Y - a.Y;
			var len = dx * dx + dy * dy;
			if (len == 0)
			{
				alongPermille = 0;
				return px * px + py * py;
			}

			var dot = px * dx + py * dy;
			var t = Math.Clamp(dot * 1000 / len, 0, 1000);
			alongPermille = (int)t;
			var cx = dx * t / 1000 - px;
			var cy = dy * t / 1000 - py;
			return cx * cx + cy * cy;
		}

		/// <summary>
		/// The blocking building among <paramref name="candidates"/>: within <paramref name="blockCells"/> cells of the line from
		/// <paramref name="home"/> to <paramref name="target"/>, the first one along the line (the push meets it first); ties by id.
		/// -1 = none blocks.
		/// </summary>
		public static int PickBlocking(WPos home, WPos target, IReadOnlyList<(uint Id, WPos Pos)> candidates, int blockCells)
		{
			var reach = (long)Math.Max(0, blockCells) * 1024;
			var reachSq = reach * reach;
			var best = -1;
			var bestAlong = int.MaxValue;
			for (var i = 0; i < candidates.Count; i++)
			{
				var d = SegmentDistSq(home, target, candidates[i].Pos, out var along);
				if (d > reachSq)
					continue;

				if (along < bestAlong || (along == bestAlong && candidates[i].Id < candidates[best].Id))
				{
					best = i;
					bestAlong = along;
				}
			}

			return best;
		}

		/// <summary>
		/// Civilian-last over the known enemy buildings per seat: garrisoned civilians (<paramref name="isCivilian"/>) are dropped while any other building is
		/// known (a seat left with none drops out); when only civilians are known, they all stay. Order kept.
		/// </summary>
		public static Dictionary<TKey, List<(uint Id, WPos Pos)>> CivilianLast<TKey>(Dictionary<TKey, List<(uint Id, WPos Pos)>> known, Func<uint, bool> isCivilian)
		{
			var others = new Dictionary<TKey, List<(uint Id, WPos Pos)>>();
			foreach (var kv in known)
				foreach (var b in kv.Value)
				{
					if (isCivilian(b.Id))
						continue;

					if (!others.TryGetValue(kv.Key, out var list))
						others[kv.Key] = list = new List<(uint Id, WPos Pos)>();
					list.Add(b);
				}

			return others.Count > 0 ? others : known;
		}
	}
}
