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
	// CRAWL-FIX-E X6 (switch CrawlExhaustedKeepCash, row crawl_exhausted_keep_cash). CrawlLinkProbe off = no pre-start probe: the crawl link is claimed and paid as on master, and a forward search
	// that proves exhausted at placement puts the paid link at a base cell (62 of 128 crawl orders in the 12-09 E playtest).
	public static partial class AblationIds
	{
		public const string CrawlLinkProbe = "crawl_link_probe";
	}
}
