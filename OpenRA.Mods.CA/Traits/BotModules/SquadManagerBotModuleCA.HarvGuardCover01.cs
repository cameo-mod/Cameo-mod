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

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	// HARV-HIT-FAR-GUARD-01: read only. A fleeing harvester may run under the guard's guns; the guard is not ordered and nothing waits for it.
	public partial class SquadManagerBotModuleCA : IBotGuardUnits
	{
		void IBotGuardUnits.GuardUnits(List<Actor> into)
		{
			if (IsTraitDisabled)
				return;

			foreach (var squad in Squads)
			{
				if (squad.Type != SquadCAType.Protection)
					continue;

				for (var i = 0; i < squad.Units.Count; i++)
				{
					var a = squad.Units[i].Actor;
					if (a != null && !a.IsDead && a.IsInWorld)
						into.Add(a);
				}
			}
		}
	}
}
