#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>What the allocator decided for one target in one plan.</summary>
	public enum TargetPrioTargetState : byte
	{
		/// <summary>Not taken in this plan (no free eligible shooter was left for it).</summary>
		Open,

		/// <summary>A full kill set is on it, or its need was 0 already: nobody new goes there.</summary>
		Covered,

		/// <summary>Every free eligible shooter is on it and they do not reach the need: closed for this plan.</summary>
		Partial
	}

	/// <summary>Why a shooter has its target (the decision-log reason of 06 section 8).</summary>
	public enum TargetPrioAssignReason : byte
	{
		None,
		KillSet,
		Finisher,
		Partial,

		/// <summary>P0 part B: a shooter the plan left free, put on an uncovered target inside the longer secondary horizon (TargetPrioSecondary).</summary>
		Secondary
	}

	/// <summary>
	/// TARGET-PRIO stage 2, A1: the exact-kill group allocation (USER 2026-12-07; design TARGET_PRIO_06 section 4 with
	/// TARGET_PRIO_07 F1 and F2 and the tie order of TARGET_PRIO_06_RULINGS_01 R2).
	/// A target gets exactly the shooters whose volleys reach its need (times the learned margin), the rest go on to the
	/// next target: no spread, no overkill. Targets are taken in the order of strength over time to kill (v / t, Smith's
	/// rule, compared by cross-multiplication). Pure and deterministic: integer and tick arithmetic only, every tie ends at
	/// the lower actor id, no dictionary, no random draw, and no allocation after construction (06 test 51).
	/// The caller fills the input arrays (own state and the shown state of targets this player sees now), calls
	/// <see cref="Plan"/> and reads <see cref="Assigned"/>.
	/// </summary>
	public sealed class TargetPrioAllocator
	{
		/// <summary>06 section 7: at most 40 shooters per plan (a larger squad is planned in blocks) and the filter cap of 24 targets.</summary>
		public const int MaxShooters = 40;
		public const int MaxTargets = TargetPrioFilter.GroupCap;

		// ---- input: shooters (own state) ----
		public int ShooterCount;
		public readonly uint[] ShooterId = new uint[MaxShooters];

		/// <summary>Target actor id the shooter had in the previous plan (0 = none). Only a sort key (06 4.4).</summary>
		public readonly uint[] PreviousTargetId = new uint[MaxShooters];

		/// <summary>Ticks per volley of the shooter (its reload cycle), at least 1. Used for a partial set's damage per tick.</summary>
		public readonly int[] CycleTicks = new int[MaxShooters];

		// ---- input: targets (seen now) ----
		public int TargetCount;
		public readonly uint[] TargetId = new uint[MaxTargets];

		/// <summary>Health points still to deal (shown health minus what is already accounted for), floor 0.</summary>
		public readonly long[] Need = new long[MaxTargets];

		/// <summary>Strength v(j) (07 F1): squad-summed damage per tick x 1000 in the Combat and Defence groups, cost otherwise.</summary>
		public readonly long[] Strength = new long[MaxTargets];
		public readonly long[] Cost = new long[MaxTargets];
		public readonly long[] DistSq = new long[MaxTargets];

		// ---- input: pairs, index i * MaxTargets + j ----
		/// <summary>Volley damage of shooter i on target j for the next volley; 0 = cannot hit j.</summary>
		public readonly long[] Volley = new long[MaxShooters * MaxTargets];

		/// <summary>a(i, j): ticks until that volley lands (ready-in or move-in, plus flight). Above the horizon = not eligible.</summary>
		public readonly int[] Impact = new int[MaxShooters * MaxTargets];

		// ---- input: parameters ----
		/// <summary>tp.alloc_margin in per-mille (prior 1000, clamp 1000..1500).</summary>
		public int MarginPermille = 1000;

		/// <summary>I: the squad's measured visit interval in ticks, at least 1 (07).</summary>
		public int Interval = 1;

		/// <summary>H: tp.alloc_horizon_ticks (prior 40, clamp 10..150).</summary>
		public int Horizon = 40;

		// ---- output ----
		/// <summary>Target index per shooter, or -1 (the caller sends it to the next group or the attack-move, 06 4.5).</summary>
		public readonly int[] Assigned = new int[MaxShooters];
		public readonly TargetPrioAssignReason[] Reason = new TargetPrioAssignReason[MaxShooters];
		public readonly TargetPrioTargetState[] State = new TargetPrioTargetState[MaxTargets];

		/// <summary>Pairs read by the last plan (shooters x targets): the work unit of the per-tick quota (06 section 7).</summary>
		public int Pairs;

		/// <summary>Comparisons of the last plan's per-target sorts (Fable F1, 30b89f30): one insertion sort per target per plan, at most
		/// 24 x 40 x 39 / 2 = 18 720, inside the 23 040 steps of 06 section 7.</summary>
		public int SortSteps;

		/// <summary>TP-2 S1c (row tp_alloc_subset; the caller sets it each plan, default off): refine the chosen target's full kill set by a
		/// bounded exact subset search. Off = greedy + trim, as before.</summary>
		public bool SubsetSearch;
		public bool LethalFirst;

		/// <summary>S1c: at most 12 candidate shooters per refined set. <see cref="SubsetStepCap"/> is the prior of the step budget PER BOT PER TICK
		/// (Fable F1 ruling, R_TP2_S1C_B9C783CB_01): the caller keeps its own step counter, shared by every plan of the tick, and passes what is left.</summary>
		public const int SubsetPoolMax = 12;
		public const int SubsetStepCap = 4096;

		/// <summary>S1c input: the search steps this plan may still take (what is left of the bot's per-tick budget). 0 = no search: every chosen
		/// set stays the greedy incumbent and the plan is flagged <see cref="Approximate"/>.</summary>
		public int SubsetStepBudget = SubsetStepCap;

		/// <summary>S1c: search steps of the last plan, at most <see cref="SubsetStepBudget"/>; 0 with <see cref="SubsetSearch"/> off.</summary>
		public int SubsetSteps;

		/// <summary>S1c (Fable F2): the last plan's refined sets are not proven optimal, because the step budget cut a search or a pool was
		/// truncated to the 12 largest volleys (smaller exact fillers dropped). Always false with <see cref="SubsetSearch"/> off.</summary>
		public bool Approximate;

		// ---- work buffers ----
		readonly long[] goal = new long[MaxTargets];
		int[] setBuf = new int[MaxShooters];
		int[] bestBuf = new int[MaxShooters];
		readonly int[] trimOrder = new int[MaxShooters];
		readonly bool[] removed = new bool[MaxShooters];

		// Per target, the shooters with a volley inside the horizon in set order (06 4.1), sorted once per plan: the key (a, previous
		// target, volley, id) does not change inside a plan, so BuildSet walks this order and skips the assigned shooters.
		readonly int[] sorted = new int[MaxShooters * MaxTargets];
		readonly int[] sortedCount = new int[MaxTargets];

		// S1c search state (fixed size, no allocation in a plan).
		readonly int[] subPool = new int[MaxShooters];
		readonly long[] subSuffix = new long[MaxShooters + 1];
		readonly int[] subCur = new int[MaxShooters];
		readonly int[] subBest = new int[MaxShooters];
		int subPoolCount;
		int subTarget;
		long subGoal;
		long subBestOver;
		long subBestLatest;
		int subBestCount;
		bool subFound;

		public static int Pair(int shooter, int target) => shooter * MaxTargets + target;

		/// <summary>Resets the inputs for <paramref name="shooters"/> x <paramref name="targets"/>: no pair eligible, no previous target.</summary>
		public void Reset(int shooters, int targets)
		{
			if (shooters < 0 || shooters > MaxShooters)
				throw new ArgumentOutOfRangeException(nameof(shooters));

			if (targets < 0 || targets > MaxTargets)
				throw new ArgumentOutOfRangeException(nameof(targets));

			ShooterCount = shooters;
			TargetCount = targets;
			for (var i = 0; i < shooters; i++)
			{
				ShooterId[i] = 0;
				PreviousTargetId[i] = 0;
				CycleTicks[i] = 1;
				for (var j = 0; j < targets; j++)
				{
					Volley[Pair(i, j)] = 0;
					Impact[Pair(i, j)] = int.MaxValue;
				}
			}

			for (var j = 0; j < targets; j++)
			{
				TargetId[j] = 0;
				Need[j] = 0;
				Strength[j] = 0;
				Cost[j] = 0;
				DistSq[j] = 0;
			}
		}

		bool Eligible(int i, int j) => Assigned[i] < 0 && Volley[Pair(i, j)] > 0 && Impact[Pair(i, j)] <= Horizon;

		/// <summary>Runs one plan over the inputs (06 4.2). Returns the number of shooters that got a target.</summary>
		public int Plan()
		{
			var n = ShooterCount;
			var m = TargetCount;
			var interval = Math.Max(1, Interval);
			var margin = Math.Max(1, MarginPermille);
			Pairs = n * m;

			for (var i = 0; i < n; i++)
			{
				Assigned[i] = -1;
				Reason[i] = TargetPrioAssignReason.None;
			}

			for (var j = 0; j < m; j++)
			{
				var need = Math.Max(0, Need[j]);

				// goal = ceil(need x margin / 1000)
				goal[j] = need == 0 ? 0 : (need * margin + 999) / 1000;
				State[j] = goal[j] == 0 ? TargetPrioTargetState.Covered : TargetPrioTargetState.Open;
			}

			SortSteps = 0;
			SubsetSteps = 0;
			Approximate = false;
			for (var j = 0; j < m; j++)
			{
				var row = j * MaxShooters;
				var count = 0;
				for (var i = 0; i < n; i++)
				{
					if (Volley[Pair(i, j)] <= 0 || Impact[Pair(i, j)] > Horizon)
						continue;

					var pos = count++;
					while (pos > 0)
					{
						SortSteps++;
						if (!SortsBefore(i, sorted[row + pos - 1], j))
							break;

						sorted[row + pos] = sorted[row + pos - 1];
						pos--;
					}

					sorted[row + pos] = i;
				}

				sortedCount[j] = count;
			}

			var placed = 0;
			while (placed < n)
			{
				var best = -1;
				var bestCount = 0;
				var bestFull = false;
				var bestFinisher = false;
				long bestT = 0;

				for (var j = 0; j < m; j++)
				{
					if (State[j] != TargetPrioTargetState.Open)
						continue;

					var count = BuildSet(j, setBuf, interval, out var full, out var t, out var finisher);
					if (count == 0)
						continue;

					if (best < 0 || Better(j, t, full, best, bestT, bestFull))
					{
						best = j;
						bestCount = count;
						bestFull = full;
						bestFinisher = finisher;
						bestT = t;
						(setBuf, bestBuf) = (bestBuf, setBuf);
					}
				}

				if (best < 0)
					break;

				// S1c: only the chosen target's full set is refined (the greedy t picked the target; LethalFirst permits later in-horizon fillers).
				if (bestFull && SubsetSearch)
				{
					bestCount = Refine(best, bestBuf, bestCount);
					bestFinisher = bestCount == 1;
				}

				var reason = !bestFull ? TargetPrioAssignReason.Partial
					: bestFinisher ? TargetPrioAssignReason.Finisher
					: TargetPrioAssignReason.KillSet;

				for (var k = 0; k < bestCount; k++)
				{
					Assigned[bestBuf[k]] = best;
					Reason[bestBuf[k]] = reason;
				}

				placed += bestCount;
				State[best] = bestFull ? TargetPrioTargetState.Covered : TargetPrioTargetState.Partial;
			}

			// 06 4.5 step 1 (join a partial kill) cannot apply inside one plan: a partial set already holds every free shooter
			// eligible for it, and eligibility does not change within the plan. Steps 2 and 3 are the caller's.
			return placed;
		}

		/// <summary>
		/// 07 F1: v1 / t1 > v2 / t2, as v1 x t2 against v2 x t1. Ties (R2): cost, full before partial, smaller need, nearer, lower id.
		/// </summary>
		bool Better(int j, long t, bool full, int k, long tk, bool fullK)
		{
			if (LethalFirst && full != fullK)
				return full;

			var lhs = Strength[j] * tk;
			var rhs = Strength[k] * t;
			if (lhs != rhs)
				return lhs > rhs;

			if (Cost[j] != Cost[k])
				return Cost[j] > Cost[k];

			if (full != fullK)
				return full;

			if (Need[j] != Need[k])
				return Need[j] < Need[k];

			if (DistSq[j] != DistSq[k])
				return DistSq[j] < DistSq[k];

			return TargetId[j] < TargetId[k];
		}

		/// <summary>
		/// 06 4.1 with 07 F1 and F2. The kill set of target j over the free eligible shooters, written to <paramref name="buf"/>.
		/// Returns its size (0 = no eligible shooter). <paramref name="t"/> is t(j) >= 1.
		/// </summary>
		int BuildSet(int j, int[] buf, int interval, out bool full, out long t, out bool finisher)
		{
			full = false;
			finisher = false;
			t = 0;

			// Eligible free shooters in set order (a ascending, then on j in the previous plan, then volley descending, then id): the plan's
			// presorted order of j without the shooters already assigned.
			var count = 0;
			var row = j * MaxShooters;
			for (var k = 0; k < sortedCount[j]; k++)
			{
				var i = sorted[row + k];
				if (Assigned[i] < 0)
					buf[count++] = i;
			}

			if (count == 0)
				return 0;

			var need = goal[j];
			long sum = 0;
			var taken = 0;
			while (taken < count && sum < need)
				sum += Volley[Pair(buf[taken++], j)];

			if (sum < need)
			{
				// Partial: every eligible shooter. t = largest a + I + remaining need / the set's damage per tick, rounded up.
				long maxA = 0;
				long dptPermille = 0;
				for (var k = 0; k < count; k++)
				{
					var p = Pair(buf[k], j);
					maxA = Math.Max(maxA, Impact[p]);
					dptPermille += Volley[p] * 1000 / Math.Max(1, CycleTicks[buf[k]]);
				}

				var remaining = need - sum;
				var extra = dptPermille <= 0 ? remaining * 1000 : (remaining * 1000 + dptPermille - 1) / dptPermille;
				t = maxA + interval + extra;
				return count;
			}

			full = true;
			count = Trim(j, buf, taken, need, sum);

			if (count == 1)
			{
				// 07 F2: the smallest volley that still reaches the need and lands no later than a(s) + I.
				var s = buf[0];
				var limit = (long)Impact[Pair(s, j)] + interval;
				var swap = s;
				for (var i = 0; i < ShooterCount; i++)
				{
					if (!Eligible(i, j))
						continue;

					var p = Pair(i, j);
					if (Volley[p] < need || Impact[p] > limit)
						continue;

					var q = Pair(swap, j);
					// Ties: earlier a, then lower id; a full tie with s keeps s (the previous-plan key of 4.1, no flap).
					if (Volley[p] < Volley[q]
						|| (Volley[p] == Volley[q] && (Impact[p] < Impact[q] || (Impact[p] == Impact[q] && swap != s && ShooterId[i] < ShooterId[swap]))))
						swap = i;
				}

				// One shot kills: logged as a finisher (06 section 8).
				finisher = true;
				buf[0] = swap;
				t = (long)Impact[Pair(swap, j)] + interval;
				return 1;
			}

			long largest = 0;
			for (var k = 0; k < count; k++)
				largest = Math.Max(largest, Impact[Pair(buf[k], j)]);

			t = largest + interval;
			return count;
		}

		/// <summary>
		/// TP-2 S1c (CHATGPT_S9_TRIAGE_01 row 4; S10 row 16 checklist): the greedy + trim set is not overkill-optimal (need 100, volleys
		/// 90 / 60 / 40: greedy 150, best 100). The greedy set of <paramref name="buf"/> is the incumbent (a valid answer before any search). The pool is
		/// normally capped at 12 free eligible shooters landing by the incumbent's latest impact. LethalFirst searches all eligible shooters.
		/// A depth-first include/exclude search with a suffix-sum prune looks for a set that reaches the goal with a better key: less overkill,
		/// then an earlier latest a, then fewer shooters. A full tie keeps the incumbent unless LethalFirst compares sorted shooter ids.
		/// Stops when <see cref="SubsetStepBudget"/> is spent, keeping the best set found so far (flagged <see cref="Approximate"/>). Returns the set size written to buf.
		/// </summary>
		int Refine(int j, int[] buf, int count)
		{
			var need = goal[j];
			long sum = 0;
			long latest = 0;
			for (var k = 0; k < count; k++)
			{
				var p = Pair(buf[k], j);
				sum += Volley[p];
				latest = Math.Max(latest, Impact[p]);
			}

			subTarget = j;
			subGoal = need;
			subBestOver = sum - need;
			subBestLatest = latest;
			subBestCount = count;
			subFound = false;

			// The sorted row already excludes out-of-horizon and incompatible shots.
			var limit = LethalFirst ? MaxShooters : SubsetPoolMax;
			if (LethalFirst)
				Array.Copy(buf, subBest, count);
			subPoolCount = 0;
			var row = j * MaxShooters;
			for (var k = 0; k < sortedCount[j]; k++)
			{
				var i = sorted[row + k];
				if (Assigned[i] >= 0 || (!LethalFirst && Impact[Pair(i, j)] > latest))
					continue;

				// A full pool drops one candidate here (the new one or the old last): the pool is truncated.
				if (subPoolCount == limit)
					Approximate = true;

				var pos = subPoolCount < limit ? subPoolCount++ : limit;
				while (pos > 0 && PoolsBefore(i, subPool[pos - 1], j))
				{
					if (pos < limit)
						subPool[pos] = subPool[pos - 1];

					pos--;
				}

				if (pos < limit)
					subPool[pos] = i;
			}

			subSuffix[subPoolCount] = 0;
			for (var k = subPoolCount - 1; k >= 0; k--)
				subSuffix[k] = subSuffix[k + 1] + Volley[Pair(subPool[k], j)];

			Search(0, 0, 0, 0);
			if (!subFound)
				return count;

			for (var k = 0; k < subBestCount; k++)
				buf[k] = subBest[k];

			return subBestCount;
		}

		void Search(int k, int depth, long sum, long latest)
		{
			// Budget gone with a node still to visit: the search is cut (the best set so far, at worst the greedy one, stands).
			if (SubsetSteps >= SubsetStepBudget)
			{
				Approximate = true;
				return;
			}

			SubsetSteps++;
			if (sum >= subGoal)
			{
				Consider(depth, sum - subGoal, latest);
				return;
			}

			// Suffix prune: the rest of the pool cannot reach the goal. Overkill is at least 0, so with a zero-overkill best a later latest a never wins.
			if (k == subPoolCount || sum + subSuffix[k] < subGoal || (subBestOver == 0 && latest > subBestLatest))
				return;

			var p = Pair(subPool[k], subTarget);
			subCur[depth] = subPool[k];
			Search(k + 1, depth + 1, sum + Volley[p], Math.Max(latest, Impact[p]));
			Search(k + 1, depth, sum, latest);
		}

		void Consider(int size, long over, long latest)
		{
			if (over > subBestOver)
				return;

			if (over == subBestOver && (latest > subBestLatest || (latest == subBestLatest && (size > subBestCount || (size == subBestCount && (!LethalFirst || !EarlierIds(size)))))))
				return;

			subBestOver = over;
			subBestLatest = latest;
			subBestCount = size;
			subFound = true;
			for (var k = 0; k < size; k++)
				subBest[k] = subCur[k];
		}

		// Equal cardinality. The smallest id in the symmetric difference decides.
		bool EarlierIds(int size)
		{
			ulong different = 0;
			for (var i = 0; i < size; i++)
				different ^= (1UL << subCur[i]) ^ (1UL << subBest[i]);

			long first = long.MaxValue;
			long incumbent = long.MaxValue;
			for (var i = 0; i < size; i++)
			{
				if ((different & (1UL << subCur[i])) != 0)
					first = Math.Min(first, ShooterId[subCur[i]]);
				if ((different & (1UL << subBest[i])) != 0)
					incumbent = Math.Min(incumbent, ShooterId[subBest[i]]);
			}

			return first < incumbent;
		}

		/// <summary>S1c pool order: volley descending, then the earlier shot, then the lower id.</summary>
		bool PoolsBefore(int x, int y, int j)
		{
			var px = Pair(x, j);
			var py = Pair(y, j);
			if (Volley[px] != Volley[py])
				return Volley[px] > Volley[py];

			if (Impact[px] != Impact[py])
				return Impact[px] < Impact[py];

			return ShooterId[x] < ShooterId[y];
		}

		/// <summary>06 4.1 step 2: from the smallest volley up, drop a shooter while the rest still reaches the need. Keeps the order.</summary>
		int Trim(int j, int[] buf, int count, long need, long sum)
		{
			for (var k = 0; k < count; k++)
			{
				removed[k] = false;
				var pos = k;
				while (pos > 0 && TrimsBefore(buf[k], buf[trimOrder[pos - 1]], j))
				{
					trimOrder[pos] = trimOrder[pos - 1];
					pos--;
				}

				trimOrder[pos] = k;
			}

			for (var r = 0; r < count; r++)
			{
				var k = trimOrder[r];
				var v = Volley[Pair(buf[k], j)];
				if (sum - v >= need)
				{
					removed[k] = true;
					sum -= v;
				}
			}

			var kept = 0;
			for (var k = 0; k < count; k++)
				if (!removed[k])
					buf[kept++] = buf[k];

			return kept;
		}

		/// <summary>Trim order: smallest volley first; ties: the later shot first, then the higher id (keep the earlier, lower-id shooter).</summary>
		bool TrimsBefore(int x, int y, int j)
		{
			var px = Pair(x, j);
			var py = Pair(y, j);
			if (Volley[px] != Volley[py])
				return Volley[px] < Volley[py];

			if (Impact[px] != Impact[py])
				return Impact[px] > Impact[py];

			return ShooterId[x] > ShooterId[y];
		}

		/// <summary>Set order of 06 4.1: a ascending, then shooters already on j in the previous plan, then volley descending, then id.</summary>
		bool SortsBefore(int x, int y, int j)
		{
			var px = Pair(x, j);
			var py = Pair(y, j);
			if (Impact[px] != Impact[py])
				return Impact[px] < Impact[py];

			var onX = PreviousTargetId[x] != 0 && PreviousTargetId[x] == TargetId[j];
			var onY = PreviousTargetId[y] != 0 && PreviousTargetId[y] == TargetId[j];
			if (onX != onY)
				return onX;

			if (Volley[px] != Volley[py])
				return Volley[px] > Volley[py];

			return ShooterId[x] < ShooterId[y];
		}
	}
}
