#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// DEFENCE-ON-SIGHT-01 (USER 12-23: early defences only on a seen or scouted threat). Row off = the anti-rush set starts right after the first production building, as before.
	public static partial class AblationIds
	{
		public const string DefenceOnSight01 = "defence_on_sight_01";
		public const string DefenceOnFirstSight01 = "defence_on_first_sight_01"; // off = the second refinery opens the hold whether or not an enemy was seen
	}
}
