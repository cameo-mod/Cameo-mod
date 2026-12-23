#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	internal static class NavyPanicCA
	{
		internal static bool ShouldFlee(int combatants, int squadSize, int observed, int damage)
		{
			if (combatants == 0)
				return false;

			var panic = (combatants + squadSize - observed) * (int)DamageState.Critical + damage;
			return panic > squadSize * (int)DamageState.Medium;
		}
	}
}
