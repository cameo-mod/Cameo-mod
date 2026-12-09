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
	// CRAWL-LEARN-01 F6a FORWARD CRAWL. CrawlForward off = a claimable refinery anchor in reach holds the crawl link back (claimable_anchors_in_reach), so the chain only grows when something else is queued.
	public static partial class AblationIds
	{
		public const string CrawlForward = "crawl_forward";
	}
}
