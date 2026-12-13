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
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S2, D4 GOAL HOLD (ablation row crawl_goal_hold; USER 12-12: "keep the goal until reached or truly blocked", no target flip-flop).
	// With the row on the committed goal is judged by CrawlGoalHold.Release instead of CrawlGoal.Judge:
	//   - no other field takes it, whatever its score (no challenger is read; crawl.commit_margin_pct is left to the pick);
	//   - reached is still "the centre is in reach" in this slice (see HoldReached for why the flush reading waits);
	//   - a field the scoring loop dropped ends with the loop's own cause (an own refinery that serves it is "reached"); a parked field ends with the reason of its park.
	// The stall expiry, the pause bound and the "field reached" step keep their own releases. Nothing here scans: every input is a value the plan already holds (one dictionary read per plan).
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlGoalHold;
		bool CrawlGoalHoldOn => Info.CrawlGoalHold && CrawlGoalCommitOn && !ablateCrawlGoalHold.Off(player, AblationIds.CrawlGoalHold);

		// Why the scoring loop dropped the committed goal at this plan (the release-build twin of the DEV note NoteCrawlGoalDrop: the judge needs the cause to tell "served" from "gone").
		int holdDropField = -1;
		int holdDropTick = int.MinValue;
		string holdDropCause;

		// The scoring loop is about to skip `field` for `cause`. One int compare per field; kept only for the committed goal, read only with the row on.
		void HoldCrawlGoalDrop(int field, string cause)
		{
			if (field < 0 || field != crawlCommitIndex)
				return;

			holdDropField = field;
			holdDropTick = world.WorldTick;
			holdDropCause = cause;
		}

		// Why a field's crawl park (crawlParkedUntil) was set, for the release reason of a goal that park ends. Not saved: after a load the reason reads lost_crawl_parked, the release is the same.
		readonly Dictionary<int, string> crawlParkWhy = new();

		void NoteCrawlParkWhy(int field, string why)
		{
			if (field >= 0)
				crawlParkWhy[field] = why;
		}

		// The cause of a goal that is not among this plan's scored fields: the loop's note, and for a crawl park the reason that park was set with.
		string HoldLostCause(int goalIndex)
		{
			var cause = CrawlLostCause.Resolve(holdDropField, holdDropTick, holdDropCause, goalIndex, world.WorldTick);
			if (cause == CrawlLostCause.CrawlParked && crawlParkWhy.TryGetValue(goalIndex, out var why))
				return why;

			return cause;
		}

		// Reached, as the judge reads it in this slice: the field's centre is in reach (master's reading). Design D4 asks for "an own refinery can stand flush" instead, so that a field an ally's
		// building brought into reach stays the goal. That needs the link want to go on at hops <= 0 (CrawlLinkWanted asks for targetHops > 0): with the judge alone the goal would be kept and no
		// link wanted, with no clock to end it. So the stricter reading waits for the slice that owns the link want (S4); the flush owner already decides the in-reach park (CrawlLinkInReachParks).
		static bool HoldReached(FieldScore goal) => goal.Hops <= 0;

		/// <summary>
		/// The committed goal of this plan with crawl_goal_hold on: kept (returned) unless <see cref="CrawlGoalHold.Release"/> names a reason. A release is logged with that reason and the caller's
		/// itinerary head as the pick, as the row-off release does.
		/// </summary>
		FieldScore? KeepHeldGoal(int goalIndex, bool present, FieldScore goal, IReadOnlyList<CPos> yards, IReadOnlyList<CPos> teamClaimCenters, FieldScore[] itinerary)
		{
			// crawl_team_goal_claim (D7, C7): an ally that committed the field first, or that took it after my claim lapsed, is its one owner.
			if (TeamGoalTaken(goalIndex))
			{
				ReleaseTeamTakenGoal(goalIndex, present, goal, itinerary);
				return null;
			}

			var facts = new CrawlGoalHold.Facts(
				present,
				present ? null : HoldLostCause(goalIndex),
				present && HoldReached(goal),
				allyRefineryFlush: present && CrawlTeamGoalClaimOn && AllyRefineryServes(goal.Center),
				crawlable: present && CrawlGoalEligible(goal, yards, teamClaimCenters),
				noForwardProven: false,
				noBuildablePath: false,
				contestedPastBound: false);

			var reason = CrawlGoalHold.Release(facts);
			if (reason == null)
				return goal;

			// C8: a goal the judge ends as reached keeps its team claim for the refinery-wait window (SyncCrawlTeamGoalClaim).
			if (reason == CrawlGoalHold.Reached)
				NoteHeldGoalReached(goalIndex);

			var pick = itinerary != null && itinerary.Length > 0 ? itinerary[0].Index : -1;
			SaveReleasedCommit(goalIndex);
			RecordCrawlGoal("crawl_goal_release", reason, goalIndex, present ? goal.Hops : -1, -1, CrawlCommitMarginLearned, pick);
			RecordCrawlOwnStall(goalIndex);

			// Review N3: a goal an own refinery serves was reached, not lost.
			if (!present && !CrawlGoalHold.IsServed(reason))
				RecordCrawlGoalLost(goalIndex);

			crawlCommitIndex = -1;
			return null;
		}

		// The release reasons of the paths outside the judge, in the words of design section 7 (row on): the pause bound is the contested park.
		string HoldReleaseReason(string reason)
		{
			if (!CrawlGoalHoldOn)
				return reason;

			if (reason == "pause_bound_parked")
				return CrawlGoalHold.ContestedParked;

			// S2-d: a stall park after the own-queue budget was used is starvation (audit item 14).
			return reason == "stalled_parked" && crawlStarveClock.Starved(crawlCommitIndex, CrawlMaxPauseTicks()) ? CrawlStarveClock.StarvedParked : reason;
		}

		// S2-d (audit triage item 14, review N4): the own-stall account of the committed goal. See CrawlStarveClock.
		readonly CrawlStarveClock crawlStarveClock = new();

		// Row on, a link is wanted and our own queue refused it for a reason that is not the allowance: the stall clock is frozen within the goal's budget instead of restarted.
		// True = the caller lets the stall expiry go on (progress is still read; the clock runs once the budget is used).
		bool CrawlOwnQueueRefusalBounded()
		{
			if (!CrawlGoalHoldOn || wantedLinkBuilding == null || !crawlOwnQueueRefused || crawlRefusalRunsClock)
				return false;

			crawlProgressTick = crawlStarveClock.Freeze(crawlCommitIndex, crawlProgressTick, world.WorldTick, CrawlMaxPauseTicks());
			return true;
		}

		// DEV read (review N4): how long the released goal was held by the bot's own stalls. One row per release, only with held ticks and the decision log on.
		void RecordCrawlOwnStall(int goalIndex)
		{
			if (!CrawlGoalHoldOn || !CrawlDecisionLogOn || goalIndex < 0 || crawlStarveClock.Goal != goalIndex
				|| (crawlStarveClock.Used == 0 && crawlStarveClock.OwnWorkHeld == 0))
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_goal_own_stall")
				.Int("field", goalIndex)
				.Int("own_queue_held", crawlStarveClock.Used)
				.Int("own_work_held", crawlStarveClock.OwnWorkHeld)
				.Int("budget", CrawlMaxPauseTicks()));
		}
	}
}
