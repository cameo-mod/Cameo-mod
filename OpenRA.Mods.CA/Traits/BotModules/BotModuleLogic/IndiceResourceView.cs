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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BWM step 5 slice 8a (row fog_resource_view): what the bot's team remembers about the valuable ore of one resource-map region, as the planner and the harvester read it instead of the live
	/// <c>ResourceCellsCount</c> / <c>ResourceCellsCenter</c>. Cells = remembered cells with ore; Centre = the counted cell nearest the mean (the engine's rule); OldestAgeTicks = ticks since the
	/// least recently seen counted cell was seen (a never-seen cell ages from tick 0); AnyNeverSeen = some counted cell is still the authored start value.
	/// </summary>
	public readonly struct IndiceResourceView
	{
		public readonly int Cells;
		public readonly long Amount;
		public readonly CPos Centre;
		public readonly int OldestAgeTicks;
		public readonly bool AnyNeverSeen;

		/// <summary>Slice 8d: every remembered valuable-type cell of the region, ore or seen-empty (EverCells above Cells = the team has seen part of the field mined out).</summary>
		public readonly int EverCells;

		/// <summary>Slice 8d: ticks since the least recently seen of the EverCells cells was seen (0 = none). Unlike OldestAgeTicks it also ages a field the team saw fully empty.</summary>
		public readonly int OldestEverAgeTicks;

		public IndiceResourceView(int cells, long amount, CPos centre, int oldestAgeTicks, bool anyNeverSeen, int everCells = 0, int oldestEverAgeTicks = 0)
		{
			EverCells = everCells;
			OldestEverAgeTicks = oldestEverAgeTicks;
			Cells = cells;
			Amount = amount;
			Centre = centre;
			OldestAgeTicks = oldestAgeTicks;
			AnyNeverSeen = anyNeverSeen;
		}

		public bool HasResourceCells => Cells > 0;
	}
}
