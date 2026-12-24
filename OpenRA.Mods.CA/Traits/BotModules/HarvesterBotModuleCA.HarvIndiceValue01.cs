#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string HarvIndiceValue01 = "harv_indice_value_01";
	}

	public partial class HarvesterBotModuleCA
	{
		AblationLatch ablateHarvIndiceValue;

		bool HarvIndiceValueOn => Info.HarvIndiceValue && !ablateHarvIndiceValue.Off(player, AblationIds.HarvIndiceValue01);

		// One count per assignment pass. The index is already scoped to own refinery actors.
		Dictionary<int2, int> HarvIndiceRefineryCounts()
		{
			var counts = new Dictionary<int2, int>();
			foreach (var refinery in refineries.Actors)
			{
				if (refinery.Owner != player || !refinery.IsInWorld || refinery.IsDead
					|| !refinery.Info.HasTraitInfo<RefineryInfo>() || refinery.Info.HasTraitInfo<BaseBuildingInfo>())
					continue;

				var region = resourceMapModule.FindClosestIndiceFromCPos(refinery.Location);
				if (region != null)
					counts[region.IndiceIndex] = counts.GetValueOrDefault(region.IndiceIndex) + 1;
			}

			return counts;
		}

		// A mixed field can retain its cheaper workers. Intake still asks with the price of the incoming worker.
		Dictionary<int2, int> HarvIndiceCheapestOccupants()
		{
			var prices = new Dictionary<int2, int>();
			foreach (var actor in harvesters.Keys)
			{
				if (actor.Owner != player || !actor.IsInWorld || actor.IsDead)
					continue;

				var region = resourceMapModule.FindClosestIndiceFromCPos(actor.Location);
				if (region == null)
					continue;

				var price = HarvesterValueOf(actor.Info.Name);
				if (!prices.TryGetValue(region.IndiceIndex, out var old) || price < old)
					prices[region.IndiceIndex] = price;
			}

			return prices;
		}
	}
}
