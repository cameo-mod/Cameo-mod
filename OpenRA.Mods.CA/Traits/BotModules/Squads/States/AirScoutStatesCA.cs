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
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	// AIR-SCOUT-01 (USER 12-14: helicopters scout the enemy base, fog-honest, and never sit idle before or after the scout).
	// A helicopter squad with no frontline and no target scouts instead of idling (switch row air_scout; off = idle as before).
	// The aim, in order:
	//   1. an unexplored public start (the start cells the tank sneak infers; read once at load),
	//   2. the frontier cell nearest a visible enemy building (IsNotHiddenUnit only),
	//   3. the frontier cell nearest the squad.
	// The frontier is unexplored in-bounds cells that border an explored cell, cached per state and pruned as cells are seen.
	// An aim with remembered threat, or with visible AA over it, is never picked; its path is threat-routed or a clean direct line.
	// One route search per re-aim, never per candidate. An aim is done once its cell is explored (seen) or its learned time runs out;
	// the aim just left is skipped. With no safe aim the squad goes home once and waits a hold before the next pick, and a frontline
	// (a CAS anchor squad) hands the squad back to the Gunship state.
	class AirScoutStateCA : AirStateBaseCA, IState
	{
		// Perf budgets, not behaviour values: a no-aim pick waits this many ticks before it tries again, and a stuck unit is sent
		// its path again at most this often.
		const int NoAimRetryTicks = 150;
		const int ReissueTicks = 25;

		CPos? aim;
		CPos? abandoned;
		int aimTick;
		int nextPickTick;
		int lastIssueTick;
		bool returnedToPool;
		List<CPos> path = new();
		List<CPos> frontierCache;
		bool frontierExhausted;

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

			// A frontline exists: the Gunship state attaches the squad to it, as before.
			if (FrontlineAnchor(owner) != null)
			{
				owner.FuzzyStateMachine.ChangeState(owner, new GunshipCASStateCA(), true);
				return;
			}

			// Enemy aircraft on the way are taken as the generic air wing takes them (air-to-air, visible only).
			var target = FindAirTarget(owner);
			if (target != null)
			{
				owner.TargetActor = target;
				owner.FuzzyStateMachine.ChangeState(owner, new AirAttackStateCA(), true);
				return;
			}

			var now = owner.World.WorldTick;
			if (aim != null)
			{
				var explored = owner.SquadManager.Player.Shroud.IsExplored(aim.Value);
				var timedOut = now - aimTick >= owner.SquadManager.ScoutAimTicks;
				if (!explored && !timedOut)
				{
					// Still on the way: units that stopped short are sent the path again, throttled.
					if (now - lastIssueTick >= ReissueTicks)
						IssuePath(owner, true);

					return;
				}

				abandoned = aim;
				aim = null;
			}

			if (now < nextPickTick)
				return;

			if (!PickAim(owner))
			{
				// No safe aim: home once, then a hold before the next pick, so the squad is never left without an order.
				nextPickTick = now + NoAimRetryTicks;
				if (!returnedToPool)
				{
					returnedToPool = true;
					Retreat(owner, flee: false, rearm: true, repair: true);
				}

				return;
			}

			// N1: every successful pick also spaces the next pick, so an aim that ends at once cannot re-pick every tick.
			nextPickTick = now + ReissueTicks;
			returnedToPool = false;
			aimTick = now;
			IssuePath(owner, false);
		}

		// Queues the path: the first waypoint replaces the current order, the rest and the aim are appended. With stoppedOnly, only
		// units with no activity that are still short of the aim are sent again.
		void IssuePath(SquadCA owner, bool stoppedOnly)
		{
			lastIssueTick = owner.World.WorldTick;
			var aimPos = owner.World.Map.CenterOfCell(aim.Value);
			var radius = (long)WDist.FromCells(owner.SquadManager.Info.DangerScanRadius).Length;
			var radiusSq = radius * radius;
			foreach (var a in owner.Units)
			{
				if (stoppedOnly && (a.Actor.IsDead || a.Actor.CurrentActivity != null || (a.Actor.CenterPosition - aimPos).HorizontalLengthSquared <= radiusSq))
					continue;

				for (var i = 0; i < path.Count; i++)
					SquadOrderDoor.Issue(owner.Bot, new Order("Move", a.Actor, Target.FromCell(owner.World, path[i]), i != 0));
			}
		}

		// The frontline the Gunship state would attach to: the largest ground-combat squad, as in GunshipCASStateCA.
		static SquadCA FrontlineAnchor(SquadCA owner)
		{
			return owner.SquadManager.Squads
				.Where(s => s.IsValid && s != owner &&
					(s.Type == SquadCAType.Rush || s.Type == SquadCAType.Protection ||
					 s.Type == SquadCAType.FireSupport || s.Type == SquadCAType.Guerrilla ||
					 s.Type == SquadCAType.Artillery))
				.MaxByOrDefault(s => s.Units.Count);
		}

		// Picks the aim and its path. False when no safe aim exists this pick.
		bool PickAim(SquadCA owner)
		{
			var picked = ScoutAim(owner);
			if (picked == null)
				return false;

			aim = picked.Value.Cell;
			path = picked.Value.Path;
			return true;
		}

		// The aim by priority, then one route check for the chosen cell only.
		(CPos Cell, List<CPos> Path)? ScoutAim(SquadCA owner)
		{
			var map = owner.World.Map;
			var shroud = owner.SquadManager.Player.Shroud;
			var leader = owner.Units[0].Actor;
			var leaderCell = map.CellContaining(leader.CenterPosition);
			var skip = abandoned;

			bool Usable(CPos c) => map.Contains(c) && !shroud.IsExplored(c) && (!skip.HasValue || skip.Value != c) && owner.SquadManager.RememberedThreatAt(c) == 0;

			CPos? chosen = null;

			// 1. An unexplored public start, nearest first.
			foreach (var s in owner.SquadManager.PublicStartCells())
				if (Usable(s) && (!chosen.HasValue || (s - leaderCell).LengthSquared < (chosen.Value - leaderCell).LengthSquared))
					chosen = s;

			// 2 and 3. The frontier, nearest the visible enemy building that steers the scout, else nearest the squad. The cache is
			// built once per state and pruned on each pick, so a pick reads it and does not scan the map again unless it is empty.
			// N2: an empty frontier is rebuilt once; if it is still empty the flag stops every later pick from rescanning the map.
			if (!chosen.HasValue && !frontierExhausted)
			{
				frontierCache ??= BuildFrontier(owner);
				frontierCache.RemoveAll(c => !map.Contains(c) || shroud.IsExplored(c));
				if (frontierCache.Count == 0)
				{
					frontierCache = BuildFrontier(owner);
					frontierExhausted = frontierCache.Count == 0;
				}

				var steer = VisibleEnemyBuildingCell(owner, leaderCell) ?? leaderCell;
				foreach (var c in frontierCache)
					if (Usable(c) && (!chosen.HasValue || (c - steer).LengthSquared < (chosen.Value - steer).LengthSquared))
						chosen = c;
			}

			if (!chosen.HasValue)
			{
				var grid = owner.SquadManager.airStrikeGrid;
				if (grid == null || grid.Length == 0)
					return null;

				// N1: a grid cell is taken only if it is usable now (an explored cell would end the aim at once).
				var cell = grid[BotRng.For(owner.Bot, nameof(AirScoutStateCA)).Next(0, grid.Length)];
				if (!Usable(cell))
					return null;

				chosen = cell;
			}

			var route = owner.SquadManager.RouteAroundThreat(leader, chosen.Value);
			if (!SafeAim(owner, chosen.Value, route))
				return null;

			return (chosen.Value, RoutedPath(route, chosen.Value));
		}

		// The cell of the visible enemy building nearest the squad, or null when none is visible.
		static CPos? VisibleEnemyBuildingCell(SquadCA owner, CPos from)
		{
			var map = owner.World.Map;
			CPos? nearest = null;
			foreach (var a in owner.World.Actors)
			{
				if (a.IsDead || !a.Info.HasTraitInfo<BuildingInfo>() || owner.SquadManager.Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || !owner.SquadManager.IsNotHiddenUnit(a))
					continue;

				var c = map.CellContaining(a.CenterPosition);
				if (!nearest.HasValue || (c - from).LengthSquared < (nearest.Value - from).LengthSquared)
					nearest = c;
			}

			return nearest;
		}

		// The unexplored in-bounds cells that border an explored cell: the frontier the squad can scout.
		static List<CPos> BuildFrontier(SquadCA owner)
		{
			var map = owner.World.Map;
			var shroud = owner.SquadManager.Player.Shroud;

			bool NeighbourExplored(CPos c)
			{
				for (var dx = -1; dx <= 1; dx++)
					for (var dy = -1; dy <= 1; dy++)
						if ((dx != 0 || dy != 0) && map.Contains(new CPos(c.X + dx, c.Y + dy)) && shroud.IsExplored(new CPos(c.X + dx, c.Y + dy)))
							return true;

				return false;
			}

			return map.AllCells.Where(c => map.Contains(c) && !shroud.IsExplored(c) && NeighbourExplored(c)).ToList();
		}

		// An aim is safe when no visible AA covers it and its path is threat-routed or a clean direct line.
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
