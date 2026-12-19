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
	// Order: WorldLoaded runs in trait order. The resource layer fills its content in its own WorldLoaded (without a CellChanged), and SpawnMapActors creates the neutral map actors
	// (the spreaders, the civilian structures) in its own: a table built before either would be empty and look valid (Fable review R_BWM_STEP7_S1, S1).
	public class BotMapModelInfo : TraitInfo, NotBefore<IResourceLayerInfo>, NotBefore<SpawnMapActorsInfo>
	{
		[Desc("BOT-WORLD-MODEL-01 step 7 table 4 (row bwm_neutral_blockers): keep the neutral blocking actors for the stalemate breaker's routes from the load snapshot and the world's add/remove events. Off = nothing is built and every squad manager walks the world at its first route query.")]
		public readonly bool NeutralBlockerTable04 = false;

		[Desc("BOT-WORLD-MODEL-01 step 7 table 3 (row bwm_spawn_points): read the map's multiplayer spawn cells once at load. Off = nothing is built and every scout reads the map's actor definitions at its first interest query.")]
		public readonly bool SpawnPointTable03 = false;

		[Desc("BOT-WORLD-MODEL-01 step 7 table 1 (row bwm_resource_field_table): build the resource-field table at load. Off = nothing is built and every planner keeps its own model.")]
		public readonly bool ResourceFieldTable01 = false;

		public override object Create(ActorInitializer init) { return new BotMapModel(this); }
	}

	public sealed class BotMapModel : IBotMapModel, IWorldLoaded, IPostWorldLoaded
	{
		readonly BotMapModelInfo info;
		readonly List<BotResourceFieldTable> fieldTables = new();
		BotNeutralBlockerTable neutralTable;
		BotSpawnPointTable spawnTable;

		public BotMapModel(BotMapModelInfo info)
		{
			this.info = info;
		}

		/// <summary>Build time of the load-time pass, for the DEV log. 0 when nothing was built.</summary>
		public double BuildMilliseconds { get; private set; }

		public IBotNeutralBlockerTable NeutralBlockers => neutralTable;

		public IBotSpawnPointTable SpawnPoints => spawnTable;

		public IBotResourceFieldTable ResourceFieldsFor(FrozenSet<string> valuableTypes)
		{
			foreach (var table in fieldTables)
				if (valuableTypes != null && table.ValuableTypes.SetEquals(valuableTypes))
					return table;

			return null;
		}

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			BuildNeutralBlockers(w);
			BuildSpawnPoints(w);
			BuildResourceFields(w);
		}

		// Table 4: only for a map that has a bot whose squad manager runs the stalemate breaker and reads it.
		void BuildNeutralBlockers(World w)
		{
			if (!info.NeutralBlockerTable04 || !w.Players.Any(p => p.IsBot && p.PlayerActor.Info.TraitInfos<SquadManagerBotModuleCAInfo>().Any(i => i.UsesSharedNeutralBlockers)))
				return;

			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			neutralTable = new BotNeutralBlockerTable(w);
			neutralTable.Seed();
			neutralTable.Subscribe();
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(w))
				Log.Write("debug", $"BOT-MAP-MODEL neutral_blockers built at load: ms={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} actors={neutralTable.Count}");
#endif
		}

		// Table 3: only for a map that has a bot whose scout reads it. Map actor definitions are static from the map load on, so no trait order applies.
		void BuildSpawnPoints(World w)
		{
			if (!info.SpawnPointTable03 || !w.Players.Any(p => p.IsBot && p.PlayerActor.Info.TraitInfos<ScoutBotModuleInfo>().Any(i => i.UsesSharedSpawnCells)))
				return;

			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			spawnTable = BotSpawnPointTable.Build(w.Map);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(w))
				Log.Write("debug", $"BOT-MAP-MODEL spawn_points built at load: ms={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} cells={spawnTable.Cells.Count}");
#endif
		}

		void BuildResourceFields(World w)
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
				// A map with no valuable cell yields no table: the planners then build their own (an empty table must never read as a valid model).
				var cells = ExpansionPlannerBotModule.ValuableCells(layer, valuable, w.Map);
				if (cells.Count == 0)
					continue;

				var table = BotResourceFieldTable.Build(valuable, cells, ExpansionPlannerBotModule.SpreaderCellsOf(w));
				table.Subscribe(layer);
				fieldTables.Add(table);
			}

			BuildMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
#if CAMEO_DEV_LOGGING
			foreach (var t in fieldTables)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(w))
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

	/// <summary>Table 3: the multiplayer spawn cells, read once from the map's actor definitions with the scout's own expression (definitions whose type is mpspawn, their LocationInit, in definition order).</summary>
	public sealed class BotSpawnPointTable : IBotSpawnPointTable
	{
		BotSpawnPointTable(CPos[] cells) { Cells = cells; }

		public bool Ready => true;

		public int Generation => 1;

		public IReadOnlyList<CPos> Cells { get; }

		public static BotSpawnPointTable Build(Map map)
		{
			var cells = new List<CPos>();
			foreach (var d in map.ActorDefinitions)
				if (d.Value.Value == SpawnRegionRules.SpawnActor)
					cells.Add(new ActorReference(d.Value.Value, d.Value).Get<LocationInit>().Value);

			return new BotSpawnPointTable(cells.ToArray());
		}
	}

	/// <summary>
	/// Table 4: the neutral blocking actors, event driven. Entries are the actors that qualify when they enter the world (an owner change is World.Remove, set owner, World.Add, so the
	/// handler sees the new owner) and leave with them. The cells are those the actor occupies when it is added (non-mobile occupiers keep them: accepted delta).
	/// Fog: the set is the neutral actors of the whole map, live, exactly as the per-manager walk read them ("live map-wide read, unchanged from today").
	/// </summary>
	public sealed class BotNeutralBlockerTable : IBotNeutralBlockerTable
	{
		readonly World world;
		readonly SortedDictionary<uint, (Actor Actor, CPos[] Cells)> entries = new();

		public BotNeutralBlockerTable(World world)
		{
			this.world = world;
		}

		public bool Ready => true;
		public int Generation => 1;
		public int Count => entries.Count;

		/// <summary>The load snapshot: every qualifying actor in the world now, in actor-id order (World.Actors order).</summary>
		public void Seed()
		{
			foreach (var a in world.Actors)
				Consider(a);
		}

		public void Subscribe()
		{
			world.ActorAdded += Consider;
			world.ActorRemoved += Forget;
		}

		void Consider(Actor a)
		{
			if (!Qualifies(a))
				return;

			entries[a.ActorID] = (a, a.OccupiesSpace.OccupiedCells().Select(c => c.Cell).ToArray());
		}

		void Forget(Actor a) => entries.Remove(a.ActorID);

		// The owner test first: nearly every actor added during a game is a player's, and this runs for each of them.
		static bool Qualifies(Actor a) => a.Owner != null && !a.Owner.Playable && StalemateNeutralRules.Qualifies(a.IsDead, a.IsInWorld, a.Owner != null, a.Owner != null && a.Owner.Playable,
			a.OccupiesSpace != null, a.Info.HasTraitInfo<MobileInfo>());

		public Dictionary<uint, CPos[]> Snapshot()
		{
			var result = new Dictionary<uint, CPos[]>(entries.Count);
			foreach (var kv in entries)
			{
				var a = kv.Value.Actor;
				if (StalemateNeutralRules.Qualifies(a.IsDead, a.IsInWorld, a.Owner != null, a.Owner != null && a.Owner.Playable, true, false))
					result[kv.Key] = kv.Value.Cells;
			}

			return result;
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
