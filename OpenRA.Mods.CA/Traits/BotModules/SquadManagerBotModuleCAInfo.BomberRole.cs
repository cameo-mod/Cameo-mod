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

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("AIR-ROLES-01 master flag (switch row bomber_no_opportunity, Fable F1). On = bombers take no opportunity target and return to base once with no strategic target. Off = the old generic opportunity fallback.")]
		public readonly bool BomberNoOpportunityOn = false;
	}
}
