#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// HARV-CAP-01 row. Owner: Fable.
	// Ablation row for HarvesterRefineryValueCap: when the row is ablated, harvester production uses the count limit or the fixed value limit as before.
	public static partial class AblationIds
	{
		public const string HarvRefineryCap = "harv_refinery_value_cap";
	}
}
