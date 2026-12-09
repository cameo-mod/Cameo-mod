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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public enum CrawlGoalVerdict
	{
		/// <summary>The committed goal stands.</summary>
		Keep,

		/// <summary>The goal needs no more links (in reach): served, the commit ends.</summary>
		Reached,

		/// <summary>The goal can no longer be crawled to: parked, reserved by an MCV or an ally claim, or beyond the crawl cap.</summary>
		Unreachable,

		/// <summary>The goal is no longer a field of this plan (depleted, taken, the base is gone).</summary>
		Lost,

		/// <summary>Another crawlable field beats the goal by the learned margin.</summary>
		Beaten,
	}

	/// <summary>
	/// CRAWL-LEARN-01 L1 COMMIT (PLAN_03, triage #4; ablation row crawl_goal_commit). The 12-09 playtest stalled after the 4th link: the aim (45, 32) lay about 40 cells from the frontier, the hop window refused it
	/// at the start gate and the plan returned silently (wanted_link null, no reason logged), and the stall expiry would have parked it and let the aim drift. The goal is one committed field, separate from the link:
	/// it is chosen by value x safety / time, kept until it is reached, unreachable or lost, or until another crawlable field beats it by a learned margin, and a stall the bot caused itself (no link wanted, so
	/// nothing could progress) never expires it. Pure and world-free, for the tests.
	/// </summary>
	public static class CrawlGoal
	{
		/// <summary>Bounds of the learned commit margin (knob crawl.commit_margin_pct); the prior is the Info value, 50.</summary>
		public const int MinMarginPct = 10;
		public const int MaxMarginPct = 300;

		/// <summary>The learned knob's registry name (tools/ai/learnables.yaml).</summary>
		public const string MarginKnob = "crawl.commit_margin_pct";

		public static int ClampMarginPct(int pct) => Math.Clamp(pct, MinMarginPct, MaxMarginPct);

		/// <summary>The score a challenger must exceed to take the goal over: the goal's score plus the margin of its magnitude (a non-positive goal score is beaten by any larger score past the margin of its absolute value).</summary>
		public static double Threshold(double committedScore, int marginPct) =>
			committedScore + Math.Abs(committedScore) * ClampMarginPct(marginPct) / 100.0;

		/// <summary>
		/// What happens to the committed goal at this plan. Order: lost, then reached (no links needed), then unreachable, then beaten, else keep. <paramref name="bestOtherScore"/> is the best score among the OTHER crawlable
		/// fields that still need links (NaN or -infinity = none).
		/// </summary>
		public static CrawlGoalVerdict Judge(bool present, int hops, bool crawlable, double committedScore, double bestOtherScore, int marginPct)
		{
			if (!present)
				return CrawlGoalVerdict.Lost;

			if (hops <= 0)
				return CrawlGoalVerdict.Reached;

			if (!crawlable)
				return CrawlGoalVerdict.Unreachable;

			var challenged = !double.IsNaN(bestOtherScore) && !double.IsNegativeInfinity(bestOtherScore);

			// A goal whose own score is not a number (or -infinity) pins nothing: any real challenger takes over, none keeps it. +infinity is never beaten.
			if (double.IsNaN(committedScore) || double.IsNegativeInfinity(committedScore))
				return challenged ? CrawlGoalVerdict.Beaten : CrawlGoalVerdict.Keep;

			if (challenged && bestOtherScore > Threshold(committedScore, marginPct))
				return CrawlGoalVerdict.Beaten;

			return CrawlGoalVerdict.Keep;
		}

		/// <summary>
		/// Whether the no-progress clock of the stall expiry runs. The clock runs when the last refusal was a BUDGET refusal (<paramref name="lastRefusalWasBudget"/>: the safety gate, the route or the spend allowance: a spent
		/// allowance used to leave a dead crawl for the rest of the game, 12-09, review F1), or when a link was wanted (<paramref name="lastPlanWantedALink"/>) and our own queue did NOT refuse it
		/// (<paramref name="ownQueueRefused"/>: TryClaimCrawlLink said no for a reason that is not the allowance): a wanted link our own queue refuses is the bot's own stall and holds the clock, like a refinery first,
		/// a field in reach or the start gate. A wanted link the queue never asked for is not visible here and runs the clock.
		/// </summary>
		public static bool StallClockRuns(bool lastPlanWantedALink, bool lastRefusalWasBudget, bool ownQueueRefused) =>
			lastRefusalWasBudget || (lastPlanWantedALink && !ownQueueRefused);

		/// <summary>
		/// Whether <paramref name="field"/> lies on the way from the frontier to the goal: within <paramref name="corridorCells"/> of the segment and not farther from the frontier than the goal is. A field on the way is a stop of
		/// the same crawl, never a rival of the goal (review F2: a near stop must not steal the goal). Integer maths, deterministic.
		/// </summary>
		public static bool OnTheWay(CPos field, CPos frontier, CPos goal, int corridorCells)
		{
			var toField = (long)(field - frontier).LengthSquared;
			var toGoal = (long)(goal - frontier).LengthSquared;
			if (toField > toGoal)
				return false;

			var corridor = (long)Math.Max(0, corridorCells);
			return ExpansionPlannerBotModule.CrawlFrontSafety.PointToSegmentDistanceSq(field, frontier, goal) <= corridor * corridor;
		}

		/// <summary>The decision-log name of a verdict (the release reason).</summary>
		public static string ReasonOf(CrawlGoalVerdict verdict) => verdict switch
		{
			CrawlGoalVerdict.Reached => "reached",
			CrawlGoalVerdict.Unreachable => "unreachable",
			CrawlGoalVerdict.Lost => "lost",
			CrawlGoalVerdict.Beaten => "beaten_by_margin",
			_ => "keep",
		};

		/// <summary>The dedupe key of a refusal reason: the text without digits, so "army parity 3&lt;5" and "army parity 4&lt;5" are one reason (the numbers stay in the logged text).</summary>
		public static string RefusalKey(string reason)
		{
			if (string.IsNullOrEmpty(reason))
				return "";

			var hasDigit = false;
			foreach (var c in reason)
				if (char.IsDigit(c))
				{
					hasDigit = true;
					break;
				}

			if (!hasDigit)
				return reason;

			var chars = new char[reason.Length];
			var n = 0;
			foreach (var c in reason)
				if (!char.IsDigit(c))
					chars[n++] = c;

			return new string(chars, 0, n);
		}

		/// <summary>
		/// Whether a refusal row is written: a new reason or a new field at once, the same pair again only after <paramref name="repeatTicks"/> ticks (one row per change, not one per replan).
		/// </summary>
		public static bool ShouldLogRefusal(string reason, int field, string lastReason, int lastField, int lastTick, int tick, int repeatTicks) =>
			lastTick == int.MinValue || !string.Equals(reason, lastReason, StringComparison.Ordinal) || field != lastField || tick - lastTick >= repeatTicks;

		/// <summary>
		/// CRAWL-FIX-E X2 change 1 (ablation row crawl_goal_flap_guard; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_02 C3, Fable F4): the goal's challenger is taken from the itinerary the caller already built, so the
		/// field that wins the judgement is the field that gets picked. Empty itinerary, or its head is the goal = -1 (no challenger: Keep unless reached, unreachable or lost). Otherwise the first entry that is not
		/// the goal, needs links (Hops &gt; 0), has a score, and passes <paramref name="eligibleAndNotOnTheWay"/> (CrawlGoalEligible and not CrawlGoal.OnTheWay: master's challenger filter). -1 = none.
		/// </summary>
		public static int ItineraryChallenger(IReadOnlyList<ExpansionPlannerBotModule.FieldScore> itinerary, int goalIndex, Func<ExpansionPlannerBotModule.FieldScore, bool> eligibleAndNotOnTheWay)
		{
			if (itinerary == null || itinerary.Count == 0 || itinerary[0].Index == goalIndex)
				return -1;

			for (var i = 0; i < itinerary.Count; i++)
			{
				var f = itinerary[i];
				if (f.Index == goalIndex || f.Hops <= 0 || double.IsNaN(f.Score) || !eligibleAndNotOnTheWay(f))
					continue;

				return i;
			}

			return -1;
		}

		/// <summary>
		/// CRAWL-FIX-E X2 change 2: a commit of the field released earlier in this same plan (same tick) is a re-commit, and the clocks saved at the release are restored instead of reset (a same-plan flap can no
		/// longer hide a stall from the sticky expiry). Any other commit starts fresh clocks.
		/// </summary>
		public static bool SamePlanRecommit(int releasedIndex, int releasedTick, int index, int tick) =>
			releasedIndex >= 0 && releasedIndex == index && releasedTick == tick;
	}
}
