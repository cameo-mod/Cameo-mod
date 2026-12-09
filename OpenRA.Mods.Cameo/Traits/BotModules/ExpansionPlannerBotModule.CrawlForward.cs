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
	// CRAWL-LEARN-01 F6a FORWARD CRAWL (ablation row crawl_forward; Orchestrator FIX_PLAN_20261209B_01, F6): see CrawlForward. UpdateCrawlWant asks CrawlForwardBlocks for the refinery-block count of the want, so a
	// COMMITTED goal that still needs links is crawled toward whether or not a refinery anchor is claimable in reach. The refinery keeps its place in the queue (the pipeline serves the expansion refinery before
	// the planner's wants), the TF-1 spend allowance and the crawl safety gates still bound the optional link, and the unbuildable-refinery bypass keeps its own path (crawlWantBypassedRefineryGate stays false for a
	// forward want, so its claim-time check and its power reclassification do not apply to it).
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlForward;
		bool CrawlForwardOn => Info.CrawlForward && CrawlGoalCommitOn && !ablateCrawlForward.Off(player, AblationIds.CrawlForward);

		// True while the want of the last plan was released from the claimable-anchor block by the row. Read by the want's bypass flag; set at every plan that reaches the block count.
		bool crawlWantForward;
		int crawlForwardLoggedField = -1;

		int CrawlForwardBlocks(int blocks, bool linkAvailable) =>
			CrawlForward.Blocks(blocks, CrawlForwardOn, CrawlForward.CommittedFarGoal(CrawlGoalCommitOn, crawlCommitIndex, Target?.Index, Target?.Hops), linkAvailable);

		// The decision row of the release (U4: crawling is visible): once per goal field, with the claimable anchors that no longer hold the link and the link building the want asks for. Observation only.
		void RecordCrawlForward(int claimableAnchors, string linkName)
		{
			if (!CrawlDecisionLogOn || Target is not FieldScore target || crawlForwardLoggedField == target.Index)
				return;

			crawlForwardLoggedField = target.Index;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_forward")
				.Int("field", target.Index)
				.Int("hops", target.Hops)
				.Int("anchors", claimableAnchors)
				.Str("link", linkName ?? string.Empty));
		}
	}
}
