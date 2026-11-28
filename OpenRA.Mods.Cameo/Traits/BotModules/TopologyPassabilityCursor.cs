#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits
{
	// TACMAP-SPIKE-01 S1: the terrain passability fill as a resumable cursor. The cells are visited in a fixed order (the caller's
	// list), one fixed-size unit of work per Step, so the work per tick is deterministic and independent of machine speed. The
	// visit has no RNG and no shared state, so the result is identical to a single synchronous pass for any unit size.
	internal sealed class TopologyPassabilityCursor
	{
		readonly IReadOnlyList<CPos> cells;
		readonly Func<CPos, bool> passable;
		int cursor;

		public TopologyPassabilityCursor(IReadOnlyList<CPos> cells, Func<CPos, bool> passable)
		{
			this.cells = cells ?? throw new ArgumentNullException(nameof(cells));
			this.passable = passable ?? throw new ArgumentNullException(nameof(passable));
		}

		public bool Done => cursor >= cells.Count;

		public int Visited => cursor;

		public int Total => cells.Count;

		// Visits up to unitCells more cells in order and reports each (cell, passable) to the sink. Returns the number visited.
		public int Step(int unitCells, Action<CPos, bool> sink)
		{
			var end = Math.Min(cells.Count, cursor + Math.Max(1, unitCells));
			var start = cursor;
			for (; cursor < end; cursor++)
			{
				var c = cells[cursor];
				sink(c, passable(c));
			}

			return cursor - start;
		}
	}
}
