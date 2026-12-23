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
using System.Collections.Frozen;
using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// DEPOT-BEHIND-FRONT-01 (USER 12-22; row depot_behind_front_01): the one service depot stands just behind the front defences, not at the very front.
	// Pure geometry over cells the bot already has, no threat map. The axis runs from the base to the front. A cell's depth is its projection on that
	// axis (integers, in axis units). The line is the forward-most own ground defence within 45 degrees of the axis; with none, the front-defence cell.
	public static class DepotSetbackCA
	{
		public const string Knob = "bb.depot_setback_cells";
		public const int MinCells = 1;
		public const int MaxCells = 12;

		// Above the crawl rank (bits 40-41), below "no free approach" (bit 48).
		public const long FrontBit = 1L << 47;

		// Sites with no legal one behind the line are ordered by cells beyond the line (high part), then by distance to the wanted spot (low part).
		public const int MaxBeyond = 2047;
		const int DistanceBits = 20;

		// Half width of the small site rectangle searched first, around the wanted spot.
		const int ProbeRadius = 2;

		public readonly record struct Line(CPos Home, CVec Axis, long Depth, CPos Target, int Length);

		public static long Depth(CPos home, CVec axis, CPos cell) =>
			(long)(cell.X - home.X) * axis.X + (long)(cell.Y - home.Y) * axis.Y;

		public static bool InCone(CPos home, CVec axis, CPos cell)
		{
			var forward = Depth(home, axis, cell);
			var side = (long)(cell.X - home.X) * axis.Y - (long)(cell.Y - home.Y) * axis.X;
			return forward > 0 && Math.Abs(side) <= forward;
		}

		/// <summary>Null when there is no front or no direction to it.</summary>
		public static Line? Find(CPos home, CPos? front, IEnumerable<CPos> defences, int setback)
		{
			if (front is not CPos aim || aim == home)
				return null;

			var axis = aim - home;
			CPos? anchor = null;
			var depth = 0L;
			foreach (var cell in defences)
			{
				if (!InCone(home, axis, cell))
					continue;

				var d = Depth(home, axis, cell);
				if (anchor == null || d > depth || (d == depth && (cell - aim).LengthSquared < (anchor.Value - aim).LengthSquared))
				{
					anchor = cell;
					depth = d;
				}
			}

			if (anchor == null)
			{
				anchor = aim;
				depth = Depth(home, axis, aim);
			}

			var length = Math.Max(1, Exts.ISqrt(axis.LengthSquared, Exts.ISqrtRoundMode.Nearest));
			var cells = Math.Clamp(setback, MinCells, MaxCells);
			var target = anchor.Value - new CVec(Round(axis.X * cells, length), Round(axis.Y * cells, length));
			return new Line(home, axis, depth, target, length);
		}

		static int Round(int value, int by) => value >= 0 ? (value + by / 2) / by : -((-value + by / 2) / by);

		/// <summary>True iff every occupied tile of the footprint is strictly behind the line.</summary>
		public static bool Behind(in Line line, CPos origin, FrozenDictionary<CVec, FootprintCellType> shape)
		{
			foreach (var tile in shape)
				if (tile.Value != FootprintCellType.Empty && Depth(line.Home, line.Axis, origin + tile.Key) >= line.Depth)
					return false;

			return true;
		}

		/// <summary>Whole cells by which the forward-most tile of the footprint is beyond the line (0 = on it or behind it).</summary>
		public static int CellsBeyond(in Line line, CPos origin, FrozenDictionary<CVec, FootprintCellType> shape)
		{
			var excess = 0L;
			foreach (var tile in shape)
				if (tile.Value != FootprintCellType.Empty)
					excess = Math.Max(excess, Depth(line.Home, line.Axis, origin + tile.Key) - line.Depth);

			return (int)(excess / line.Length);
		}

		public static int DistanceSq(in Line line, CPos origin, CVec size) =>
			(origin + new CVec(size.X / 2, size.Y / 2) - line.Target).LengthSquared;

		/// <summary>
		/// The ordering key of a depot site, smaller wins (Orchestrator 12-22). A site with a free approach always beats one without. Then a site
		/// behind the line, nearest to the wanted spot at the learned distance. With none behind: the site closest to the line, then nearest to the
		/// wanted spot. Crawl progress does not order depot sites; the planned-plan rank is never taken.
		/// </summary>
		public static long Merit(bool behind, int rank, int cellsBeyond, int distance, bool recentLoss, bool noAccess)
		{
			if (rank == 3)
				return long.MaxValue;

			if (behind)
				return CrawlPlacementOrder.Preference(0, 0, distance, recentLoss, noAccess);

			var key = (Math.Min(cellsBeyond, MaxBeyond) << DistanceBits) + Math.Min(distance, (1 << DistanceBits) - 1);
			return CrawlPlacementOrder.Preference(0, 0, key, recentLoss, noAccess) + FrontBit;
		}

		/// <summary>The rectangle of depot origins around the wanted spot.</summary>
		public static PlaceAnywhereCA.Rect Probe(in Line line, CVec size) =>
			new(line.Target.X - size.X / 2 - ProbeRadius, line.Target.Y - size.Y / 2 - ProbeRadius, 2 * ProbeRadius + 1, 2 * ProbeRadius + 1);
	}
}
