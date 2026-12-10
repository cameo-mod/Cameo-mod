#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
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

		// F2 (row crawl_link_bot_cap): the per-bot rolling cap of paid links over every target field. The links are counted where TF-1 charges them (Reconcile marks a claim paid), so the cap
		// sees exactly the links the per-target allowance charges, whatever field they were for. Mandatory power bypasses it in the caller, as it bypasses the allowance.
		AblationLatch ablateCrawlLinkBotCap;
		readonly CrawlLinkBotCap crawlLinkBotCap = new();
#if CAMEO_DEV_LOGGING
		bool crawlLinkBotCapRefusing;
#endif

		bool CrawlLinkBotCapOn => Info.CrawlLinkBotCap && Info.BoundCrawlLinkSupply && !ablateCrawlLinkBotCap.Off(player, AblationIds.CrawlLinkBotCap);

		void CrawlLinkBotCapPaid(int links)
		{
			if (links > 0 && CrawlLinkBotCapOn)
				crawlLinkBotCap.Record(world.WorldTick, links);
		}

		bool CrawlLinkBotCapAdmits()
		{
			if (!CrawlLinkBotCapOn)
				return true;

			var admits = crawlLinkBotCap.Admits(world.WorldTick, Info.CrawlLinkBotCapLinks, Info.CrawlLinkBotCapTicks);
#if CAMEO_DEV_LOGGING
			// DEV reason, once per refusal run: the window count behind the TF-1 refusal 'bot link cap'.
			if (!admits && !crawlLinkBotCapRefusing)
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-LINK-01 bot link cap: {crawlLinkBotCap.InWindow(world.WorldTick, Info.CrawlLinkBotCapTicks)}/{Info.CrawlLinkBotCapLinks} paid links in the last {Info.CrawlLinkBotCapTicks} ticks, crawl link refused at tick {world.WorldTick}");
			crawlLinkBotCapRefusing = !admits;
#endif
			return admits;
		}

		// F3 (row crawl_link_in_reach): needs the advance law, whose target park (crawlParkedUntil) the field scoring honours.
		AblationLatch ablateCrawlLinkInReach;

		bool CrawlLinkInReachOn => Info.CrawlLinkInReach && CrawlAdvanceOnlyOn && !ablateCrawlLinkInReach.Off(player, AblationIds.CrawlLinkInReach);

		// The frontier (the own buildable-area tiles) is within the claim reach of the field's edge (crawlTargetEdge, LinkTargetEdge: the field cell nearest those tiles): the target parks as
		// CrawlLinkNoAdvance parks it (crawlParkedUntil, CrawlNoAdvanceParkTicks) with its own reason, and the edge is not published. One pass over the tiles the plan already holds, per replan.
		bool CrawlLinkInReachParks(List<CPos> buildingTiles)
		{
			if (!CrawlLinkInReachOn || Target is not FieldScore target || crawlTargetEdge is not CPos edge || buildingTiles.Count == 0)
				return false;

			var frontierSq = int.MaxValue;
			foreach (var b in buildingTiles)
				frontierSq = Math.Min(frontierSq, (b - edge).LengthSquared);

			if (!CrawlLink01.EdgeInReach(frontierSq, Info.ReachCells))
				return false;

			crawlParkedUntil[target.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;
			crawlTargetEdge = null;
			RecordCrawlRefusal("in_reach_no_link", target);
#if CAMEO_DEV_LOGGING
			Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-LINK-01 in_reach_no_link: parked target field {target.Index} at {target.Center} for {Info.CrawlNoAdvanceParkTicks} ticks, frontier distSq {frontierSq} to the edge {edge} is within the reach {Info.ReachCells}, at tick {world.WorldTick}");
#endif
			return true;
		}
	}
}
