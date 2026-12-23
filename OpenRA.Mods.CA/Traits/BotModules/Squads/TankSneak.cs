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
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// TANK-SNEAK-01 (USER 12-08; design pending/TANK_SNEAK_01_DESIGN.md): the pure rules of the one-time early tank harass, for the unit tests.
	/// The route is NOT a custom-cost search (PERF RULE): a ring of anchors around the map edge, the arc chosen by the observed exposure of its anchors,
	/// and engine-driven legs between the anchors. Nothing here reads the world; every input is a number or a cell the seat saw or the map publishes.
	/// </summary>
	public static class TankSneak
	{
		public readonly record struct Pt(int X, int Y);

		// At normal speed one minute is 1500 world ticks. Only the requested value grows.
		public static (int Minutes, int Wanted, int Capped, int Minimum) RaidGrowth(int tick, int budget, int minimum, int percent, long headroom)
		{
			var minutes = Math.Max(0, tick) / 1500;
			var factor = 100L + Math.Clamp(percent, 0, 50) * (long)minutes;
			var wanted = (int)Math.Min(int.MaxValue, Math.Max(0, budget) * factor / 100);
			var units = Math.Clamp(minimum, 3, 8);
			return (minutes, wanted, (int)Math.Clamp(headroom, 0L, (long)wanted), units);
		}

		public static int Scale(int raw, int peak) => peak <= 0 ? 0 : (int)(1000L * raw / peak);

		public static int RaidGrant(int budget, int minimum, int cost) =>
			(int)Math.Min(int.MaxValue, (long)Math.Max(minimum, Demand(0, budget, cost, 0)) * cost);

		public static int NextWait(int wait, int previous, int factor, bool loss, bool hit)
		{
			if (hit)
				return wait;

			var current = Math.Max(wait, previous);
			return loss ? Math.Min(9000, current * factor / 100) : current;
		}

		public static bool RaidReady(int count, long value, int minimum, int budget, int cost, int grant) =>
			count >= minimum && (value >= budget || value + cost > grant);

		public static bool LegSafe(int peak, int site, int threshold) => Math.Max(peak, site) <= threshold;

		/// <summary>Idle = not started, Forming = the package is being asked for and gathered at home, Travel = along the ring, Hunt = at the target zone, Done = spent for this game.</summary>
		public enum Stage { Idle, Forming, Travel, Hunt, Done }

		/// <summary>The package is complete: its present value reaches the learned budget prior (a prior, not a cap).</summary>
		public static bool BudgetReached(long presentValue, int budgetPrior) => budgetPrior > 0 && presentValue >= budgetPrior;

		/// <summary>
		/// How many more tanks to ask the unit builder for: the missing value over the price of the cheapest buildable tank, less those already requested
		/// (the PRESSURE-01 rule: requested units count against the ask, they are not present yet). 0 when complete or when no price is known.
		/// </summary>
		public static int Demand(long presentValue, int budgetPrior, int cheapestTank, int alreadyRequested)
		{
			if (budgetPrior <= 0 || cheapestTank <= 0 || presentValue >= budgetPrior)
				return 0;

			var missing = budgetPrior - presentValue;
			var units = (int)((missing + cheapestTank - 1) / cheapestTank);
			return Math.Max(0, units - Math.Max(0, alreadyRequested));
		}

		/// <summary>The earliest launch: the learned delay after the package became complete (readyTick = the tick it did; below 0 = not complete yet).</summary>
		public static bool LaunchDue(int now, int readyTick, int delayTicks) => readyTick >= 0 && now - readyTick >= Math.Max(0, delayTicks);

		/// <summary>
		/// Retreat when the squad lost too much of its own start value (ownLeft below abortRatioPct percent of ownStart) or when the armed enemy force the seat sees or remembers
		/// near it (the merged threat grid: its own shroud and its threat memory, never a hidden actor) exceeds enemySeenPct percent of what it has left. A value of 0 never aborts on its own.
		/// </summary>
		public static bool AbortDue(long ownLeft, long ownStart, int abortRatioPct, long enemySeenValue, int enemySeenPct)
		{
			if (ownStart <= 0)
				return false;

			if (ownLeft * 100 < ownStart * Math.Max(0, abortRatioPct))
				return true;

			return enemySeenValue > 0 && enemySeenValue * 100 > Math.Max(1, ownLeft) * Math.Max(1, enemySeenPct);
		}

		public static long StrengthAfterRelease(long ownStart, long releasedValue) => Math.Max(0, ownStart - releasedValue);

		public enum FinalLegAction { Wait, Arrived, Renew, Release }

		public static FinalLegAction DecideFinalLeg(long arrivalDistanceSquared, int arriveSquared, bool expired,
			long previousGroupDistanceSquared, long groupDistanceSquared, int renewals)
		{
			if (arrivalDistanceSquared <= arriveSquared)
				return FinalLegAction.Arrived;

			if (!expired)
				return FinalLegAction.Wait;

			return renewals < 2 && groupDistanceSquared < previousGroupDistanceSquared ? FinalLegAction.Renew : FinalLegAction.Release;
		}

		/// <summary>
		/// The anchors of a closed ring at <paramref name="inset"/> cells from the map edge, one every <paramref name="step"/> cells, clockwise from the
		/// top-left corner of the inset rectangle (map bounds are public map data). Fewer than 4 anchors are never returned for a usable map.
		/// </summary>
		public static List<Pt> Ring(int minX, int minY, int maxX, int maxY, int inset, int step)
		{
			var ring = new List<Pt>();
			var x0 = minX + Math.Max(0, inset);
			var y0 = minY + Math.Max(0, inset);
			var x1 = maxX - Math.Max(0, inset);
			var y1 = maxY - Math.Max(0, inset);
			if (x1 - x0 < 2 || y1 - y0 < 2)
				return ring;

			var s = Math.Max(2, step);
			for (var x = x0; x < x1; x += s)
				ring.Add(new Pt(x, y0));

			for (var y = y0; y < y1; y += s)
				ring.Add(new Pt(x1, y));

			for (var x = x1; x > x0; x -= s)
				ring.Add(new Pt(x, y1));

			for (var y = y1; y > y0; y -= s)
				ring.Add(new Pt(x0, y));

			return ring;
		}

		/// <summary>The index of the anchor nearest to a cell (Chebyshev, ties by the lower index); -1 for an empty ring.</summary>
		public static int Nearest(IReadOnlyList<Pt> ring, int x, int y)
		{
			var best = -1;
			var bestD = int.MaxValue;
			for (var i = 0; i < ring.Count; i++)
			{
				var d = Math.Max(Math.Abs(ring[i].X - x), Math.Abs(ring[i].Y - y));
				if (d < bestD)
				{
					bestD = d;
					best = i;
				}
			}

			return best;
		}

		/// <summary>
		/// The anchors from index <paramref name="from"/> to <paramref name="to"/> going one way round the ring, both ends included. A <c>forward</c> arc
		/// follows the ring order, the other goes backwards.
		/// </summary>
		public static List<Pt> Arc(IReadOnlyList<Pt> ring, int from, int to, bool forward)
		{
			var arc = new List<Pt>();
			var n = ring.Count;
			if (n == 0 || from < 0 || to < 0 || from >= n || to >= n)
				return arc;

			var i = from;
			arc.Add(ring[i]);
			while (i != to)
			{
				i = forward ? (i + 1) % n : (i - 1 + n) % n;
				arc.Add(ring[i]);
			}

			return arc;
		}

		/// <summary>
		/// The arc with the lower total exposure (exposure of an anchor: the threat the seat remembers or sees near it, always at least 0); a tie goes to the
		/// shorter arc, then to the forward one. Deterministic: the same observations give the same arc whatever the hidden enemy layout.
		/// </summary>
		public static List<Pt> ChooseArc(IReadOnlyList<Pt> ring, int from, int to, Func<Pt, int> exposure)
		{
			var forward = Arc(ring, from, to, true);
			var backward = Arc(ring, from, to, false);
			if (forward.Count == 0)
				return forward;

			long Sum(List<Pt> arc)
			{
				long sum = 0;
				foreach (var p in arc)
					sum += Math.Max(0, exposure(p));

				return sum;
			}

			var f = Sum(forward);
			var b = Sum(backward);
			if (f != b)
				return f < b ? forward : backward;

			return forward.Count <= backward.Count ? forward : backward;
		}

		/// <summary>The next target of the hunt: observed harvesters before refineries, then the nearest to the squad (Chebyshev), then the lower actor id.</summary>
		public static int PickTarget(IReadOnlyList<(uint Id, int X, int Y, bool Harvester)> sightings, int fromX, int fromY)
		{
			var best = -1;
			for (var i = 0; i < sightings.Count; i++)
			{
				if (best < 0 || Better(sightings[i], sightings[best], fromX, fromY))
					best = i;
			}

			return best;

			static bool Better((uint Id, int X, int Y, bool Harvester) a, (uint Id, int X, int Y, bool Harvester) b, int fx, int fy)
			{
				if (a.Harvester != b.Harvester)
					return a.Harvester;

				var da = Math.Max(Math.Abs(a.X - fx), Math.Abs(a.Y - fy));
				var db = Math.Max(Math.Abs(b.X - fx), Math.Abs(b.Y - fy));
				return da != db ? da < db : a.Id < b.Id;
			}
		}
	}
}
