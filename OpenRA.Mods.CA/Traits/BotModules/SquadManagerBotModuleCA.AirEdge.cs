#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	// TACTICS-01 T5: the choice made for one air strike. Edge = the edge arc was taken. ForwardCost and BackwardCost are the best discounted
	// path cost per arc direction (-1 when that direction had no usable exit). ArcLength is the chosen arc's anchor count (0 for the threat route).
	public readonly record struct AirEdgeChoice(bool Edge, List<CPos> Route, long ThreatCost, long EdgeCost, long ForwardCost, long BackwardCost, long Discount, int ArcLength, int Lookups);

	public partial class SquadManagerBotModuleCA
	{
		// TACTICS-01 T5 (tac_air_edge, rank 388): an air strike may take an edge arc round the map (the TankSneak ring) when the whole path's
		// remembered anti-air cost, after the learned discount, is below the threat route's. The discount is learned as tac.air_edge_bonus_permille.
		public const string AirEdgeBonusKnob = "tac.air_edge_bonus_permille";

		// Order budget: the arc is sampled to this many anchors, the same cap as RouteAroundThreat's default.
		public const int AirEdgeWaypoints = 4;

		// Perf budget: exit anchors tried per route call (evenly spaced round the ring, both arc directions each).
		public const int AirEdgeExitCandidates = 8;

		// Perf budget: samples per leg of the path cost.
		public const int AirEdgeLegSamples = 8;

		IBotLearnedKnobs airEdgeKnobs;
		bool airEdgeKnobsResolved;

		// The map-edge ring, built once (N1): it depends only on the map bounds and the ring knobs.
		List<TankSneak.Pt> airEdgeRing;

		// The switch row tac_air_edge: the Info flag, armed in ai.yaml. Off = an air strike takes only the threat route, as before.
		AblationLatch ablateAirEdge;

		internal bool AirEdgeOn => Info.AirEdgeOn && !ablateAirEdge.Off(Player, AblationIds.AirEdge);

		internal int AirEdgeBonusPermille
		{
			get
			{
				if (!airEdgeKnobsResolved)
				{
					airEdgeKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
					airEdgeKnobsResolved = true;
				}

				return RefineryLearn.Resolve(airEdgeKnobs, AirEdgeBonusKnob, Info.AirEdgeBonusPermille, 0, 1000);
			}
		}

		List<TankSneak.Pt> AirEdgeRing
		{
			get
			{
				if (airEdgeRing == null)
				{
					var b = World.Map.Bounds;
					airEdgeRing = TankSneak.Ring(b.Left, b.Top, b.Right - 1, b.Bottom - 1, Math.Max(1, Info.TankSneakRingInset), Math.Max(2, Info.TankSneakRingStep));
				}

				return airEdgeRing;
			}
		}

		// The remembered anti-air cost of an air route through these cells, each region counted once: the router's own air read.
		internal int RememberedAirCost(IReadOnlyList<CPos> cells)
		{
			if (routeRouters == null || routeRouters.Length == 0 || cells == null || cells.Count == 0)
				return 0;

			return routeRouters[0].RememberedAirCost(cells);
		}

		// The remembered anti-air cost of the whole path from -> waypoints -> to. Each leg is sampled at AirEdgeLegSamples cells, so a long
		// straight leg is measured, not only its ends; the router counts each region once across the path.
		long PathCost(CPos from, IReadOnlyList<CPos> waypoints, CPos to)
		{
			var cells = new List<CPos>();
			var prev = from;
			for (var i = 0; i <= waypoints.Count; i++)
			{
				var next = i < waypoints.Count ? waypoints[i] : to;
				for (var s = 1; s <= AirEdgeLegSamples; s++)
					cells.Add(new CPos(prev.X + (next.X - prev.X) * s / AirEdgeLegSamples, prev.Y + (next.Y - prev.Y) * s / AirEdgeLegSamples));

				prev = next;
			}

			return RememberedAirCost(cells);
		}

		// Chooses the cheaper of the threat route and the best edge arc. An edge arc runs from the ring anchor nearest the leader, round the ring
		// (both directions), to one of AirEdgeExitCandidates exits. Each candidate is priced over its whole path, discounted by the learned bonus.
		// Among the edge candidates the lowest cost wins; a tie goes to the shorter arc, then to the forward one. The edge arc is taken only when
		// strictly cheaper than the threat route, so a tie keeps the threat route.
		internal AirEdgeChoice PreferAirEdge(CPos from, CPos to, List<CPos> threatRoute)
		{
			var threatCost = PathCost(from, threatRoute, to);
			var lookups = PathCellCount(threatRoute.Count);
			var discount = 1000L - AirEdgeBonusPermille;
			var ring = AirEdgeRing;
			var map = World.Map;
			var dirCost = new long[] { -1, -1 };
			List<CPos> edgeRoute = null;
			long edgeCost = 0;
			var edgeLength = 0;
			var edgeForward = false;

			if (ring.Count >= 4)
			{
				var entry = TankSneak.Nearest(ring, from.X, from.Y);
				for (var k = 0; k < AirEdgeExitCandidates; k++)
				{
					var exit = (int)((long)k * ring.Count / AirEdgeExitCandidates);
					for (var dir = 0; dir < 2; dir++)
					{
						var forward = dir == 0;
						var arc = TankSneak.Arc(ring, entry, exit, forward);
						if (arc.Count < 2)
							continue;

						var waypoints = AirEdgeSample(arc, map);
						if (waypoints.Count == 0)
							continue;

						var cost = PathCost(from, waypoints, to) * discount / 1000L;
						lookups += PathCellCount(waypoints.Count);
						if (dirCost[dir] < 0 || cost < dirCost[dir])
							dirCost[dir] = cost;

						if (edgeRoute == null || cost < edgeCost
							|| (cost == edgeCost && (arc.Count < edgeLength || (arc.Count == edgeLength && forward && !edgeForward))))
						{
							edgeRoute = waypoints;
							edgeCost = cost;
							edgeLength = arc.Count;
							edgeForward = forward;
						}
					}
				}
			}

			var edge = edgeRoute != null && edgeCost < threatCost;
			return new AirEdgeChoice(
				edge,
				edge ? edgeRoute : threatRoute,
				threatCost,
				edgeRoute != null ? edgeCost : -1,
				dirCost[0],
				dirCost[1],
				discount,
				edge ? edgeLength : 0,
				lookups);
		}

		// The cells PathCost prices for a path of this many waypoints (the DEV timing row reads the count).
		static int PathCellCount(int waypointCount) => (waypointCount + 1) * AirEdgeLegSamples;

		// At most AirEdgeWaypoints evenly spaced anchors of the arc, inside the map.
		static List<CPos> AirEdgeSample(List<TankSneak.Pt> arc, Map map)
		{
			var cells = new List<CPos>();
			var n = Math.Min(AirEdgeWaypoints, arc.Count);
			for (var i = 0; i < n; i++)
			{
				var p = arc[(i + 1) * arc.Count / (n + 1)];
				var c = new CPos(p.X, p.Y);
				if (map.Contains(c))
					cells.Add(c);
			}

			return cells;
		}
	}
}
