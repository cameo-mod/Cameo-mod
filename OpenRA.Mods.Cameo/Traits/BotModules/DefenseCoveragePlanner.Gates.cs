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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// DEF-LANES P3b step 2 (design notes 03-05): gate FLOORS. Every gate of the bot's base zone that an enemy can reach gets a floor of
	// defence value before the lane extras and the base coverage take over; placements alternate floor / coverage while a floor is open.
	// The team shares one board (TeamGateBoard): one owner per gate, pledges while an order is in flight, helpers when the owner fails.
	// Off (LaneGates false, the lanes off, or the row def_lanes_gate) = every entry point returns before it touches any state.
	// Not in this step: the extra phase (attack weight per gate), the approach walk for a gate with no legal cell in reach (such a gate is
	// marked unbuildable for a time and the placement follows the lanes or the coverage rule), and saving the alternation.
	public partial class DefenseCoveragePlanner
	{
		AblationLatch ablateGates;
		TacticalMapBotModule gateTopology;
		IBotRememberedDefenceProvider gateDefences;
		bool gateResolved;
		TeamGateBoard gateBoard;
		string gateTeamKey;
		TeamGateBoard.Member gateMember;
		readonly LaneSweep gateSweep;
		readonly LaneGateTurns gateTurns = new();
		readonly List<(string Type, CPos Cell, int Index, int StoreGeneration)> gatePending = [];
		int[] gateOf = [];
		int[] gateZoneOf = [];
		int gateLayoutSeen = -1;
		long gateFloorSwept = -1;
		int gateStateTick = int.MinValue;
		int gateConfirmed;
		long gateBasicValue;
		bool gateFloorWasOpen;
		int gateFloorPermille, gateReach, gateUnbuildable, gatePledge, gateMinCount;

		bool GatesArmed => Info.LaneGates && LanesArmed && !ablateGates.Off(player, AblationIds.DefLanesGate);

		long GateFloor => gateBasicValue * gateFloorPermille / 1000;

		bool GroundDefence(ActorInfo info)
		{
			if (MaxRangeCells(info) <= 0)
				return false;

			specialties ??= BotUnitRoles.BuildDefenceSpecialties(world.Map.Rules);
			return RolesOf(specialties, info.Name, false).Any(r => r != BotUnitRole.AntiAir);
		}

		static long ValueOf(ActorInfo info) => info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

		// Call RefreshLaneKnobs first. False = the gate phases are skipped for this call (bearing lanes and coverage as before).
		bool RefreshGates()
		{
			if (!gateResolved)
			{
				gateTopology = player.PlayerActor.TraitOrDefault<TacticalMapBotModule>();
				gateDefences = player.PlayerActor.TraitsImplementing<IBotRememberedDefenceProvider>().FirstOrDefault();
				gateResolved = true;
			}

			if (gateTopology == null || gateTopology.Generation < 0)
				return false;

			if (gateBoard == null || !string.Equals(laneTeamKey, gateTeamKey, StringComparison.Ordinal))
			{
				LeaveGateBoard();
				gateTeamKey = laneTeamKey;
				gateBoard = TeamBrain.For(world, gateTeamKey).Board<TeamGateBoard>();
				gateBoard.Store.Attach(gateSweep);
			}

			var tick = world.WorldTick;
			gateMember = gateBoard.Join(player.InternalName, player.HomeLocation, () => player.WinState == WinState.Lost);
			if (gateStateTick == int.MinValue || tick - gateStateTick >= Info.LaneDecayIntervalTicks)
			{
				gateStateTick = tick;
				gateFloorPermille = RefineryLearn.Resolve(laneKnobs, "def_gate.floor_value", Info.GateFloorPermille, 100, 3000);
				gateReach = RefineryLearn.Resolve(laneKnobs, "def_lanes.gate_reach", Info.GateReachCells, 2, 12);
				gateUnbuildable = RefineryLearn.Resolve(laneKnobs, "def_lanes.unbuildable_ticks", Info.GateUnbuildableTicks, 250, 6000);
				gatePledge = RefineryLearn.Resolve(laneKnobs, "def_lanes.pledge_ticks", Info.GatePledgeTicks, 250, 3000);
				gateMinCount = RefineryLearn.Resolve(laneKnobs, "def_cover.min_count", Info.GateCoverMinCount, 1, 4);
				RefreshGateSources();
			}

			// The graph of the newest topology generation any member has adopted. A member still on an older one waits.
			if (gateBoard.Graph == null || gateBoard.Graph.Generation < gateTopology.Generation)
				gateBoard.Adopt(BuildGateGraph());

			if (gateBoard.Graph.Generation != gateTopology.Generation)
				return false;

			if (gateBoard.LaidOutGeneration != gateBoard.Graph.Generation || gateBoard.LaidOutMembers != gateBoard.MembersVersion)
				LayOutGates();

			if (gateLayoutSeen != gateBoard.Store.Generation)
				ReadGateLayout();

			// The sweep ranks with the floor: a floor it has not seen yet (the first basic value, a learned change) asks for a new sweep.
			if (GateFloor != gateFloorSwept)
			{
				gateFloorSwept = GateFloor;
				gateSweep.Request();
			}

			gateBoard.Store.Expire(tick);
			GateWork(tick);
			return gateMember.BaseZone >= 0;
		}

		LaneGraph BuildGateGraph()
		{
			var zones = gateTopology.Regions;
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
				if (gateTopology.GetRegionGateCorridor(corridor) is { } found && found.Cells.Length > 0)
					gates.Add((LaneFootprint.From(found.Cells), touching));

			return new LaneGraph(gateTopology.Generation, centres, gates);
		}

		// The obligations of the whole team for this graph: per member base zone, every gate of that zone with the cells next to it on the
		// base side. One owner per obligation: the lowest member name of that zone. Runs on a new generation or a change of members only.
		void LayOutGates()
		{
			var graph = gateBoard.Graph;
			var ownerOfZone = new SortedDictionary<int, string>();
			foreach (var member in gateBoard.Members)
			{
				member.BaseZone = gateBoard.IsGone(member.Key) ? -1 : gateTopology.NearestRegionId(member.Home);
				if (member.BaseZone >= graph.ZoneCount)
					member.BaseZone = -1;

				if (member.BaseZone >= 0 && !ownerOfZone.ContainsKey(member.BaseZone))
					ownerOfZone[member.BaseZone] = member.Key;
			}

			var obligations = new List<LaneObligation>();
			var side = new List<CPos>();
			for (var g = 0; g < graph.GateCount; g++)
				foreach (var zone in graph.ZonesOf(g))
				{
					if (!ownerOfZone.TryGetValue(zone, out var owner))
						continue;

					side.Clear();
					foreach (var cell in graph.Gate(g).Cells())
						foreach (var d in CVec.Directions)
							if (gateTopology.RegionIdAt(cell + d) == zone)
								side.Add(cell + d);

					if (side.Count > 0)
						obligations.Add(new LaneObligation(graph.Gate(g), LaneFootprint.From(side)) { Owner = owner });
				}

			gateBoard.Store.Rebuild(obligations);
			gateBoard.LaidOutGeneration = graph.Generation;
			gateBoard.LaidOutMembers = gateBoard.MembersVersion;
		}

		// After a new layout: where each obligation sits in the graph, and this bot's standing defences queued again (their cover was reset).
		void ReadGateLayout()
		{
			var store = gateBoard.Store;
			var graph = gateBoard.Graph;
			gateLayoutSeen = store.Generation;
			gateOf = new int[store.Count];
			gateZoneOf = new int[store.Count];
			var gateIndex = new Dictionary<LaneFootprint, int>();
			for (var g = 0; g < graph.GateCount; g++)
				gateIndex[graph.Gate(g)] = g;

			for (var i = 0; i < store.Count; i++)
			{
				gateOf[i] = gateIndex[store[i].Gate];
				gateZoneOf[i] = gateTopology.RegionIdAt(store[i].Side.Anchor);
			}

			gatePending.Clear();
			if (gateBoard.QueuedGeneration == store.Generation)
				return;

			// The first member to read a new layout queues every standing ground defence of the board's MEMBERS (an ally's buildings are visible), so the
			// cover does not wait for each member's own next placement. Until the jobs are applied the store reports CoverLagging and no gate is chosen.
			// Members only: each member's planner adds and removes its own defences afterwards. An ally without a planner (a human) is not counted,
			// because nothing would take its defence out again when it dies.
			gateBoard.QueuedGeneration = store.Generation;
			foreach (var a in world.Actors)
				if (!a.IsDead && a.IsInWorld && a.Owner != null && (a.Owner == player || gateBoard.IsMember(a.Owner.InternalName))
					&& a.Info.HasTraitInfo<BuildingInfo>() && GroundDefence(a.Info))
					store.QueueCover(a.Location, MaxRangeCells(a.Info), ValueOf(a.Info));
		}

		// Observed only: the zones of the enemy defences this bot remembers. None yet = every gate counts as applicable.
		void RefreshGateSources()
		{
			if (gateDefences == null || gateBoard.Graph == null || gateBoard.Graph.Generation != gateTopology.Generation)
				return;

			var zones = new SortedSet<int>();
			foreach (var defence in gateDefences.RememberedDefences())
			{
				var zone = gateTopology.NearestRegionId(defence.Cell);
				if (zone >= 0 && zone < gateBoard.Graph.ZoneCount)
					zones.Add(zone);
			}

			// The board keeps the union of what its members reported in this generation: a member that has seen less does not shrink it.
			if (gateBoard.SourcesKey != null)
				foreach (var part in gateBoard.SourcesKey.Split(','))
					if (int.TryParse(part, out var known) && known < gateBoard.Graph.ZoneCount)
						zones.Add(known);

			gateBoard.SetSources([.. zones]);
		}

		void GateWork(int tick)
		{
			var store = gateBoard.Store;
			var budget = TeamGateBoard.BudgetOf(world, Info.LaneWorkUnitsPerTick, Info.LaneMinUnitsPerSeat);
			var tablesWork = gateBoard.PendingReach() != null;
			var coverWork = store.CoverLagging;
			var sweepWork = gateSweep.HasWork && store.Count > 0;
			var any = tablesWork || coverWork || sweepWork;
			budget.SetPending(player.InternalName, any);
			if (!any)
				return;

			var grant = budget.Take(tick, player.InternalName, Info.LaneWorkUnitsPerTick);
			if (grant <= 0)
				return;

#if CAMEO_DEV_LOGGING
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var used = LaneSeatWork.Run(grant, GateTablesStep, store.StepCover, b => gateSweep.Step(store, b, i => RankGate(i, tick)), tablesWork, coverWork, sweepWork);
			budget.GiveBack(tick, grant - used);
#if CAMEO_DEV_LOGGING
			var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			if (ms >= 1.0)
				Log.Write("debug", $"AI {player.InternalName}: DEF-LANES gate work {ms:0.00} ms at tick {tick}: grant {grant}, used {used}, " +
					$"obligations {store.Count}, sweeps done {gateSweep.Completed}");
#endif
		}

		int GateTablesStep(int budget)
		{
			var used = 0;
			while (used < budget && gateBoard.PendingReach() is { } reach)
			{
				used += Math.Max(1, reach.Step(budget - used));
				if (!reach.Done)
					break;

				// The pass of one base zone is complete: its obligations learn whether an enemy can reach their gate.
				var store = gateBoard.Store;
				for (var i = 0; i < store.Count && i < gateOf.Length; i++)
					if (gateZoneOf[i] >= 0 && reach.IsDefended(gateZoneOf[i]))
						store.SetApplicable(i, reach.Applicable(gateOf[i]));
			}

			return used;
		}

		LaneRank RankGate(int index, int tick)
		{
			var store = gateBoard.Store;
			var mine = string.Equals(store.ActingOwner(index, gateBoard.MemberKeys, tick, gateBoard.IsGone, _ => true), player.InternalName, StringComparison.Ordinal);
			return store.Rank(index, tick, GateFloor, mine);
		}

		/// <summary>The cell for a gate floor placement, or null: the placement follows the lanes and the coverage rule.</summary>
		CPos? ChooseGateCell(ActorInfo defense, Func<CPos, bool> canPlace)
		{
			gateFloorWasOpen = false;
			if (!Info.LaneGates || !GatesArmed)
				return null;

			// The value of one basic defence: the first ground defence this bot is asked to place in the game. Known before the gate work runs, so the
			// first sweep already ranks with a real floor.
			if (gateBasicValue <= 0)
				gateBasicValue = Math.Max(1, ValueOf(defense));

			RefreshLaneKnobs();
			if (!RefreshGates() || gateLayoutSeen != gateBoard.Store.Generation)
				return null;

			var tick = world.WorldTick;
			var store = gateBoard.Store;

			// Cover that is still being applied (a new layout, a defence just placed or lost) reads too low: no gate placement on it.
			if (store.CoverLagging)
				return null;

			var index = gateSweep.Choose(store, i => RankGate(i, tick), out var floorOpen);
			gateFloorWasOpen = index >= 0 && floorOpen;
			if (index < 0 || !gateTurns.GateTurn(gateConfirmed, gateMinCount, floorOpen, laneSplit.LaneTurn(Math.Clamp(laneShare, 10, 80))))
				return null;

			// The nearest legal cell on the defended side within reach of the gate; at most 64 cells are tested.
			var middle = store[index].Gate.Middle;
			var zone = gateZoneOf[index];
			CPos? best = null;
			var tested = 0;
			foreach (var cell in world.Map.FindTilesInCircle(middle, gateReach)
				.OrderBy(c => (c - middle).LengthSquared).ThenBy(c => c.Y).ThenBy(c => c.X))
			{
				if (gateTopology.RegionIdAt(cell) != zone)
					continue;

				if (++tested > 64)
					break;

				if (canPlace(cell))
				{
					best = cell;
					break;
				}
			}

			if (best == null)
			{
				store.MarkUnbuildable(index, player.InternalName, tick + gateUnbuildable);
#if CAMEO_DEV_LOGGING
				Log.Write("debug", $"AI {player.InternalName}: DEF-LANES gate {store[index].Gate} has no legal cell within {gateReach}: " +
					$"skipped for {gateUnbuildable} ticks at tick {tick}");
#endif
				return null;
			}

			store.AddPledge(index, player.InternalName, ValueOf(defense), tick + gatePledge);
			gatePending.Add((defense.Name, best.Value, index, store.Generation));
			gateTurns.Committed(floorOpen, true);
#if CAMEO_DEV_LOGGING
			Log.Write("debug", $"AI {player.InternalName}: DEF-LANES gate floor: {defense.Name} at {best.Value} for gate {store[index].Gate} " +
				$"(owner {store[index].Owner}, cover {store.Cover(index, tick)} of floor {GateFloor}) at tick {tick}");
#endif
			return best;
		}

		// A coverage or bearing-lane placement was chosen while a gate floor was open: the next one is the floor's.
		void GateOtherPlaced()
		{
			if (gateFloorWasOpen)
				gateTurns.Committed(true, false);

			gateFloorWasOpen = false;
		}

		// A building of ours entered the world. Confirmed placements are what the counters and the cover are fed from.
		void GateDefenceAdded(Actor a)
		{
			if (!GroundDefence(a.Info))
				return;

			gateConfirmed++;
			if (gateBoard == null)
				return;

			var store = gateBoard.Store;
			if (gateLayoutSeen == store.Generation)
				for (var p = 0; p < gatePending.Count; p++)
					if (gatePending[p].Cell == a.Location && string.Equals(gatePending[p].Type, a.Info.Name, StringComparison.Ordinal))
					{
						if (gatePending[p].StoreGeneration == store.Generation)
							store.EndPledge(gatePending[p].Index, player.InternalName, false);

						gatePending.RemoveAt(p);
						break;
					}

			// The pledge ended and its cover job is queued in the same call: the store is CoverLagging until the job is applied, so the dip is never
			// placed on. A layout whose defences are not queued yet picks this building up in its queue pass.
			if (gateBoard.QueuedGeneration == store.Generation)
				store.QueueCover(a.Location, MaxRangeCells(a.Info), ValueOf(a.Info));
		}

		void GateDefenceRemoved(Actor a)
		{
			if (gateBoard == null || gateBoard.QueuedGeneration != gateBoard.Store.Generation || !GroundDefence(a.Info))
				return;

			gateBoard.Store.QueueCover(a.Location, MaxRangeCells(a.Info), -ValueOf(a.Info));
		}

		void LeaveGateBoard()
		{
			if (gateBoard == null)
				return;

			gateBoard.Store.Detach(gateSweep);
			gateBoard.Leave(player.InternalName);
			TeamGateBoard.BudgetOf(world, Info.LaneWorkUnitsPerTick, Info.LaneMinUnitsPerSeat).SetPending(player.InternalName, false);
			gateBoard = null;
			gateMember = null;
			gateLayoutSeen = -1;
			gateFloorSwept = -1;
			gatePending.Clear();
		}
	}
}
