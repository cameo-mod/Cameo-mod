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
	// TACMAP-SPIKE-01 S1: the terrain passability fill as a resumable cursor. The cells are visited lazily in the caller's order
	// (no list is materialized), one fixed-size unit of work per Step, so the work per tick is deterministic and independent of
	// machine speed. The visit has no RNG and no shared state, so the result is identical to a single synchronous pass for any unit size.
	internal sealed class TopologyPassabilityCursor
	{
		readonly IEnumerator<CPos> cells;
		readonly Func<CPos, bool> passable;
		bool done;
		int visited;

		public TopologyPassabilityCursor(IEnumerable<CPos> cells, Func<CPos, bool> passable)
		{
			if (cells == null)
				throw new ArgumentNullException(nameof(cells));

			this.cells = cells.GetEnumerator();
			this.passable = passable ?? throw new ArgumentNullException(nameof(passable));
		}

		public bool Done => done;

		public int Visited => visited;

		// Visits up to unitCells more cells in order and reports each (cell, passable) to the sink. Returns the number visited.
		public int Step(int unitCells, Action<CPos, bool> sink)
		{
			var start = visited;
			var end = visited + Math.Max(1, unitCells);
			while (!done && visited < end)
			{
				if (!cells.MoveNext())
				{
					done = true;
					break;
				}

				var c = cells.Current;
				sink(c, passable(c));
				visited++;
			}

			return visited - start;
		}
	}

	// TACMAP-SPIKE-01 S1, Luna FIX (a) / Orchestrator ruling: a watched cell (bridge terrain, or a bridge actor footprint cell) is
	// recorded with the value the fill read for it. Every step re-reads the recorded cells BEFORE it visits more cells; a recorded
	// cell that no longer matches means the partial snapshot mixes states, so the run is discarded (Restart) and the caller starts
	// a fresh fill. The check is bounded by the number of watched cells (bridges), never by the map size.
	internal sealed class SpreadFillRun
	{
		public enum StepResult { Advanced, Done, Restart }

		readonly TopologyPassabilityCursor cursor;
		readonly Func<CPos, bool> passable;
		readonly Func<CPos, bool> watched;
		readonly List<(CPos Cell, bool Passable)> recorded = [];

		public SpreadFillRun(IEnumerable<CPos> cells, Func<CPos, bool> passable, Func<CPos, bool> watched)
		{
			this.passable = passable ?? throw new ArgumentNullException(nameof(passable));
			this.watched = watched ?? throw new ArgumentNullException(nameof(watched));
			cursor = new TopologyPassabilityCursor(cells, passable);
		}

		public bool Done => cursor.Done;

		public int Visited => cursor.Visited;

		public int WatchedCount => recorded.Count;

		public StepResult Advance(int unitCells, Action<CPos, bool> sink)
		{
			foreach (var (cell, value) in recorded)
				if (passable(cell) != value)
					return StepResult.Restart;

			cursor.Step(unitCells, (c, p) =>
			{
				sink(c, p);
				if (watched(c))
					recorded.Add((c, p));
			});

			return cursor.Done ? StepResult.Done : StepResult.Advanced;
		}
	}
}
