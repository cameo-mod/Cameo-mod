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

namespace OpenRA.Mods.CA.Traits
{
	// CIVIL-GARRISON-01 row (USER playtest 12-07). Owner: Sonnet. Ablated = GarrisonContestBotModule does not scan or claim (neutral garrisonables stay unmanned, as in the playtest build).
	public static partial class AblationIds
	{
		public const string GarrisonContest = "gc_garrison_contest";
	}
}
