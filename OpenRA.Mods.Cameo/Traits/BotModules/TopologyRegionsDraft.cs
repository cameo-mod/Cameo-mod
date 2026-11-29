#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// TACMAP-SPIKE-01 S2 slice 3: the regions half of the topology, built into a draft (double buffer). The region units fill this
	// object while the live topology is still in use; the swap at Done assigns its lists and layer by reference (O(1), no cell work).
	internal sealed class TopologyRegionsDraft
	{
		public TopologyRegionsDraft(Map map)
		{
			RegionIdByCell = new CellLayer<int>(map);
		}

		public List<Zone> Regions { get; } = [];

		public List<ZoneGateCorridor> GateCorridors { get; } = [];

		public CellLayer<int> RegionIdByCell { get; set; }

		public HashSet<CPos> RegionBarrier { get; set; } = [];
	}
}
