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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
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
		/// Compute budget for rung 2: at most this many pathfinder routes per ask (the nearest fields by straight line, then the shortest path among
		/// them), the same count as the planned-site loop's attempts, so the ask costs what today's ask costs.
		/// </summary>
		public const int FieldRouteTries = 3;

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

		/// <summary>The danger trigger or a failed site: a search is wanted unless one runs or has a cell. An exhausted search is wanted again (a re-scan).</summary>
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
		}

		/// <summary>After a step: a finished search with no cell is the end of the ladder; one with a cell clears it.</summary>
		public void AfterStep()
		{
			if (Spiral != null && Spiral.Done)
				Exhausted = !Spiral.Found.HasValue;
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
