#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// FIELD-ORDER-VALUE-01 stage S2a (row field_order_crawl_01): the crawl's field value. The field loop scored a field by its resource CELLS, so a blue field
	/// counted like an ore field of the same size. With the switch on the cells are scaled by the value of the resource on them: the mean value of one unit
	/// around the field's first-seen centre, read from the authored map and ResourceValues (public map data, the same reading as stage S1), against the cheapest
	/// resource of the rules. Everything that ranks crawl fields reads this one number (the score, the three-field window, the MCV site), so the order is one.
	/// The number measures income per harvester load, not the credits lying on the field. The weight is learned (field.crawl_value_weight_pct). Off = the cell count, unchanged.
	/// </summary>
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateFieldCrawl;
		bool FieldCrawlValueOn => Info.FieldOrderCrawlValue && !ablateFieldCrawl.Off(player, AblationIds.FieldOrderCrawl01);

		// Resource index -> (credits of one unit, full density of a cell); built once. Null = not built; empty = the rules name no resource value.
		Dictionary<byte, (int Value, int Density)> fieldUnitValues;
		int fieldUnitBase;

		// Per resource-map field: the per-mille worth of its resource, read once (the authored map does not change).
		readonly Dictionary<int, int> fieldWorthPermille = new();
		int fieldCrawlWeightTick = -1;
		int fieldCrawlWeight;

		int FieldCrawlWeight()
		{
			var tick = world.WorldTick;
			if (fieldCrawlWeightTick < 0 || tick - fieldCrawlWeightTick >= FieldScoreCA.RefreshTicks)
			{
				fieldCrawlWeightTick = tick;
				fieldCrawlWeight = RefineryLearn.Resolve(RefineryKnobs, FieldScoreCA.CrawlWeightKnob, Info.FieldOrderCrawlWeightPercent,
					FieldScoreCA.MinCrawlWeight, FieldScoreCA.MaxCrawlWeight);
			}

			return fieldCrawlWeight;
		}

		/// <summary>The value the crawl scores field <paramref name="index"/> with: <paramref name="cells"/> with the row off, else the cells scaled by the resource's worth.</summary>
		int FieldWorth(int index, CPos centre, int cells)
		{
			if (cells <= 0 || !FieldCrawlValueOn)
				return cells;

			if (!fieldWorthPermille.TryGetValue(index, out var permille))
				fieldWorthPermille[index] = permille = FieldWorthPermilleAt(centre);

			return FieldScoreCA.Worth(cells, permille, FieldCrawlWeight());
		}

		/// <summary>The largest worth among the fields seen so far, in the scale of <see cref="FieldWorth"/> (the largest cell count with the row off): the MCV's full-field test compares like with like.</summary>
		int FieldWorthMax()
		{
			var max = 0;
			foreach (var pair in initialCells)
			{
				var worth = initialCenters.TryGetValue(pair.Key, out var centre) ? FieldWorth(pair.Key, centre, pair.Value) : pair.Value;
				if (worth > max)
					max = worth;
			}

			return max;
		}

		int FieldWorthPermilleAt(CPos centre)
		{
			if (fieldUnitValues == null)
			{
				fieldUnitValues = new Dictionary<byte, (int Value, int Density)>();
				fieldUnitBase = 0;
				var layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
				var values = player.PlayerActor.Info.TraitInfoOrDefault<PlayerResourcesInfo>()?.ResourceValues;
				if (layer != null && values != null)
					foreach (var (type, value) in values)
					{
						if (value <= 0 || !layer.Info.TryGetResourceIndex(type, out var resourceIndex))
							continue;

						if (!fieldUnitValues.TryGetValue(resourceIndex, out var known) || value > known.Value)
							fieldUnitValues[resourceIndex] = (value, layer.GetMaxDensity(type));

						if (fieldUnitBase == 0 || value < fieldUnitBase)
							fieldUnitBase = value;
					}
			}

			if (fieldUnitValues.Count == 0 || resourceMap == null)
				return 1000;

			// The square the resource map scans for one field (its stride radius), around the first-seen centre.
			var radius = resourceMap.Info.ResourceMapStrideRadius;
			var map = world.Map;
			long credits = 0;
			long units = 0;
			for (var y = centre.Y - radius; y <= centre.Y + radius; y++)
				for (var x = centre.X - radius; x <= centre.X + radius; x++)
				{
					var c = new CPos(x, y);
					if (!map.Contains(c) || !fieldUnitValues.TryGetValue(map.Resources[c].Type, out var r))
						continue;

					credits += (long)r.Value * r.Density;
					units += r.Density;
				}

			return FieldScoreCA.WorthPermille(FieldScoreCA.MeanValue(credits, units), fieldUnitBase);
		}
	}
}
