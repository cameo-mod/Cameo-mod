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
	// BWM step 5 slice 8b (capability; needs fog_resource_view): placement, dock access and the refinery sell rule read the ore the team can know.
	public static partial class AblationIds
	{
		// fog_resource_sites off = the base builder, its queue managers and the refinery site search read the live resource layer (an unseen cell's ore counts); on = a cell's ore is live where a team member sees it now, else remembered.
		public const string FogResourceSites = "fog_resource_sites";
	}
}
