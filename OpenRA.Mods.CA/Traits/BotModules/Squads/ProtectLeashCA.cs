#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// PROTECT-LEASH-01 (Orchestrator ruling 12-18 on PT1218; USER 12-18, binding: never take bad fights). The pure half of three rows; no world access, no RNG, no
	/// state, integer maths only (see PROTECT_LEASH_01_DESIGN_FRONTRUNNER_01.md and the Orchestrator's rulings on it).
	///  - protect_leash: a Protection squad never chases beyond a leash measured from its PROTECTED POINT (the damaged own asset that raised it), capped by the distance to
	///    the nearest own base building (crawl-aware; a threatened own field counts as one), the leash being a learned permille of the base's own spread (the core radius);
	///    a target that leaves it is dropped, not chased.
	///  - protect_verdict: outside the core, an engagement needs the squad to cover the estimated opposing force at a learned margin and to field a learned minimum of units.
	///  - protect_feed: a quiet squad keeps only what the known threat at home needs; the rest goes to the idle pool (the arbiter's feed).
	/// There is no fixed distance in this file: the core comes from the base's spread, and every factor is a learned permille with a prior and a safety clamp.
	/// </summary>
	public static class ProtectLeashCA
	{
		public const string LeashKnob = "prot.leash_milli";
		public const int LeashPrior = 1800, MinLeash = 1000, MaxLeash = 4000;

		public const string EngageKnob = "prot.engage_min_milli";
		public const int EngagePrior = 1200, MinEngage = 800, MaxEngage = 4000;

		public const string CommitKnob = "prot.min_commit_units";
		public const int CommitPrior = 3, MinCommit = 1, MaxCommit = 8;

		public const string KeepKnob = "prot.keep_milli";
		public const int KeepPrior = 1500, MinKeep = 1000, MaxKeep = 3000;

		/// <summary>
		/// The core radius in cells: the largest distance from the cluster's mean cell to any member of the home cluster (production, construction yards, refineries). A
		/// base of one building has a core of 0; the caller's leash then rests on its own floor (<see cref="LeashCells"/>). Integer maths: the mean cell is rounded
		/// down, the distance is the integer square root of the largest squared distance.
		/// </summary>
		public static int CoreCells(ReadOnlySpan<int> xs, ReadOnlySpan<int> ys)
		{
			var n = Math.Min(xs.Length, ys.Length);
			if (n == 0)
				return 0;

			long sx = 0, sy = 0;
			for (var i = 0; i < n; i++)
			{
				sx += xs[i];
				sy += ys[i];
			}

			var cx = sx / n;
			var cy = sy / n;
			long best = 0;
			for (var i = 0; i < n; i++)
			{
				var dx = xs[i] - cx;
				var dy = ys[i] - cy;
				best = Math.Max(best, dx * dx + dy * dy);
			}

			return (int)Exts.ISqrt(best);
		}

		/// <summary>The distance in cells from (x, y) to the nearest cluster member (integer square root of the smallest squared distance); -1 when the cluster is empty.</summary>
		public static int NearestCells(int x, int y, ReadOnlySpan<int> xs, ReadOnlySpan<int> ys)
		{
			var n = Math.Min(xs.Length, ys.Length);
			if (n == 0)
				return -1;

			long best = long.MaxValue;
			for (var i = 0; i < n; i++)
			{
				long dx = xs[i] - x;
				long dy = ys[i] - y;
				best = Math.Min(best, dx * dx + dy * dy);
			}

			return (int)Exts.ISqrt(best);
		}

		/// <summary>The index of the cluster member nearest to (x, y) (the first on a tie); -1 when the cluster is empty.</summary>
		public static int NearestIndex(int x, int y, ReadOnlySpan<int> xs, ReadOnlySpan<int> ys)
		{
			var n = Math.Min(xs.Length, ys.Length);
			var index = -1;
			var best = long.MaxValue;
			for (var i = 0; i < n; i++)
			{
				long dx = xs[i] - x;
				long dy = ys[i] - y;
				var d = dx * dx + dy * dy;
				if (d < best)
				{
					best = d;
					index = i;
				}
			}

			return index;
		}

		/// <summary>The distance in cells between two cells (integer square root of the squared distance).</summary>
		public static int DistanceCells(int ax, int ay, int bx, int by)
		{
			long dx = ax - bx;
			long dy = ay - by;
			return (int)Exts.ISqrt(dx * dx + dy * dy);
		}

		/// <summary>
		/// The leash in cells: the core radius times the learned leash permille (clamped to 1000-4000), never inside the core (core + 1) and never beyond <paramref name="mapCells"/>
		/// (the larger map side, a safety clamp). With a core of 0 the leash is 1 cell: a one-building base chases nothing past it, which is the safe side.
		/// </summary>
		public static int LeashCells(int coreCells, int leashMilli, int mapCells)
		{
			var core = Math.Max(0, coreCells);
			var scaled = (int)Math.Min(int.MaxValue, (long)core * Math.Clamp(leashMilli, MinLeash, MaxLeash) / 1000);
			return Math.Clamp(scaled, core + 1, Math.Max(core + 1, mapCells));
		}

		/// <summary>True when a point at <paramref name="homeCells"/> from the nearest home building lies beyond the leash. An unknown home (-1) is never beyond: no leash without a home.</summary>
		public static bool BeyondLeash(int homeCells, int leashCells) => homeCells >= 0 && homeCells > leashCells;

		/// <summary>The leash latch's input (Fable F1, review 71f42373): the target is beyond the leash, or the leader is beyond it with no target. A leader far from the protected point
		/// with a target inside the leash is not beyond: it is on its way to the fight (a squad drafted at home for a far field, the far end of a long crawl base).</summary>
		public static bool LeashInput(bool leaderBeyond, bool hasTarget, bool targetBeyond) => targetBeyond || (leaderBeyond && !hasTarget);

		/// <summary>The squad walks back only when its leader is beyond the leash and it has no target inside the leash to go to.</summary>
		public static bool LeashWalkBack(bool leaderBeyond, bool hasTarget, bool targetBeyond) => leaderBeyond && (!hasTarget || targetBeyond);

		/// <summary>The zone where a base under attack is always fought: no verdict applies inside the core (and an unknown home counts as inside).</summary>
		public static bool InsideCore(int homeCells, int coreCells) => homeCells < 0 || homeCells <= coreCells;

		/// <summary>Why an engagement is allowed or refused.</summary>
		public enum Verdict : byte
		{
			Core = 0,
			Engage = 1,
			RefuseWeak = 2,
			RefuseSmall = 3
		}

		/// <summary>
		/// The engage verdict. Inside the core: always <see cref="Verdict.Core"/> (fight). Outside it: fewer than the learned minimum of units is <see cref="Verdict.RefuseSmall"/>;
		/// then the squad's own value must cover the estimated opposing force: own x 1000 >= estimate x engageMilli / 1000 (the estimate is the fog-honest quote at the target:
		/// seen + remembered + unlocated share). An estimate of 0 (nothing known or seen that can fight) engages. Saturating products, so no input can wrap.
		/// </summary>
		public static Verdict Judge(int homeCells, int coreCells, long ownValue, int ownUnits, long enemyAt, int engageMilli, int minCommitUnits)
		{
			if (InsideCore(homeCells, coreCells))
				return Verdict.Core;

			if (ownUnits < Math.Clamp(minCommitUnits, MinCommit, MaxCommit))
				return Verdict.RefuseSmall;

			if (enemyAt <= 0)
				return Verdict.Engage;

			var need = SatMul(enemyAt, Math.Clamp(engageMilli, MinEngage, MaxEngage));
			var have = SatMul(Math.Max(0, ownValue), 1000);
			return have >= need ? Verdict.Engage : Verdict.RefuseWeak;
		}

		/// <summary>
		/// The number of units a quiet squad keeps (its values listed from the most valuable down): with a known threat at home, the smallest prefix whose value covers
		/// threat x keepMilli / 1000 (all of them when none does); with none known, the learned minimum commit. Never more than the list and never fewer than 0.
		/// </summary>
		public static int KeepCount(ReadOnlySpan<long> valuesDescending, long knownThreatAtHome, int keepMilli, int minCommitUnits)
		{
			var n = valuesDescending.Length;
			var floor = Math.Min(n, Math.Clamp(minCommitUnits, MinCommit, MaxCommit));
			if (knownThreatAtHome <= 0)
				return floor;

			var need = SatMul(knownThreatAtHome, Math.Clamp(keepMilli, MinKeep, MaxKeep)) / 1000;
			long sum = 0;
			for (var i = 0; i < n; i++)
			{
				sum += Math.Max(0, valuesDescending[i]);
				if (sum >= need)
					return Math.Max(floor, i + 1);
			}

			return n;
		}

		static long SatMul(long a, long b)
		{
			if (a <= 0 || b <= 0)
				return 0;

			return a > long.MaxValue / b ? long.MaxValue : a * b;
		}
	}
}
