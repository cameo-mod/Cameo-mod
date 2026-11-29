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
	/// TEAM-CLUSTER-01 slice team_pincer: what an attack order asks of the gate tables of ONE topology generation. The entrances of a target
	/// zone, the travel from a start zone to each of them (routes that do not cross the target zone), and a staging cell before an entrance.
	/// Routes are kept per start zone and are stepped under the caller's budget (<see cref="Step"/>): a query never does route work itself.
	/// Pure: the map is read through the delegates the caller passes. Dropped whole when the generation changes.
	/// </summary>
	public sealed class GateEntranceTables
	{
		public const int Unreachable = int.MaxValue;

		readonly LaneGraph graph;
		readonly int maxStarts;

		// Insertion order = age: the oldest start zone leaves when a new one does not fit.
		readonly List<(int Start, LaneRoutes Routes)> routes = [];

		// The entrance cells handed out, with the target zone they were handed out for (the side of the gate that is NOT the approach side).
		readonly Dictionary<CPos, (int Gate, int TargetZone)> entrances = [];

		public LaneGraph Graph => graph;

		public GateEntranceTables(LaneGraph graph, int maxStarts)
		{
			this.graph = graph;
			this.maxStarts = Math.Max(1, maxStarts);
		}

		/// <summary>
		/// The middle cells of the gates of a zone that lead to another zone, in gate key order. A later call for another target zone that
		/// shares a gate takes that gate over (one order at a time asks; the newest asker is the live one).
		/// </summary>
		public IReadOnlyList<CPos> EntrancesOf(int targetZone)
		{
			var list = new List<CPos>();
			if (targetZone < 0 || targetZone >= graph.ZoneCount)
				return list;

			var last = -1;
			foreach (var edge in graph.EdgesOf(targetZone))
			{
				// Edges are in (gate, zone) order: a gate that joins three zones shows up twice in a row.
				if (edge.Gate == last)
					continue;

				last = edge.Gate;
				var middle = graph.Gate(edge.Gate).Middle;
				if (entrances.TryGetValue(middle, out var known) && known.Gate != edge.Gate)
					continue;

				entrances[middle] = (edge.Gate, targetZone);
				list.Add(middle);
			}

			return list;
		}

		/// <summary>Asks for the routes of a start zone. False = not a zone.</summary>
		public bool Want(int startZone)
		{
			if (startZone < 0 || startZone >= graph.ZoneCount)
				return false;

			foreach (var (start, _) in routes)
				if (start == startZone)
					return true;

			if (routes.Count >= maxStarts)
				routes.RemoveAt(0);

			routes.Add((startZone, new LaneRoutes(graph, [startZone])));
			return true;
		}

		public bool HasWork
		{
			get
			{
				foreach (var (_, r) in routes)
					if (!r.Done)
						return true;

				return false;
			}
		}

		/// <summary>Route work, oldest start zone first. Returns the units used (one unit = one edge visit).</summary>
		public int Step(int budget)
		{
			var used = 0;
			foreach (var (_, r) in routes)
			{
				if (used >= budget)
					break;

				if (!r.Done)
					used += r.Step(budget - used);
			}

			return used;
		}

		LaneRoutes Ready(int startZone)
		{
			foreach (var (start, r) in routes)
				if (start == startZone)
					return r.Done ? r : null;

			return null;
		}

		// The route from the start set to this zone passes through the target zone (or starts in it): an approach from there is no flank.
		bool Crosses(LaneRoutes r, int zone, int targetZone)
		{
			for (var steps = 0; zone >= 0 && steps <= graph.ZoneCount; steps++)
			{
				if (zone == targetZone)
					return true;

				zone = r.NextToward(zone);
			}

			return false;
		}

		// The approach zone of an entrance (the cheapest zone of its gate that is not the target zone and is reached without crossing it) and the
		// travel to the entrance through it. Ties: the lower zone id.
		int Approach(LaneRoutes r, int startZone, CPos from, int gate, int targetZone, out int approachZone)
		{
			approachZone = -1;
			var best = Unreachable;
			var middle = graph.Gate(gate).Middle;
			foreach (var zone in graph.ZonesOf(gate))
			{
				if (zone == targetZone)
					continue;

				var cost = r.Cost(zone);
				if (cost == LaneRoutes.Unreached || Crosses(r, zone, targetZone))
					continue;

				// The last leg: from where the route enters the approach zone (the caller's own cell in its start zone) to the entrance.
				var entered = zone == startZone ? from : graph.Gate(r.GateToward(zone)).Middle;
				var total = (long)cost + (entered - middle).Length;
				if (total < best)
				{
					best = (int)Math.Min(total, Unreachable - 1);
					approachZone = zone;
				}
			}

			return best;
		}

		/// <summary>
		/// Travel in cells from a cell of the start zone to an entrance. <see cref="Unreachable"/> = not an entrance that was handed out, the routes
		/// of the start zone are not done yet (they are asked for here), or no route that stays out of the target zone.
		/// </summary>
		public int TravelCells(int startZone, CPos from, CPos entrance)
		{
			if (!Want(startZone) || !entrances.TryGetValue(entrance, out var e))
				return Unreachable;

			var r = Ready(startZone);
			return r == null ? Unreachable : Approach(r, startZone, from, e.Gate, e.TargetZone, out _);
		}

		/// <summary>
		/// A staging cell <paramref name="hops"/> zones before the entrance on the route from the start zone (1 = the approach zone itself). The
		/// cells on the straight line from the way onward back to the way in are tried in that order, at most <paramref name="maxCells"/> of
		/// them: the first that lies in the staging zone and that <paramref name="usable"/> accepts (passable, hidden) wins. Null = none.
		/// </summary>
		public CPos? StagingCell(int startZone, CPos from, CPos entrance, int hops, int maxCells, Func<CPos, int> zoneAt, Func<CPos, bool> usable)
		{
			if (!Want(startZone) || !entrances.TryGetValue(entrance, out var e))
				return null;

			var r = Ready(startZone);
			if (r == null || Approach(r, startZone, from, e.Gate, e.TargetZone, out var zone) == Unreachable)
				return null;

			// Back along the route: the staging zone and the gate that leads onward from it.
			var onward = entrance;
			for (var i = 1; i < hops && zone != startZone; i++)
			{
				var gate = r.GateToward(zone);
				var next = r.NextToward(zone);
				if (gate < 0 || next < 0)
					break;

				onward = graph.Gate(gate).Middle;
				zone = next;
			}

			var entered = zone == startZone ? from : graph.Gate(r.GateToward(zone)).Middle;
			var dx = entered.X - onward.X;
			var dy = entered.Y - onward.Y;
			var length = Math.Max(Math.Abs(dx), Math.Abs(dy));
			var tries = Math.Min(length, Math.Max(1, maxCells));
			for (var i = 1; i <= tries; i++)
			{
				var cell = new CPos(onward.X + dx * i / length, onward.Y + dy * i / length);
				if (zoneAt(cell) == zone && usable(cell))
					return cell;
			}

			return null;
		}
	}
}
