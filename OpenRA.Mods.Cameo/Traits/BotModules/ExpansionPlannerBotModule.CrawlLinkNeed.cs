#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using CAAIUtils = OpenRA.Mods.CA.AIUtils;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-FRONT-01 F1 (row crawl_link_need; USER 12-18: barracks are preferred crawl links, cheap and they add unit capacity). The pure rule is CrawlLinkNeed.
	// Read-only on the economy state and the power target; it only picks WHICH legal link the existing UpdateCrawlWant publishes. A READY or in-production legal link in a Building queue IS the next link.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlLinkNeed;

		// Every legal link (IsCrawlLink) the Building queues can build, filled by CheapestBuildables' own scan (no second scan of the buildables).
		readonly List<(ActorInfo Info, int Cost, int BuildTicks)> crawlLinkLegal = new();

		bool CrawlLinkNeedOn => Info.CrawlLinkNeed && CrawlAdvanceOnlyOn && !ablateCrawlLinkNeed.Off(player, AblationIds.CrawlLinkNeed);

		bool IBotExpansionTargetProvider.CrawlLinkNeed => CrawlLinkNeedOn;

#if CAMEO_DEV_LOGGING
		string crawlLinkNeedLogged;
#endif

		(ActorInfo Info, int Cost, int BuildTicks) ApplyCrawlLinkNeed()
		{
			// A legal link already ready or in production wins: ready first, then queue order.
			(ActorInfo Info, int Cost, int BuildTicks) queued = default;
			var queuedDone = false;
			foreach (var queue in BuildingQueueTypes().SelectMany(t => CAAIUtils.FindQueues(player, t)).Distinct())
			{
				foreach (var item in queue.AllQueued())
				{
					if (!world.Map.Rules.Actors.TryGetValue(item.Item, out var info) || !IsCrawlLink(info))
						continue;

					if (queued.Info != null && (queuedDone || !item.Done))
						continue;

					queued = (info, info.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? 0, queue.GetBuildTime(info, info.TraitInfos<BuildableInfo>().First()));
					queuedDone = item.Done;
				}
			}

			if (queued.Info != null)
			{
				CrawlLinkNeedLog("queue", queued.Info.Name);
				return queued;
			}

			var bb = baseBuilders?.FirstOrDefault(b => b.IsTraitEnabled());
			// The live headroom (USER 12-18: no more production when the money cannot feed it). On this base the signal is PROD-FIX-01's economy state: Surplus = every eligible unit queue busy and the bank
			// rising = open; anything else = closed. PROD-OPENER's graded headroom replaces this one line when it merges.
			var headroom = bb != null && bb.EconStateArmed && bb.EconMachine.Current.State == EconState.Surplus ? CrawlLinkNeed.HeadroomFull : 0;
			var candidates = new List<CrawlLinkNeed.Candidate>(crawlLinkLegal.Count);
			foreach (var entry in crawlLinkLegal)
			{
				var production = entry.Info.TraitInfos<ProductionInfo>().Count();
				var need = 0;
				if (IsPowerPlant(entry.Info))
				{
					// A plant the power target does not admit is no candidate: the link never overbuilds power (1.25x / +500 stays).
					if (bb != null && !bb.PowerPlantFitsTarget(entry.Info))
						continue;

					need = 1;
				}

				var dim = entry.Info.TraitInfo<BuildingInfo>().Dimensions;
				candidates.Add(new CrawlLinkNeed.Candidate(entry.Info.Name, entry.Cost, dim.X * dim.Y, production, need));
			}

			var reach = RefineryLearn.Resolve(RefineryKnobs, CrawlLinkNeed.ReachKnob, CrawlLinkNeed.ClampWeight(Info.CrawlLinkReachWeight), CrawlLinkNeed.MinWeight, CrawlLinkNeed.MaxWeight);
			var prod = RefineryLearn.Resolve(RefineryKnobs, CrawlLinkNeed.ProdKnob, CrawlLinkNeed.ClampWeight(Info.CrawlLinkProdWeight), CrawlLinkNeed.MinWeight, CrawlLinkNeed.MaxWeight);
			var best = CrawlLinkNeed.Choose(candidates, headroom, reach, prod);
			if (best == null)
			{
				CrawlLinkNeedLog("none", null);
				return default;
			}

			var chosen = crawlLinkLegal.First(e => e.Info.Name == best.Value.Name);
			CrawlLinkNeedLog(headroom > 0 ? "scored_open" : "scored_closed", chosen.Info.Name);
			return chosen;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CrawlLinkNeedLog(string source, string name)
		{
#if CAMEO_DEV_LOGGING
			var line = source + ":" + name;
			if (line == crawlLinkNeedLogged)
				return;

			crawlLinkNeedLogged = line;
			OpenRA.Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-FRONT-01 crawl_link_need source={source} link={name ?? "none"} candidates={crawlLinkLegal.Count} at tick {world.WorldTick}");
#else
			_ = source;
			_ = name;
#endif
		}
	}
}
