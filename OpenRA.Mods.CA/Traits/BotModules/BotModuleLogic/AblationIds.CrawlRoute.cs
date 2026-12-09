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
	// CRAWL-LEARN-01 L2 FIELD ROUTE. CrawlRoute off = the crawl link aims straight at the field's nearest resource cell, so a cliff band wider than a link step ends in "no forward cell" and a park (the 12-09 behaviour).
	public static partial class AblationIds
	{
		public const string CrawlRoute = "crawl_route";
	}
}
