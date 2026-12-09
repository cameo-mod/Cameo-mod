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
	/// ARMY-BLOB-01 F1b (pure, row tl_push_progress). Playtest 12-09B: the push stalled in the own base. The order rally was the leader's
	/// staging cell at home, so "arrived" meant "still at home", and nothing checked that a pushed blob moved toward its target.
	/// </summary>
	public static class TeamLeadPush
	{
		const int CellUnits = 1024;

		/// <summary>The nearest of <paramref name="buildings"/> lies within <paramref name="clearCells"/> of <paramref name="p"/>.</summary>
		public static bool InBase(WPos p, IReadOnlyList<WPos> buildings, int clearCells)
		{
			var reach = (long)Math.Max(0, clearCells) * CellUnits;
			var reachSq = reach * reach;
			for (var i = 0; i < buildings.Count; i++)
			{
				long dx = buildings[i].X - p.X, dy = buildings[i].Y - p.Y;
				if (dx * dx + dy * dy <= reachSq)
					return true;
			}

			return false;
		}

		/// <summary>
		/// The rally moved out of the allied base: unchanged when it is already clear of every allied building, or when the target itself is inside
		/// the base (a defence: the rally stays). Else the first point clear of the base on the line from the rally to the target, walked one cell
		/// at a time, but never past <paramref name="maxPercent"/> of that line (the cap point is the rally then: still forward, never at the target).
		/// </summary>
		public static WPos RallyOutOfBase(WPos rally, WPos target, IReadOnlyList<WPos> buildings, int clearCells, int maxPercent)
		{
			if (!InBase(rally, buildings, clearCells) || InBase(target, buildings, clearCells))
				return rally;

			var line = target - rally;
			var length = (long)line.HorizontalLength;
			var cap = length * Math.Clamp(maxPercent, 0, 100) / 100;
			if (length <= 0 || cap <= 0)
				return rally;

			for (var walked = (long)CellUnits; walked < cap; walked += CellUnits)
			{
				var p = new WPos(rally.X + (int)(line.X * walked / length), rally.Y + (int)(line.Y * walked / length), rally.Z);
				if (!InBase(p, buildings, clearCells))
					return p;
			}

			return new WPos(rally.X + (int)(line.X * cap / length), rally.Y + (int)(line.Y * cap / length), rally.Z);
		}

		/// <summary>
		/// A squad of the pushed order reports its nearest unit's distance (world units) to the order target. Progress = a new best by at least
		/// <paramref name="stepCells"/>, or a squad in a fight; a new target (TargetSeq) restarts the track. True = progress noted now.
		/// </summary>
		public static bool Note(TeamLeadOrder order, int dist, bool fighting, int now, int stepCells)
		{
			if (order.PushBestSeq != order.TargetSeq)
			{
				order.PushBestSeq = order.TargetSeq;
				order.PushBestDist = dist;
				order.PushProgressTick = now;
				return true;
			}

			var step = (long)Math.Max(1, stepCells) * CellUnits;
			var advanced = (long)dist + step <= order.PushBestDist;
			if (advanced)
				order.PushBestDist = dist;

			if (!advanced && !fighting)
				return false;

			order.PushProgressTick = now;
			return true;
		}

		/// <summary>The pushed blob made no progress for <paramref name="stallTicks"/> (counted from the push when nothing was ever reported). 0 or less = never.</summary>
		public static bool Stalled(int now, int pushTick, int progressTick, int stallTicks) =>
			stallTicks > 0 && pushTick >= 0 && now - Math.Max(pushTick, progressTick) > stallTicks;
	}
}
