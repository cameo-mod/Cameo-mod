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
	// ROLL-BUILDABLE-01 (SPIKE_FIX_DESIGN_01, Orchestrator 12-23): the building rolls weigh and draw only the listed types this queue can build now.
	// Row off = every listed type of every faction is weighed, drawn and then refused, as before.
	public static partial class AblationIds
	{
		public const string RollBuildable01 = "roll_buildable_01";
	}
}
