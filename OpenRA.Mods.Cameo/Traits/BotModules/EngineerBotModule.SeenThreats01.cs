#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// HARV-HIT-FAR-GUARD-01: the remembered observations name the enemies near a field; only those this bot can see now are passed on (fog-honest, no world scan).
	public partial class EngineerBotModule : IBotSeenThreatProvider
	{
		void IBotSeenThreatProvider.SeenArmedUnits(Func<CPos, bool> near, List<Actor> into)
		{
			if (IsTraitDisabled)
				return;

			var situation = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation;
			if (situation == null)
				return;

			foreach (var enemy in world.Players)
			{
				if (enemy == player || enemy.NonCombatant || player.RelationshipWith(enemy) != PlayerRelationship.Enemy)
					continue;

				foreach (var o in situation.Remembered(enemy))
				{
					if (!o.Combat || o.Building || o.Defence || !near(o.Location))
						continue;

					var a = world.GetActorById(o.ActorID);
					if (a != null && !a.IsDead && a.IsInWorld && a.CanBeViewedByPlayer(player))
						into.Add(a);
				}
			}
		}
	}
}
