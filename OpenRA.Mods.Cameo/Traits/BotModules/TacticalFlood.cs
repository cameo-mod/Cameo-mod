#region Copyright & License Information
/*
 * Copyright (c) The Cameo Developers (see AUTHORS)
 * This file is part of Cameo, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Threading;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// ALLOC-GC-01 batch 5 (pending/ALLOC_GC_01_DESIGN_FABLE_01.md row 14): the flood fills of the tactical map, moved out of TacticalMapBotModule
	// so they can be tested on a plain grid and can borrow their sets. Before, one territory rebuild allocated the claimed / mine / theirs sets and
	// the walk queue (up to TerritoryCellCap = 40,000 cells each: large-object-heap arrays that only a gen2 collection frees), each door measure copied
	// the whole territory into a fresh set, and every chokepoint test built its own visited set. Same cells, same order, same answers.

	/// <summary>The two terrain questions a flood asks. A struct, so the generic floods below compile to direct calls.</summary>
	internal interface ITacticalTerrain
	{
		bool InMap(CPos cell);
		bool Passable(CPos cell);
	}

	/// <summary>The tactical map's own terrain test (the former TacticalMapBotModule.IsPassable): inside the map, then the frozen snapshot, else the locomotor.</summary>
	internal readonly struct TacticalTerrainView : ITacticalTerrain
	{
		readonly Map map;
		readonly CellLayer<bool> passability;
		readonly Locomotor locomotor;

		public TacticalTerrainView(Map map, CellLayer<bool> passability, Locomotor locomotor)
		{
			this.map = map;
			this.passability = passability;
			this.locomotor = locomotor;
		}

		public bool InMap(CPos cell) => map.Contains(cell);

		public bool Passable(CPos cell)
		{
			if (!map.Contains(cell))
				return false;

			if (passability != null)
				return passability[cell];

			return locomotor != null && locomotor.MovementCostForCell(cell) != short.MaxValue;
		}
	}

	/// <summary>
	/// The sets and queues of the floods. One instance is shared by the whole process through a single-slot pool: a bot that wants one takes it
	/// (the slot is empty while it is in use), so a second taker, or a flood reached from inside another, simply gets a fresh instance and nothing is
	/// ever shared between two live floods. Each flood clears what it uses when it starts and nobody keeps a reference past its own call.
	/// Bound (ALLOC-GC-01 rule): an instance whose sets grew past <see cref="RetainCells"/> is not returned to the pool, so no
	/// unbounded permanent large-object buffer exists. The default territory cap (40,000) stays under it.
	/// </summary>
	internal sealed class TacticalFloodScratch
	{
		internal const int RetainCells = 65536;

		static TacticalFloodScratch pooled;

		// Territory walk.
		internal readonly HashSet<CPos> Claimed = new();
		internal readonly HashSet<CPos> Theirs = new();
		internal readonly Queue<(CPos Cell, bool Mine, int Dist)> Walk = new();

		// Chokepoint access test and door ground measure.
		internal readonly HashSet<CPos> Visited = new();
		internal readonly Queue<CPos> Fifo = new();
		internal readonly List<CPos> Seeds = new(3);

		internal static TacticalFloodScratch Rent() => Interlocked.Exchange(ref pooled, null) ?? new TacticalFloodScratch();

		internal void Return()
		{
			if (ShouldRetain())
				Interlocked.CompareExchange(ref pooled, this, null);
		}

		internal bool ShouldRetain() => Claimed.Count <= RetainCells && Theirs.Count <= RetainCells && Visited.Count <= RetainCells;
	}

	internal static class TacticalFlood
	{
		/// <summary>
		/// Claims ground by a race: own cells and remembered enemy cells are seeded into one breadth-first walk and whichever side reaches a cell
		/// first keeps it (see TacticalMapBotModule.RebuildTerritory). Own cells are added straight into <paramref name="territory"/> (which the
		/// caller has cleared; before, they went through a third set and a UnionWith into the empty territory, which gives the same insertion order).
		/// The enemy claim stays in <c>scratch.Theirs</c> for the caller's door pass. <paramref name="horizon"/> is cleared here.
		/// </summary>
		internal static void Claim<T>(
			TacticalFloodScratch scratch, T terrain, HashSet<CPos> ownCells, HashSet<CPos> enemyCells, HashSet<CPos> gate,
			int unopposedLimit, int cap, HashSet<CPos> territory, HashSet<CPos> horizon)
			where T : struct, ITacticalTerrain
		{
			var claimed = scratch.Claimed;
			var theirs = scratch.Theirs;
			var queue = scratch.Walk;
			claimed.Clear();
			theirs.Clear();
			queue.Clear();

			foreach (var cell in ownCells)
				if (terrain.InMap(cell) && claimed.Add(cell))
				{
					territory.Add(cell);
					queue.Enqueue((cell, true, 0));
				}

			foreach (var cell in enemyCells)
				if (terrain.InMap(cell) && claimed.Add(cell))
				{
					theirs.Add(cell);
					queue.Enqueue((cell, false, 0));
				}

			// Where the walk ran out of budget rather than out of ground (see RebuildTerritory).
			horizon.Clear();

			while (queue.Count > 0)
			{
				var (cell, isMine, dist) = queue.Dequeue();
				if (dist >= unopposedLimit || claimed.Count >= cap)
				{
					if (isMine)
						horizon.Add(cell);

					continue;
				}

				foreach (var dir in CVec.Directions)
				{
					var next = cell + dir;
					if (!terrain.InMap(next) || !terrain.Passable(next) || gate.Contains(next) || !claimed.Add(next))
						continue;

					if (isMine)
						territory.Add(next);
					else
						theirs.Add(next);

					queue.Enqueue((next, isMine, dist + 1));
				}
			}
		}

		/// <summary>
		/// Does the ground beyond a chokepoint lead anywhere (the former HasRealAccessBeyond): flood from the far side with the local pinch line blocked
		/// and say yes when it reaches a remembered enemy building, or, with none known, <paramref name="beyondLimit"/> cells.
		/// The pinch barrier only ever seeded the visited set, so its cells go straight into it.
		/// </summary>
		// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
		internal static bool AccessBeyond<T>(
			TacticalFloodScratch scratch, T terrain, CPos reference, CPos chokepoint, HashSet<CPos> enemyBuildings, int beyondLimit, int cellCap)
			where T : struct, ITacticalTerrain
		{
			var hasEnemyBuildings = enemyBuildings.Count > 0;
			var forward = chokepoint - reference;
			if (forward.LengthSquared == 0)
				return true;

			var perp = Math.Abs(forward.X) < Math.Abs(forward.Y) ? new CVec(1, 0) : new CVec(0, 1);
			const int MaxPinch = 16;
			var visited = scratch.Visited;
			var queue = scratch.Fifo;
			var seeds = scratch.Seeds;
			visited.Clear();
			queue.Clear();
			seeds.Clear();

			visited.Add(chokepoint);
			for (var sign = 1; sign >= -1; sign -= 2)
			{
				for (var k = 1; k <= MaxPinch; k++)
				{
					var c = chokepoint + perp * (sign * k);
					if (!terrain.InMap(c) || !terrain.Passable(c))
						break;

					visited.Add(c);
				}
			}

			if (forward.X != 0)
				seeds.Add(chokepoint + new CVec(Math.Sign(forward.X), 0));
			if (forward.Y != 0)
				seeds.Add(chokepoint + new CVec(0, Math.Sign(forward.Y)));
			if (forward.X != 0 && forward.Y != 0)
				seeds.Add(chokepoint + new CVec(Math.Sign(forward.X), Math.Sign(forward.Y)));

			foreach (var seed in seeds)
			{
				if (!terrain.InMap(seed) || !terrain.Passable(seed) || !visited.Add(seed))
					continue;

				queue.Enqueue(seed);
			}

			var farCount = 0;
			while (queue.Count > 0)
			{
				var cell = queue.Dequeue();
				if (hasEnemyBuildings && enemyBuildings.Contains(cell))
					return true;

				farCount++;
				if (!hasEnemyBuildings && farCount >= beyondLimit)
					return true;

				// Hard safety cap (see HasRealAccessBeyond).
				if (farCount >= cellCap)
					return false;

				foreach (var dir in CVec.Directions)
				{
					var next = cell + dir;
					if (!terrain.InMap(next) || !terrain.Passable(next) || !visited.Add(next))
						continue;

					queue.Enqueue(next);
				}
			}

			return false;
		}

		/// <summary>
		/// Ground just outside a door, counted up to <paramref name="cap"/> cells (the former GroundBeyondDoor). The flood may not enter the door
		/// itself or any territory cell; before, that was a copy of the whole territory made for every door, now it is a lookup in the territory set.
		/// </summary>
		internal static int GroundBeyond<T>(
			TacticalFloodScratch scratch, T terrain, List<CPos> run, List<CPos> outside, HashSet<CPos> territory, int cap)
			where T : struct, ITacticalTerrain
		{
			var visited = scratch.Visited;
			var queue = scratch.Fifo;
			visited.Clear();
			queue.Clear();

			foreach (var cell in run)
				visited.Add(cell);

			foreach (var cell in outside)
				if (!territory.Contains(cell) && visited.Add(cell))
					queue.Enqueue(cell);

			var count = 0;
			while (queue.Count > 0 && count < cap)
			{
				var cell = queue.Dequeue();
				count++;

				foreach (var dir in CVec.Directions)
				{
					var next = cell + dir;
					if (!terrain.InMap(next) || !terrain.Passable(next) || territory.Contains(next) || !visited.Add(next))
						continue;

					queue.Enqueue(next);
				}
			}

			return count;
		}
	}
}
