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
	// CRAWL-HOLD-01 (row crawl_hold_01): a blocked crawl search keeps the READY building, one order at a time, and the wait ends at the nearest legal cell to the aim.
	public static partial class AblationIds
	{
		public const string CrawlHold01 = "crawl_hold_01";
	}
}
