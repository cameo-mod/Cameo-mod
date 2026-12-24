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
	// CRAWL-LEARN-01 L1 COMMIT (plan CRAWL_LEARN_01_PLAN_03, triage #4; ablation row crawl_goal_commit). The crawl GOAL (the field the chain aims at) is separate from the LINK it builds next:
	// the goal is committed at the pick, kept until it is reached, unreachable or lost, or until another crawlable field beats it by the learned margin, and it is admitted by the crawl cap and the
	// park/reservation checks alone, not by the start hop window (that window stays the rule for which fields enter the lookahead). A stall the bot caused itself (no link wanted, so nothing could be
	// placed) never expires the goal. Every refusal of the crawl want writes its reason to the decision log (observation only, whatever the row says).
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlGoalCommit;
		bool CrawlGoalCommitOn => Info.CrawlGoalCommit && CrawlTargetStickyOn && CrawlFieldLookaheadOn && !ablateCrawlGoalCommit.Off(player, AblationIds.CrawlGoalCommit);

		const int CrawlCommitMarginRefreshTicks = 250;
		int crawlCommitMarginTick = int.MinValue;
		int crawlCommitMargin;

		// The learned margin (knob crawl.commit_margin_pct, bounds 10..300, prior Info.CrawlCommitMarginPct): refreshed at most every 250 ticks, read through the learned-knob seam of the refinery knobs.
		int CrawlCommitMarginLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (crawlCommitMarginTick == int.MinValue || tick - crawlCommitMarginTick >= CrawlCommitMarginRefreshTicks || tick < crawlCommitMarginTick)
				{
					crawlCommitMarginTick = tick;
					crawlCommitMargin = RefineryLearn.Resolve(RefineryKnobs, CrawlGoal.MarginKnob, CrawlGoal.ClampMarginPct(Info.CrawlCommitMarginPct),
						CrawlGoal.MinMarginPct, CrawlGoal.MaxMarginPct);
				}

				return crawlCommitMargin;
			}
		}

		// The three parks of a crawl field (refinery wait, crawl park, claim park): the same terms CrawlLookaheadEligible always had.
		bool CrawlFieldParkedNow(int index) =>
			CrawlRefineryWaitParked(index)
			|| (crawlParkedUntil.TryGetValue(index, out var crawlUntil) && world.WorldTick < crawlUntil)
			|| (parkedUntil.TryGetValue(index, out var fieldUntil) && world.WorldTick < fieldUntil);

		// A goal may be crawled toward when it is not parked, not taken by an MCV or an ally claim, and (while it still needs links) inside the crawl cap of a yard. The start hop window is NOT a term.
		// crawl_team_goal_claim (C7): for my committed goal the claim centres leave out the sites an ally claimed after my commit (GoalClaimCenters; every other field and the row off: the list as given).
		bool CrawlGoalEligible(FieldScore field, IReadOnlyList<CPos> yards, IReadOnlyList<CPos> claimCenters)
		{
			var teamClaimCenters = GoalClaimCenters(field.Index, claimCenters);
			return !CrawlFieldParkedNow(field.Index)
				&& !CrawlDestinationReserved(field.Center, teamClaimCenters)
				&& !AllyHomeKeepsFromCrawl(field.Index, field.Center)
				&& (field.Hops <= 0 || !CrawlBeyondCap(field.Center, yards ?? CrawlAnchorCells(), CrawlMaxDistanceCells()));
		}

		// The yard list and the live claim centres are read once per tick for the admission checks that run outside the replan's own snapshot (the start gate, the active crawl); the spend check takes a fresh read
		// (fresh = true), as the lookahead's own revalidation does, so a claim that arrived this tick still refuses the link.
		int crawlGoalContextTick = int.MinValue;
		IReadOnlyList<CPos> crawlGoalYards;
		IReadOnlyList<CPos> crawlGoalClaims;

		// ONE claim snapshot per tick for every judgement of the goal: ChooseTarget seeds it with the very list it ranks the candidates with, and the admission at the pick, the start gate, the active-crawl check and
		// KeepCommittedGoal all read it, so a goal under an ally or MCV claim is judged the same way at admission and on keep (it is never committed at the pick and released as unreachable one plan later).
		// Only the spend check (fresh = true) reads the claims again: a claim that arrived after the plan refuses the link itself.
		void SeedCrawlGoalContext(IReadOnlyList<CPos> yards, IReadOnlyList<CPos> claims)
		{
			if (!CrawlGoalCommitOn)
				return;

			crawlGoalContextTick = world.WorldTick;
			crawlGoalYards = yards;
			crawlGoalClaims = claims;
		}

		void CrawlGoalContext(out IReadOnlyList<CPos> yards, out IReadOnlyList<CPos> claims)
		{
			var tick = world.WorldTick;
			if (tick != crawlGoalContextTick)
			{
				crawlGoalContextTick = tick;
				crawlGoalYards = CrawlAnchorCells();
				crawlGoalClaims = LiveExpansionClaimCenters();
			}

			yards = crawlGoalYards;
			claims = crawlGoalClaims;
		}

		bool CrawlGoalAdmits(FieldScore field, bool fresh = false)
		{
			if (!CrawlGoalCommitOn)
				return false;

			if (fresh)
				return CrawlGoalEligible(field, null, null);

			CrawlGoalContext(out var yards, out var claims);
			return CrawlGoalEligible(field, yards, claims);
		}

		/// <summary>The crawl target may be crawled toward: in the lookahead window (the pre-row rule) or, with crawl_goal_commit on, a goal inside the crawl cap, both judged against the one claim snapshot of this tick.</summary>
		bool CrawlTargetAdmitted(FieldScore field)
		{
			CrawlGoalContext(out var yards, out var claims);
			return CrawlLookaheadEligible(field, yards, claims) || CrawlGoalEligible(field, yards, claims);
		}

		// The best rival of the goal: the highest-scored OTHER field that needs links and may be crawled toward, among ALL fields of this plan (not only the lookahead head). A field on the way from the frontier to the goal is
		// a stop of the same crawl, not a rival (it cannot steal the goal). NaN / -1 = none.
		void BestGoalChallenger(List<FieldScore> scores, FieldScore goal, IReadOnlyList<CPos> yards, IReadOnlyList<CPos> teamClaimCenters, out double best, out int index)
		{
			best = double.NaN;
			index = -1;
			var frontier = FrontierAnchor(crawlOwnCells, goal.Center);
			foreach (var f in scores)
			{
				if (f.Index == goal.Index || f.Hops <= 0 || double.IsNaN(f.Score) || !CrawlGoalEligible(f, yards, teamClaimCenters))
					continue;

				if (frontier.HasValue && CrawlGoal.OnTheWay(f.Center, frontier.Value, goal.Center, Info.ReachCells))
					continue;

				if (index < 0 || f.Score > best)
				{
					best = f.Score;
					index = f.Index;
				}
			}
		}

		/// <summary>
		/// The committed goal of this plan: <see cref="CrawlGoal.Judge"/> over the committed field and its challenger. Keep = the goal is returned and stands as the target; any other verdict releases the commit (and
		/// is logged with the pick the caller returns). Row on only. The challenger: with crawl_goal_flap_guard on (CRAWL-FIX-E X2 change 1) the first fitting entry of the <paramref name="itinerary"/> the caller
		/// built, and after a beaten release that entry is <paramref name="flapPick"/>, so the field that won is the field that is picked; off, the best rival among all fields that need links (excluding the
		/// ones on the way to the goal), and the caller's itinerary head follows the release.
		/// </summary>
		FieldScore? KeepCommittedGoal(List<FieldScore> scores, IReadOnlyList<CPos> yards, IReadOnlyList<CPos> teamClaimCenters, FieldScore[] itinerary, out FieldScore? flapPick)
		{
			flapPick = null;
			var goalIndex = crawlCommitIndex;
			if (goalIndex < 0)
				return null;

			var at = scores.FindIndex(s => s.Index == goalIndex);
			var present = at >= 0;
			var goal = present ? scores[at] : default;

			// crawl_goal_hold (CRAWL_FULL_COMMIT S2, D4): no challenger is read; the goal ends only when it is reached, gone or blocked.
			if (CrawlGoalHoldOn)
				return KeepHeldGoal(goalIndex, present, goal, yards, teamClaimCenters, itinerary);

			var challenger = double.NaN;
			var challengerIndex = -1;
			var challengerAt = -1;
			// Null-provider rule (Leader GO on C3): no itinerary handed in = master's challenger and master's pick, never a goal that cannot be beaten.
			var flapGuard = CrawlGoalFlapGuardOn && itinerary != null;
			if (present)
			{
				if (flapGuard)
				{
					challengerAt = ItineraryChallengerOf(itinerary, goal, yards, teamClaimCenters);
					if (challengerAt >= 0)
					{
						challenger = itinerary[challengerAt].Score;
						challengerIndex = itinerary[challengerAt].Index;
					}
				}
				else
					BestGoalChallenger(scores, goal, yards, teamClaimCenters, out challenger, out challengerIndex);
			}

			var margin = CrawlCommitMarginLearned;
			var verdict = CrawlGoal.Judge(present, present ? goal.Hops : 0, present && CrawlGoalEligible(goal, yards, teamClaimCenters),
				present ? goal.Score : 0, challenger, margin);
			if (verdict == CrawlGoalVerdict.Keep)
				return goal;

			if (flapGuard && verdict == CrawlGoalVerdict.Beaten && challengerAt >= 0)
				flapPick = itinerary[challengerAt];

			var pick = flapPick.HasValue ? flapPick.Value.Index : itinerary != null && itinerary.Length > 0 ? itinerary[0].Index : -1;
			SaveReleasedCommit(goalIndex);
			RecordCrawlGoal("crawl_goal_release", CrawlGoal.ReasonOf(verdict), goalIndex, present ? goal.Hops : -1, challengerIndex, margin, pick);
			if (verdict == CrawlGoalVerdict.Lost)
				RecordCrawlGoalLost(goalIndex);

			crawlCommitIndex = -1;
			return null;
		}

		// The goal is committed at the pick (not when a link is wanted), so a refused or held want does not let the aim drift. Row on only; a field in reach needs no crawl and is never a goal.
		void CommitCrawlGoalAtPick()
		{
			if (!CrawlGoalCommitOn || Target is not FieldScore pick || pick.Hops <= 0 || crawlCommitIndex == pick.Index || !CrawlTargetAdmitted(pick))
				return;

			CommitCrawl(pick);

			// CRAWL-FIX-E X2 change 2: a same-plan re-commit of the released field restored its clocks and wrote crawl_goal_recommit instead.
			if (ConsumeRecommitRestored())
				return;

			RecordCrawlGoal("crawl_goal_commit", "picked", pick.Index, pick.Hops, -1, CrawlCommitMarginLearned);
		}

		// The stall clock of ExpireStalledCrawl, row on: with no link wanted at the last plan because the bot's own work holds the crawl (a refinery first, a field in reach, the start gate) the stall is the bot's own, so the
		// clock restarts instead of running. A refusal of the safety gate, the route or the spend allowance lets it run (crawlRefusalRunsClock). True = the caller returns.
		bool crawlRefusalRunsClock;

		// A link that is wanted but that OUR OWN queue refused (TryClaimCrawlLink false for a reason that is not the spend allowance) is the bot's own stall: the clock holds. Set by the claim, cleared when a claim is
		// accepted and at the top of every plan. A wanted link the queue never asked for (busy queue, no cash) is not seen here and runs the clock as before; the queue-idle rows own that.
		bool crawlOwnQueueRefused;

		bool RefusedByOwnQueue(bool currentCrawlIntent)
		{
			if (currentCrawlIntent)
				crawlOwnQueueRefused = true;

			return false;
		}

		bool AcceptedByOwnQueue(bool currentCrawlIntent)
		{
			if (currentCrawlIntent)
				crawlOwnQueueRefused = false;

			return true;
		}

		bool CrawlStallClockHeld()
		{
			// CRAWL-FIX-E X2 change 4: a parity refusal holds the clock, bounded by the pause bound from the hold start on the committed goal (N3, N4). After that the clock runs as below.
			// R4 (R_CRAWL_FIX_E f0ac74cf): the hold freezes the clock for the held ticks only, charged to the goal's total budget; it never resets it.
			if (CrawlParityHoldsClock())
			{
				crawlProgressTick = crawlParityHold.Freeze(crawlProgressTick, world.WorldTick, CrawlMaxPauseTicks());
				crawlStarveClock.NotHeld(); // review N4: ticks the parity hold froze are never charged to the own-queue budget as well
				return true;
			}

			// S2-d (audit item 14): with crawl_goal_hold on, a repeated own-queue refusal freezes the clock within a budget per goal; it no longer restarts it for ever.
			if (CrawlOwnQueueRefusalBounded())
				return false;

			if (!CrawlGoalCommitOn || CrawlGoal.StallClockRuns(wantedLinkBuilding != null, crawlRefusalRunsClock, crawlOwnQueueRefused))
			{
				crawlStarveClock.NotHeld();
				return false;
			}

			crawlStarveClock.NoteOwnWork(crawlCommitIndex, world.WorldTick);
			crawlProgressTick = world.WorldTick;
			return true;
		}

		// The release of the committed goal by a path outside KeepCommittedGoal (a stall expiry, a pause bound, a reached nearer field): one row, with the reason, before the commit is cleared.
		void RecordCrawlGoalReleased(string reason)
		{
			// CRAWL-FIX-E X2 change 2 (belt): the clocks of the released goal, should the same plan commit it again.
			if (crawlCommitIndex >= 0)
				SaveReleasedCommit(crawlCommitIndex);

			if (!CrawlGoalCommitOn || crawlCommitIndex < 0 || !CrawlDecisionLogOn)
				return;

			RecordCrawlOwnStall(crawlCommitIndex);

			RecordCrawlGoal("crawl_goal_release", HoldReleaseReason(reason), crawlCommitIndex, -1, -1, CrawlCommitMarginLearned);
		}

		string crawlRefusalKey;
		int crawlRefusalField = -1;
		int crawlRefusalTick = int.MinValue;
		const int CrawlRefusalRepeatTicks = 600;

		bool CrawlDecisionLogOn => decisionHub?.Decisions.Enabled == true;

		// Why the start gate refused the target (the first failing term of CrawlLookaheadEligible, then the goal admission). Only called with the decision log on.
		string CrawlStartRefusalReason(FieldScore field)
		{
			if (CrawlRefineryWaitParked(field.Index))
				return "refinery_wait_parked";

			if (crawlParkedUntil.TryGetValue(field.Index, out var crawlUntil) && world.WorldTick < crawlUntil)
				return "crawl_parked";

			if (parkedUntil.TryGetValue(field.Index, out var fieldUntil) && world.WorldTick < fieldUntil)
				return "field_parked";

			if (CrawlDestinationReserved(field.Center))
				return "reserved_by_mcv_or_ally";

			if (AllyHomeKeepsFromCrawl(field.Index, field.Center))
				return "ally_home";

			return CrawlBeyondCap(field.Center, CrawlAnchorCells(), CrawlMaxDistanceCells()) ? "beyond_crawl_cap" : "outside_start_window";
		}

		// The refusal record: one row per change of reason or field, the same pair again after 600 ticks. Observation only; the decision log must be enabled.
		void RecordCrawlRefusal(string reason, FieldScore? target)
		{
			if (!CrawlDecisionLogOn)
				return;

			var tick = world.WorldTick;
			var field = target?.Index ?? -1;
			var key = CrawlGoal.RefusalKey(reason);
			if (!CrawlGoal.ShouldLogRefusal(key, field, crawlRefusalKey, crawlRefusalField, crawlRefusalTick, tick, CrawlRefusalRepeatTicks))
				return;

			crawlRefusalKey = key;
			crawlRefusalField = field;
			crawlRefusalTick = tick;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_refused")
				.Str("reason", reason)
				.Int("field", field)
				.Int("hops", target?.Hops ?? -1)
				.Int("commit", crawlCommitIndex));
		}

		// pick (CRAWL-FIX-E X2): the field the caller returns after a release (int.MinValue = not written: commit rows and the release paths outside KeepCommittedGoal).
		void RecordCrawlGoal(string decision, string reason, int field, int hops, int challenger, int marginPct, int pick = int.MinValue)
		{
			if (!CrawlDecisionLogOn)
				return;

			var line = BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", decision)
				.Str("reason", reason)
				.Int("field", field)
				.Int("hops", hops)
				.Int("challenger", challenger)
				.Int("margin_pct", marginPct);
			if (pick != int.MinValue)
				line.Int("pick", pick);

			decisionHub.Decisions.Commit(line);
		}
	}
}
