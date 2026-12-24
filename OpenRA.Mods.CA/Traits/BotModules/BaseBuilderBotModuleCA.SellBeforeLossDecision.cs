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
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA
	{
		bool SellLossShouldSell(Actor building, AttackInfo hit)
		{
			if (!SellLossPrecheck(building, hit))
				return false;

			// These are the two existing ShouldSell circle queries, reached only after the loss check.
			var enemies = building.World.FindActorsInCircle(building.CenterPosition, WDist.FromCells(Info.SellScanRadius))
				.Where(a => a.CanBeViewedByPlayer(player) && IsEnemyGroundUnit(a)).ToList();
			if (enemies.Count == 0)
				return SellLossRefuse(building, "no_seen_enemy");

			var allies = building.World.FindActorsInCircle(building.CenterPosition, WDist.FromCells(Info.SellScanRadius))
				.Where(a => a != null && a.Owner != null && !a.IsDead && a.IsInWorld &&
					(a.Owner == player || player.RelationshipWith(a.Owner) == PlayerRelationship.Ally)).ToList();
			return SellLossForces(building, enemies, allies);
		}
	}
}
