#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		// OBSERVATION-GAP P0 (DELTA_02 K3, DELTA_03 N2/N3): a served scout target is left at once; a target left unserved cools for the learned scout.region_cooloff_ticks.
		public const string ScoutRegionCooloff = "scout_region_cooloff";
	}
}
