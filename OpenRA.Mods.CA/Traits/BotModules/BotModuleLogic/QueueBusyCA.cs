#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// QUEUE-BUSY-01 (playtest 12-09, USER: "the building queue should never stay empty"): the pure parts. An empty Building queue may stay empty for exactly three reasons:
	/// cash_starved (cash below the cost of every candidate, or below the reserve), no_legal_space (every candidate banned for lack of a legal cell) and limit_reached
	/// (every candidate at its BuildingLimits). Anything else is a bug and is logged as bug_other with the blocking gate named. Holds, latches, front/back, crawl aims and
	/// saturation are never a reason. No world access here.
	/// </summary>
	public static class QueueBusyCA
	{
		public const string CashStarved = "cash_starved";
		public const string NoLegalSpace = "no_legal_space";
		public const string LimitReached = "limit_reached";
		public const string BugOther = "bug_other";

		// PROD-FIX-02 E (Orchestrator ruling 12-14 on ECON-STATE-02 item 1): an empty split building queue whose remaining candidates the economy state holds
		// (PROD-FIX-01: not Surplus) has no justified item to start. A DEV classification only, not a bug and not a retry: nothing in the planner reads it.
		public const string EconHoldNoJustifiedItem = "econ_hold_no_justified_item";

		/// <summary>One rescue candidate: the type, whether no copy stands or is in flight, and its cost.</summary>
		public readonly record struct Candidate(string Name, bool FirstCopy, int Cost);

		/// <summary>What each candidate of an empty sweep was refused by (one cause per candidate; <see cref="Other"/> names the first non-listed gate).</summary>
		public readonly record struct Counts(int Feasible, int Cash, int Space, int Limited, int Delayed, int Other, string OtherGate, int EconHeld = 0);

		/// <summary>
		/// The rescue order: the MCV prerequisite want (when offered) first, then first copies cheapest first, then the rest cheapest first; ties by name. Deterministic, no random draw.
		/// </summary>
		public static IEnumerable<string> Order(string mcvWant, IEnumerable<Candidate> candidates)
		{
			if (mcvWant != null)
				yield return mcvWant;

			foreach (var c in candidates.Where(c => c.Name != mcvWant).OrderBy(c => c.FirstCopy ? 0 : 1).ThenBy(c => c.Cost).ThenBy(c => c.Name, StringComparer.Ordinal))
				yield return c.Name;
		}

		/// <summary>The first candidate in rescue order the feasibility test admits (null = none).</summary>
		public static string Pick(string mcvWant, IEnumerable<Candidate> candidates, Func<string, bool> feasible)
		{
			foreach (var name in Order(mcvWant, candidates))
				if (feasible(name))
					return name;

			return null;
		}

		/// <summary>Exactly one reason for an empty sweep. A feasible candidate that was not started is a bug (the rescue should have taken it).</summary>
		public static (string Reason, string Gate) Classify(Counts c)
		{
			if (c.Feasible > 0)
				return (BugOther, "rescue_missed_feasible");

			if (c.Cash > 0)
				return (CashStarved, null);

			if (c.Other > 0)
				return (BugOther, c.OtherGate ?? "other");

			// PROD-FIX-02 E: the economy state holds what could start; space and limits would not have stopped it.
			if (c.EconHeld > 0)
				return (EconHoldNoJustifiedItem, null);

			if (c.Space > 0)
				return (NoLegalSpace, null);

			if (c.Limited > 0)
				return (LimitReached, null);

			return (BugOther, c.Delayed > 0 ? "all_delayed" : "no_candidate");
		}

		// ---- QUEUE-BUSY-02 (row queue_busy_02; ChatGPT S10 triage row 7 and R_CHATGPT_S10_FABLE_01 A3): useful before cheap ----

		/// <summary>What a rescue candidate is for the need ranking.</summary>
		public enum RescueKind { Power, Production, Other }

		/// <summary>A rescue candidate with its kind.</summary>
		public readonly record struct RankedCandidate(string Name, bool FirstCopy, int Cost, RescueKind Kind);

		/// <summary>The seat's state the need is read from, and the three learned weights (per mille, knobs queue_busy.need_*).</summary>
		public readonly record struct NeedInput(int PowerExcess, int PowerMargin, int Bank, int Reserve, int PowerWeight, int ProductionWeight, int OtherWeight);

		public const int MinNeedWeight = 0;
		public const int MaxNeedWeight = 3000;
		public const string PowerWeightKnob = "queue_busy.need_power";
		public const string ProductionWeightKnob = "queue_busy.need_production";
		public const string OtherWeightKnob = "queue_busy.need_other";

		/// <summary>
		/// How much one more copy of a type is needed now, 0..weight. Power: the full weight while the power margin is short, else 0 (a power plant nobody needs ranks last).
		/// Production: the weight scaled by the cash that would still sit idle above the reserve after paying for it, measured in copies of its own cost and capped at one
		/// (idle cash means the standing producers cannot spend the income). Other: half its weight, a steady middle.
		/// </summary>
		public static int NeedScore(RescueKind kind, int cost, NeedInput n)
		{
			switch (kind)
			{
				case RescueKind.Power:
					return n.PowerExcess < n.PowerMargin ? Math.Max(0, n.PowerWeight) : 0;
				case RescueKind.Production:
				{
					var c = Math.Max(1, cost);
					var idle = Math.Clamp((long)n.Bank - Math.Max(0, n.Reserve) - c, 0, c);
					return (int)(Math.Max(0, n.ProductionWeight) * idle / c);
				}

				default:
					return Math.Max(0, n.OtherWeight) / 2;
			}
		}

		/// <summary>
		/// The need-ranked rescue order: the MCV prerequisite want first, then first copies cheapest first (as QUEUE-BUSY-01), then the rest by need (highest first), cost and name.
		/// Deterministic, no random draw; with equal needs it is the QUEUE-BUSY-01 order.
		/// </summary>
		public static IEnumerable<string> OrderByNeed(string mcvWant, IEnumerable<RankedCandidate> candidates, NeedInput need)
		{
			if (mcvWant != null)
				yield return mcvWant;

			foreach (var c in candidates.Where(c => c.Name != mcvWant).OrderBy(c => c.FirstCopy ? 0 : 1)
				.ThenByDescending(c => c.FirstCopy ? 0 : NeedScore(c.Kind, c.Cost, need)).ThenBy(c => c.Cost).ThenBy(c => c.Name, StringComparer.Ordinal))
				yield return c.Name;
		}

		/// <summary>The first candidate in need order the feasibility test admits (null = none).</summary>
		public static string PickByNeed(string mcvWant, IEnumerable<RankedCandidate> candidates, NeedInput need, Func<string, bool> feasible)
		{
			foreach (var name in OrderByNeed(mcvWant, candidates, need))
				if (feasible(name))
					return name;

			return null;
		}

		/// <summary>
		/// A3: the stage a rescued type is admitted under, which sets its cash reserve (BaseBuildPlanCA.ReserveFor). With the row on a FIRST copy rides as the planner's own
		/// first copies do (S5CoreOnce, reserve 0), so "cash_starved" means it cannot be paid at all; a further copy keeps the S10 reserve. Row off = S10 for both, as before.
		/// </summary>
		public static BaseBuildStage RescueStage(bool rowOn, bool firstCopy) =>
			rowOn && firstCopy ? BaseBuildStage.S5CoreOnce : BaseBuildStage.S10Fractions;

		/// <summary>The queue-wide placement latch no longer stops a pick: with the row off the old gate stands.</summary>
		public static bool LatchStopsPick(bool armed, int failCount, int maximumFailedPlacementAttempts) =>
			!armed && failCount >= maximumFailedPlacementAttempts;
	}
}
