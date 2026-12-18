#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	// AIR-SCOUT-01 (USER 12-14: helicopters scout the enemy base, fog-honest, never idle before or after the scout). A helicopter
	// squad with no frontline and no target scouts instead of idling. The aim is an unexplored frontier cell (a cell the bot's own
	// shroud has not explored, next to one it has): the frontier nearest an enemy building the bot can see now, else the frontier
	// farthest from the squad. No hidden enemy is read.
	// Threat (Orchestrator, USER rule: threat map everywhere, garrisons count as AA): an aim cell must carry no remembered threat and no
	// visible anti-air, and its route must be a threat-routed path or a clean direct line. A scout that flies into known AA is a loss.
	// After the aim is reached a new one is picked, so the squad never sits.
	class AirScoutStateCA : AirStateBaseCA, IState
	{
		CPos? aim;
		List<CPos> path = new();

		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			if (ShouldFlee(owner))
			{
				owner.FuzzyStateMachine.ChangeState(owner, new AirFleeStateCA(), true);
				return;
			}

			// A target found on the way is taken like the generic air wing would take it.
			var target = FindDefenselessTarget(owner);
			if (target != null)
			{
				owner.TargetActor = target;
				owner.FuzzyStateMachine.ChangeState(owner, new AirAttackStateCA(), true);
				return;
			}

			var map = owner.World.Map;
			var radius = WDist.FromCells(owner.SquadManager.Info.DangerScanRadius).Length;

			if (aim == null || owner.Units.All(a => a.Actor.IsDead || (a.Actor.CenterPosition - map.CenterOfCell(aim.Value)).HorizontalLength <= radius))
			{
				if (!PickAim(owner))
					return;

				IssuePath(owner);
				return;
			}

			// Still on the way: a unit that stopped short gets the path again, the aim is kept.
			var aimPos = map.CenterOfCell(aim.Value);
			if (owner.Units.Any(a => !a.Actor.IsDead && a.Actor.CurrentActivity == null && (a.Actor.CenterPosition - aimPos).HorizontalLength > radius))
				IssuePath(owner);
		}

		// Threat-routed path for the whole squad: the route waypoints (if the squad has one), then the aim.
		void IssuePath(SquadCA owner)
		{
			foreach (var a in owner.Units)
				for (var i = 0; i < path.Count; i++)
					owner.Bot.QueueOrder(new Order("Move", a.Actor, Target.FromCell(owner.World, path[i]), i != 0));
		}

		// Picks the aim and its path. False when no safe aim exists this tick (the squad keeps its current aim).
		bool PickAim(SquadCA owner)
		{
			var picked = ScoutAim(owner);
			if (picked == null)
				return false;

			aim = picked.Value.Cell;
			path = picked.Value.Path;
			return true;
		}

		// The scout aim and its path. Remembered threat and visible AA both veto a cell; the route must be threat-routed or the direct line
		// must be clean. With no frontier left the squad takes a random strike-grid cell, so it still moves.
		(CPos Cell, List<CPos> Path)? ScoutAim(SquadCA owner)
		{
			var map = owner.World.Map;
			var shroud = owner.SquadManager.Player.Shroud;
			var leader = owner.Units[0].Actor;
			var leaderCell = map.CellContaining(leader.CenterPosition);

			bool NeighbourExplored(CPos c)
			{
				for (var dx = -1; dx <= 1; dx++)
					for (var dy = -1; dy <= 1; dy++)
						if ((dx != 0 || dy != 0) && map.Contains(new CPos(c.X + dx, c.Y + dy)) && shroud.IsExplored(new CPos(c.X + dx, c.Y + dy)))
							return true;

				return false;
			}

			var frontier = map.AllCells
				.Where(c => !shroud.IsExplored(c) && NeighbourExplored(c) && owner.SquadManager.RememberedThreatAt(c) == 0)
				.ToList();

			if (frontier.Count == 0)
			{
				var grid = owner.SquadManager.airStrikeGrid;
				if (grid == null || grid.Length == 0)
					return null;

				var cell = grid.Random(owner.Random);
				var gridRoute = owner.SquadManager.RouteAroundThreat(leader, cell);
				if (!SafeAim(owner, cell, gridRoute))
					return null;

				return (cell, RoutedPath(gridRoute, cell));
			}

			var visibleEnemyCells = owner.World.Actors
				.Where(a => !a.IsDead && a.Info.HasTraitInfo<BuildingInfo>() && owner.SquadManager.Player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy && owner.SquadManager.IsNotHiddenUnit(a))
				.Select(a => map.CellContaining(a.CenterPosition))
				.ToList();

			// Nearest-first order of the candidates; the first one that passes the threat checks wins.
			var ordered = frontier.OrderByDescending(c => (c - leaderCell).LengthSquared).AsEnumerable();
			if (visibleEnemyCells.Count > 0)
			{
				var nearestEnemy = visibleEnemyCells.MinBy(e => (e - leaderCell).LengthSquared);
				ordered = frontier.OrderBy(c => (c - nearestEnemy).LengthSquared);
			}

			foreach (var cell in ordered)
			{
				var route = owner.SquadManager.RouteAroundThreat(leader, cell);
				if (SafeAim(owner, cell, route))
					return (cell, RoutedPath(route, cell));
			}

			return null;
		}

		// An aim is safe when no visible AA covers it and the path is threat-routed or a clean direct line.
		bool SafeAim(SquadCA owner, CPos cell, List<CPos> route)
		{
			var map = owner.World.Map;
			var leader = owner.Units[0].Actor;
			if (!NearToPosSafely(owner, map.CenterOfCell(cell)))
				return false;

			if (route != null && route.Count > 0)
				return true;

			return IsPathSafe(owner, leader.CenterPosition, map.CenterOfCell(cell));
		}

		static List<CPos> RoutedPath(List<CPos> route, CPos cell)
		{
			var path = route != null && route.Count > 0 ? new List<CPos>(route) : new List<CPos>();
			path.Add(cell);
			return path;
		}

		public void Deactivate(SquadCA owner) { }
	}
}
