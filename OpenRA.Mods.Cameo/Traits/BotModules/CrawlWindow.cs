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
	/// <summary>One field the rolling route may take: its index and the income it is worth (its value times its safety, in the planner's own units).</summary>
	public readonly struct CrawlWindowCandidate
	{
		public readonly int Index;
		public readonly double Income;

		public CrawlWindowCandidate(int index, double income)
		{
			Index = index;
			Income = income;
		}
	}

	/// <summary>The best order of the window: the field indices in the order they are crawled to, the score, the cumulative construction-route distance to each field and the income of each.</summary>
	public sealed class CrawlWindowPlan
	{
		public int[] Order { get; }

		public double Score { get; }

		public double[] CumulativeCells { get; }

		public double[] Incomes { get; }

		public double TotalCells => CumulativeCells.Length == 0 ? 0 : CumulativeCells[CumulativeCells.Length - 1];

		public CrawlWindowPlan(int[] order, double score, double[] cumulativeCells, double[] incomes)
		{
			Order = order;
			Score = score;
			CumulativeCells = cumulativeCells;
			Incomes = incomes;
		}
	}

	/// <summary>
	/// CRAWL-LEARN-01 L2b ROLLING ROUTE (USER addendum U1, 12-09): the planner holds the next THREE fields as one route and picks it as a whole, not field by field. The USER's words: "order the resource fields so that the
	/// total income and the income over time are best with the shortest overall distance between the crawls". The score of an order is the income secured over time per cell of crawl:
	/// <c>sum over the fields of income x exp(-rho x cells to reach it) / (1 + total cells of the window)</c>, where the cells are CONSTRUCTION-ROUTE distances (the L2 route search, around cliffs and water), never
	/// straight lines, and rho is the learned route discount. A slightly poorer field on the way to a rich one is taken first (it costs no extra distance and secures its income early); a detour that lengthens the whole
	/// route is not (the total in the divisor and the later discount both fall on it). With a window of three and up to six candidates every ordered triple is scored: at most 6 x 5 x 4 = 120 orders.
	/// Pure and world-free: the distance is a delegate (-1 = the frontier), so the tests can use a hand-made map.
	/// </summary>
	public static class CrawlWindow
	{
		/// <summary>The fields in the window.</summary>
		public const int WindowSize = 3;

		/// <summary>The most candidate fields the window is chosen from (the best by income): every ordered triple of them is scored, 6 x 5 x 4 = 120 orders.</summary>
		public const int MaxCandidates = 6;

		/// <summary>The most orders one search scores: the bound the tests pin.</summary>
		public const int MaxOrders = 120;

		/// <summary>The learned knob: the discount per cell of route, in per mille (15 = 1.5 per cent of a field's income lost for every cell crawled before its refinery can start).</summary>
		public const string DiscountKnob = "crawl.route_discount_permille";

		public const int MinDiscountPermille = 1;

		public const int MaxDiscountPermille = 100;

		public static int ClampDiscountPermille(int permille) => Math.Max(MinDiscountPermille, Math.Min(MaxDiscountPermille, permille));

		/// <summary>The score of one order. A leg that is unreachable, negative or not a number makes the order unscorable: negative infinity.</summary>
		public static double Score(IReadOnlyList<CrawlWindowCandidate> order, Func<int, int, double> cells, double discountPerCell, out double[] cumulative)
		{
			cumulative = new double[order.Count];
			var total = 0.0;
			var previous = -1;
			var income = 0.0;
			for (var k = 0; k < order.Count; k++)
			{
				var leg = cells(previous, order[k].Index);
				if (double.IsNaN(leg) || double.IsInfinity(leg) || leg < 0)
					return double.NegativeInfinity;

				total += leg;
				cumulative[k] = total;
				income += order[k].Income * Math.Exp(-discountPerCell * total);
				previous = order[k].Index;
			}

			return income / (1.0 + total);
		}

		/// <summary>
		/// The best order of at most <see cref="WindowSize"/> fields from the best <see cref="MaxCandidates"/> candidates by income (ties by index). Returns null when no order is scorable (nothing reachable). Deterministic:
		/// equal scores are decided by the shorter total, then the lower indices in order. <paramref name="evaluated"/> is the number of orders scored (at most <see cref="MaxOrders"/>).
		/// </summary>
		public static CrawlWindowPlan Best(IReadOnlyList<CrawlWindowCandidate> candidates, Func<int, int, double> cells, double discountPerCell, out int evaluated)
		{
			evaluated = 0;
			if (candidates == null || candidates.Count == 0)
				return null;

			var pool = new List<CrawlWindowCandidate>(candidates);
			pool.Sort((a, b) =>
			{
				var c = b.Income.CompareTo(a.Income);
				return c != 0 ? c : a.Index.CompareTo(b.Index);
			});

			if (pool.Count > MaxCandidates)
				pool.RemoveRange(MaxCandidates, pool.Count - MaxCandidates);

			var size = Math.Min(WindowSize, pool.Count);
			CrawlWindowPlan best = null;
			var order = new CrawlWindowCandidate[size];
			var used = new bool[pool.Count];
			var count = 0;

			void Walk(int depth)
			{
				if (depth == size)
				{
					count++;
					var score = Score(order, cells, discountPerCell, out var cumulative);
					if (double.IsNegativeInfinity(score))
						return;

					var indices = new int[size];
					var incomes = new double[size];
					for (var i = 0; i < size; i++)
					{
						indices[i] = order[i].Index;
						incomes[i] = order[i].Income;
					}

					var candidate = new CrawlWindowPlan(indices, score, cumulative, incomes);
					if (best == null || Better(candidate, best))
						best = candidate;

					return;
				}

				for (var i = 0; i < pool.Count; i++)
				{
					if (used[i])
						continue;

					used[i] = true;
					order[depth] = pool[i];
					Walk(depth + 1);
					used[i] = false;
				}
			}

			Walk(0);
			evaluated = count;
			return best;
		}

		static bool Better(CrawlWindowPlan a, CrawlWindowPlan b)
		{
			var c = a.Score.CompareTo(b.Score);
			if (c != 0)
				return c > 0;

			c = a.TotalCells.CompareTo(b.TotalCells);
			if (c != 0)
				return c < 0;

			for (var i = 0; i < a.Order.Length && i < b.Order.Length; i++)
			{
				c = a.Order[i].CompareTo(b.Order[i]);
				if (c != 0)
					return c < 0;
			}

			return false;
		}
	}

	/// <summary>The window the book chose: the plan, whether every leg of it is a measured route (settled) and the first leg that is still an estimate (the one to measure next).</summary>
	public sealed class CrawlWindowChoice
	{
		public CrawlWindowPlan Plan { get; }

		/// <summary>Every leg of the plan is a measured construction route: no other order can beat it.</summary>
		public bool Settled { get; }

		/// <summary>How many of the plan's legs are measured.</summary>
		public int ExactLegs { get; }

		/// <summary>The first leg of the plan (from the frontier = -1, or from a field) that is still an estimate; null when settled.</summary>
		public (int From, int To)? NextLeg { get; }

		public CrawlWindowChoice(CrawlWindowPlan plan, bool settled, int exactLegs, (int From, int To)? nextLeg)
		{
			Plan = plan;
			Settled = settled;
			ExactLegs = exactLegs;
			NextLeg = nextLeg;
		}
	}

	/// <summary>
	/// The measured construction-route legs of the rolling route and the choice of the window over them. A leg is the route cost in cells from the frontier (-1) to a field, or from one field to another (the same both ways: the
	/// terrain does not change). A leg that is not measured yet counts with an OPTIMISTIC estimate (never more than the route can cost), so the best order by the estimates is the best order there can be: the planner measures
	/// the first estimated leg of the best order, one search slice per plan, and when every leg of the best order is measured it IS the best order (every other order scores no more by its estimates than the best one does by
	/// its measures). A field that cannot be reached from the frontier is dropped from the window. Pure and world-free.
	/// </summary>
	public sealed class CrawlWindowBook
	{
		readonly Dictionary<(int, int), (double Cost, int Links)> legs = new();

		/// <summary>The measured legs held.</summary>
		public int Count => legs.Count;

		static (int, int) Key(int from, int to) => from >= 0 && to >= 0 && from > to ? (to, from) : (from, to);

		public bool TryGet(int from, int to, out double cost, out int links)
		{
			if (legs.TryGetValue(Key(from, to), out var known))
			{
				cost = known.Cost;
				links = known.Links;
				return true;
			}

			cost = double.PositiveInfinity;
			links = 0;
			return false;
		}

		/// <summary>Records a measured leg; an unreachable one has infinite cost.</summary>
		public void Set(int from, int to, double cost, int links) => legs[Key(from, to)] = (cost, links);

		/// <summary>Forgets the legs from the frontier: they were measured from a base that has grown since. The legs between fields stay (the terrain does not change).</summary>
		public void ForgetFrontier()
		{
			var stale = new List<(int, int)>();
			foreach (var key in legs.Keys)
				if (key.Item1 < 0)
					stale.Add(key);

			foreach (var key in stale)
				legs.Remove(key);
		}

		/// <summary>The best window of the candidates by the measured legs and, for the legs not measured, <paramref name="optimistic"/> estimates.</summary>
		public CrawlWindowChoice Plan(IReadOnlyList<CrawlWindowCandidate> candidates, Func<int, int, double> optimistic, double discountPerCell, out int evaluated)
		{
			var pool = new List<CrawlWindowCandidate>(candidates.Count);
			foreach (var candidate in candidates)
				if (!(legs.TryGetValue((-1, candidate.Index), out var fromFrontier) && double.IsPositiveInfinity(fromFrontier.Cost)))
					pool.Add(candidate);

			double Cells(int from, int to) => legs.TryGetValue(Key(from, to), out var known) ? known.Cost : optimistic(from, to);

			var plan = CrawlWindow.Best(pool, Cells, discountPerCell, out evaluated);
			if (plan == null)
				return new CrawlWindowChoice(null, false, 0, null);

			var previous = -1;
			var exact = 0;
			(int From, int To)? next = null;
			foreach (var index in plan.Order)
			{
				if (legs.ContainsKey(Key(previous, index)))
					exact++;
				else if (next == null)
					next = (previous, index);

				previous = index;
			}

			return new CrawlWindowChoice(plan, next == null, exact, next);
		}
	}

	/// <summary>
	/// One leg measured by the L2 route search, coarse lattice first and one fine search before the leg is called unreachable (the coarse lattice can miss a hop a link could take): the same two-stage rule as the committed
	/// goal's route. Each Step is ONE bounded slice (the node, terrain-test and lookup budgets of <see cref="CrawlRoute"/>); a refinement starts now and takes its first slice at the next Step. Pure and world-free: the search
	/// for a lattice spacing comes from the factory.
	/// </summary>
	public sealed class CrawlWindowLegSearch
	{
		readonly Func<int, CrawlRouteSearch> create;
		CrawlRouteSearch search;
		int stride = CrawlRoute.Stride;

		public CrawlWindowLegSearch(Func<int, CrawlRouteSearch> create)
		{
			this.create = create;
			search = create(stride);
		}

		/// <summary>The lattice spacing of the search now running.</summary>
		public int Stride => stride;

		/// <summary>
		/// One bounded slice: Searching = call again; Found = the cost and the links are valid; Unreachable = no path on either lattice. <paramref name="maxLookups"/> and <paramref name="maxTests"/> are what is left of the
		/// plan's lookup and terrain-test budgets (never more than <see cref="CrawlRoute.LookupsPerCall"/> and <see cref="CrawlRoute.TerrainTestsPerCall"/>): the planner starts a slice only with at least
		/// <see cref="CrawlRoute.MinSliceLookups"/> and <see cref="CrawlRoute.MinSliceTests"/> left, so the slice, the committed goal's search and the waypoint scan of one plan share those two budgets (Fable N2; Code
		/// Monkey on 7408cb4d5: the terrain-test budget is per plan, not per call).
		/// </summary>
		public CrawlRouteVerdict Step(int maxLookups = CrawlRoute.LookupsPerCall, int maxTests = CrawlRoute.TerrainTestsPerCall)
		{
			var verdict = search.Step(CrawlRoute.Budget(stride), Math.Min(CrawlRoute.TerrainTestsPerCall, maxTests), Math.Min(CrawlRoute.LookupsPerCall, maxLookups));

			// The work of THIS slice, read before a refinement replaces the search (a new search has done nothing yet): the coarse slice that ended in Unreachable is still work of this call.
			lastCallLookups = search.LastCallLookups;
			lastCallTests = search.LastCallTests;
			if (verdict == CrawlRouteVerdict.Unreachable && stride > CrawlRoute.FineStride)
			{
				stride = CrawlRoute.FineStride;
				search = create(stride);
				return CrawlRouteVerdict.Searching;
			}

			return verdict;
		}

		/// <summary>The route cost in cells of the found leg (infinity before it is found).</summary>
		public double Cost => search.RouteCost;

		/// <summary>The links of the found leg.</summary>
		public int Links => search.Links;

		int lastCallLookups;
		int lastCallTests;

		/// <summary>Neighbour lookups of the last slice (never more than the budget it was given but for one forced node).</summary>
		public int LastCallLookups => lastCallLookups;

		/// <summary>Terrain tests of the last slice (never more than the budget it was given but for one forced node).</summary>
		public int LastCallTests => lastCallTests;
	}
}
