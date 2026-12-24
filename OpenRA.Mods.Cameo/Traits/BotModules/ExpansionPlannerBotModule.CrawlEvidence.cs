#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// A leg starts at publication. Only TF-1's measured advance completes it.
	// An unmatched request at end of capture is right-censored, never a successful placement.
	public partial class ExpansionPlannerBotModule : ICrawlSearchEvidence
	{
		int observedCrawlGoal = -1;
		int observedCrawlRequest = -1;
		int observedCrawlBlock = -1;
		int observedCrawlLeg;

		void ObserveCrawlPublication()
		{
			if (!CrawlDecisionLogOn)
				return;

			if (observedCrawlGoal >= 0 && observedCrawlGoal != crawlCommitIndex)
				CloseObservedCrawl("censored");

			if (observedCrawlGoal >= 0 || wantedLinkBuilding == null || crawlCommitIndex < 0 ||
				Target is not FieldScore field || field.Index != crawlCommitIndex)
				return;

			observedCrawlGoal = crawlCommitIndex;
			observedCrawlRequest = world.WorldTick;
			observedCrawlLeg++;
			decisionHub.Decisions.Commit(CrawlEvidenceLine("requested").Str("item", wantedLinkBuilding));
		}

		BotDecisionLine CrawlEvidenceLine(string phase)
		{
			var now = world.WorldTick;
			return BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", Seat).Str("decision", "crawl_goal_evidence").Str("phase", phase)
				.Int("field", observedCrawlGoal).Int("leg", observedCrawlLeg)
				.Int("requested_tick", observedCrawlRequest).Int("request_age", now - observedCrawlRequest)
				.Int("blocked_tick", observedCrawlBlock).Int("blocked_age", observedCrawlBlock < 0 ? -1 : now - observedCrawlBlock);
		}

		void CloseObservedCrawl(string phase)
		{
			if (observedCrawlGoal < 0)
				return;

			if (CrawlDecisionLogOn)
			{
				var line = CrawlEvidenceLine(phase);
				if (phase == "censored")
				{
					var cause = crawlCommitIndex < 0 ? "released" :
						crawlCommitIndex == observedCrawlGoal ? "new_episode" : "goal_switch";
					if (crawlParkedUntil.TryGetValue(observedCrawlGoal, out var until) && until > world.WorldTick)
						cause = crawlParkWhy.TryGetValue(observedCrawlGoal, out var why) ? why : "parked";

					line.Str("cause", cause);
				}

				decisionHub.Decisions.Commit(line);
			}
			observedCrawlGoal = observedCrawlRequest = observedCrawlBlock = -1;
		}

		void ObserveCrawlAdvance()
		{
			if (observedCrawlGoal >= 0 && observedCrawlGoal == crawlCommitIndex &&
				Target is FieldScore field && field.Index == observedCrawlGoal)
				CloseObservedCrawl("advanced");
		}

		void ICrawlSearchEvidence.ObservePlacementSearch(string item, CPos aim, BaseBuilderQueueEvalCA.CrawlSearchStats stats, long bytes)
		{
			if (!CrawlDecisionLogOn || observedCrawlGoal < 0 || observedCrawlGoal != crawlCommitIndex ||
				Target is not FieldScore field || field.Index != observedCrawlGoal)
				return;

			var mismatch = crawlTargetEdge != aim;
			if (!mismatch && observedCrawlBlock < 0 && stats.Outcome == BaseBuilderQueueEvalCA.CrawlOutcome.TemporarilyBlocked)
				observedCrawlBlock = world.WorldTick;

			// Timing and allocation cover the full visit. Revalidated counts the actual revisited cells.
			decisionHub.Decisions.Commit(CrawlEvidenceLine("search")
				.Bool("aim_mismatch", mismatch).Str("item", item).Int("aim_x", aim.X).Int("aim_y", aim.Y)
				.Str("outcome", stats.Outcome.ToString()).Str("cause", stats.Cause)
				.Int("generation", stats.Generation).Int("visit", stats.Visits)
				.Int("scanned", stats.Scanned).Int("revalidated", stats.Revalidated)
				.Long("search_us", stats.ElapsedUs).Long("search_bytes", bytes));
		}
	}
}
#endif
