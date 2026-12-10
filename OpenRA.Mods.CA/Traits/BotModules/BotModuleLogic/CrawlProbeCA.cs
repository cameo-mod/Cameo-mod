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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// CRAWL-FIX-E X6 (row crawl_exhausted_keep_cash, ablation crawl_link_probe; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_03 C4, K1 binding): the pure parts of the pre-start crawl probe.
	/// The forward search ran only at placement, after the link was paid; an exhausted search then put the link at a base cell (62 of 128 crawl orders in the 12-09 E playtest).
	/// The probe runs the same budgeted search at the claim, before the money is spent. Found or pending: the claim goes as today. Exhausted: the claim of the crawl want is refused
	/// and the cash stays; QueueBusyRescue (the single owner of "the queue never idles") starts the next legal item by need. K1: when the rescue finds nothing, the link is admitted
	/// as master does when it is affordable and a legal base cell exists. No world access here.
	/// </summary>
	public static class CrawlProbeCA
	{
		public enum Verdict
		{
			/// <summary>No verdict yet (the budget ran out, or cells are blocked or await revalidation): never a refusal, the link starts as today.</summary>
			Pending,

			/// <summary>A legal cell whose footprint advances the frontier: the link starts, and placement re-tests and reuses the cell.</summary>
			Found,

			/// <summary>Every cell that can advance was examined and none is legal: the crawl want is not claimed and the cash stays.</summary>
			Exhausted,
		}

		public enum Choice
		{
			/// <summary>No refusal on this sweep (nothing to settle).</summary>
			None,

			/// <summary>The probe allowed the claim: the link starts.</summary>
			Start,

			/// <summary>The probe refused the link: another item started instead (the target parks), or nothing at all started (the lane idles for a USER reason, no park).</summary>
			KeepCash,

			/// <summary>K1: the probe refused the link, the rescue found nothing, and the link was affordable with a legal base cell: it started as on master.</summary>
			StartNoAlternative,
		}

		/// <summary>The search outcome as a probe verdict: a cell is Found, the proven verdict is Exhausted, every other outcome (a yield) is Pending.</summary>
		public static Verdict VerdictOf(bool found, BaseBuilderQueueEvalCA.CrawlOutcome outcome)
		{
			if (found)
				return Verdict.Found;

			return outcome == BaseBuilderQueueEvalCA.CrawlOutcome.ProvenExhausted ? Verdict.Exhausted : Verdict.Pending;
		}

		/// <summary>
		/// Whether a stored record answers this claim without a new search: a record made on this tick (one probe per tick and key), or a found (not yet used) or exhausted record no older than
		/// the bound (the park knob, CrawlSearchBoundTicks). A pending record never stands: the next claim resumes the search at its cursor.
		/// </summary>
		public static bool Reusable(Verdict verdict, bool used, int age, int bound, bool sameTick)
		{
			if (sameTick)
				return true;

			if (age < 0 || age > bound)
				return false;

			return verdict == Verdict.Exhausted || (verdict == Verdict.Found && !used);
		}

		/// <summary>
		/// The claim refusal: only with the row on (which needs the QueueBusy rescue on that queue), only for the published link, only for the crawl want's own stage (or the rescue, which has no stage;
		/// N5: the S1 power stage and the A5 power swap of another candidate keep master's claim) and only on a proven exhaustion.
		/// </summary>
		public static bool Refuses(bool keepCashOn, bool isLink, bool crawlStage, Verdict verdict) =>
			keepCashOn && isLink && crawlStage && verdict == Verdict.Exhausted;

		/// <summary>K1: the link is admitted when the rescue found nothing only if it is feasible as master's start (affordable, limits, delays, power), a legal base cell exists and its claim holds. Lazy, in that order.</summary>
		public static bool NoAlternativeAdmits(Func<bool> feasible, Func<bool> baseCell, Func<bool> claimed) =>
			feasible() && baseCell() && claimed();

		/// <summary>What a refusal on this sweep became, from the item that started (null = none) and the refused link (null = no refusal).</summary>
		public static Choice Settle(string refusedLink, string started)
		{
			if (refusedLink == null)
				return Choice.None;

			if (started == null)
				return Choice.KeepCash;

			return started == refusedLink ? Choice.StartNoAlternative : Choice.KeepCash;
		}

		/// <summary>The target parks (CrawlLinkNoAdvance) only when another item took the lane: an idle lane keeps the want (master would not have started an unaffordable link either), and a K1 start is placed as on master.</summary>
		public static bool ParksTarget(string refusedLink, string started) =>
			refusedLink != null && started != null && started != refusedLink;

		/// <summary>
		/// CRAWL-LINK-01 F1 (row crawl_link_probe_veto; PLAYTEST_20261210_6V6_BEHAV_RCA_01 A, F-A1): whether K1 may still start the link the probe refused. A refusal is only ever made on a proven
		/// exhaustion (<see cref="Refuses"/>), so a refused link reaches K1 with the Exhausted verdict; Found and Pending are never refused and start as today. Veto on: an Exhausted link is never
		/// bought (no legal cell advances the frontier, so it could only land at a base cell). Veto off: K1 as before.
		/// </summary>
		public static bool NoAlternativeMayStart(bool vetoOn, Verdict verdict) => !(vetoOn && verdict == Verdict.Exhausted);

		/// <summary>CRAWL-LINK-01 F1: with the veto on a refused link parks its target whatever took the lane (an idle lane too: no K1 start follows). Veto off = <see cref="ParksTarget(string, string)"/>.</summary>
		public static bool ParksTarget(string refusedLink, string started, bool vetoOn) =>
			vetoOn ? refusedLink != null && started != refusedLink : ParksTarget(refusedLink, started);

		/// <summary>The found cell is placed at Done only if it is still legal, still near the base and still advances the frontier (the frontier moves while the link builds). Lazy, in that order.</summary>
		public static bool StillPlaceable(Func<bool> canPlace, Func<bool> nearBase, Func<bool> advances) =>
			canPlace() && nearBase() && advances();

		/// <summary>K1's base-cell answer is kept this long per item before it is re-tested (a full annulus walk is not repeated every sweep of an idle lane).</summary>
		public const int BaseCellRecheckTicks = 250;

		public static bool BaseCellCached(int testedTick, int now) => testedTick >= 0 && now - testedTick < BaseCellRecheckTicks;

		/// <summary>
		/// Crawl R1 (Fable f0ac74cf, PERF RULE no call of 5 ms or more after tick 10): K1's base-cell walk tests at most this many annulus cells per call and resumes on the next call
		/// where it stopped (the annulus order is fixed: by distance, then the grid's offset order). Named prior.
		/// </summary>
		public const int BaseCellWalkBudget = 400;

		/// <summary>Crawl R1 (Fable 2194e410 N3): a walk whose last step is this old (or that never stepped) starts over from the first cell.</summary>
		public static bool BaseCellWalkStale(int lastStepTick, int now) => lastStepTick < 0 || now - lastStepTick >= BaseCellRecheckTicks;

		/// <summary>
		/// Crawl R1 (Fable d96dd32d F1): the empty-sweep row (QUEUE-BUSY) is not written while K1's base-cell walk for a buildable link is unfinished. K1 tests the cell only after the link's
		/// feasibility passed, so the row would count it feasible and report rescue_missed_feasible on every sweep of the walk.
		/// </summary>
		public static bool EmptyRowWaits(string walkingLink, Func<string, bool> buildable) => walkingLink != null && buildable(walkingLink);

		/// <summary>One bounded step of K1's base-cell walk. Ended = a legal cell was found or the annulus ran out; Cursor = the cells done so far in this pass (0 once it ended).</summary>
		public readonly struct BaseCellStep
		{
			public readonly bool Ended;
			public readonly bool Ok;
			public readonly int Cursor;
			public readonly int Tested;

			public BaseCellStep(bool ended, bool ok, int cursor, int tested)
			{
				Ended = ended;
				Ok = ok;
				Cursor = cursor;
				Tested = tested;
			}
		}

		/// <summary>
		/// Crawl R1: skip the <paramref name="cursor"/> cells already tested in this pass, then test at most <paramref name="budget"/> more, first legal cell wins. An unfinished pass is
		/// not an answer (the caller treats it as "no base cell" for this sweep and resumes next sweep). Pure, for the tests.
		/// </summary>
		public static BaseCellStep WalkBaseCells(IEnumerable<CPos> annulus, int cursor, int budget, Func<CPos, bool> legal)
		{
			var index = 0;
			var tested = 0;
			foreach (var cell in annulus)
			{
				if (index++ < cursor)
					continue;

				if (tested >= budget)
					return new BaseCellStep(false, false, cursor + tested, tested);

				tested++;
				if (legal(cell))
					return new BaseCellStep(true, true, 0, tested);
			}

			return new BaseCellStep(true, false, 0, tested);
		}

		public static string VerdictName(Verdict verdict) => verdict switch
		{
			Verdict.Found => "found",
			Verdict.Exhausted => "exhausted",
			_ => "pending",
		};

		public static string ChoiceName(Choice choice) => choice switch
		{
			Choice.Start => "start",
			Choice.KeepCash => "keep_cash",
			Choice.StartNoAlternative => "start_no_alternative",
			_ => "none",
		};

		/// <summary>The one probe record of a queue manager, keyed (item, aim). No producer and no variant in the key: the variant the search resolved is stored for the placement reuse.</summary>
		public sealed class Record
		{
			public string Item;
			public CPos Aim;
			public CPos Anchor;
			public Verdict Verdict;
			public CPos? Cell;
			public int Variant;
			public int Scanned;
			public int Tick = -1;
			public bool Used;

			// K1: the last base-cell answer for Item (-1 = not tested).
			public int BaseCellTick = -1;
			public bool BaseCellOk;

			// Crawl R1: the walk in progress (cells done in this pass and the pass's centre), and what the last call did (DEV row only).
			public int BaseCellCursor;
			public int BaseCellWalkTick = -1;
			public CPos BaseCellCentre;
			public int BaseCellScanned = -1;
			public long BaseCellUs = -1;

			public bool Matches(string item, CPos aim) => Item != null && Item == item && Aim == aim;

			public int Age(int now) => Tick < 0 ? -1 : now - Tick;

			public void Set(string item, CPos aim, CPos anchor, Verdict verdict, CPos? cell, int variant, int scanned, int tick)
			{
				if (!Matches(item, aim))
				{
					BaseCellTick = -1;
					BaseCellCursor = 0;
					BaseCellWalkTick = -1;
					BaseCellScanned = -1;
					BaseCellUs = -1;
				}

				Item = item;
				Aim = aim;
				Anchor = anchor;
				Verdict = verdict;
				Cell = cell;
				Variant = variant;
				Scanned = scanned;
				Tick = tick;
				Used = false;
			}
		}
	}
}
