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
	/// <summary>What a fleeing harvester heads for. Old = the retreat as before.</summary>
	public enum HarvFleeGoal { Old, Dock, OwnDefence, Guard, SafeCell }

	/// <summary>HARV-HIT-FAR-GUARD-01 part A: the pure decisions of a harvester's flight. No world.</summary>
	public static class HarvFleeCA
	{
		public static bool InReach(CPos cell, CPos threat, int reachCells) => (cell - threat).LengthSquared <= reachCells * reachCells;

		/// <summary>True when the straight leg from <paramref name="from"/> to <paramref name="to"/> comes within the threat's reach and closer to it than the truck is now.</summary>
		public static bool Passes(CPos from, CPos to, CPos threat, int reachCells)
		{
			long dx = to.X - from.X, dy = to.Y - from.Y;
			long wx = threat.X - from.X, wy = threat.Y - from.Y;
			var dot = wx * dx + wy * dy;
			if (dot <= 0)
				return false;

			var ww = wx * wx + wy * wy;
			var dd = dx * dx + dy * dy;
			var limit = Math.Min((long)reachCells * reachCells + 1, ww);
			if (dot >= dd)
			{
				long ex = threat.X - to.X, ey = threat.Y - to.Y;
				return ex * ex + ey * ey < limit;
			}

			return ww * dd - dot * dot < limit * dd;
		}

		// The vector stretched or shrunk so its longer axis is length cells (integers only).
		static CVec Scaled(CVec v, int length)
		{
			var longest = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
			return longest == 0 ? CVec.Zero : new CVec(v.X * length / longest, v.Y * length / longest);
		}

		/// <summary>Where to stand under an own gun: on the truck's side of it, well inside its range; behind it when that side is nearer the threat.</summary>
		public static CPos CoverPoint(CPos cover, CPos truck, CPos? threat, int coverCells)
		{
			var depth = Math.Max(1, coverCells / 2);
			var toTruck = truck - cover;
			var point = Math.Max(Math.Abs(toTruck.X), Math.Abs(toTruck.Y)) <= depth ? truck : cover + Scaled(toTruck, depth);
			if (threat.HasValue && (point - threat.Value).LengthSquared < (cover - threat.Value).LengthSquared)
				point = cover + Scaled(cover - threat.Value, depth);

			return point;
		}

		/// <summary>Cells away from the threat: straight, half left, half right, left, right.</summary>
		public static CPos[] AwayCells(CPos truck, CPos threat, int cells)
		{
			var v = truck - threat;
			if (v == CVec.Zero)
				return Array.Empty<CPos>();

			return new[]
			{
				truck + Scaled(v, cells),
				truck + Scaled(new CVec(v.X - v.Y, v.X + v.Y), cells),
				truck + Scaled(new CVec(v.X + v.Y, v.Y - v.X), cells),
				truck + Scaled(new CVec(-v.Y, v.X), cells),
				truck + Scaled(new CVec(v.Y, -v.X), cells)
			};
		}

		/// <summary>An own harvester died at or near the cell within the window.</summary>
		public static bool NearLoss(CPos cell, IReadOnlyList<(CPos Cell, int Tick)> losses, int now, int windowTicks, int radiusCells)
		{
			for (var i = 0; i < losses.Count; i++)
				if (now - losses[i].Tick < windowTicks && InReach(cell, losses[i].Cell, radiusCells))
					return true;

			return false;
		}

		/// <summary>The route cost of one cell. A cell that brings the truck closer to the seen attacker inside its reach is never entered; a cell of a known
		/// firing envelope is entered only by a truck that already stands in one (it has to get out).</summary>
		public static int CellCost(CPos cell, CPos start, CPos? threat, int reachCells, Func<CPos, bool> lethal, int invalid, int penalty)
		{
			if (cell == start)
				return 0;

			if (threat.HasValue && InReach(cell, threat.Value, reachCells) && (cell - threat.Value).LengthSquared < (start - threat.Value).LengthSquared)
				return invalid;

			if (!lethal(cell))
				return 0;

			return lethal(start) ? penalty : invalid;
		}

		/// <summary>Move waypoints of a path that runs from the start to the goal: every step-th cell, then the goal.</summary>
		public static List<CPos> Waypoints(IReadOnlyList<CPos> path, int step)
		{
			var list = new List<CPos>();
			step = Math.Max(1, step);
			for (var i = step; i < path.Count - 1; i += step)
				list.Add(path[i]);

			if (path.Count > 0)
				list.Add(path[path.Count - 1]);

			return list;
		}

		/// <summary>The first goal that fits. Docks are read for a loaded truck only; cover and away cells only as far as needed.</summary>
		public static (HarvFleeGoal Goal, int Dock, CPos Cell) Choose(bool loaded, IEnumerable<CPos> docks, Func<CPos, bool> safe,
			IEnumerable<(CPos Point, bool Guard)> cover, int coverTries, IEnumerable<CPos> away, Func<CPos, CPos?> standAt)
		{
			if (loaded)
			{
				var index = 0;
				foreach (var entrance in docks)
				{
					if (safe(entrance))
						return (HarvFleeGoal.Dock, index, entrance);

					index++;
				}
			}

			var tries = 0;
			foreach (var (point, guard) in cover)
			{
				if (tries++ >= coverTries)
					break;

				if (standAt(point) is CPos cell)
					return (guard ? HarvFleeGoal.Guard : HarvFleeGoal.OwnDefence, -1, cell);
			}

			foreach (var point in away)
				if (standAt(point) is CPos cell)
					return (HarvFleeGoal.SafeCell, -1, cell);

			return (HarvFleeGoal.Old, -1, default);
		}

		public static string GoalName(HarvFleeGoal goal) => goal switch
		{
			HarvFleeGoal.Dock => "dock",
			HarvFleeGoal.OwnDefence => "own_defence",
			HarvFleeGoal.Guard => "guard",
			HarvFleeGoal.SafeCell => "safe_cell",
			_ => "old_goal"
		};

		/// <summary>One cheap armed unit alone is a scout: it takes two, or one worth the given share of the harvester.</summary>
		public static bool CountsAsRaid(int closing, int value, int harvesterValue, int loneValuePct) =>
			closing >= 2 || (closing == 1 && (long)value * 100 >= (long)harvesterValue * loneValuePct);
	}

	/// <summary>The "heading in" test of DEFENCE-ON-SIGHT-01 (same watch and closing distances) for harvest fields: per field and enemy, the farthest
	/// distance since it was first seen. An enemy that is not looked at again is forgotten.</summary>
	public sealed class HarvFleeSight
	{
		readonly Dictionary<(int2 Field, uint Enemy), (int Farthest, int Look)> followed = [];
		readonly List<(int2 Field, uint Enemy)> gone = [];
		int look;

		public void StartLook() => look++;

		public bool Heading(int2 field, uint enemy, int cells, int nearCells)
		{
			if (cells > DefenceSightGate.WatchCells(nearCells))
				return false;

			var key = (field, enemy);
			var far = followed.TryGetValue(key, out var s) && s.Farthest > cells ? s.Farthest : cells;
			followed[key] = (far, look);
			return cells <= Math.Max(1, nearCells) || far - cells >= DefenceSightGate.ClosingCells(nearCells);
		}

		public void EndLook()
		{
			foreach (var pair in followed)
				if (pair.Value.Look != look)
					gone.Add(pair.Key);

			foreach (var key in gone)
				followed.Remove(key);

			gone.Clear();
		}
	}
}
