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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-LEARN-01 L2b ROLLING ROUTE (plan CRAWL_LEARN_01_PLAN_03 + USER addendum U1, 12-09: "order the resource fields so that the total income and the income over time are best with the shortest overall distance
	// between the crawls. Like the rolling next 3 resource fields base crawl."; ablation row crawl_window). The lookahead orders the next three fields by link hops; with the row on the order is the best WINDOW: every
	// ordered triple of the six best fields scored as income over time per cell of construction route (CrawlWindow), the distances being the L2 route search's costs (around cliffs and water), not straight lines.
	//
	// The head of the window is the field the crawl picks when no goal is committed (the L1 commit, its margin and the park/reservation checks are untouched). Only the HEAD is reserved against the MCV planner, by the
	// goal-commit's existing active-crawl reservation (ActiveCrawlField reads the committed goal, never the itinerary); fields 2 and 3 are not reserved: the MCV planner may take one, it then leaves the candidates
	// (CrawlLookaheadEligible) and the window is re-planned, which is not a crawl failure (Orchestrator ruling N4).
	//
	// Work per plan (PERF RULE): the window itself is at most 120 orders of three legs (no allocation per leg); the legs are measured one search slice at a time, in the part of the plan's 24000 lookups the committed goal's
	// search and waypoint scan left over (Fable N2), the first estimated leg of the best window first, so a leg is only ever measured when the best window needs it. The legs between fields are static and stay for the game;
	// the legs from the frontier are measured again when the committed goal changes (the base has moved).
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlWindow;
		bool CrawlWindowOn => Info.CrawlWindow && CrawlRouteOn && !ablateCrawlWindow.Off(player, AblationIds.CrawlWindow);

		readonly CrawlWindowBook crawlWindowBook = new();
		readonly Dictionary<int, CPos> crawlWindowCenters = new();
		CrawlWindowChoice crawlWindowChoice;
		int crawlWindowCommitSeen = -1;
		CrawlWindowLegSearch crawlWindowLeg;
		(int From, int To) crawlWindowLegKey;
		string crawlWindowLogKey;

		// The lookups and terrain tests the plan has spent so far (the committed goal's search slice, the waypoint scan, the leg slice): one budget of CrawlRoute.LookupsPerCall lookups and one of
		// CrawlRoute.TerrainTestsPerCall tests per plan.
		int crawlPlanLookupsTick = int.MinValue;
		int crawlPlanLookups;
		int crawlPlanTests;

		// The tick the window was last ordered in: the leg step of a plan measures only a leg of THAT plan's choice (a plan that did not reach the lookahead leaves the choice of an earlier plan behind).
		int crawlWindowChoiceTick = int.MinValue;

		const int CrawlWindowDiscountRefreshTicks = 250;
		int crawlWindowDiscountTick = int.MinValue;
		int crawlWindowDiscount;

		// The learned route discount (knob crawl.route_discount_permille, bounds 1..100, prior Info.CrawlRouteDiscountPermille): refreshed at most every 250 ticks, read through the learned-knob seam of the refinery knobs.
		int CrawlWindowDiscountLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (crawlWindowDiscountTick == int.MinValue || tick - crawlWindowDiscountTick >= CrawlWindowDiscountRefreshTicks || tick < crawlWindowDiscountTick)
				{
					crawlWindowDiscountTick = tick;
					crawlWindowDiscount = RefineryLearn.Resolve(RefineryKnobs, CrawlWindow.DiscountKnob, CrawlWindow.ClampDiscountPermille(Info.CrawlRouteDiscountPermille),
						CrawlWindow.MinDiscountPermille, CrawlWindow.MaxDiscountPermille);
				}

				return crawlWindowDiscount;
			}
		}

		void CrawlPlanSpent(int lookups, int tests = 0)
		{
			var tick = world.WorldTick;
			if (tick != crawlPlanLookupsTick)
			{
				crawlPlanLookupsTick = tick;
				crawlPlanLookups = 0;
				crawlPlanTests = 0;
			}

			crawlPlanLookups += lookups;
			crawlPlanTests += tests;
		}

		int CrawlPlanLookupsLeft() =>
			Math.Max(0, CrawlRoute.LookupsPerCall - (world.WorldTick == crawlPlanLookupsTick ? crawlPlanLookups : 0));

		int CrawlPlanTestsLeft() =>
			Math.Max(0, CrawlRoute.TerrainTestsPerCall - (world.WorldTick == crawlPlanLookupsTick ? crawlPlanTests : 0));

		/// <summary>
		/// The itinerary of the window: the best order of the eligible candidates by the rolling-route score, the head first. Without the row (or without a scorable window) the lookahead's own itinerary stands. The
		/// candidates are the ones the lookahead was given: every one passed CrawlLookaheadEligible (not parked, not reserved by an MCV or an ally claim, inside the start rules).
		/// </summary>
		FieldScore[] CrawlWindowOrder(FieldScore[] candidates, FieldScore[] itinerary)
		{
			if (!CrawlWindowOn || candidates.Length == 0)
			{
				crawlWindowChoice = null;
				crawlWindowLeg = null;
				return itinerary;
			}

			// The frontier moved when the committed goal changed (reached, released, switched or newly picked): what was measured from the old frontier is measured again.
			if (crawlWindowCommitSeen != crawlCommitIndex)
			{
				crawlWindowCommitSeen = crawlCommitIndex;
				crawlWindowBook.ForgetFrontier();
				if (crawlWindowLeg != null && crawlWindowLegKey.From < 0)
					crawlWindowLeg = null;
			}

			crawlWindowCenters.Clear();
			var window = new List<CrawlWindowCandidate>(candidates.Length);
			foreach (var field in candidates)
			{
				crawlWindowCenters[field.Index] = field.Center;
				window.Add(new CrawlWindowCandidate(field.Index, field.Value * field.Safety));
			}

			var choice = crawlWindowBook.Plan(window, (a, b) => CrawlWindowOptimisticCells(candidates, a, b), CrawlWindowDiscountLearned / 1000.0, out _);
			crawlWindowChoice = choice;
			crawlWindowChoiceTick = world.WorldTick;
			if (choice.Plan == null)
				return itinerary;

			var order = choice.Plan.Order;
			var ordered = new FieldScore[order.Length];
			for (var i = 0; i < order.Length; i++)
				foreach (var field in candidates)
					if (field.Index == order[i])
					{
						ordered[i] = field;
						break;
					}

			return ordered;
		}

		// The estimate of a leg that is not measured yet: the cells a straight link chain would need (the hops of the centre distance, less the first, times the link step) - never meant to be more than the route costs.
		// From the frontier (-1) the planner's own hop count of the field is used.
		double CrawlWindowOptimisticCells(FieldScore[] candidates, int a, int b)
		{
			var step = Math.Max(1, Info.LinkStepCells);
			CPos? ca = null;
			CPos? cb = null;
			foreach (var field in candidates)
			{
				if (a < 0 && field.Index == b)
					return Math.Max(0, field.Hops - 1) * step;

				if (field.Index == a)
					ca = field.Center;

				if (field.Index == b)
					cb = field.Center;
			}

			if (!ca.HasValue || !cb.HasValue)
				return 0;

			return Math.Max(0, Hops((ca.Value - cb.Value).Length, Info.ReachCells, Info.LinkStepCells) - 1) * step;
		}

		/// <summary>
		/// The last step of a plan: writes the decision row of the window, then measures the first estimated leg of the best window by ONE search slice in what is left of the plan's lookups (a plan whose committed goal
		/// search and waypoint scan used the budget measures nothing), and records the leg when it is found or unreachable.
		/// </summary>
		void StepCrawlWindowLeg(IReadOnlyList<CPos> buildingTiles, (ActorInfo Info, int Cost, int BuildTicks) link)
		{
			var choice = crawlWindowChoice;
			if (!CrawlWindowOn || choice?.Plan == null)
			{
				crawlWindowLeg = null;
				return;
			}

			// The choice of an earlier plan is not measured and not logged again: only a plan that ordered the window measures a leg of its choice (the running leg search is kept for the plan that does).
			if (crawlWindowChoiceTick != world.WorldTick)
				return;

			RecordCrawlWindow(choice, link);
			var next = choice.NextLeg;
			if (next == null)
			{
				crawlWindowLeg = null;
				return;
			}

			var left = CrawlPlanLookupsLeft();
			var testsLeft = CrawlPlanTestsLeft();
			if (left < CrawlRoute.MinSliceLookups || testsLeft < CrawlRoute.MinSliceTests)
				return;

			var bi = link.Info?.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null || buildingTiles == null || buildingTiles.Count == 0)
				return;

			var leg = next.Value;
			if (crawlWindowLeg == null || crawlWindowLegKey != leg)
			{
				crawlWindowLeg = StartCrawlWindowLeg(leg.From, leg.To, bi, buildingTiles);
				crawlWindowLegKey = leg;
				if (crawlWindowLeg == null)
				{
					// A field without a known centre or cells can never be measured: it counts as unreachable, so the window drops it.
					crawlWindowBook.Set(leg.From, leg.To, double.PositiveInfinity, 0);
					return;
				}
			}

#if CAMEO_DEV_LOGGING
			var begin = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var verdict = crawlWindowLeg.Step(left, testsLeft);
			CrawlPlanSpent(crawlWindowLeg.LastCallLookups, crawlWindowLeg.LastCallTests);
#if CAMEO_DEV_LOGGING
			LogCrawlRouteWork("leg", leg.To, begin, crawlWindowLeg.LastCallLookups);
#endif
			if (verdict == CrawlRouteVerdict.Found)
			{
				crawlWindowBook.Set(leg.From, leg.To, crawlWindowLeg.Cost, crawlWindowLeg.Links);
				crawlWindowLeg = null;
			}
			else if (verdict == CrawlRouteVerdict.Unreachable)
			{
				crawlWindowBook.Set(leg.From, leg.To, double.PositiveInfinity, 0);
				crawlWindowLeg = null;
			}
		}

		// The search of one leg: from the frontier (the own cells nearest the field) or from the field before it (the cells of that field nearest the next) to the goal region of the field after it, coarse then fine, as the committed
		// goal's route. The goal region is built by the same rule as the committed goal's (CrawlRoute.GoalRegion).
		CrawlWindowLegSearch StartCrawlWindowLeg(int from, int to, BuildingInfo bi, IReadOnlyList<CPos> buildingTiles)
		{
			if (!crawlWindowCenters.TryGetValue(to, out var toCenter))
				return null;

			var toField = CrawlWindowFieldAt(toCenter);
			if (toField == null)
				return null;

			IReadOnlyList<CPos> starts;
			if (from < 0)
				starts = CrawlRoute.NearestCells(buildingTiles, toCenter, CrawlRoute.MaxStartCells);
			else
			{
				if (!crawlWindowCenters.TryGetValue(from, out var fromCenter))
					return null;

				var fromField = CrawlWindowFieldAt(fromCenter);
				if (fromField == null)
					return null;

				starts = CrawlRoute.NearestCells(fromField.Cells, toCenter, CrawlRoute.MaxStartCells);
			}

			var inGoal = CrawlRoute.GoalRegion(toField.Cells, toCenter, Info.ReachCells, out var radius);
			return new CrawlWindowLegSearch(stride => new CrawlRouteSearch(stride, Info.LinkStepCells, Info.ReachCells, toCenter, radius, starts,
				cell => CrawlRouteCellBuildable(cell, bi), inGoal));
		}

		// The field whose centre is nearest the given one: a linear scan, no sort.
		RefineryField CrawlWindowFieldAt(CPos center)
		{
			RefineryField found = null;
			var best = int.MaxValue;
			if (fields != null)
				foreach (var f in fields)
				{
					var d = (f.Center - center).LengthSquared;
					if (d < best)
					{
						best = d;
						found = f;
					}
				}

			return found;
		}

		// One row when the window, or how much of it is measured, changes (not one per replan). Observation only (U4): the three fields in order with their value, the construction-route cells to reach each and an ETA
		// (route cells per link x the link's build ticks), and the link type. Whole numbers only; the decision log must be enabled.
		void RecordCrawlWindow(CrawlWindowChoice choice, (ActorInfo Info, int Cost, int BuildTicks) link)
		{
			if (!CrawlDecisionLogOn)
				return;

			var plan = choice.Plan;
			var key = string.Join(",", plan.Order) + "|" + choice.ExactLegs + "|" + (int)Math.Round(plan.TotalCells);
			if (key == crawlWindowLogKey)
				return;

			crawlWindowLogKey = key;
			var perLink = Math.Max(1, Info.LinkStepCells) + CrawlRouteSearch.LinkPenaltyCells;
			int Field(int i) => i < plan.Order.Length ? plan.Order[i] : -1;
			int Value(int i) => i < plan.Order.Length ? (int)Math.Round(plan.Incomes[i]) : -1;
			int Cells(int i) => i < plan.Order.Length ? (int)Math.Round(plan.CumulativeCells[i]) : -1;
			int Eta(int i) => i < plan.Order.Length ? (int)(plan.CumulativeCells[i] / perLink * link.BuildTicks) : -1;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_window")
				.Str("reason", choice.Settled ? "settled" : "estimating")
				.Int("f1", Field(0)).Int("f2", Field(1)).Int("f3", Field(2))
				.Int("value1", Value(0)).Int("value2", Value(1)).Int("value3", Value(2))
				.Int("cells1", Cells(0)).Int("cells2", Cells(1)).Int("cells3", Cells(2))
				.Int("eta1", Eta(0)).Int("eta2", Eta(1)).Int("eta3", Eta(2))
				.Str("link", link.Info?.Name ?? string.Empty)
				.Int("exact_legs", choice.ExactLegs)
				.Int("score_milli", (int)Math.Round(plan.Score * 1000))
				.Int("discount_permille", CrawlWindowDiscountLearned));
		}
	}
}
