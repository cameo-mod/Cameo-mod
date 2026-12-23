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

using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CRAWL-HOLD-01 (row crawl_hold_01): the module half - the switch and the one restart of the READY watchdog's clock.
	public partial class BaseBuilderBotModuleCA
	{
		public bool CrawlHoldArmed => Info.CrawlHoldNearest && switchesActive;

		// At most once per paid item: a front order that does not land gets one more hold window, never two.
		internal bool RestartCrawlReady(ProductionItem item)
		{
			CrawlReadyAt(item);
			if (!crawlReady.TryGetValue(item, out var stamp) || stamp.Restarted)
				return false;

			stamp.Restarted = true;
			stamp.Tick = world.WorldTick;
			return true;
		}
	}
}
