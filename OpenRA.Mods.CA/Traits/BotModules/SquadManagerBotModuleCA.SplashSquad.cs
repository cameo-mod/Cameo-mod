#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		/// <summary>SPLASH-SPREAD-01 step 0 (DEV only): the squad that lists the unit now. False = none (idle pool, harvester, any unit this module does not lead). Reads only.</summary>
		public bool DevSquadOf(Actor unit, out bool push, out bool guard, out int units)
		{
			push = guard = false;
			units = 0;
			if (!Members.TryGet(unit, out var container))
				return false;

			foreach (var s in Squads)
			{
				if (!ReferenceEquals(s.Units, container))
					continue;

				push = s.Type == SquadCAType.Rush && s.TeamPushSeq > 0;
				guard = s.Type == SquadCAType.Protection;
				units = s.Units.Count;
				return true;
			}

			return false;
		}
	}
}
#endif
