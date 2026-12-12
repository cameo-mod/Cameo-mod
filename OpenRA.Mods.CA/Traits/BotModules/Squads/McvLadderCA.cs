#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// M2-d commit 3b (M2D_MCV_SINGLE_ISSUER_COMMIT_PLAN_01 section 3b, DESIGN_02 section 1): the never-wander ladder's pure decisions. No world, no RNG.
// The world side (field routes, cell legality, visible threats) lives in ExpansionPlannerBotModule.McvLadder.cs (Cameo assembly).
using System;
using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// M2-d 3c: one rung-2 candidate for the pure tier selection (<see cref="McvLadderCA.SelectByTier"/>): its squared straight-line distance from the MCV,
	/// whether it lies in the enemy half (F1; MCV-SAFE on only), whether an ally's yard or refinery takes it (N1).
	/// </summary>
	public readonly struct McvLadderCandidate
	{
		public readonly long Distance;
		public readonly bool EnemyHalf;
		public readonly bool AllyExcluded;

		public McvLadderCandidate(long distance, bool enemyHalf, bool allyExcluded)
		{
			Distance = distance;
			EnemyHalf = enemyHalf;
			AllyExcluded = allyExcluded;
		}
	}

	/// <summary>The ladder's answer for an MCV whose planned site (rung 1) failed. Retreat is not a rung (DESIGN_02 section 1): rungs 3 and 4 deploy.</summary>
	public enum McvLadderRung
	{
		/// <summary>Rung 2: the nearest safe legal resource field (FieldSite + Via).</summary>
		FieldSite,

		/// <summary>Rung 3: deploy in place (DeployHere on the MCV's own cell).</summary>
		OwnCell,

		/// <summary>Rung 4: the spiral's cell (DeployHere on it; the manager moves there and deploys).</summary>
		SpiralCell,

		/// <summary>The spiral has not ended yet and rung 3 does not apply: Deferred with cause cell_budget, the only Deferred (a compute bound).</summary>
		CellBudget,

		/// <summary>K3, the end of the ladder: the spiral covered the whole map and found no cell. NoLegalSite.</summary>
		NoCellAnywhere,
	}

	/// <summary>Where an MCV's rung-4 search stands.</summary>
	public enum McvSpiralStatus
	{
		/// <summary>No search and none wanted.</summary>
		Idle,

		/// <summary>A search is wanted (it starts in the next planner tick) or runs.</summary>
		Running,

		/// <summary>The search found a cell.</summary>
		Found,

		/// <summary>The last full search found no cell (a re-scan may run; the answer stays NoLegalSite until it finds one).</summary>
		Exhausted,
	}

	public static class McvLadderCA
	{
		/// <summary>
		/// Perf budget (the default of ExpansionPlannerBotModuleInfo.McvLadderCellBudget): spiral cells per planner tick, across all MCVs. It bounds the work
		/// per tick and never decides where or whether an MCV goes, so a fixed value is allowed (USER rule "everything learnable": perf budgets stay fixed).
		/// </summary>
		public const int DefaultCellBudget = 400;

		/// <summary>
		/// DEV/log budget (the `_09` 600-tick fail check): an MCV asked and answered that has no moving or deploying outcome for this many ticks writes the
		/// DEV row mcv_noorder. Reporting only: nothing is ordered or changed when it fires.
		/// </summary>
		public const int NoOrderTicks = 600;

		/// <summary>
		/// Compute budget for rung 2: at most this many pathfinder routes per tier and ask (the nearest fields by straight line, then the shortest path among
		/// them), the same count as the planned-site loop's attempts, so the ask costs what today's ask costs. M2-d 3c (Fable 3b review F1): with MCV-SAFE on,
		/// rung 2 runs in two tiers (own side, then the enemy half), so an ask whose whole own-side tier handed out nothing routes at most this many more.
		/// </summary>
		public const int FieldRouteTries = 3;

		/// <summary>
		/// M2-d 3c (F1): rung 2's tiers with MCV-SAFE on. Tier 0 = the own side, tier 1 = the enemy half, offered only when tier 0 handed out nothing (the USER
		/// rule: the enemy half is a lower tier, never a ban). With MCV-SAFE off there is no half test, so every field is tier 0 and there is one tier.
		/// </summary>
		public const int FieldTiers = 2;

		/// <summary>F1: the rung-2 tier of a field: 1 = the enemy half while MCV-SAFE is on, else 0.</summary>
		public static int FieldTier(bool safeOn, bool enemyHalf) => safeOn && enemyHalf ? 1 : 0;

		/// <summary>F1: how many rung-2 tiers run: two with MCV-SAFE on, one with it off.</summary>
		public static int TierCount(bool safeOn) => safeOn ? FieldTiers : 1;

		/// <summary>
		/// M2-d 3c (Fable 3b review N1): the order inside one tier. A field no ally excludes (ExpandFixPolicy.AllyExcluded: an ally's yard or refinery) comes
		/// before one an ally excludes; then the smaller key (distance or path length). True only when <paramref name="a"/> is strictly before
		/// <paramref name="b"/>, so a tie keeps the earlier field.
		/// </summary>
		public static bool FieldBefore(bool allyA, long a, bool allyB, long b) => allyA != allyB ? allyB : a < b;

		/// <summary>
		/// F1 + N1: the candidates of tier <paramref name="tier"/>, the best <c>picks.Length</c> by <see cref="FieldBefore"/> on the straight-line distance, in
		/// order, as candidate indices written into <paramref name="picks"/>. Returns how many were written. A tie keeps the earlier candidate.
		/// </summary>
		public static int TierPicks(IReadOnlyList<McvLadderCandidate> candidates, bool safeOn, int tier, int[] picks)
		{
			var n = 0;
			for (var i = 0; i < candidates.Count; i++)
			{
				var c = candidates[i];
				if (FieldTier(safeOn, c.EnemyHalf) != tier)
					continue;

				var at = n;
				while (at > 0 && FieldBefore(c.AllyExcluded, c.Distance, candidates[picks[at - 1]].AllyExcluded, candidates[picks[at - 1]].Distance))
					at--;

				if (at >= picks.Length)
					continue;

				for (var k = Math.Min(n, picks.Length - 1); k > at; k--)
					picks[k] = picks[k - 1];

				picks[at] = i;
				if (n < picks.Length)
					n++;
			}

			return n;
		}

		/// <summary>
		/// N1: among the routed picks still open (<paramref name="ok"/>), the next to hand out: a field no ally excludes before one an ally excludes, then the
		/// shortest path; a tie keeps the earlier pick. -1 = none left.
		/// </summary>
		public static int NextHandOut(bool[] ok, bool[] ally, int[] pathCells, int n)
		{
			var best = -1;
			for (var i = 0; i < n; i++)
				if (ok[i] && (best < 0 || FieldBefore(ally[i], pathCells[i], ally[best], pathCells[best])))
					best = i;

			return best;
		}

		/// <summary>
		/// M2-d 3c (Fable 3b review F1): rung 2's selection by tier. The tiers run in order (<see cref="TierCount"/>); each takes its best
		/// <paramref name="tries"/> candidates (<see cref="TierPicks"/>) and hands them to <paramref name="tryTier"/>(picks, count), which routes and hands out
		/// and returns the handed-out candidate index or -1. The enemy-half tier is reached only when the own-side tier handed out nothing (no candidate, or
		/// none routed and accepted). Returns the handed-out candidate index, or -1 when no tier handed one out. Pure: the world side is the callback.
		/// </summary>
		public static int SelectByTier(IReadOnlyList<McvLadderCandidate> candidates, bool safeOn, int tries, Func<int[], int, int> tryTier)
		{
			var picks = new int[Math.Max(1, tries)];
			var tiers = TierCount(safeOn);
			for (var tier = 0; tier < tiers; tier++)
			{
				var n = TierPicks(candidates, safeOn, tier, picks);
				if (n == 0)
					continue;

				var handed = tryTier(picks, n);
				if (handed >= 0)
					return handed;
			}

			return -1;
		}

		/// <summary>
		/// M2-d 3c (Fable 3b review N3): after a full search found no cell, a new full search may begin no sooner than one full scan time after the last one
		/// ended. Full scan time = <see cref="Steps"/>(cells, budget) = ceil(cells / McvLadderCellBudget) planner ticks (the planner ticks every world tick),
		/// derived from the existing budget: no new constant. <paramref name="endedAt"/> &lt; 0 = no search has ended: due.
		/// </summary>
		public static bool RescanDue(int endedAt, long cells, int cellBudget, int now) =>
			endedAt < 0 || (long)now - endedAt >= Steps(cells, cellBudget);

		/// <summary>The cause the DEV line gives for the ladder's only Deferred (BotMcvPlan carries no cause field).</summary>
		public const string CauseCellBudget = "cell_budget";

		/// <summary>
		/// The rung order of DESIGN_02 section 1, after rung 1 failed: a safe field, else the own cell, else the spiral's cell; a spiral that has not ended
		/// is a compute bound (Deferred), a spiral that covered the map with no cell is the end of the ladder (NoLegalSite). No defer or wait otherwise.
		/// </summary>
		public static McvLadderRung Choose(bool safeField, bool ownCellOk, McvSpiralStatus spiral)
		{
			if (safeField)
				return McvLadderRung.FieldSite;

			if (ownCellOk)
				return McvLadderRung.OwnCell;

			if (spiral == McvSpiralStatus.Found)
				return McvLadderRung.SpiralCell;

			return spiral == McvSpiralStatus.Exhausted ? McvLadderRung.NoCellAnywhere : McvLadderRung.CellBudget;
		}

		/// <summary>The budget a tick spends: at least one cell, so a zero or negative yaml value cannot stall the search for ever.</summary>
		public static int StepBudget(int cellBudget) => Math.Max(1, cellBudget);

		/// <summary>Planner ticks the spiral needs to cover <paramref name="cells"/> cells at <paramref name="cellBudget"/> a tick: ceil(cells / budget).</summary>
		public static long Steps(long cells, int cellBudget)
		{
			if (cells <= 0)
				return 0;

			long b = StepBudget(cellBudget);
			return (cells + b - 1) / b;
		}

		/// <summary>The Chebyshev radius at which the square spiral around <paramref name="origin"/> covers the whole box topLeft..bottomRight.</summary>
		public static int CoverRadius(CPos origin, CPos topLeft, CPos bottomRight) =>
			Math.Max(0, Math.Max(Math.Max(origin.X - topLeft.X, bottomRight.X - origin.X), Math.Max(origin.Y - topLeft.Y, bottomRight.Y - origin.Y)));

		/// <summary>The number of spiral cells up to and including ring <paramref name="radius"/>: (2r + 1)^2.</summary>
		public static long SpiralCells(int radius)
		{
			long side = 2L * Math.Max(0, radius) + 1;
			return side * side;
		}

		/// <summary>
		/// Cell <paramref name="index"/> of the outward square spiral around <paramref name="origin"/>: index 0 is the origin; ring k (k &gt;= 1) holds the 8k
		/// cells at Chebyshev distance k, indices (2k - 1)^2 to (2k + 1)^2 - 1, walked as four sides of 2k cells (east side down, south side west, west side
		/// up, north side east). O(1), integer only, so a cursor resumes anywhere.
		/// </summary>
		public static CPos SpiralCell(CPos origin, long index)
		{
			if (index <= 0)
				return origin;

			var k = (ISqrt(index) + 1) / 2;
			var inner = 2 * k - 1;
			var j = index - inner * inner;
			var side = j / (2 * k);
			var t = j % (2 * k);
			long dx, dy;
			switch (side)
			{
				case 0:
					dx = k;
					dy = -k + 1 + t;
					break;
				case 1:
					dx = k - 1 - t;
					dy = k;
					break;
				case 2:
					dx = -k;
					dy = k - 1 - t;
					break;
				default:
					dx = -k + 1 + t;
					dy = -k;
					break;
			}

			return new CPos(origin.X + (int)dx, origin.Y + (int)dy);
		}

		/// <summary>The integer square root (floor), exact for every non-negative long the spiral can reach.</summary>
		public static long ISqrt(long n)
		{
			if (n <= 0)
				return 0;

			var r = (long)Math.Sqrt(n);
			while (r * r > n)
				r--;

			while ((r + 1) * (r + 1) <= n)
				r++;

			return r;
		}
	}

	/// <summary>
	/// The rung-4 search for one MCV: a resumable cursor over the outward square spiral from <see cref="Origin"/>, <see cref="Total"/> cells (the whole map's
	/// bounding square). Each <see cref="Step"/> visits at most the budget's cells and stops at the first legal one. Pure: the caller supplies the tests.
	/// </summary>
	public sealed class McvSpiralCursor
	{
		public readonly CPos Origin;
		public readonly long Total;

		/// <summary>The next spiral index to visit (the cells before it are done).</summary>
		public long Next { get; private set; }

		/// <summary>The on-map cells tested so far (the "scanned" of the mcv_no_cell_anywhere row).</summary>
		public long Scanned { get; private set; }

		public CPos? Found { get; private set; }

		public bool Done => Found.HasValue || Next >= Total;

		public McvSpiralCursor(CPos origin, long total)
		{
			Origin = origin;
			Total = Math.Max(1, total);
		}

		/// <summary>
		/// Visits at most <paramref name="budget"/> spiral cells (every visited index counts, on the map or not, so the bound per tick is exact) and returns how
		/// many it visited. An off-map cell is skipped; an on-map cell is tested with <paramref name="legal"/> and the first legal one ends the search.
		/// </summary>
		public int Step(int budget, Func<CPos, bool> onMap, Func<CPos, bool> legal)
		{
			var used = 0;
			while (used < budget && !Done)
			{
				var cell = McvLadderCA.SpiralCell(Origin, Next);
				Next++;
				used++;
				if (!onMap(cell))
					continue;

				Scanned++;
				if (legal(cell))
					Found = cell;
			}

			return used;
		}
	}

	/// <summary>
	/// The ladder's per-MCV state behind the McvSingleIssuer switch: the rung-4 search (started by the planner's tick, never by the ask), the end-of-ladder
	/// flag and its once-only row, and the 600-tick fail clock (DEV row mcv_noorder). Pure, no world.
	/// </summary>
	public sealed class McvLadderTrack
	{
		bool noCellWritten;

		public McvSpiralCursor Spiral { get; private set; }

		/// <summary>The ask or the danger trigger wants a search; the next planner tick begins it.</summary>
		public bool StartWanted { get; private set; }

		/// <summary>The last full search found no cell. It stays set during a re-scan, so the answer stays NoLegalSite until a cell is found.</summary>
		public bool Exhausted { get; private set; }

		/// <summary>N3: the planner tick the current search ended (-1 = it has not ended, or none began). Read only to space the re-scans of an exhausted search.</summary>
		public int ScanEndedAt { get; private set; } = -1;

		/// <summary>The tick the fail clock runs from (-1 = not running).</summary>
		public int WaitSince { get; private set; } = -1;

		/// <summary>An Ordered plan is open (the MCV moves or deploys): the clock is paused, not reset.</summary>
		public bool InFlight { get; private set; }

		/// <summary>Abandoned receipts so far (M4: a DeployHere cell that turned illegal on the way ends as an idle MCV with this receipt).</summary>
		public int Abandoned { get; private set; }

		public CPos? FoundCell => Spiral?.Found;

		public bool Scanning => Spiral != null && !Spiral.Done;

		public McvSpiralStatus Status
		{
			get
			{
				if (Spiral?.Found != null)
					return McvSpiralStatus.Found;

				if (Exhausted)
					return McvSpiralStatus.Exhausted;

				return Spiral != null || StartWanted ? McvSpiralStatus.Running : McvSpiralStatus.Idle;
			}
		}

		/// <summary>
		/// The danger trigger or a failed site: a search is wanted unless one runs or has a cell. An exhausted search is wanted again (a re-scan), which the
		/// planner's tick begins only once <see cref="MayBegin"/> allows it (N3).
		/// </summary>
		public void Want()
		{
			if (Spiral == null || (Spiral.Done && !Spiral.Found.HasValue))
				StartWanted = true;
		}

		/// <summary>The planner's tick begins the wanted search from the MCV's cell.</summary>
		public void Begin(CPos origin, long total)
		{
			Spiral = new McvSpiralCursor(origin, total);
			StartWanted = false;
			ScanEndedAt = -1;
		}

		/// <summary>
		/// M2-d 3c (Fable 3b review N3): may the wanted search begin at <paramref name="now"/>? Always, unless the last full search found no cell: then only
		/// one full scan time (<see cref="McvLadderCA.RescanDue"/>, ceil(that search's cells / budget) planner ticks) after it ended. Until then the answer
		/// stays NoLegalSite (rung 3 is still judged on every ask) and the wish waits.
		/// </summary>
		public bool MayBegin(int now, int cellBudget) =>
			!Exhausted || Spiral == null || McvLadderCA.RescanDue(ScanEndedAt, Spiral.Total, cellBudget, now);

		/// <summary>After a step at planner tick <paramref name="now"/>: a finished search with no cell is the end of the ladder; one with a cell clears it. The end tick is kept (N3).</summary>
		public void AfterStep(int now)
		{
			if (Spiral != null && Spiral.Done)
			{
				Exhausted = !Spiral.Found.HasValue;
				if (ScanEndedAt < 0)
					ScanEndedAt = now;
			}
		}

		/// <summary>The found cell is no longer legal or safe at the ask (one cell judged, never a search): the next planner tick searches again.</summary>
		public void FoundStale()
		{
			Spiral = null;
			StartWanted = true;
		}

		/// <summary>Rung 1 or 2 answered: a search from an old position is void.</summary>
		public void Reset()
		{
			Spiral = null;
			StartWanted = false;
			Exhausted = false;
		}

		/// <summary>
		/// The ask, after rung 1 failed (field = rung 2 found a field, own = rung 3 applies). It never searches: a field resets the search, anything else
		/// wants one (it starts in the planner's tick) and the rung follows <see cref="McvLadderCA.Choose"/>.
		/// </summary>
		public McvLadderRung Ask(bool field, bool own)
		{
			if (field)
			{
				Reset();
				return McvLadderRung.FieldSite;
			}

			Want();
			return McvLadderCA.Choose(false, own, Status);
		}

		/// <summary>K3: true exactly once per MCV, the first time its search covered the whole map with no cell (the one-time row mcv_no_cell_anywhere).</summary>
		public bool TakeNoCellRow()
		{
			if (!Exhausted || noCellWritten)
				return false;

			noCellWritten = true;
			return true;
		}

		/// <summary>An armed ask: the fail clock starts unless it runs or a plan is open.</summary>
		public void Asked(int now)
		{
			if (!InFlight && WaitSince < 0)
				WaitSince = now;
		}

		/// <summary>
		/// A receipt from the manager. Ordered opens the plan (the clock pauses). Rejected and Abandoned close it as a failure: the clock keeps its start
		/// (M4: the time of a trip that ended idle counts). Revoked is the danger guard acting: a fresh start. True = Deployed or Lost: the caller drops the state.
		/// </summary>
		public bool Receipt(BotMcvPlanOutcome outcome, int now)
		{
			switch (outcome)
			{
				case BotMcvPlanOutcome.Ordered:
					InFlight = true;
					return false;
				case BotMcvPlanOutcome.Deployed:
				case BotMcvPlanOutcome.Lost:
					return true;
				case BotMcvPlanOutcome.Revoked:
					InFlight = false;
					WaitSince = now;
					return false;
				default:
					if (outcome == BotMcvPlanOutcome.Abandoned)
						Abandoned++;

					InFlight = false;
					if (WaitSince < 0)
						WaitSince = now;

					return false;
			}
		}

		/// <summary>The 600-tick fail check: true when no plan is open and the clock ran NoOrderTicks; the clock then restarts (one row per 600 stuck ticks).</summary>
		public bool NoOrderRowDue(int now, out int since)
		{
			since = WaitSince;
			if (InFlight || WaitSince < 0 || now - WaitSince < McvLadderCA.NoOrderTicks)
				return false;

			WaitSince = now;
			return true;
		}
	}
}
