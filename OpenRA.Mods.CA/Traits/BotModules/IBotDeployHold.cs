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
	// DEPLOY-AHEAD-01 (row deploy_ahead_01): a module that keeps its own set-up units where they are. The bot asks every implementer for each order it is given.
	public interface IBotDeployHold
	{
		// The order without the held units, the same order when none of its units is held, or null when nothing is left to order.
		Order WithoutHeld(Order order);
	}
}
