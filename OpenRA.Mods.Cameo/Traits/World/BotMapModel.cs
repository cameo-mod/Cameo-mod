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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("BOT-WORLD-MODEL-01 step 7 (layer L0): the static tables of the map, built once while the map loads and shared by every bot, instead of once per bot at the first replan.",
		"Table 1 (this trait's first row): the resource fields and the neutral spreader cells. Built only when its switch is on and at least one bot's expansion planner reads it.",
		"Public map data only, so it is fog honest. A planner that finds no table builds its own, as before.")]
	public class BotMapModelInfo : TraitInfo
	{
		[Desc("BOT-WORLD-MODEL-01 step 7 table 1 (row bwm_resource_field_table): build the resource-field table at load. Off = nothing is built and every planner keeps its own model.")]
		public readonly bool ResourceFieldTable01 = false;

		public override object Create(ActorInitializer init) { return new BotMapModel(this); }
	}

	public sealed class BotMapModel : IBotMapModel, IWorldLoaded, IPostWorldLoaded
	{
		readonly BotMapModelInfo info;
		readonly List<BotResourceFieldTable> fieldTables = new();

		public BotMapModel(BotMapModelInfo info)
		{
			this.info = info;
		}

		/// <summary>Build time of the load-time pass, for the DEV log. 0 when nothing was built.</summary>
		public double BuildMilliseconds { get; private set; }

		public IBotResourceFieldTable ResourceFieldsFor(FrozenSet<string> valuableTypes)
		{
			foreach (var table in fieldTables)
				if (valuableTypes != null && table.ValuableTypes.SetEquals(valuableTypes))
					return table;

			return null;
		}

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			if (!info.ResourceFieldTable01)
				return;

			var layer = w.WorldActor.TraitOrDefault<IResourceLayer>();
			if (layer == null)
				return;

			// One table per distinct valuable-type set among the bots whose planner reads it (every bot of a map normally shares one set).
			var sets = new List<FrozenSet<string>>();
			foreach (var p in w.Players)
			{
				if (!p.IsBot)
					continue;

				var planner = p.PlayerActor.Info.TraitInfos<ExpansionPlannerBotModuleInfo>().FirstOrDefault();
				if (planner == null || !planner.UsesSharedFieldTable)
					continue;

				var valuable = p.PlayerActor.Info.TraitInfos<ResourceMapBotModuleInfo>().FirstOrDefault()?.ValuableResourceTypes;
				if (valuable == null || valuable.Count == 0 || sets.Any(s => s.SetEquals(valuable)))
					continue;

				sets.Add(valuable);
			}

			if (sets.Count == 0)
				return;

			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			foreach (var valuable in sets)
			{
				var table = BotResourceFieldTable.Build(valuable, ExpansionPlannerBotModule.ValuableCells(layer, valuable, w.Map), ExpansionPlannerBotModule.SpreaderCellsOf(w));
				table.Subscribe(layer);
				fieldTables.Add(table);
			}

			BuildMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
#if CAMEO_DEV_LOGGING
			foreach (var t in fieldTables)
				Log.Write("debug", $"BOT-MAP-MODEL resource_fields built at load: ms={BuildMilliseconds:F1} tables={fieldTables.Count} fields={t.Fields.Count} cells={t.CellCount} spreaders={t.Spreaders.Count}");
#endif
		}

		// Every planner has taken (or declined) its table by now: a table nobody watches stops listening.
		void IPostWorldLoaded.PostWorldLoaded(World w, WorldRenderer wr)
		{
			foreach (var table in fieldTables)
				table.LoadFinished();
		}
	}

	/// <summary>Table 1. The builder is pure (<see cref="Build"/>); the change watch is the only live part.</summary>
	public sealed class BotResourceFieldTable : IBotResourceFieldTable
	{
		readonly List<List<CPos>> fields;
		readonly HashSet<CPos> cellSet;
		readonly List<CPos> spreaders;
		Action detach;
		int readers;
		bool loadFinished;

		BotResourceFieldTable(FrozenSet<string> valuableTypes, List<List<CPos>> fields, HashSet<CPos> cellSet, List<CPos> spreaders)
		{
			ValuableTypes = valuableTypes;
			this.fields = fields;
			this.cellSet = cellSet;
			this.spreaders = spreaders;
		}

		public bool Ready => true;
		public int Generation => 1;
		public FrozenSet<string> ValuableTypes { get; }
		public IReadOnlyList<IReadOnlyList<CPos>> Fields => fields;
		public IReadOnlyList<CPos> Spreaders => spreaders;
		public bool CellsDirty { get; private set; }
		public int CellCount => cellSet.Count;

		/// <summary>The same two builders the per-bot load model used (<c>ExpansionPlannerBotModule.ResourceFields</c> on the valuable cells, in map cell order), so the content is the
		/// per-bot content on the same map.</summary>
		public static BotResourceFieldTable Build(FrozenSet<string> valuableTypes, List<CPos> valuableCells, List<CPos> spreaderCells) =>
			new(valuableTypes, ExpansionPlannerBotModule.ResourceFields(valuableCells), new HashSet<CPos>(valuableCells), spreaderCells);

		public void Subscribe(IResourceLayer layer)
		{
			layer.CellChanged += NoteCellChanged;
			Attach(() => layer.CellChanged -= NoteCellChanged);
		}

		/// <summary>The one way the watch is attached; <paramref name="stop"/> ends it. Separate from the layer so the counting is testable without one.</summary>
		internal void Attach(Action stop) => detach = stop;

		internal bool Listening => detach != null;

		internal void NoteCellChanged(CPos cell, string type)
		{
			if (!CellsDirty && ExpansionPlannerBotModule.CellChangeBreaksModel(cellSet.Contains(cell), type == null, type != null && ValuableTypes.Contains(type)))
				CellsDirty = true;
		}

		public void Watch() => readers++;

		public void Release()
		{
			if (readers > 0)
				readers--;

			StopWhenUnused();
		}

		public void LoadFinished()
		{
			loadFinished = true;
			StopWhenUnused();
		}

		// Not before every planner has had its WorldLoaded (a reader that Releases early must not stop the watch for one that has not taken the table yet).
		void StopWhenUnused()
		{
			if (!loadFinished || readers > 0 || detach == null)
				return;

			detach();
			detach = null;
		}
	}
}
