#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// BOT-DISGUISE-02: what this computer player last saw of each enemy that can wear a disguise. While the enemy is out of its sight
	// that answer stands (SquadManagerBotModuleCA.DisguiseFools). Bots think only on the host, so nothing here is synced; it lasts as
	// long as the player actor, and a loaded game starts with nothing seen.
	public sealed partial class ModularBot : IBotLastSeenDisguise
	{
		Dictionary<Actor, (OpenRA.Player Owner, bool Fooled)> lastSeenDisguises;

		bool IBotLastSeenDisguise.Watching => IsEnabled;

		bool IBotLastSeenDisguise.LastSawFooled(Actor target)
		{
			return lastSeenDisguises != null && lastSeenDisguises.TryGetValue(target, out var seen) && seen.Owner == target.Owner && seen.Fooled;
		}

		// every tick, before the modules think: only actors that can wear a disguise, and of those only the enemies in sight
		void NoteDisguisesInSight()
		{
			foreach (var pair in world.ActorsWithTrait<IEffectiveOwner>())
			{
				var target = pair.Actor;
				if (target.IsDead || !target.IsInWorld || player.RelationshipWith(target.Owner) != PlayerRelationship.Enemy || !target.CanBeViewedByPlayer(player))
					continue;

				lastSeenDisguises ??= [];
				lastSeenDisguises[target] = (target.Owner, !target.AppearsHostileTo(player.PlayerActor));
			}

			// the dead and those that changed their real owner leave
			if (lastSeenDisguises != null && world.WorldTick % 100 == 0)
				foreach (var gone in lastSeenDisguises.Where(x => x.Key.IsDead || x.Key.Owner != x.Value.Owner).Select(x => x.Key).ToList())
					lastSeenDisguises.Remove(gone);
		}
	}
}
