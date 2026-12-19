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

using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 8a (row fog_resource_view): what one team knows about the ore, a <see cref="TeamBrain"/> board
	/// (<c>TeamBrain.For(world, player).Board&lt;TeamResourceBoard&gt;()</c>). Bot state, never hashed, host-only. One sparse record per RESOURCE cell:
	/// the type, the amount and the tick a team member last saw the cell. It is seeded from the AUTHORED map (the public start state, tick 0 = "static start") and changed only by
	/// <see cref="Note"/>, which the writer calls for a cell a living member sees NOW. A cell nobody has seen keeps its authored value: the readers never see a live value of an unseen cell.
	/// This class is world-free (cells, types and amounts are passed in), so its rules run in tests. Bounded: the table never exceeds the authored cell count plus <see cref="MaxExtraCells"/>.
	/// </summary>
	public sealed class TeamResourceBoard
	{
		/// <summary>Mechanical bound on cells that appear beyond the authored set (ore spread seen later). A full table refuses new cells and counts it; it is not a behaviour number.</summary>
		public const int MaxExtraCells = 16384;

		/// <summary>One remembered cell. <see cref="SeenTick"/> 0 = never seen by the team (the authored start value).</summary>
		public struct Record
		{
			public string Type;
			public int Amount;
			public int SeenTick;
		}

		readonly Dictionary<CPos, Record> cells = new();
		int authoredCount;

		/// <summary>Grows on every change of the table; 0 before the first. A reader that caches a summary compares it with this.</summary>
		public int Generation { get; private set; }

		/// <summary>The number of remembered cells.</summary>
		public int Count => cells.Count;

		/// <summary>How often a new cell was refused because the table was full (one int, reported by the DEV row only).</summary>
		internal int FullRefusals;

		/// <summary>Fills the table from the authored map. Called once per team at load, before any bot tick. A second call is ignored (the table is the team's, not the bot's).</summary>
		internal bool Seed(IEnumerable<(CPos Cell, string Type, int Amount)> authored)
		{
			if (authoredCount > 0 || cells.Count > 0)
				return false;

			foreach (var (cell, type, amount) in authored)
				if (type != null && amount > 0)
					cells[cell] = new Record { Type = type, Amount = amount, SeenTick = 0 };

			authoredCount = cells.Count;
			Generation++;
			return true;
		}

		/// <summary>
		/// A living member sees <paramref name="cell"/> now: record its live type and amount (<paramref name="type"/> null or <paramref name="amount"/> 0 = seen empty, which is remembered
		/// as an amount of 0 for a cell already in the table). A seen-empty cell that was never in the table adds nothing. True when the table changed.
		/// </summary>
		internal bool Note(CPos cell, string type, int amount, int tick)
		{
			if (tick <= 0)
				tick = 1; // 0 is reserved for "never seen"

			var empty = type == null || amount <= 0;
			if (!cells.TryGetValue(cell, out var old))
			{
				if (empty)
					return false;

				if (cells.Count >= authoredCount + MaxExtraCells)
				{
					FullRefusals++;
					return false;
				}

				cells[cell] = new Record { Type = type, Amount = amount, SeenTick = tick };
				Generation++;
				return true;
			}

			var next = empty ? new Record { Type = old.Type, Amount = 0, SeenTick = tick } : new Record { Type = type, Amount = amount, SeenTick = tick };
			if (next.Type == old.Type && next.Amount == old.Amount && next.SeenTick == old.SeenTick)
				return false;

			cells[cell] = next;
			if (next.Type != old.Type || next.Amount != old.Amount)
				Generation++;

			return true;
		}

		/// <summary>The remembered record of a cell (false = no resource known there). <paramref name="ageTicks"/> counts from the last sighting; a never-seen cell ages from tick 0.</summary>
		internal bool TryAt(CPos cell, int now, out string type, out int amount, out int ageTicks)
		{
			if (!cells.TryGetValue(cell, out var r))
			{
				type = null;
				amount = 0;
				ageTicks = 0;
				return false;
			}

			type = r.Type;
			amount = r.Amount;
			ageTicks = now > r.SeenTick ? now - r.SeenTick : 0;
			return true;
		}

		/// <summary>True when the team has never seen the cell (its record is the authored start value).</summary>
		internal bool NeverSeen(CPos cell) => cells.TryGetValue(cell, out var r) && r.SeenTick == 0;

		/// <summary>What a set of cells holds: the count of cells with a remembered amount, the total amount, the centre (mean cell), the oldest age and whether any of them was never seen.</summary>
		public readonly struct Summary
		{
			public readonly int Cells;
			public readonly long Amount;
			public readonly CPos Centre;
			public readonly int OldestAgeTicks;
			public readonly bool AnyNeverSeen;

			internal Summary(int cells, long amount, CPos centre, int oldestAgeTicks, bool anyNeverSeen)
			{
				Cells = cells;
				Amount = amount;
				Centre = centre;
				OldestAgeTicks = oldestAgeTicks;
				AnyNeverSeen = anyNeverSeen;
			}
		}

		/// <summary>Summarises the remembered cells among <paramref name="cellsOfInterest"/> (cells with no record or an amount of 0 do not count). No allocation beyond the enumerator.</summary>
		internal Summary Summarize(IEnumerable<CPos> cellsOfInterest, int now)
		{
			var count = 0;
			long amount = 0;
			long sx = 0, sy = 0;
			var oldest = 0;
			var anyNever = false;
			foreach (var c in cellsOfInterest)
			{
				if (!cells.TryGetValue(c, out var r) || r.Amount <= 0)
					continue;

				count++;
				amount += r.Amount;
				sx += c.X;
				sy += c.Y;
				var age = now > r.SeenTick ? now - r.SeenTick : 0;
				if (age > oldest)
					oldest = age;

				if (r.SeenTick == 0)
					anyNever = true;
			}

			return count == 0
				? new Summary(0, 0, default, 0, false)
				: new Summary(count, amount, new CPos((int)(sx / count), (int)(sy / count)), oldest, anyNever);
		}
	}
}
