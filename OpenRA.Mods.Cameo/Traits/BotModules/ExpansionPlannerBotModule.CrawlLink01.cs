#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-LINK-01 (PLAYTEST_20261210_6V6_BEHAV_RCA_01 A): in the 12-10 6v6, 275 of 447 crawl links were placed at a base cell and advanced nothing, and every link was the cheapest power plant.
	// Each fix is its own row, off in code and armed in ai.yaml.
	public partial class ExpansionPlannerBotModule
	{
		// F1 (row crawl_link_probe_veto): the planner only publishes the switch; the veto and the park at the claim are the queue manager's (BaseBuilderQueueManagerCA.CrawlProbe).
		AblationLatch ablateCrawlLinkProbeVeto;

		bool CrawlLinkProbeVetoOn => Info.CrawlLinkProbeVeto && CrawlExhaustedKeepCashOn && !ablateCrawlLinkProbeVeto.Off(player, AblationIds.CrawlLinkProbeVeto);

		bool IBotExpansionTargetProvider.CrawlLinkProbeVeto => CrawlLinkProbeVetoOn;
	}
}
