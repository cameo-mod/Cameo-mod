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
	// The check is event driven (Orchestrator review of 294e0e89f): from the build to the first use the resource layer's CellChanged event sets a dirty flag when a cell enters or leaves
	// the valuable set the model was built from, so the first use costs O(1) for the cells (no map-wide re-read) plus one pass over the few spreader actors.
	public partial class ExpansionPlannerBotModule
	{
		bool loadModelPending;
		bool loadModelBuilding;
		IReadOnlyList<CPos> loadSpreaders;
		IBotResourceFieldTable loadTable;
		HashSet<CPos> loadCellSet;
		System.Collections.Frozen.FrozenSet<string> loadValuable;
		IResourceLayer loadLayer;
		bool loadCellsDirty;
		int loadZoneCount;
		int loadZonePoints;
		bool loadZonePending;

		/// <summary>The load model is the replan's model when no valuable cell entered or left the model's cell set since the build, the valuable types are the ones it was built with
		/// and the spreader cells read the same. Pure.</summary>
		internal static bool LoadModelStillValid(bool cellsDirty, bool sameValuableTypes, IReadOnlyList<CPos> builtSpreaders, IReadOnlyList<CPos> spreadersNow) =>
			!cellsDirty && sameValuableTypes && builtSpreaders.SequenceEqual(spreadersNow);

		/// <summary>A resource-layer cell change breaks the model when a cell of the model emptied (type null) or changed to a non-valuable type, or a valuable type appeared on a cell outside it.
		/// A density change on a cell already in the model (still valuable), or a non-valuable type elsewhere, changes nothing the models read. Pure.</summary>
		internal static bool CellChangeBreaksModel(bool cellInModel, bool emptied, bool valuableType) =>
			emptied ? cellInModel : cellInModel != valuableType;

		void WarmModelsAtLoad()
		{
			// A disabled planner (a bot without genericbot, such as the classic reference bot) never ran TraitEnabled, so the field named self is still null here.
			// Return before any use of it: the models are then built at their first use, as with the row off (EnsureFieldModel, EnsureAnchorModel).
			if (IsTraitDisabled)
				return;

			// A human seat or a bot the planner is not enabled for never builds the models, and the replan that would use them never runs.
			if (!Info.PerfLoadModels || !player.IsBot || !Info.FieldCoverage || !Info.DriveRefineries || fields != null)
				return;

			var layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			var valuable = self.Info.TraitInfos<ResourceMapBotModuleInfo>().FirstOrDefault()?.ValuableResourceTypes;
			if (layer == null || valuable == null || valuable.Count == 0)
				return;

			// BOT-WORLD-MODEL-01 step 7 table 1: the world's one table, when it is built for this valuable set. The fields and the spreader list are what this bot would have built
			// (same builders, same map at load); only the map-wide scan is not repeated. The zone model is per bot (it depends on this bot's own radii) and is built from them as before.
			var shared = Info.UsesSharedFieldTable
				? world.WorldActor.TraitsImplementing<IBotMapModel>().FirstOrDefault()?.ResourceFieldsFor(valuable)
				: null;
			if (shared != null && !shared.Ready)
				shared = null;

			loadModelBuilding = true;
			try
			{
				if (shared != null)
				{
					loadSpreaders = shared.Spreaders;
					fields = shared.Fields.Select((component, i) => new RefineryField(i, component.ToList())).ToList();
					loadValuable = shared.ValuableTypes;
				}
				else
				{
					var cells = ValuableCells(layer, valuable, world.Map);
					loadSpreaders = SpreaderCells();
					fields = ResourceFields(cells).Select((component, i) => new RefineryField(i, component)).ToList();
					loadCellSet = new HashSet<CPos>(cells);
					loadValuable = valuable;
				}

				if (Info.RefDemand)
					EnsureZoneModel(loadSpreaders);
			}
			finally
			{
				loadModelBuilding = false;
			}

			if (shared != null)
			{
				loadTable = shared;
				shared.Watch();
			}
			else
			{
				loadLayer = layer;
				loadCellsDirty = false;
				layer.CellChanged += LoadCellChanged;
			}

			loadModelPending = true;
		}

		// The shared table's latch when this bot took it, else this bot's own watch.
		bool LoadCellsDirty => loadTable != null ? loadTable.CellsDirty : loadCellsDirty;

		void LoadCellChanged(CPos cell, string type)
		{
			if (!loadCellsDirty && CellChangeBreaksModel(loadCellSet.Contains(cell), type == null, type != null && loadValuable.Contains(type)))
				loadCellsDirty = true;
		}

		// Ends the watch: once at the first use of the model, or when the planner is disposed before it.
		void ReleaseLoadWatch()
		{
			if (loadTable != null)
			{
				loadTable.Release();
				loadTable = null;
			}

			if (loadLayer != null)
				loadLayer.CellChanged -= LoadCellChanged;

			loadLayer = null;
			loadCellSet = null;
		}

		// Called once, from EnsureFieldModel, at the first use of the field model. Success keeps the load model; failure drops everything built at load.
		void CheckLoadModel()
		{
			loadModelPending = false;
			var valuable = resourceMap?.Info.ValuableResourceTypes;
			var valid = valuable != null && valuable.Count > 0
				&& LoadModelStillValid(LoadCellsDirty, ReferenceEquals(valuable, loadValuable) || valuable.SetEquals(loadValuable), loadSpreaders, SpreaderCells())
				// The zone model is the replan's only when the replan would build one (the row, the trait and the ablation latch decide at first use).
				&& (zoneAnchors == null || RefDemandOn);
			if (valid)
			{
				if (zoneAnchors != null)
					ZonesBuiltObserved(loadZoneCount, fields.Count, loadZonePoints);

				ReleaseLoadWatch();

				// The zone model is first used later (EnsureAnchorModel) with the spreaders read then, so its spreaders are re-checked there (Fable review N1).
				loadZonePending = zoneAnchors != null;
				if (!loadZonePending)
					loadSpreaders = null;

				return;
			}

			fields = null;
			zoneAnchors = null;
			zoneFieldIds = System.Array.Empty<int>();
			zoneResourceFieldIds = System.Array.Empty<int>();
			zoneCellsById = new();
			ReleaseLoadWatch();
			loadSpreaders = null;
			loadZonePending = false;
		}

		// Called from EnsureAnchorModel before the zone model's first use: the zones were built from the spreaders read at load, so a different spreader list drops the zone model only
		// (the field model was checked at its own first use) and EnsureZoneModel rebuilds it from the spreaders read now, as with the row off.
		void RecheckLoadZones(List<CPos> spreadersNow)
		{
			if (!loadZonePending)
				return;

			loadZonePending = false;
			var same = loadSpreaders != null && loadSpreaders.SequenceEqual(spreadersNow);
			loadSpreaders = null;
			if (same)
				return;

			zoneAnchors = null;
			zoneFieldIds = System.Array.Empty<int>();
			zoneResourceFieldIds = System.Array.Empty<int>();
			zoneCellsById = new();
		}
	}
}
