#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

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
	// farthest from the squad. No hidden enemy is read. After the aim is reached a new one is picked, so the squad never sits.
	class AirScoutStateCA : AirStateBaseCA, IState
	{
		CPos? aim;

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
				aim = ScoutAim(owner);
				if (aim == null)
					return;

				foreach (var a in owner.Units)
					owner.Bot.QueueOrder(new Order("Move", a.Actor, Target.FromCell(owner.World, aim.Value), false));

				return;
			}

			// Still on the way: a unit that stopped short is sent again, the aim is kept.
			var aimPos = map.CenterOfCell(aim.Value);
			foreach (var a in owner.Units)
				if (!a.Actor.IsDead && a.Actor.CurrentActivity == null && (a.Actor.CenterPosition - aimPos).HorizontalLength > radius)
					owner.Bot.QueueOrder(new Order("Move", a.Actor, Target.FromCell(owner.World, aim.Value), false));
		}

		// The scout aim. Explored-only: the bot's own shroud decides the frontier, and only enemy buildings that are visible now
		// (IsNotHiddenUnit) steer it. With no frontier left the squad takes a random strike-grid cell, so it still moves.
		CPos? ScoutAim(SquadCA owner)
		{
			var map = owner.World.Map;
			var shroud = owner.SquadManager.Player.Shroud;
			var leaderCell = map.CellContaining(owner.Units[0].Actor.CenterPosition);

			bool NeighbourExplored(CPos c)
			{
				for (var dx = -1; dx <= 1; dx++)
					for (var dy = -1; dy <= 1; dy++)
						if ((dx != 0 || dy != 0) && map.Contains(new CPos(c.X + dx, c.Y + dy)) && shroud.IsExplored(new CPos(c.X + dx, c.Y + dy)))
							return true;

				return false;
			}

			var frontier = map.AllCells.Where(c => !shroud.IsExplored(c) && NeighbourExplored(c)).ToList();
			if (frontier.Count == 0)
			{
				var grid = owner.SquadManager.airStrikeGrid;
				return grid == null || grid.Length == 0 ? null : grid.Random(owner.Random);
			}

			var visibleEnemyCells = owner.World.Actors
				.Where(a => !a.IsDead && a.Info.HasTraitInfo<BuildingInfo>() && owner.SquadManager.Player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy && owner.SquadManager.IsNotHiddenUnit(a))
				.Select(a => map.CellContaining(a.CenterPosition))
				.ToList();

			if (visibleEnemyCells.Count > 0)
			{
				var enemyCell = visibleEnemyCells.MinBy(c => (c - leaderCell).LengthSquared);
				return frontier.MinBy(c => (c - enemyCell).LengthSquared);
			}

			return frontier.MaxBy(c => (c - leaderCell).LengthSquared);
		}

		public void Deactivate(SquadCA owner) { }
	}
}
