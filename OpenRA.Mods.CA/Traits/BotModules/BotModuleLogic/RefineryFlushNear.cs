#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PLANNER-FLUSH-COST-01: per field the number of near building tiles and the two change keys of <see cref="RefineryFlushSites"/>, kept until something they are made of changes:
	/// the building tiles (compared by content once per replan), the field's cell collection or the margin. The answer is always the one a full read gives.
	/// The caller never changes a cell collection in place: a changed field is a new collection.
	/// </summary>
	public sealed class RefineryFlushNear
	{
		public readonly record struct Near(int Count, long CellsKey, long FrontierKey);

		readonly record struct Scan(IReadOnlyCollection<CPos> Cells, int Revision, int Margin, Near Near);

		readonly Dictionary<long, Scan> scans = new();
		readonly List<CPos> scratch = new();
		CPos[] tiles = Array.Empty<CPos>();
		int revision;

		/// <summary>How many fields were read in full; for the tests.</summary>
		public int Reads { get; private set; }

		/// <summary>The building tiles of this replan. Other tiles, or the same ones in another order, start a new revision.</summary>
		public void UseTiles(IReadOnlyList<CPos> current)
		{
			if (tiles.SequenceEqual(current))
				return;

			tiles = current.ToArray();
			revision++;
		}

		public Near Read(long key, IReadOnlyCollection<CPos> cells, int margin)
		{
			var known = scans.TryGetValue(key, out var scan) && ReferenceEquals(scan.Cells, cells);
			if (known && scan.Revision == revision && scan.Margin == margin)
				return scan.Near;

			Reads++;
			scratch.Clear();
			RefineryFlushSites.NearTiles(cells, tiles, margin, scratch);
			var near = new Near(scratch.Count, known ? scan.Near.CellsKey : RefineryFlushSites.CellsKeyOf(cells), RefineryFlushSites.CellsKeyOf(scratch));
			scans[key] = new Scan(cells, revision, margin, near);
			return near;
		}
	}
}
