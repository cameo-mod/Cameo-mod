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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// DEF-LANES P3b: the zone graph of one topology generation, as the lane code reads it: zones, and gates that join them. Gates are
	/// held in key order (<see cref="LaneFootprint.CompareTo"/>), so a smaller gate index is a smaller gate key and every tie rule can be
	/// stated on the index. Zone ids are valid for this generation only and are never stored anywhere else. Pure, immutable.
	/// </summary>
	public sealed class LaneGraph
	{
		public readonly struct Edge
		{
			public readonly int Gate;
			public readonly int To;
			public readonly int Cost;

			public Edge(int gate, int to, int cost)
			{
				Gate = gate;
				To = to;
				Cost = cost;
			}
		}

		public readonly int Generation;
		public readonly int ZoneCount;
		readonly LaneFootprint[] gates;
		readonly int[][] gateZones;
		readonly Edge[][] edges;

		public int GateCount => gates.Length;
		public LaneFootprint Gate(int gate) => gates[gate];

		/// <summary>The zones a gate touches, ascending. Usually two; a gate on the map edge of a dead end can have one.</summary>
		public IReadOnlyList<int> ZonesOf(int gate) => gateZones[gate];

		/// <summary>The ways out of a zone, in (gate, zone) order.</summary>
		public IReadOnlyList<Edge> EdgesOf(int zone) => edges[zone];

		/// <summary>
		/// <paramref name="gateList"/>: each gate's footprint and the zones it touches, in any order (duplicates of one footprint are merged).
		/// <paramref name="zoneCentres"/>: one cell per zone, for the travel cost (centre to gate middle to centre, in cells, at least 1).
		/// </summary>
		public LaneGraph(int generation, IReadOnlyList<CPos> zoneCentres, IReadOnlyList<(LaneFootprint Footprint, IReadOnlyList<int> Zones)> gateList)
		{
			Generation = generation;
			ZoneCount = zoneCentres.Count;

			var merged = new SortedDictionary<LaneFootprint, SortedSet<int>>();
			foreach (var (footprint, zones) in gateList)
			{
				if (footprint == null || footprint.Count == 0)
					continue;

				if (!merged.TryGetValue(footprint, out var set))
					merged[footprint] = set = [];

				foreach (var zone in zones)
					if (zone >= 0 && zone < ZoneCount)
						set.Add(zone);
			}

			gates = new LaneFootprint[merged.Count];
			gateZones = new int[merged.Count][];
			var perZone = new List<Edge>[ZoneCount];
			for (var z = 0; z < ZoneCount; z++)
				perZone[z] = [];

			var g = 0;
			foreach (var (footprint, set) in merged)
			{
				gates[g] = footprint;
				gateZones[g] = [.. set];
				var middle = footprint.Middle;
				foreach (var from in gateZones[g])
					foreach (var to in gateZones[g])
						if (from != to)
							perZone[from].Add(new Edge(g, to, Math.Max(1, (zoneCentres[from] - middle).Length + (middle - zoneCentres[to]).Length)));

				g++;
			}

			// Gates were visited in key order and zones ascending, so each list is already in (gate, zone) order.
			edges = new Edge[ZoneCount][];
			for (var z = 0; z < ZoneCount; z++)
				edges[z] = [.. perZone[z]];
		}
	}

	/// <summary>
	/// The applicability pass (note 05 A), in zone-set form: which zones an enemy can reach from its sources without entering the defended
	/// zones. A gate of a defended zone is applicable when one of its zones outside the defended set is reached. Resumable under a work
	/// budget: one unit = one edge visit. The result does not depend on how the budget was cut.
	/// </summary>
	public sealed class LaneReach
	{
		readonly LaneGraph graph;
		readonly bool[] defended;
		readonly bool[] reached;
		readonly Queue<int> open = new();
		int zone = -1;
		int edge;

		public bool Done { get; private set; }
		public int Generation => graph.Generation;

		public LaneReach(LaneGraph graph, IEnumerable<int> defendedZones, IEnumerable<int> sourceZones)
		{
			this.graph = graph;
			defended = new bool[graph.ZoneCount];
			reached = new bool[graph.ZoneCount];
			foreach (var z in defendedZones)
				if (z >= 0 && z < graph.ZoneCount)
					defended[z] = true;

			foreach (var z in sourceZones)
				if (z >= 0 && z < graph.ZoneCount && !defended[z] && !reached[z])
				{
					reached[z] = true;
					open.Enqueue(z);
				}
		}

		/// <summary>Works until done or the budget is used; returns the units used.</summary>
		public int Step(int budget)
		{
			var used = 0;
			while (!Done && used < budget)
			{
				if (zone < 0)
				{
					if (open.Count == 0)
					{
						Done = true;
						break;
					}

					zone = open.Dequeue();
					edge = 0;
				}

				var list = graph.EdgesOf(zone);
				while (edge < list.Count && used < budget)
				{
					var to = list[edge++].To;
					used++;
					if (!defended[to] && !reached[to])
					{
						reached[to] = true;
						open.Enqueue(to);
					}
				}

				if (edge >= list.Count)
					zone = -1;
			}

			return used;
		}

		public bool IsDefended(int z) => defended[z];
		public bool Reached(int z) => Done && reached[z];

		/// <summary>Not done = applicable (the safe side). A gate that does not touch the defended set is never applicable for it.</summary>
		public bool Applicable(int gate)
		{
			var touches = false;
			var outsideReached = false;
			foreach (var z in graph.ZonesOf(gate))
			{
				if (defended[z])
					touches = true;
				else if (!Done || reached[z])
					outsideReached = true;
			}

			return touches && outsideReached;
		}
	}

	/// <summary>
	/// The travel table from one set of start zones (note 03 section 3.5, TEAM-CLUSTER-01 section 2): the cost in cells to every zone, and
	/// the first gate crossed on the way back to the start. Ties do not depend on the visit order: among all equally short ways the smallest
	/// gate index (= key) wins. Resumable under a work budget: one unit = one edge visit.
	/// </summary>
	public sealed class LaneRoutes
	{
		public const int Unreached = int.MaxValue;

		readonly LaneGraph graph;
		readonly int[] cost;
		readonly int[] viaGate;
		readonly int[] viaZone;
		readonly bool[] settled;
		readonly PriorityQueue<int, (int Cost, int Zone)> open = new();
		int zone = -1;
		int edge;

		public bool Done { get; private set; }
		public int Generation => graph.Generation;

		public LaneRoutes(LaneGraph graph, IEnumerable<int> startZones)
		{
			this.graph = graph;
			cost = new int[graph.ZoneCount];
			viaGate = new int[graph.ZoneCount];
			viaZone = new int[graph.ZoneCount];
			settled = new bool[graph.ZoneCount];
			Array.Fill(cost, Unreached);
			Array.Fill(viaGate, -1);
			Array.Fill(viaZone, -1);
			foreach (var z in startZones)
				if (z >= 0 && z < graph.ZoneCount && cost[z] != 0)
				{
					cost[z] = 0;
					open.Enqueue(z, (0, z));
				}
		}

		public int Step(int budget)
		{
			var used = 0;
			while (!Done && used < budget)
			{
				if (zone < 0)
				{
					// The queue can hold a zone more than once (one entry per improvement): only its first, cheapest entry counts.
					var next = -1;
					while (open.Count > 0)
					{
						var candidate = open.Dequeue();
						if (!settled[candidate])
						{
							next = candidate;
							break;
						}
					}

					if (next < 0)
					{
						Done = true;
						break;
					}

					settled[next] = true;
					zone = next;
					edge = 0;
				}

				var list = graph.EdgesOf(zone);
				while (edge < list.Count && used < budget)
				{
					var e = list[edge++];
					used++;
					var through = cost[zone] + e.Cost;
					if (through < cost[e.To])
					{
						cost[e.To] = through;
						viaGate[e.To] = e.Gate;
						viaZone[e.To] = zone;
						open.Enqueue(e.To, (through, e.To));
					}
					else if (through == cost[e.To] && !settled[e.To] && (e.Gate < viaGate[e.To] || (e.Gate == viaGate[e.To] && zone < viaZone[e.To])))
					{
						viaGate[e.To] = e.Gate;
						viaZone[e.To] = zone;
					}
				}

				if (edge >= list.Count)
					zone = -1;
			}

			return used;
		}

		/// <summary>Cells from the start set, or <see cref="Unreached"/>. Only read when <see cref="Done"/>.</summary>
		public int Cost(int z) => Done ? cost[z] : Unreached;

		/// <summary>The gate to cross from this zone toward the start set, -1 at a start zone or when unreached.</summary>
		public int GateToward(int z) => Done ? viaGate[z] : -1;

		/// <summary>The zone behind that gate, one step nearer the start set.</summary>
		public int NextToward(int z) => Done ? viaZone[z] : -1;
	}
}
