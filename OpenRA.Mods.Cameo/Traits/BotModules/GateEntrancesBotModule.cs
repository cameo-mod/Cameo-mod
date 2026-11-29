#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>The zone graph of a topology generation, built once per world and generation for every reader (the terrain is the same for all).</summary>
	public static class LaneGraphSource
	{
		sealed class Holder
		{
			public LaneGraph Graph;
		}

		static readonly ConditionalWeakTable<World, Holder> Cache = new();

		public static LaneGraph For(World world, TacticalMapBotModule topology)
		{
			var holder = Cache.GetValue(world, _ => new Holder());
			if (holder.Graph == null || holder.Graph.Generation != topology.Generation)
				holder.Graph = Build(topology);

			return holder.Graph;
		}

		public static LaneGraph Build(TacticalMapBotModule topology)
		{
			var zones = topology.Regions;
			var centres = new CPos[zones.Count];
			var byCorridor = new SortedDictionary<int, List<int>>();
			for (var z = 0; z < zones.Count; z++)
			{
				long x = 0, y = 0;
				foreach (var cell in zones[z].Cells)
				{
					x += cell.X;
					y += cell.Y;
				}

				var n = Math.Max(1, zones[z].Cells.Length);
				centres[z] = new CPos((int)(x / n), (int)(y / n));
				foreach (var corridor in zones[z].GateCorridorIndices)
				{
					if (!byCorridor.TryGetValue(corridor, out var touching))
						byCorridor[corridor] = touching = [];

					touching.Add(z);
				}
			}

			var gates = new List<(LaneFootprint, IReadOnlyList<int>)>();
			foreach (var (corridor, touching) in byCorridor)
				if (topology.GetRegionGateCorridor(corridor) is { } found && found.Cells.Length > 0)
					gates.Add((LaneFootprint.From(found.Cells), touching));

			return new LaneGraph(topology.Generation, centres, gates);
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("TEAM-CLUSTER-01 slice team_pincer: answers the squad manager's questions about the entrance gates of an attack target from the",
		"DEF-LANES gate tables (zone graph, routes). Terrain and the bot's own fog memory only. It issues no orders and does no work until",
		"the squad manager asks (row team_pincer); route work runs under the one lane budget of the world.")]
	public class GateEntrancesBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Route tables are kept for at most this many start zones (the oldest leaves).")]
		public readonly int MaxStartZones = 4;

		[Desc("A staging cell keeps this many cells beyond the range of every remembered enemy defence.")]
		public readonly int HiddenMarginCells = 4;

		[Desc("At most this many cells are tried for one staging cell.")]
		public readonly int StagingSearchCells = 64;

		[Desc("The lane budget of the world when the defence planner has not made it (its own values win): work units per tick, least share per seat.")]
		public readonly int LaneWorkUnitsPerTick = 2000;
		public readonly int LaneMinUnitsPerSeat = 32;

		public override object Create(ActorInitializer init) { return new GateEntrancesBotModule(init.Self, this); }
	}

	public class GateEntrancesBotModule : ConditionalTrait<GateEntrancesBotModuleInfo>, IBotTick, IBotGateEntrances
	{
		readonly World world;
		readonly OpenRA.Player player;

		// The defence planner asks the same budget under the player's name and clears that name when it has no work: this module asks under its own.
		readonly string seat;

		TacticalMapBotModule topology;
		IBotRememberedDefenceProvider[] defences;
		bool resolved;
		GateEntranceTables tables;
		readonly List<BotRememberedDefence> remembered = [];

		public GateEntrancesBotModule(Actor self, GateEntrancesBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			seat = player.InternalName + "#entrances";
		}

		LaneWorkBudget Budget()
		{
			var planner = player.PlayerActor.Info.TraitInfoOrDefault<DefenseCoveragePlannerInfo>();
			return TeamGateBoard.BudgetOf(world, planner?.LaneWorkUnitsPerTick ?? Info.LaneWorkUnitsPerTick, planner?.LaneMinUnitsPerSeat ?? Info.LaneMinUnitsPerSeat);
		}

		// False = no topology yet. The tables of an older generation are dropped here: zone ids mean nothing across generations.
		bool Refresh()
		{
			if (IsTraitDisabled)
				return false;

			if (!resolved)
			{
				topology = player.PlayerActor.TraitOrDefault<TacticalMapBotModule>();
				defences = player.PlayerActor.TraitsImplementing<IBotRememberedDefenceProvider>().ToArray();
				resolved = true;
			}

			if (topology == null || topology.Generation < 0)
				return false;

			if (tables == null || tables.Graph.Generation != topology.Generation)
				tables = new GateEntranceTables(LaneGraphSource.For(world, topology), Info.MaxStartZones);

			return true;
		}

		void IBotTick.BotTick(IBot bot)
		{
			// Nothing was ever asked (row team_pincer off, classic): no graph is built and no budget is touched.
			if (tables == null)
				return;

			// The topology is gone (a new generation is being built): the seat must not keep a share of the budget it cannot use.
			if (!Refresh())
			{
				Budget().SetPending(seat, false);
				return;
			}

			Work();
		}

		protected override void TraitDisabled(Actor self)
		{
			if (tables == null)
				return;

			Budget().SetPending(seat, false);
			tables = null;
		}

		void Work()
		{
			var budget = Budget();
			var pending = tables.HasWork;
			budget.SetPending(seat, pending);
			if (!pending)
				return;

			var tick = world.WorldTick;
			var grant = budget.Take(tick, seat, Info.LaneWorkUnitsPerTick);
			if (grant <= 0)
				return;

			var used = tables.Step(grant);
			budget.GiveBack(tick, grant - used);
			if (!tables.HasWork)
				budget.SetPending(seat, false);
		}

		bool IBotGateEntrances.GatesReady => Refresh();

		IReadOnlyList<CPos> IBotGateEntrances.EntrancesOf(CPos target)
		{
			if (!Refresh())
				return [];

			return tables.EntrancesOf(topology.NearestRegionId(target));
		}

		int IBotGateEntrances.TravelCells(CPos from, CPos entrance)
		{
			if (!Refresh())
				return GateEntranceTables.Unreachable;

			var start = topology.NearestRegionId(from);
			var cells = tables.TravelCells(start, from, entrance);
			if (cells == GateEntranceTables.Unreachable && tables.HasWork)
			{
				// New routes: what this tick's budget still allows is done now, the rest in the next bot ticks. The asker asks again later.
				Work();
				cells = tables.TravelCells(start, from, entrance);
			}

			return cells;
		}

		CPos? IBotGateEntrances.StagingCell(CPos from, CPos entrance, int hops, Func<CPos, bool> accept)
		{
			if (!Refresh())
				return null;

			remembered.Clear();
			foreach (var provider in defences)
				foreach (var d in provider.RememberedDefences())
					if (d.Enemy != null && !player.IsAlliedWith(d.Enemy))
						remembered.Add(d);

			return tables.StagingCell(topology.NearestRegionId(from), from, entrance, Math.Max(1, hops), Info.StagingSearchCells, topology.RegionIdAt,
				accept == null ? Hidden : c => Hidden(c) && accept(c));
		}

		// Passable for the topology's locomotor and beyond the range (plus the margin) of every enemy defence this bot remembers.
		bool Hidden(CPos cell)
		{
			if (!topology.IsPassableCell(cell))
				return false;

			foreach (var d in remembered)
			{
				var reach = d.MaxRangeCells + Info.HiddenMarginCells;
				if ((d.Cell - cell).LengthSquared <= reach * reach)
					return false;
			}

			return true;
		}
	}
}
