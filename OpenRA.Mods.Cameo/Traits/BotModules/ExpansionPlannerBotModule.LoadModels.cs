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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// PERF-EXP-ENG-01 item 4 (row perf_exp_load_models; UNIFIED_PERF_CONSOLIDATION_PLAN_01 N9, PERF rule: no call >= 5 ms after tick 10). The first replan (about tick 250) built two
	// static models inside one bot tick: the refinery field model (a map-wide resource scan and a flood fill) and the refinery-demand zone model. Both read the map's resources
	// and the neutral spreader actors, which are public map data. With the row on they are built in the loading screen. At the first replan the same two reads are made again
	// and compared with what the load model was built from: equal means the load model IS what the replan would have built (the builders are deterministic), different means the
	// map changed in between (a spreader grew a cell) and the load model is dropped, so the replan builds as before. The result is therefore identical with the row on or off.
	public partial class ExpansionPlannerBotModule
	{
		bool loadModelPending;
		bool loadModelBuilding;
		List<CPos> loadCells;
		List<CPos> loadSpreaders;
		int loadZoneCount;
		int loadZonePoints;

		/// <summary>The load model is the replan's model when the valuable cells and the spreader cells read the same now as when it was built. Pure.</summary>
		internal static bool LoadModelStillValid(IReadOnlyList<CPos> builtCells, IReadOnlyList<CPos> cellsNow, IReadOnlyList<CPos> builtSpreaders, IReadOnlyList<CPos> spreadersNow) =>
			builtCells.SequenceEqual(cellsNow) && builtSpreaders.SequenceEqual(spreadersNow);

		void WarmModelsAtLoad()
		{
			// A human seat or a bot the planner is not enabled for never builds the models, and the replan that would use them never runs.
			if (!Info.PerfLoadModels || !player.IsBot || !Info.FieldCoverage || !Info.DriveRefineries || fields != null)
				return;

			var layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			var valuable = self.Info.TraitInfos<ResourceMapBotModuleInfo>().FirstOrDefault()?.ValuableResourceTypes;
			if (layer == null || valuable == null || valuable.Count == 0)
				return;

			loadModelBuilding = true;
			try
			{
				loadCells = ValuableCells(layer, valuable, world.Map);
				loadSpreaders = SpreaderCells();
				fields = ResourceFields(loadCells).Select((component, i) => new RefineryField(i, component)).ToList();
				if (Info.RefDemand)
					EnsureZoneModel(loadSpreaders);
			}
			finally
			{
				loadModelBuilding = false;
			}

			loadModelPending = true;
		}

		// Called once, from EnsureFieldModel, at the first use of the field model. Success keeps the load model; failure drops everything built at load.
		void CheckLoadModel()
		{
			loadModelPending = false;
			var layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			var valuable = resourceMap?.Info.ValuableResourceTypes;
			var valid = layer != null && valuable != null && valuable.Count > 0
				&& LoadModelStillValid(loadCells, ValuableCells(layer, valuable, world.Map), loadSpreaders, SpreaderCells())
				// The zone model is the replan's only when the replan would build one (the row, the trait and the ablation latch decide at first use).
				&& (zoneAnchors == null || RefDemandOn);
			if (valid)
			{
				if (zoneAnchors != null)
					ZonesBuiltObserved(loadZoneCount, fields.Count, loadZonePoints);

				loadCells = loadSpreaders = null;
				return;
			}

			fields = null;
			zoneAnchors = null;
			zoneFieldIds = System.Array.Empty<int>();
			zoneResourceFieldIds = System.Array.Empty<int>();
			zoneCellsById = new();
			loadCells = loadSpreaders = null;
		}
	}
}
