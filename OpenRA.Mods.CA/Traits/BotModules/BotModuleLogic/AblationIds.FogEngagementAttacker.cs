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
	// BWM step 5 slice 6 (capability: what the engagement log, and InMatchAdapt through it, learns about the attacker narrows to what the bot could see).
	public static partial class AblationIds
	{
		// fog_engagement_attacker off = a hit on an own actor records the attacker's id, type and cell even when the attacker is not visible (the old rule).
		public const string FogEngagementAttacker = "fog_engagement_attacker";
	}
}
