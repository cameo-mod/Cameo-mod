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
	// CRAWL-FRONT-01 F1 (row crawl_link_need). Off = the cheapest power plant first, else the cheapest other legal link; a ready legal link is crawl-placed only if it is production.
	public static partial class AblationIds
	{
		public const string CrawlLinkNeed = "crawl_link_need";

		// CRAWL-FRONT-01 F3. Off = no pace gate: the crawl runs at the speed the other gates allow.
		public const string CrawlFrontPace = "crawl_front_pace";
	}
}
