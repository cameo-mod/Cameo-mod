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
	// CRAWL-LEARN-01 L2b ROLLING ROUTE. CrawlWindow off = the order of the crawl fields is the lookahead's hop-count order: the next field is chosen on its own, not as the head of the best three-field route by income over time per cell of construction route.
	public static partial class AblationIds
	{
		public const string CrawlWindow = "crawl_window";
	}
}
