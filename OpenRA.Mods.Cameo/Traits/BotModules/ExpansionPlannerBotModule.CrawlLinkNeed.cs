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

		// F2 exit: the tick the current run of "no filler" began (-1 = none) and the link the bound published (null = not latched). The latch holds until a normal pick (or a queued link) appears.
		int crawlLinkNoneSince = -1;
		string crawlLinkNoneBoundName;

		// True while the none-bound link is the published want: the crawl power exemption then admits it although the power target does not (the bound is the decay of the power target).
		bool IBotExpansionTargetProvider.CrawlLinkNoneBound => CrawlLinkNeedOn && crawlLinkNoneBoundName != null;

		void ClearCrawlLinkNone()
		{
			crawlLinkNoneSince = -1;
			crawlLinkNoneBoundName = null;
		}

#if CAMEO_DEV_LOGGING
		string crawlLinkNeedLogged;
#endif

		ActorInfo crawlGapCandidate;
		CrawlPowerWait crawlPowerWait;

		CrawlPowerWait IBotExpansionTargetProvider.WaitingCrawlPower =>
			LawActive && Info.DriveBaseCrawl && CrawlLinkNeedOn && crawlPowerWait?.Load.Name == wantedLinkBuilding
				? crawlPowerWait : null;

		void WithdrawCrawlPower()
		{
			if (crawlPowerWait != null && wantedLinkBuilding == crawlPowerWait.Load.Name)
				wantedLinkBuilding = null;
			crawlPowerWait = null;
		}

		(ActorInfo Info, int Cost, int BuildTicks) ApplyCrawlLinkNeed()
		{
			// A real power deficit: only a plant may be the link, so a queued barracks is ignored and the filler is a plant (the link is then mandatory power, see UpdateCrawlWant).
			var deficit = player.PlayerActor.TraitOrDefault<PowerManager>()?.ExcessPower < 0;

			// A legal link already ready or in production wins: ready first, then queue order.
			(ActorInfo Info, int Cost, int BuildTicks) queued = default;
			var queuedDone = false;
			foreach (var queue in CrawlQueueTypes().SelectMany(t => CAAIUtils.FindQueues(player, t)).Distinct())
			{
				foreach (var item in queue.AllQueued())
				{
					if (!world.Map.Rules.Actors.TryGetValue(item.Item, out var info) || !IsCrawlLink(info, BotBunkerRule.Managed(player, info), colonyBuilder != null) || TierProducerRear(info) || (deficit && !HasPositiveDefaultPower(info)))
						continue;
					if (colonyQueues && !CreepLinkCA.Colony(info))
						continue;
					if (colonyBuilder != null && CreepLinkCA.Colony(info) && !((IBotExpansionTargetProvider)this).OrderedColonyLink(queue, item.Item))
						continue;

					if (queued.Info != null && (queuedDone || !item.Done))
						continue;

					queued = (info, info.TraitInfos<ValuedInfo>().FirstOrDefault()?.Cost ?? 0, queue.GetBuildTime(info, info.TraitInfos<BuildableInfo>().First()));
					queuedDone = item.Done;
				}
			}

			if (queued.Info != null)
			{
				ClearCrawlLinkNone();
				CrawlLinkNeedLog("queue", queued.Info.Name);
				return queued;
			}

			var bb = baseBuilders?.FirstOrDefault(b => b.IsTraitEnabled());
			// The live headroom (USER 12-18: no more production when the money cannot feed it). On this base the signal is PROD-FIX-01's economy state: Surplus = every eligible unit queue busy and the bank
			// rising = open; anything else = closed. PROD-OPENER's graded headroom replaces this one line when it merges.
			var headroom = bb != null && bb.EconStateArmed && bb.EconMachine.Current.State == EconState.Surplus ? CrawlLinkNeed.HeadroomFull : 0;
			var candidates = new List<CrawlLinkNeed.Candidate>(crawlLinkLegal.Count);
			List<CrawlLinkNeed.Candidate> waiting = null;
			foreach (var entry in crawlLinkLegal)
			{
				var gap = bb != null && !bb.HardFloorAllowsCrawlWant(entry.Info);
				if (gap && (deficit || !bb.Pipeline01Armed || IsPowerPlant(entry.Info) || !bb.HardFloorCrawlGap(entry.Info)))
					continue;

				var production = entry.Info.TraitInfos<ProductionInfo>().Count();
				var need = 0;
				var plant = IsPowerPlant(entry.Info);
				if (plant)
				{
					// The same projected target also guards the timeout fallback.
					if (!deficit && bb != null && !bb.PowerPlantFitsTarget(entry.Info))
						continue;

					need = 1;
				}

				var dim = entry.Info.TraitInfo<BuildingInfo>().Dimensions;
				var pool = gap ? (waiting ??= new List<CrawlLinkNeed.Candidate>()) : candidates;
				pool.Add(new CrawlLinkNeed.Candidate(entry.Info.Name, entry.Cost, dim.X * dim.Y, production, need, plant && HasPositiveDefaultPower(entry.Info)));
			}

			var reach = RefineryLearn.Resolve(RefineryKnobs, CrawlLinkNeed.ReachKnob, CrawlLinkNeed.ClampWeight(Info.CrawlLinkReachWeight), CrawlLinkNeed.MinWeight, CrawlLinkNeed.MaxWeight);
			var prod = RefineryLearn.Resolve(RefineryKnobs, CrawlLinkNeed.ProdKnob, CrawlLinkNeed.ClampWeight(Info.CrawlLinkProdWeight), CrawlLinkNeed.MinWeight, CrawlLinkNeed.MaxWeight);
			var best = CrawlLinkNeed.Choose(candidates, headroom, reach, prod, deficit);
			if (best == null && waiting != null)
			{
				best = CrawlLinkNeed.Choose(waiting, headroom, reach, prod, false);
				if (best != null)
					crawlGapCandidate = crawlLinkLegal.First(e => e.Info.Name == best.Value.Name).Info;
			}

			if (best == null)
				return ApplyCrawlLinkNone();

			ClearCrawlLinkNone();
			var chosen = crawlLinkLegal.First(e => e.Info.Name == best.Value.Name);
			CrawlLinkNeedLog(crawlGapCandidate != null ? "waiting_power" : headroom > 0 ? "scored_open" : "scored_closed", chosen.Info.Name);
			return chosen;
		}

		// F2 exit (Fable 57553252): no filler this plan. After crawl.pause_bound_ticks of continuous none the cheapest legal link is published and latched (source none_bound) until a normal pick appears.
		(ActorInfo Info, int Cost, int BuildTicks) ApplyCrawlLinkNone()
		{
			var bb = baseBuilders?.FirstOrDefault(b => b.IsTraitEnabled());
			var tick = world.WorldTick;
			if (crawlLinkNoneSince < 0)
				crawlLinkNoneSince = tick;

			if (crawlLinkNoneBoundName != null)
			{
				foreach (var entry in crawlLinkLegal)
					if (entry.Info.Name == crawlLinkNoneBoundName && (bb == null || bb.HardFloorAllowsCrawlWant(entry.Info)))
					{
						CrawlLinkNeedLog("none_bound", entry.Info.Name);
						return entry;
					}

				crawlLinkNoneBoundName = null; // the latched link is no longer legal: the bound runs again from now
				crawlLinkNoneSince = tick;
			}

			if (crawlLinkLegal.Count > 0 && CrawlLinkNeed.NoneBoundDue(crawlLinkNoneSince, tick, CrawlPauseBoundTicksLearned))
			{
				var legal = new List<CrawlLinkNeed.Candidate>(crawlLinkLegal.Count);
				foreach (var entry in crawlLinkLegal)
					if (bb == null || bb.HardFloorAllowsCrawlWant(entry.Info))
						legal.Add(new CrawlLinkNeed.Candidate(entry.Info.Name, entry.Cost, 0, 0));

				var cheapest = CrawlLinkNeed.Cheapest(legal);
				if (cheapest != null)
				{
					crawlLinkNoneBoundName = cheapest.Value.Name;
					var chosen = crawlLinkLegal.First(e => e.Info.Name == crawlLinkNoneBoundName);
					CrawlLinkNeedLog("none_bound", chosen.Info.Name);
					return chosen;
				}
			}

			CrawlLinkNeedLog("none", null);
			return default;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CrawlLinkNeedLog(string source, string name)
		{
#if CAMEO_DEV_LOGGING
			var line = source + ":" + name;
			if (line == crawlLinkNeedLogged)
				return;

			crawlLinkNeedLogged = line;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				OpenRA.Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-FRONT-01 crawl_link_need source={source} link={name ?? "none"} candidates={crawlLinkLegal.Count} at tick {world.WorldTick}");
#else
			_ = source;
			_ = name;
#endif
		}
	}
}
