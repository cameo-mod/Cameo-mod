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
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PLACEMENT-SCAN-NARROW-01 (row placement_scan_narrow_01): which cells of the advisor's annulus are worth the full legality test.
	/// It only skips a cell that the full test would refuse, or that the caller drops afterwards, so the caller's list and its order stay the same.
	/// (a) Base contact: a legal cell lies within the building's reach of an actor that gives buildable area. Everything outside those rectangles is skipped.
	/// (b) Reach: the caller keeps only cells near the centre (a support turret: inside its weapon range). Farther cells are skipped, unless "keep" names them.
	/// </summary>
	public sealed class PlacementScanNarrow
	{
		bool[] nearBase = [];
		int originX, originY, side;
		int footMinX, footMinY, footMaxX, footMaxY;
		bool anyTile, baseOnly;
		CPos centre;
		long reachSq;
		Func<CPos, bool> keep;

		/// <summary>
		/// The rings that hold every cell whose centre is within <paramref name="rangeLength"/> of a point inside the centre cell.
		/// The point is at most 0.71 cells from the cell's own centre; two whole cells on top of the rounded-down range cover it.
		/// </summary>
		public static int ReachCells(int rangeLength) => rangeLength / 1024 + 2;

		/// <summary>Starts a scan. Without <paramref name="reachCells"/> and without <see cref="LimitToBase"/> every cell is tested.</summary>
		public void Begin(CPos centre, int maxRadius, CVec[] footprint, int? reachCells, Func<CPos, bool> keep)
		{
			this.centre = centre;
			this.keep = keep;
			reachSq = reachCells is int r ? (long)r * r : long.MaxValue;
			baseOnly = false;
			originX = centre.X - maxRadius;
			originY = centre.Y - maxRadius;
			side = 2 * maxRadius + 1;

			anyTile = footprint.Length > 0;
			footMinX = footMinY = int.MaxValue;
			footMaxX = footMaxY = int.MinValue;
			foreach (var offset in footprint)
			{
				footMinX = Math.Min(footMinX, offset.X);
				footMinY = Math.Min(footMinY, offset.Y);
				footMaxX = Math.Max(footMaxX, offset.X);
				footMaxY = Math.Max(footMaxY, offset.Y);
			}
		}

		/// <summary>From here on only cells near an added provider are tested. For buildings whose base contact is the plain rule only.</summary>
		public void LimitToBase()
		{
			baseOnly = true;
			if (nearBase.Length < side * side)
				nearBase = new bool[side * side];
			else
				Array.Clear(nearBase, 0, side * side);
		}

		/// <summary>An actor that gives buildable area and stands inside the rectangle from <paramref name="min"/> to <paramref name="max"/>, both included.</summary>
		public void AddProvider(CPos min, CPos max, int adjacent)
		{
			if (!anyTile)
				return;

			// Some footprint tile (cell + offset) must be within "adjacent" of some provider cell on both axes.
			var fromX = Math.Max(0, min.X - footMaxX - adjacent - originX);
			var toX = Math.Min(side - 1, max.X - footMinX + adjacent - originX);
			var fromY = Math.Max(0, min.Y - footMaxY - adjacent - originY);
			var toY = Math.Min(side - 1, max.Y - footMinY + adjacent - originY);
			if (fromX > toX)
				return;

			for (var y = fromY; y <= toY; y++)
				Array.Fill(nearBase, true, y * side + fromX, toX - fromX + 1);
		}

		/// <summary>The annulus runs outwards: true = neither this cell nor a later one is wanted.</summary>
		public bool Past(CPos cell) => keep == null && (cell - centre).LengthSquared > reachSq;

		/// <summary>True = run the full legality test on this cell.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public bool Tests(CPos cell)
		{
			if (baseOnly)
			{
				var x = cell.X - originX;
				var y = cell.Y - originY;
				if (x >= 0 && y >= 0 && x < side && y < side && !nearBase[y * side + x])
					return false;
			}

			return (cell - centre).LengthSquared <= reachSq || (keep != null && keep(cell));
		}
	}
}
