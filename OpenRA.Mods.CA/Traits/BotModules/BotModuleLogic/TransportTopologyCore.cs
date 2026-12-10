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
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 3 (S3a): the world-free core of the transport topology. Built once from two sets of passable cells and a height function.
	/// The rules are the ones FransStrategicMapBotModule applies to the cells a bot has explored, applied here to every cell of the map:
	/// components by a flood over the four cardinal neighbours, seeds in (X, Y) order, ids from 1; a step between two cells whose height differs by more than 1 is refused
	/// when the map has terrain height; a shore pair is a naval cell and any of its eight neighbours that has a landmass id; nothing is thinned.
	/// Pure and deterministic: the same input gives the same ids and the same lists.
	/// </summary>
	public sealed class TransportTopologyCore
	{
		static readonly CVec[] Cardinal = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };

		readonly Dictionary<CPos, int> landmassByCell = new();
		readonly Dictionary<CPos, int> navalRegionByCell = new();
		readonly Dictionary<int, BotShoreAccess[]> shoreByLandmass = new();
		readonly HashSet<(CPos Ground, CPos Naval)> pairs = new();
		readonly HashSet<CPos> handoffNavalCells = new();

		public IReadOnlyList<BotShoreAccess> ShoreAccess { get; private set; } = Array.Empty<BotShoreAccess>();
		public int LandmassCount { get; private set; }
		public int NavalRegionCount { get; private set; }

		/// <summary>
		/// <paramref name="groundCells"/> and <paramref name="navalCells"/>: the cells passable to the ground and to the naval probe (terrain only).
		/// <paramref name="heightOf"/>: the terrain height of a cell, or null for a map without terrain height (no step is then refused).
		/// </summary>
		public static TransportTopologyCore Build(IEnumerable<CPos> groundCells, IEnumerable<CPos> navalCells, Func<CPos, int> heightOf)
		{
			var core = new TransportTopologyCore();
			var ground = new HashSet<CPos>(groundCells);
			var naval = new HashSet<CPos>(navalCells);
			core.LandmassCount = Components(ground, core.landmassByCell, heightOf);
			core.NavalRegionCount = Components(naval, core.navalRegionByCell, heightOf);

			var all = new List<BotShoreAccess>();
			foreach (var navalCell in naval.OrderBy(c => c.X).ThenBy(c => c.Y))
			{
				var navalRegionId = core.navalRegionByCell[navalCell];
				for (var dy = -1; dy <= 1; dy++)
				{
					for (var dx = -1; dx <= 1; dx++)
					{
						if (dx == 0 && dy == 0)
							continue;

						var groundCell = navalCell + new CVec(dx, dy);
						if (core.landmassByCell.TryGetValue(groundCell, out var landmassId))
							all.Add(new BotShoreAccess(landmassId, navalRegionId, groundCell, navalCell));
					}
				}
			}

			foreach (var group in all.GroupBy(a => a.GroundLandmassId))
				core.shoreByLandmass[group.Key] = group
					.OrderBy(a => a.NavalRegionId)
					.ThenBy(a => a.NavalCell.X).ThenBy(a => a.NavalCell.Y)
					.ThenBy(a => a.GroundCell.X).ThenBy(a => a.GroundCell.Y)
					.ToArray();

			core.ShoreAccess = all
				.OrderBy(a => a.GroundLandmassId)
				.ThenBy(a => a.NavalRegionId)
				.ThenBy(a => a.NavalCell.X).ThenBy(a => a.NavalCell.Y)
				.ThenBy(a => a.GroundCell.X).ThenBy(a => a.GroundCell.Y)
				.ToArray();

			foreach (var a in all)
			{
				core.pairs.Add((a.GroundCell, a.NavalCell));
				core.handoffNavalCells.Add(a.NavalCell);
			}

			return core;
		}

		static int Components(HashSet<CPos> passable, Dictionary<CPos, int> componentByCell, Func<CPos, int> heightOf)
		{
			var nextId = 1;
			var queue = new Queue<CPos>();
			foreach (var start in passable.OrderBy(c => c.X).ThenBy(c => c.Y))
			{
				if (componentByCell.ContainsKey(start))
					continue;

				var id = nextId++;
				componentByCell[start] = id;
				queue.Enqueue(start);
				while (queue.Count > 0)
				{
					var current = queue.Dequeue();
					foreach (var offset in Cardinal)
					{
						var next = current + offset;
						if (!passable.Contains(next) || componentByCell.ContainsKey(next))
							continue;

						if (heightOf != null && Math.Abs(heightOf(current) - heightOf(next)) > 1)
							continue;

						componentByCell[next] = id;
						queue.Enqueue(next);
					}
				}
			}

			return nextId - 1;
		}

		public bool TryGetGroundLandmassId(CPos cell, out int landmassId) => landmassByCell.TryGetValue(cell, out landmassId);

		public bool TryGetNavalRegionId(CPos cell, out int navalRegionId) => navalRegionByCell.TryGetValue(cell, out navalRegionId);

		public IReadOnlyList<BotShoreAccess> ShoreAccessOf(int groundLandmassId) =>
			shoreByLandmass.TryGetValue(groundLandmassId, out var access) ? access : Array.Empty<BotShoreAccess>();

		public bool IsShorePair(CPos groundCell, CPos navalCell) => pairs.Contains((groundCell, navalCell));

		/// <summary>The naval cell of at least one shore pair.</summary>
		public bool IsHandoffNavalCell(CPos navalCell) => handoffNavalCells.Contains(navalCell);

		/// <summary>The handoff naval cells among <paramref name="candidates"/> (the caller's annulus), in (X, Y) order.</summary>
		public IEnumerable<CPos> HandoffNavalCellsAmong(IEnumerable<CPos> candidates) =>
			candidates.Where(handoffNavalCells.Contains).Distinct().OrderBy(c => c.X).ThenBy(c => c.Y);
	}
}
