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
#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits;
#endif

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7, the "lost" split), DEV only: which branch of the scoring loop dropped the committed goal, written as the row crawl_goal_lost right after
	// the crawl_goal_release row of a "lost" verdict. Observation only: the notes read what the loop already decided; no order, cash or random draw changes, and a release build compiles
	// the calls away (Conditional) and the bodies out (#if).
	public partial class ExpansionPlannerBotModule
	{
#if CAMEO_DEV_LOGGING
		int crawlGoalDropField = -1;
		int crawlGoalDropTick = int.MinValue;
		string crawlGoalDropCause;
#endif

		// The scoring loop is about to skip `field` for `cause`. Kept only when the field is the committed goal.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void NoteCrawlGoalDrop(int field, string cause)
		{
#if CAMEO_DEV_LOGGING
			if (field < 0 || field != crawlCommitIndex)
				return;

			crawlGoalDropField = field;
			crawlGoalDropTick = world.WorldTick;
			crawlGoalDropCause = cause;
#endif
		}

		// The TC-2c yield of the scoring loop, for the committed goal only: the same pure test the loop runs next (the loop's own lines are pinned, so the note sits in front of them).
		// No #if around the body: it has no DEV-only member, a release build never calls it (Conditional), and the pure read below is not a claim (the DEV-block scan reads names).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void NoteCrawlGoalAllyYield(int field, CPos center, IReadOnlyCollection<(int ClientIndex, WPos Claim)> allyClaims)
		{
			if (field < 0 || field != crawlCommitIndex)
				return;

			if (YieldToAllyClaim(allyClaims, world.Map.CenterOfCell(center), player.ClientIndex, Info.AllyClaimRadiusCells))
				NoteCrawlGoalDrop(field, CrawlLostCause.TakenAlly);
		}

		// After the crawl_goal_release row of a "lost" verdict: one row with the cause.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RecordCrawlGoalLost(int goalField)
		{
#if CAMEO_DEV_LOGGING
			if (!CrawlDecisionLogOn)
				return;

			var tick = world.WorldTick;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_goal_lost")
				.Str("reason", CrawlLostCause.Resolve(crawlGoalDropField, crawlGoalDropTick, crawlGoalDropCause, goalField, tick))
				.Int("field", goalField));
#endif
		}
	}
}
