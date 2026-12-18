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
	public partial class SquadManagerBotModuleCA
	{
		// TACTICS-01 T5 (tac_air_edge, rank 388): an air strike may take an edge arc round the map (the TankSneak ring) when the arc's remembered
		// anti-air cost, after the learned discount, is below the threat route's. The discount is learned as tac.air_edge_bonus_permille (prior 200).
		// The arc is sampled to AirEdgeWaypoints anchors: an order budget, the same cap as RouteAroundThreat's default.
		public const string AirEdgeBonusKnob = "tac.air_edge_bonus_permille";
		public const int AirEdgeWaypoints = 4;

		IBotLearnedKnobs airEdgeKnobs;
		bool airEdgeKnobsResolved;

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

		// The remembered anti-air cost of an air route through these cells, each region counted once: the router's own air read.
		internal int RememberedAirCost(IReadOnlyList<CPos> cells)
		{
			if (routeRouters == null || routeRouters.Length == 0 || cells == null || cells.Count == 0)
				return 0;

			return routeRouters[0].RememberedAirCost(cells);
		}

		// Returns the cheaper of the threat route and the two edge arcs (one each way round the ring), the arc's cost discounted by the learned bonus.
		// Ties keep the threat route. The arcs run from the ring anchor nearest the leader to the one nearest the target.
		internal List<CPos> PreferAirEdge(CPos from, CPos to, List<CPos> threatRoute)
		{
			var map = World.Map;
			var b = map.Bounds;
			var ring = TankSneak.Ring(b.Left, b.Top, b.Right - 1, b.Bottom - 1, Math.Max(1, Info.TankSneakRingInset), Math.Max(2, Info.TankSneakRingStep));
			if (ring.Count < 4)
				return threatRoute;

			var ringFrom = TankSneak.Nearest(ring, from.X, from.Y);
			var ringTo = TankSneak.Nearest(ring, to.X, to.Y);
			var discount = 1000L - AirEdgeBonusPermille;
			var best = threatRoute;
			var bestCost = (long)RememberedAirCost(threatRoute);
			for (var direction = 0; direction < 2; direction++)
			{
				var arc = AirEdgeSample(TankSneak.Arc(ring, ringFrom, ringTo, direction == 0), map);
				if (arc.Count == 0)
					continue;

				var cost = (long)RememberedAirCost(arc) * discount / 1000L;
				if (cost < bestCost)
				{
					best = arc;
					bestCost = cost;
				}
			}

			return best;
		}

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
