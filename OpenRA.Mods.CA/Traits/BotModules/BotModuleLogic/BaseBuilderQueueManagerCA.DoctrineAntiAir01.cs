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

namespace OpenRA.Mods.CA.Traits
{
	// DOCTRINE-FINISH-01 x AA-FIRST-01 (BUILD3_INTERACTION_01 K1): while the anti-air need is unmet, the anti-air of S9 passes the doctrine hold. Nothing else does.
	// AA-SEEN-AIR-01 (Orchestrator 12-22): past the hold only up to twice the AA-FIRST-01 number; the guns above that wait for the doctrine or the end of the hold.
	partial class BaseBuilderQueueManagerCA
	{
		partial void AntiAirStillNeeded(HashSet<string> buildableNames, ref string[] antiAir) => antiAir = AaFirstNames(buildableNames, true);
	}
}
