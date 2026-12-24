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
	// BWM step 5 slice 6 S6-4 (capability: the defence anchor moves, nothing is held back).
	public static partial class AblationIds
	{
		// fog_defence_centre off = the defence centre and the protection squad's target take the attacker's position even when the attacker is not visible (the old rule).
		public const string FogDefenceCentre = "fog_defence_centre";
	}
}
