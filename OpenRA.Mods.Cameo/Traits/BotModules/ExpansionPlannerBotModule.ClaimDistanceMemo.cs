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
			int version;
			CPos[] anchors;
			CPos[] footprint;
			CPos[][] fields;
			(int[] Anchors, int[] Fields) distances;

			public (int[] Anchors, int[] Fields) Get(int geometryVersion, IReadOnlyList<CPos> anchorCells,
				IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells, int fieldCount, IReadOnlyList<CPos> buildingTiles)
			{
				// The topology revision is a fast rejection. It is not proof of equality:
				// field contents and the footprint itself must match the saved values.
				if (anchors != null && geometryVersion == version && fieldCount == distances.Fields.Length &&
					anchors.SequenceEqual(anchorCells) && footprint.SequenceEqual(buildingTiles) && SameFields(fieldCells))
					return distances;

				distances = Measure(anchorCells, fieldCells, fieldCount, buildingTiles);
				anchors = anchorCells.ToArray();
				footprint = buildingTiles.ToArray();
				fields = fieldCells.Select(cells => cells?.ToArray()).ToArray();
				version = geometryVersion;
				return distances;
			}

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

			[MethodImpl(MethodImplOptions.AggressiveOptimization)]
			public static (int[] Anchors, int[] Fields) Measure(IReadOnlyList<CPos> anchorCells,
				IReadOnlyList<IReadOnlyCollection<CPos>> fieldCells, int fieldCount, IReadOnlyList<CPos> buildingTiles)
			{
				var anchorDistances = new int[anchorCells.Count];
				for (var a = 0; a < anchorCells.Count; a++)
				{
					var nearest = int.MaxValue;
					foreach (var tile in buildingTiles)
						nearest = Math.Min(nearest, (tile - anchorCells[a]).Length);
					anchorDistances[a] = nearest;
				}

				var fieldDistances = new int[fieldCount];
				Array.Fill(fieldDistances, int.MaxValue);
				for (var f = 0; f < fieldCells.Count; f++)
				{
					var cells = fieldCells[f];
					if (cells == null || cells.Count == 0)
						continue;

					var nearest = int.MaxValue;
					foreach (var tile in buildingTiles)
						foreach (var cell in cells)
							nearest = Math.Min(nearest, (tile - cell).Length);
					fieldDistances[f] = nearest;
				}

				return (anchorDistances, fieldDistances);
			}
		}
	}
}
