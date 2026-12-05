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
	// EXPAND-FIX-01 F7 (TEXP-STOP-01). CrawlLinkStop off = the crawl holds the link toward a field in reach until the refinery wait times out (the pre-fix behaviour).
	public static partial class AblationIds
	{
		public const string CrawlLinkStop = "crawl_link_stop";
	}
}
