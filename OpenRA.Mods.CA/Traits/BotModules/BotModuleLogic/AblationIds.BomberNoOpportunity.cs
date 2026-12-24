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
	public static partial class AblationIds
	{
		// AIR-ROLES-01 (Fable F1): bombers take no opportunity target and return to base once with no strategic target only while this row is on.
		// Row off = the old generic opportunity fallback.
		public const string BomberNoOpportunity = "bomber_no_opportunity";
	}
}
