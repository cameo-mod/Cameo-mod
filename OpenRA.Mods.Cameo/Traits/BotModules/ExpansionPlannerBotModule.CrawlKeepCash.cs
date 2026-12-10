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
	// CRAWL-FIX-E X6 (row crawl_exhausted_keep_cash, ablation crawl_link_probe; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_03 C4, K1 binding): see CrawlProbeCA. The planner only publishes the switch;
	// the probe, the claim refusal, the K1 start and the placement reuse are the queue manager's (BaseBuilderQueueManagerCA.CrawlProbe), and only on a queue whose QUEUE-BUSY rescue is on.
	// The park after a refusal is the existing CrawlLinkNoAdvance. Needs crawl_advance_search (the probe is that search). Off = no probe, the link is claimed and paid as on master.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlLinkProbe;

		bool CrawlExhaustedKeepCashOn => Info.CrawlExhaustedKeepCash && CrawlAdvanceSearchOn && !ablateCrawlLinkProbe.Off(player, AblationIds.CrawlLinkProbe);

		bool IBotExpansionTargetProvider.CrawlExhaustedKeepCash => CrawlExhaustedKeepCashOn;
	}
}
