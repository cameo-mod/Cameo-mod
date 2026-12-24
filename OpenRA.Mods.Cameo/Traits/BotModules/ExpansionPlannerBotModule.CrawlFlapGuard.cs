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
	// CRAWL-FIX-E X2 FLAP GUARD (ablation row crawl_goal_flap_guard; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_02 C3, Fable N3/N4 of _03). In the 12-09 E playtest 249 of 407 goal releases were flaps: the goal was
	// judged against the best raw score of ALL fields, the release returned the itinerary head, the head was often the old goal, and its re-commit reset the stall clock, so the sticky expiry never fired.
	// Change 1: the challenger is taken from the itinerary the caller built, and after a beaten release that challenger is the pick. Change 2: a same-plan re-commit of the released field restores its
	// clocks and writes crawl_goal_recommit. Change 4 (ablation crawl_parity_clock_hold): a parity refusal starts the existing pause clock and holds the stall clock for a bounded time keyed on the committed
	// goal (CrawlParityHold). The optional B2 sunk-margin fold (change 3) is not part of this slice.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlGoalFlapGuard;
		AblationLatch ablateCrawlParityClockHold;

		bool CrawlGoalFlapGuardOn => Info.CrawlGoalFlapGuard && CrawlGoalCommitOn && !ablateCrawlGoalFlapGuard.Off(player, AblationIds.CrawlGoalFlapGuard);

		bool CrawlParityClockHoldOn => CrawlGoalFlapGuardOn && !ablateCrawlParityClockHold.Off(player, AblationIds.CrawlParityClockHold);

		// ParityHoldClearTicks = 2 x ReplanTicks: an admit must last two plans to end the hold. Derived from the replan cadence, not a tuning knob (Fable N3).
		int ParityHoldClearTicks => 2 * Info.ReplanTicks;

		// ---- change 1: the challenger is the pick ----

		// The first itinerary entry that may challenge the goal (master's challenger filter, applied to the itinerary): eligible, not on the way from the frontier to the goal.
		int ItineraryChallengerOf(FieldScore[] itinerary, FieldScore goal, IReadOnlyList<CPos> yards, IReadOnlyList<CPos> teamClaimCenters)
		{
			var frontier = FrontierAnchor(crawlOwnCells, goal.Center);
			return CrawlGoal.ItineraryChallenger(itinerary, goal.Index, f => CrawlGoalEligible(f, yards, teamClaimCenters)
				&& !(frontier.HasValue && CrawlGoal.OnTheWay(f.Center, frontier.Value, goal.Center, Info.ReachCells)));
		}

		// ---- change 2: a same-plan re-commit restores the clocks ----

		int releasedCommitIndex = -1;
		int releasedCommitTick = int.MinValue;
		int releasedProgressTick;
		int releasedProgressDist;
		int releasedPauseSince = -1;
		int releasedHoldStart = -1;
		int releasedHoldGoal = -1;
		int releasedHoldUsed;

		// Set by CommitCrawl when it restored instead of starting fresh clocks: the caller writes no crawl_goal_commit row then.
		bool crawlRecommitRestored;

		// Called before every release clears the commit: the clocks of the released goal, for a re-commit of the same field in this plan. A release also ends the parity hold (N3).
		void SaveReleasedCommit(int index)
		{
			if (!CrawlGoalFlapGuardOn)
				return;

			releasedCommitIndex = index;
			releasedCommitTick = world.WorldTick;
			releasedProgressTick = crawlProgressTick;
			releasedProgressDist = crawlProgressDist;
			releasedPauseSince = crawlPauseSince;
			releasedHoldStart = crawlParityHold.Start;
			releasedHoldGoal = crawlParityHold.Goal;
			releasedHoldUsed = crawlParityHold.Used;
			crawlParityHold.Clear();
		}

		// CommitCrawl's restore: true = the clocks (and the parity hold) of the same field released in this plan are back, and the crawl_goal_recommit row is written.
		bool RestoreRecommit(int index)
		{
			if (!CrawlGoalFlapGuardOn || !CrawlGoal.SamePlanRecommit(releasedCommitIndex, releasedCommitTick, index, world.WorldTick))
				return false;

			crawlProgressTick = releasedProgressTick;
			crawlProgressDist = releasedProgressDist;
			crawlPauseSince = releasedPauseSince;
			crawlPauseField = index;
			if (releasedHoldGoal == index)
				crawlParityHold.Restore(releasedHoldStart, releasedHoldGoal, releasedHoldUsed);

			releasedCommitIndex = -1;
			crawlRecommitRestored = true;
			RecordCrawlGoalRecommit(index);
			return true;
		}

		bool ConsumeRecommitRestored()
		{
			var restored = crawlRecommitRestored;
			crawlRecommitRestored = false;
			return restored;
		}

		// The row that cannot hide a flap: (release rows with pick == field) + (crawl_goal_recommit rows) = 0 is the acceptance of the next playtest. Observation only.
		void RecordCrawlGoalRecommit(int field)
		{
			if (!CrawlDecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_goal_recommit")
				.Int("field", field)
				.Bool("restored", true)
				.Int("progress_tick", crawlProgressTick));
		}

		// ---- change 4: the parity hold ----

		readonly CrawlParityHold crawlParityHold = new();

		// The last plan's safety refusal was the army-parity gate (e) with the hold row on. Reset at the top of every plan; the pause clock and the stall-clock hold read it.
		bool safetyParityRefused;

		// MIDDLE-01: this plan passed gate (e) by the cover exemption, not by the floor. Set by UpdateCrawlSafety before NoteParityAdmit reads it.
		bool parityCoverExempt;

		// Gate (e) refused: with the hold on, the refusal starts the pause clock and keys the hold on the committed goal.
		void NoteParityRefusal()
		{
			if (!CrawlParityClockHoldOn)
				return;

			safetyParityRefused = true;
			crawlParityHold.OnRefusal(crawlCommitIndex, world.WorldTick);
		}

		// Gate (e) admitted: an admit that lasts ParityHoldClearTicks ends the hold.
		void NoteParityAdmit()
		{
			var tick = world.WorldTick;
#if CAMEO_DEV_LOGGING
			// MIDDLE-01 (Sonnet F1): an exempt pass is not a pass of the floor, so it is no evidence for crawl.parity_floor_pct (a corridor loss after it credits nothing).
			if (!parityCoverExempt)
				lastParityPassTick = tick;

			// LEARN-PARITY-SIGNAL-01: a later corridor loss counts only when the last real pass was close to the floor.
			if (!parityCoverExempt)
				lastParityPassMarginal = parityPassMarginal;

			parityPassMarginal = false;
#endif
			if (CrawlParityClockHoldOn)
				crawlParityHold.OnAdmit(tick, ParityHoldClearTicks);
		}

		// N3/N4: the stall clock is held while the last refusal was parity, the hold is keyed on the goal still committed, its bound has not passed, and the pause bound is on and bounded.
		bool CrawlParityHoldsClock() =>
			CrawlGoalCommitOn && crawlParityHold.HoldsClock(crawlCommitIndex, world.WorldTick, CrawlMaxPauseTicks(), safetyParityRefused, CrawlParityClockHoldOn, CrawlPauseBoundOn);
	}

#if CAMEO_DEV_LOGGING
	// N2: the credit of crawl.parity_floor_pct (DEV only; the release build compiles no caller). Up = a crawl link lost in the corridor within 1500 ticks after a parity pass close to the floor (under floor x 1.25); down = a parity pause that
	// reached the pause bound with no corridor loss since it started, its refusal close to the floor (above floor / 1.25). One value per game, handed to the DEV exposure writer.
	public partial class ExpansionPlannerBotModule : IBotLearnSignals
	{
		int parityFloorUp;
		int parityFloorDown;
		int lastParityPassTick = -1;
		bool parityPassMarginal;
		bool lastParityPassMarginal;
		bool parityRefusalMarginal;
		int lastParityCorridorLossTick = -1;

		void NoteParityCorridorLoss(int tick)
		{
			if (lastParityPassMarginal && CrawlParityHold.LossAfterPass(lastParityPassTick, tick))
				parityFloorUp++;

			lastParityCorridorLossTick = tick;
		}

		void NoteParityPauseBound(int pauseStart)
		{
			if (parityRefusalMarginal && CrawlParityHold.QuietPause(pauseStart, lastParityCorridorLossTick))
				parityFloorDown++;
		}

		void IBotLearnSignals.CollectLearnSignals(in LearnGameEnd end, ICollection<LearnSignal> into)
		{
			if (!CrawlParityTeamOn || !CrawlParityClockHoldOn)
				return;

			// MAPFEAT-N3-EVENTS-01: the up / down counts are the knob's events of this game (the signal is their balance), so the record carries them from game 1.
			into.Add(new LearnSignal(CrawlParityTeam.FloorKnob, LearnRule.Balance(parityFloorUp, parityFloorDown, CrawlParityHold.MinSignalEvents), (parityFloorUp, parityFloorDown)));
		}
	}
#endif
}
