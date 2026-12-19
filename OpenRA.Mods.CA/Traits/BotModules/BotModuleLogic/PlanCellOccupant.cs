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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// CLEAR-PLAN-CELLS-01 phase 1a (USER 12-18: a planned footprint blocked only by friendly units is cleared, never re-planned): the ONE occupant classifier.
	/// It says who holds a footprint cell, from this player's side. Pure: it reads the ownership and the diplomatic relation only. The planned-cell rule and the
	/// DEV crawl log both read it, so there is one copy. The relation is the one the DEV log has always used: own; else neutral for a non-combatant owner;
	/// else the player's relationship to the owner.
	/// </summary>
	public static class PlanCellOccupant
	{
		public enum Relation { Own, Ally, Enemy, Neutral }

		public static Relation Of(Player player, Actor occupant)
		{
			if (occupant.Owner == player)
				return Relation.Own;

			if (occupant.Owner.NonCombatant)
				return Relation.Neutral;

			var relationship = player.RelationshipWith(occupant.Owner);
			return relationship == PlayerRelationship.Ally ? Relation.Ally
				: relationship == PlayerRelationship.Enemy ? Relation.Enemy
				: Relation.Neutral;
		}

		/// <summary>
		/// CLEAR-PLAN 1b part 2a: every actor on a footprint tile, from the actor map and the building influence (the two sources the DEV log reads). Pure: no order, no state.
		/// </summary>
		public static List<Actor> BlockersAt(World world, IEnumerable<CPos> footprint)
		{
			var influence = world.WorldActor.TraitOrDefault<BuildingInfluence>();
			var found = new List<Actor>();
			foreach (var t in footprint)
			{
				if (!world.Map.Contains(t))
					continue;

				foreach (var a in world.ActorMap.GetActorsAt(t))
					if (!found.Contains(a))
						found.Add(a);

				if (influence != null)
					foreach (var b in influence.GetBuildingsAt(t))
						if (!found.Contains(b))
							found.Add(b);
			}

			return found;
		}

		/// <summary>
		/// CLEAR-PLAN 1b part 2a: true only when there is at least one blocker and every blocker is an OWN mobile unit (not a building). This is the only refusal the move-off rule may clear.
		/// </summary>
		public static bool OnlyOwnMovable(Player player, IEnumerable<Actor> blockers)
		{
			var any = false;
			foreach (var a in blockers)
			{
				any = true;
				if (a.Owner != player || !a.Info.HasTraitInfo<MobileInfo>() || a.Info.HasTraitInfo<BuildingInfo>())
					return false;
			}

			return any;
		}
	}
}
