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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-LEARN-01 F6c SCOUT THE GOAL (ablation row crawl_goal_scout; Orchestrator ruling on F6): see CrawlGoalScout. Every plan the committed goal's field is looked for in the bot's own vision (its Shroud: the
	// centre and four cells around it); the tick of the last sight is kept per field. A field not seen for the learned number of ticks (or never) is published as scout interest through the existing seam
	// (IBotScoutInterestProvider, the same list the unexplored-aim rule uses), so the scout module (ProviderInterestBonus) sends a scout to it, and the sighting then feeds the remembered enemy economy that
	// crawl_presence (F6b) reads. The row asks; it spends nothing, builds nothing and holds no link back.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlGoalScout;
		bool CrawlGoalScoutOn => Info.CrawlGoalScout && CrawlGoalCommitOn && !ablateCrawlGoalScout.Off(player, AblationIds.CrawlGoalScout);

		readonly Dictionary<int, int> crawlGoalSeenTick = new();
		int crawlGoalScoutLoggedField = -1;
		bool crawlGoalScoutLoggedStale;

		const int CrawlGoalStaleRefreshTicks = 250;
		int crawlGoalStaleTick = int.MinValue;
		int crawlGoalStale;

		// The learned staleness (knob crawl.goal_stale_ticks, bounds 300..12000, prior Info.CrawlGoalStaleTicks): refreshed at most every 250 ticks, read through the learned-knob seam of the refinery knobs.
		int CrawlGoalStaleLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (crawlGoalStaleTick == int.MinValue || tick - crawlGoalStaleTick >= CrawlGoalStaleRefreshTicks || tick < crawlGoalStaleTick)
				{
					crawlGoalStaleTick = tick;
					crawlGoalStale = RefineryLearn.Resolve(RefineryKnobs, CrawlGoalScout.StaleKnob, CrawlGoalScout.ClampStaleTicks(Info.CrawlGoalStaleTicks),
						CrawlGoalScout.MinStaleTicks, CrawlGoalScout.MaxStaleTicks);
				}

				return crawlGoalStale;
			}
		}

		// Called once per plan right after the interest list was cleared: notes whether the committed goal's field is in the bot's vision now and, when it has not been for too long, asks the scout module for it.
		void AddCrawlGoalScoutInterest()
		{
			if (!CrawlGoalScoutOn || Target is not FieldScore goal || crawlCommitIndex != goal.Index || goal.Hops <= 0 || player.Shroud == null)
				return;

			var tick = world.WorldTick;
			foreach (var cell in CrawlGoalScout.SamplePoints(goal.Center, Info.CrawlGoalScoutSampleCells))
				if (world.Map.Contains(cell) && player.Shroud.IsVisible(cell))
				{
					crawlGoalSeenTick[goal.Index] = tick;
					break;
				}

			var last = crawlGoalSeenTick.TryGetValue(goal.Index, out var seen) ? seen : -1;
			var threshold = CrawlGoalStaleLearned;
			var stale = CrawlGoalScout.Stale(last, tick, threshold);
			if (stale)
				scoutInterestCells.Add(goal.Center);

			RecordCrawlGoalScout(goal.Index, stale, CrawlGoalScout.AgeTicks(last, tick), threshold);
		}

		// The decision row (U4: the crawl is visible): one row when the committed goal changes or its staleness flips. Observation only.
		void RecordCrawlGoalScout(int field, bool stale, int ageTicks, int thresholdTicks)
		{
			if (!CrawlDecisionLogOn || (crawlGoalScoutLoggedField == field && crawlGoalScoutLoggedStale == stale))
				return;

			crawlGoalScoutLoggedField = field;
			crawlGoalScoutLoggedStale = stale;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_goal_scout")
				.Int("field", field)
				.Bool("stale", stale)
				.Int("age", ageTicks)
				.Int("threshold", thresholdTicks));
		}
	}
}
