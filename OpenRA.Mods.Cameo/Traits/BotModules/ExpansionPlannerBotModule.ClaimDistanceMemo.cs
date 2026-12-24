// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		readonly ClaimDistanceMemo claimDistanceMemo = new();

		sealed class ClaimDistanceMemo
		{
#if CAMEO_DEV_LOGGING
			public readonly OrderCostDev Cost = new();
#endif
			int version;
			CPos[] anchors;
			CPos[] footprint;
			CPos[][] fields;
			(int[] Anchors, int[] Fields) distances;

			// PLANNER-COST-02: per target (the anchors, then the fields) the smallest squared distance to a building tile and one tile that has it, and the tiles these were
			// measured against. int.MaxValue = nothing measured.
			int[] squares;
			CPos[] nearest;
			HashSet<CPos> standing = new();
			HashSet<CPos> arriving = new();
			readonly List<CPos> added = new();

			public (int[] Anchors, int[] Fields) Get(int geometryVersion, IReadOnlyList<CPos> anchorCells,
				IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells, int fieldCount, IReadOnlyList<CPos> buildingTiles)
			{
				// The topology revision is a fast rejection. It is not proof of equality:
				// field contents and the footprint itself must match the saved values.
				var sameTargets = anchors != null && fieldCount == distances.Fields.Length && anchors.SequenceEqual(anchorCells) && SameFields(fieldCells);
				if (sameTargets && geometryVersion == version && footprint.SequenceEqual(buildingTiles))
					return distances;

#if CAMEO_DEV_LOGGING
				if (Cost.Active)
					Cost.MissStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
				// PLANNER-COST-02: the change is read from the tiles themselves, the saved ones against the current ones, so no building event can be missed. A target whose nearest
				// tile still stands only looks at the added tiles; one that lost it looks at all of them. Other anchors or fields, or a new game, measure everything.
				var savedAnchors = sameTargets ? anchors : anchorCells.ToArray();
				var savedFields = sameTargets ? fields : fieldCells.Select(cells => cells?.ToArray()).ToArray();
				anchors = null;
				if (!sameTargets)
				{
					squares = Unmeasured(savedAnchors.Length + savedFields.Length);
					nearest = new CPos[squares.Length];
					standing.Clear();
				}

				footprint = buildingTiles.ToArray();
				arriving.Clear();
				added.Clear();
				foreach (var tile in footprint)
					if (arriving.Add(tile) && !standing.Contains(tile))
						added.Add(tile);

				(standing, arriving) = (arriving, standing);
				Measure(savedAnchors, savedFields, footprint, added.ToArray(), standing, squares, nearest);
				distances = Lengths(squares, savedAnchors.Length, savedFields.Length, fieldCount);
				fields = savedFields;
				version = geometryVersion;
				anchors = savedAnchors;
				return distances;
			}

			// REF_PUMP_COST_01: only the anchor and building coordinates determine these distances.
			// An empty footprint ranks as zero in FieldOrder, not the memo's missing-distance sentinel.
			public IReadOnlyList<int> MatchingRanks(IReadOnlyList<CPos> anchorCells, IReadOnlyList<CPos> tiles) =>
				anchors != null && tiles.Count > 0 && anchors.SequenceEqual(anchorCells) && footprint.SequenceEqual(tiles)
					? distances.Anchors : null;

			bool SameFields(IReadOnlyList<IReadOnlyCollection<CPos>> current)
			{
				if (fields.Length != current.Count)
					return false;

				for (var i = 0; i < fields.Length; i++)
				{
					var saved = fields[i];
					var cells = current[i];
					if (saved == null ? cells != null : cells == null || !saved.SequenceEqual(cells))
						return false;
				}

				return true;
			}

			/// <summary>Everything measured once, for the claim orders that keep nothing.</summary>
			public static (int[] Anchors, int[] Fields) Measure(IReadOnlyList<CPos> anchorCells,
				IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells, int fieldCount, IReadOnlyList<CPos> buildingTiles)
			{
				var squares = Unmeasured(anchorCells.Count + fieldCells.Count);
				Measure(anchorCells, fieldCells, buildingTiles as CPos[] ?? buildingTiles.ToArray(), Array.Empty<CPos>(), null, squares, new CPos[squares.Length]);
				return Lengths(squares, anchorCells.Count, fieldCells.Count, fieldCount);
			}

			static int[] Unmeasured(int targets)
			{
				var squares = new int[targets];
				Array.Fill(squares, int.MaxValue);
				return squares;
			}

			// PLANNER-COST-01: Length is the rounded-down root of LengthSquared and never falls while that rises, so the smallest Length is the root of the smallest
			// LengthSquared. One root per result instead of one per pair of tile and cell; the numbers are the same (PlannerCost01Test).
			static (int[] Anchors, int[] Fields) Lengths(int[] squares, int anchorCount, int recordedFields, int fieldCount)
			{
				var anchorDistances = new int[anchorCount];
				for (var a = 0; a < anchorCount; a++)
					anchorDistances[a] = squares[a] == int.MaxValue ? int.MaxValue : Exts.ISqrt(squares[a]);

				var fieldDistances = Unmeasured(fieldCount);
				for (var f = 0; f < recordedFields; f++)
					if (squares[anchorCount + f] != int.MaxValue)
						fieldDistances[f] = Exts.ISqrt(squares[anchorCount + f]);

				return (anchorDistances, fieldDistances);
			}

			/// <summary>Brings every target up to date with <paramref name="tiles"/>, the current ones; <paramref name="added"/> are those of them that were not there before, and
			/// <paramref name="standing"/> is the current set. Which of several equally near tiles is kept does not matter: only the distance is ever read.</summary>
			[MethodImpl(MethodImplOptions.AggressiveOptimization)]
			static void Measure(IReadOnlyList<CPos> anchorCells, IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells, CPos[] tiles, CPos[] added,
				HashSet<CPos> standing, int[] squares, CPos[] nearest)
			{
				for (var t = 0; t < squares.Length; t++)
				{
					var field = t - anchorCells.Count;
					var cells = field < 0 ? null : fieldCells[field];
					if (field >= 0 && (cells == null || cells.Count == 0))
						continue;

					var best = squares[t];
					var bestTile = nearest[t];
					var scan = added;
					if (best == int.MaxValue || !standing.Contains(bestTile))
					{
						best = int.MaxValue;
						scan = tiles;
					}

					if (field < 0)
					{
						var anchor = anchorCells[t];
						foreach (var tile in scan)
						{
							var square = (tile - anchor).LengthSquared;
							if (square < best)
							{
								best = square;
								bestTile = tile;
							}
						}
					}
					else if (scan.Length > 0)
						foreach (var cell in cells)
							foreach (var tile in scan)
							{
								var square = (tile - cell).LengthSquared;
								if (square < best)
								{
									best = square;
									bestTile = tile;
								}
							}

					squares[t] = best;
					nearest[t] = bestTile;
				}
			}
		}
	}
}
