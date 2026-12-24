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
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 8a (row fog_resource_view): what one team knows about the ore, a <see cref="TeamBrain"/> board
	/// (<c>TeamBrain.For(world, player).Board&lt;TeamResourceBoard&gt;()</c>). Bot state, never hashed, host-only. One sparse record per RESOURCE cell:
	/// the type, the amount and the tick a team member last saw the cell. It is seeded from the AUTHORED map (the public start state, tick 0 = "static start") and changed only by
	/// <see cref="Note"/>, which the writer calls for a cell a living member sees NOW. A cell nobody has seen keeps its authored value: the readers never see a live value of an unseen cell.
	/// This class is world-free (cells, types and amounts are passed in), so its rules run in tests. Bounded: the table never exceeds the authored cell count plus <see cref="MaxExtraCells"/>.
	/// </summary>
	public sealed class TeamResourceBoard : IKnownHarvesterOre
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

		/// <summary>Mechanical bound on the dirty queue (cells the resource layer reported as changed and not yet looked at, or not yet seen). A full queue evicts its OLDEST entry for a new event and counts it.</summary>
		public const int MaxDirty = 4096;

		readonly Dictionary<CPos, Record> cells = new();
		readonly List<CPos> order = new(); // the same cells in insertion order: the rotating sweep walks this list
		readonly HashSet<CPos> dirty = new(); // membership of dirtyQueue
		readonly Queue<CPos> dirtyQueue = new(); // FIFO: an entry nobody could see yet goes to the back
		int authoredCount;
		int cursor;

		/// <summary>Grows on every change of the table; 0 before the first. A reader that caches a summary compares it with this.</summary>
		public int Generation { get; private set; }

		/// <summary>Raised when a cell's remembered type or amount changes (a sighting that differs from the record, or a new cell). A reader that caches a scan over the believed ore marks that cell dirty.</summary>
		internal event Action<CPos> BeliefChanged;

		/// <summary>The number of remembered cells.</summary>
		public int Count => cells.Count;

		int positiveCells;
		public bool HasKnownOre => positiveCells > 0;
		public bool HasOreAt(CPos cell) => cells.TryGetValue(cell, out var record) && record.Amount > 0;

		public IEnumerable<KeyValuePair<CPos, string>> PositiveCells()
		{
			if (positiveCells == 0)
				yield break;

			foreach (var cell in order)
			{
				var record = cells[cell];
				if (record.Amount > 0)
					yield return new KeyValuePair<CPos, string>(cell, record.Type);
			}
		}

		/// <summary>How often a new cell was refused because the table was full (one int, reported by the DEV row only).</summary>
		internal int FullRefusals;

		/// <summary>How often the full dirty queue evicted its oldest entry for a new event.</summary>
		internal int DirtyOverflows;

		/// <summary>Changed cells waiting for a sighting or a sweep.</summary>
		internal int DirtyQueued => dirty.Count;

		/// <summary>The tick of the last sweep; -1 = none yet. One sweep per team per tick, whichever member calls first.</summary>
		internal int LastSweepTick = -1;

		/// <summary>Fills the table from the authored map. Called once per team at load, before any bot tick. A second call is ignored (the table is the team's, not the bot's).</summary>
		internal bool Seed(IEnumerable<(CPos Cell, string Type, int Amount)> authored)
		{
			if (authoredCount > 0 || cells.Count > 0)
				return false;

			foreach (var (cell, type, amount) in authored)
				if (type != null && amount > 0 && !cells.ContainsKey(cell))
				{
					cells[cell] = new Record { Type = type, Amount = amount, SeenTick = 0 };
					order.Add(cell);
				}

			authoredCount = cells.Count;
			positiveCells = authoredCount;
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
				positiveCells++;
				order.Add(cell);
				Generation++;
				BeliefChanged?.Invoke(cell);
				return true;
			}

			var next = empty ? new Record { Type = old.Type, Amount = 0, SeenTick = tick } : new Record { Type = type, Amount = amount, SeenTick = tick };
			if (next.Type == old.Type && next.Amount == old.Amount && next.SeenTick == old.SeenTick)
				return false;

			cells[cell] = next;
			if ((old.Amount > 0) != (next.Amount > 0))
				positiveCells += next.Amount > 0 ? 1 : -1;

			if (next.Type != old.Type || next.Amount != old.Amount)
			{
				Generation++;
				BeliefChanged?.Invoke(cell);
			}

			return true;
		}

		/// <summary>The resource layer reported a change at <paramref name="cell"/>. EVENT ONLY: no value is passed or kept; a sweep reads the cell once a member sees it.</summary>
		internal void MarkDirty(CPos cell)
		{
			if (dirty.Contains(cell))
				return;

			if (dirty.Count >= MaxDirty)
			{
				// the exit for an entry nobody ever sees: the oldest one makes room (counted)
				dirty.Remove(dirtyQueue.Dequeue());
				DirtyOverflows++;
			}

			dirty.Add(cell);
			dirtyQueue.Enqueue(cell);
		}

		/// <summary>
		/// One bounded pass, at most once per tick (the first member to call does the team's pass). First the dirty queue, at most <paramref name="budget"/> minus a quarter of it (so the rotating chunk
		/// always advances), then a rotating chunk of the table, up to <paramref name="budget"/> cells in all. A cell is read only when <paramref name="seenNow"/> says some living member sees it now; the
		/// live value is fetched by <paramref name="live"/> AFTER that test and recorded with <see cref="Note"/>. A dirty cell nobody sees now stays queued (to the back) while the table has no record of it
		/// (new ore that grew out of sight is learned when a member comes to see it); a dirty cell that has a record is dropped after one look (the rotating chunk revisits it). Returns the number of
		/// cells visited (0 = already swept this tick or nothing to do).
		/// </summary>
		internal int Sweep(int tick, int budget, Func<CPos, bool> seenNow, Func<CPos, (string Type, int Amount)> live)
		{
			if (tick == LastSweepTick || budget <= 0)
				return 0;

			LastSweepTick = tick;
			var visited = 0;
			var pops = Math.Min(dirtyQueue.Count, budget - Math.Max(1, budget / 4));
			for (var n = 0; n < pops; n++)
			{
				var c = dirtyQueue.Dequeue();
				visited++;
				if (seenNow(c))
				{
					dirty.Remove(c);
					var (type, amount) = live(c);
					Note(c, type, amount, tick);
				}
				else if (cells.ContainsKey(c))
					dirty.Remove(c);
				else
					dirtyQueue.Enqueue(c); // unseen and unknown: wait for a sighting, behind everything else
			}

			var chunk = Math.Min(budget - visited, order.Count);
			for (var i = 0; i < chunk; i++)
			{
				if (cursor >= order.Count)
					cursor = 0;

				var c = order[cursor++];
				visited++;
				if (seenNow(c))
				{
					var (type, amount) = live(c);
					Note(c, type, amount, tick);
				}
			}

			return visited;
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

		/// <summary>What a set of cells holds: the count of cells with a remembered amount, the total amount, the centre (the counted cell nearest the mean), the oldest age and whether any of them was never seen.</summary>
		public readonly struct Summary
		{
			public readonly int Cells;
			public readonly long Amount;
			public readonly CPos Centre;
			public readonly int OldestAgeTicks;
			public readonly bool AnyNeverSeen;

			/// <summary>Every remembered cell of the filtered type in the region, ore or seen-empty (a field the team saw mined out still counts here).</summary>
			public readonly int EverCells;

			/// <summary>Ticks since the least recently seen of those EverCells cells was seen; 0 when there are none.</summary>
			public readonly int OldestEverAgeTicks;

			internal Summary(int cells, long amount, CPos centre, int oldestAgeTicks, bool anyNeverSeen, int everCells = 0, int oldestEverAgeTicks = 0)
			{
				EverCells = everCells;
				OldestEverAgeTicks = oldestEverAgeTicks;
				Cells = cells;
				Amount = amount;
				Centre = centre;
				OldestAgeTicks = oldestAgeTicks;
				AnyNeverSeen = anyNeverSeen;
			}
		}

		/// <summary>
		/// Summarises the remembered cells among <paramref name="cellsOfInterest"/> (cells with no record, an amount of 0, or a type <paramref name="typeFilter"/> refuses do not count; null filter = every type). The centre is the
		/// engine's rule: the counted cell nearest to the mean cell (first in enumeration order on a tie), so it is always a cell that holds resource. The sequence is enumerated twice (it must be repeatable and deterministic).
		/// </summary>
		// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
		internal Summary Summarize(IEnumerable<CPos> cellsOfInterest, int now, Func<string, bool> typeFilter = null)
		{
			var count = 0;
			long amount = 0;
			long sx = 0, sy = 0;
			var oldest = 0;
			var anyNever = false;
			var ever = 0;
			var oldestEver = 0;
			foreach (var c in cellsOfInterest)
			{
				if (!cells.TryGetValue(c, out var r) || (typeFilter != null && !typeFilter(r.Type)))
					continue;

				// Ore or seen-empty alike: the region's memory age, so a field the team saw empty that regrows unseen can draw a look back.
				ever++;
				var everAge = now > r.SeenTick ? now - r.SeenTick : 0;
				if (everAge > oldestEver)
					oldestEver = everAge;

				if (r.Amount <= 0)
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

			if (count == 0)
				return new Summary(0, 0, default, 0, false, ever, oldestEver);

			var mean = new CPos((int)(sx / count), (int)(sy / count));
			var best = default(CPos);
			var bestDist = int.MaxValue;
			foreach (var c in cellsOfInterest)
			{
				if (!cells.TryGetValue(c, out var r) || r.Amount <= 0 || (typeFilter != null && !typeFilter(r.Type)))
					continue;

				var dist = (c - mean).LengthSquared;
				if (dist < bestDist)
				{
					bestDist = dist;
					best = c;
				}
			}

			return new Summary(count, amount, best, oldest, anyNever, ever, oldestEver);
		}
	}
}
