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
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-LEARN-01 L2b ROLLING ROUTE (plan CRAWL_LEARN_01_PLAN_03 + USER addendum U1, 12-09; ablation row crawl_window): "order the resource fields so that the total income and the income over time are best with the
	// shortest overall distance between the crawls. Like the rolling next 3 resource fields base crawl." These tests pin the pure window (CrawlWindow: the score, the best of at most 120 orders), the book of measured legs
	// with its optimistic estimates (CrawlWindowBook), the leg search over a hand-made map with a cliff (CrawlWindowLegSearch, the read-only RouteCost and Links), the planner wiring (head only, the MCV planner may take
	// field 2 or 3, one lookup budget per plan) and the registry rows.
	[TestFixture]
	public sealed class CrawlLearn01L2bTest
	{
		const int Step = 4;
		const int Reach = 6;
		const double Rho = 0.015;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Window() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlWindow.cs");

		static string RouteRows() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRoute.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		// Distances on a line: the frontier is at 0, a field is where its index says; the same both ways.
		static Func<int, int, double> OnALine(Dictionary<int, double> positions) =>
			(a, b) => Math.Abs(positions[b] - (a < 0 ? 0 : positions[a]));

		// The best order of every ordered triple (or pair or single) of the candidates, the plain way, for the comparison.
		static double BruteForceBest(IReadOnlyList<CrawlWindowCandidate> candidates, Func<int, int, double> cells, double rho, out int[] order)
		{
			var size = Math.Min(CrawlWindow.WindowSize, candidates.Count);
			var best = double.NegativeInfinity;
			int[] bestOrder = null;
			var chosen = new CrawlWindowCandidate[size];
			var used = new bool[candidates.Count];

			void Walk(int depth)
			{
				if (depth == size)
				{
					var score = CrawlWindow.Score(chosen, cells, rho, out _);
					if (score > best)
					{
						best = score;
						bestOrder = chosen.Select(c => c.Index).ToArray();
					}

					return;
				}

				for (var i = 0; i < candidates.Count; i++)
				{
					if (used[i])
						continue;

					used[i] = true;
					chosen[depth] = candidates[i];
					Walk(depth + 1);
					used[i] = false;
				}
			}

			Walk(0);
			order = bestOrder;
			return best;
		}

		// A map of 64 x 64 cells, buildable everywhere but outside it and inside the wall rectangles (inclusive corners): a cliff, a river.
		static Func<CPos, bool> Terrain(params (int X0, int Y0, int X1, int Y1)[] walls) =>
			c => c.X >= 0 && c.Y >= 0 && c.X < 64 && c.Y < 64 && !walls.Any(w => c.X >= w.X0 && c.X <= w.X1 && c.Y >= w.Y0 && c.Y <= w.Y1);

		static CrawlWindowLegSearch Leg(Func<CPos, bool> terrain, CPos start, CPos goal) =>
			new(stride => new CrawlRouteSearch(stride, Step, Reach, goal, Reach, new[] { start }, terrain));

		static CrawlRouteVerdict Run(CrawlWindowLegSearch leg, int maxCalls = 600)
		{
			var verdict = CrawlRouteVerdict.Searching;
			for (var i = 0; i < maxCalls && verdict == CrawlRouteVerdict.Searching; i++)
				verdict = leg.Step();

			return verdict;
		}

		// ---- 1. The score ----

		[Test]
		public void TheScoreIsTheIncomeSecuredOverTimePerCellOfRoute()
		{
			var order = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 20) };
			double Cells(int from, int to) => from < 0 ? 10 : 5;

			var plain = CrawlWindow.Score(order, Cells, 0.0, out var cumulative);
			Assert.That(cumulative, Is.EqualTo(new[] { 10.0, 15.0 }), "field 2 is reached after the cells to field 1 and the cells between them");
			Assert.That(plain, Is.EqualTo((10 + 20) / (1.0 + 15)).Within(1e-9), "no discount: all the income over one plus the total cells");

			var discounted = CrawlWindow.Score(order, Cells, 0.02, out _);
			Assert.That(discounted, Is.EqualTo((10 * Math.Exp(-0.2) + 20 * Math.Exp(-0.3)) / 16.0).Within(1e-9), "each field's income falls with the cells crawled before it");
		}

		[Test]
		public void AnUnreachableNegativeOrNotANumberLegMakesTheOrderUnscorable()
		{
			var order = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 20) };
			foreach (var bad in new[] { double.PositiveInfinity, double.NaN, -1.0 })
			{
				var score = CrawlWindow.Score(order, (from, to) => to == 2 ? bad : 5, Rho, out _);
				Assert.That(double.IsNegativeInfinity(score), Is.True, "a leg of " + bad);
			}

			var none = CrawlWindow.Best(order, (from, to) => double.PositiveInfinity, Rho, out var evaluated);
			Assert.That(none, Is.Null, "nothing reachable: no window");
			Assert.That(evaluated, Is.EqualTo(2), "both orders were looked at");
		}

		// ---- 2. The best window ----

		[Test]
		public void ASlightlyPoorerFieldOnTheWayIsTakenBeforeTheRichOneBeyondIt()
		{
			// Field 1 at 10 cells (income 10) lies on the way to field 2 at 14 cells (income 12). The richer field first would cost 14 + 4 cells; the poorer first costs 10 + 4 and secures its income earlier.
			var positions = new Dictionary<int, double> { [1] = 10, [2] = 14 };
			var candidates = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 12) };

			var plan = CrawlWindow.Best(candidates, OnALine(positions), Rho, out _);
			Assert.That(plan.Order, Is.EqualTo(new[] { 1, 2 }), "the greedy pick by income (field 2 first) is not the best route");
			Assert.That(plan.CumulativeCells, Is.EqualTo(new[] { 10.0, 14.0 }));
			Assert.That(plan.Incomes, Is.EqualTo(new[] { 10.0, 12.0 }));
		}

		[Test]
		public void ADetourThatLengthensTheWholeRouteIsNotTakenAndTheBestWindowIsTheBruteForceBest()
		{
			// 1 at 10, 4 at 12, 2 at 14 are on one line out of the base; the rich field 3 is 120 cells away: its income (30) is mostly lost to the discount and to the 120 cells of the window.
			var positions = new Dictionary<int, double> { [1] = 10, [2] = 14, [3] = 120, [4] = 12 };
			var candidates = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 8), new CrawlWindowCandidate(3, 30), new CrawlWindowCandidate(4, 5) };
			var cells = OnALine(positions);

			var plan = CrawlWindow.Best(candidates, cells, Rho, out var evaluated);
			Assert.That(plan.Order, Is.EqualTo(new[] { 1, 4, 2 }), "outward along the line, the far rich field left out");
			Assert.That(evaluated, Is.EqualTo(24), "4 x 3 x 2 orders of three");

			var bruteScore = BruteForceBest(candidates, cells, Rho, out var bruteOrder);
			Assert.That(plan.Score, Is.EqualTo(bruteScore).Within(1e-12));
			Assert.That(plan.Order, Is.EqualTo(bruteOrder));
		}

		[Test]
		public void AtMostOneHundredAndTwentyOrdersAreScoredFromTheSixBestFieldsByIncome()
		{
			Assert.That(CrawlWindow.WindowSize, Is.EqualTo(3));
			Assert.That(CrawlWindow.MaxCandidates, Is.EqualTo(6));
			Assert.That(CrawlWindow.MaxOrders, Is.EqualTo(120));
			Assert.That(CrawlWindow.MaxCandidates * (CrawlWindow.MaxCandidates - 1) * (CrawlWindow.MaxCandidates - 2), Is.EqualTo(CrawlWindow.MaxOrders));

			// Eight fields with incomes 1..8, all 7 cells apart: only the six richest (3..8) are in the pool, 6 x 5 x 4 = 120 orders.
			var eight = Enumerable.Range(1, 8).Select(i => new CrawlWindowCandidate(i, i)).ToArray();
			var plan = CrawlWindow.Best(eight, (from, to) => 7, Rho, out var evaluated);
			Assert.That(evaluated, Is.EqualTo(120));
			Assert.That(plan.Order.All(i => i >= 3), Is.True, "the two poorest fields are not in the pool");

			foreach (var (count, orders) in new[] { (6, 120), (5, 60), (3, 6), (2, 2), (1, 1) })
			{
				CrawlWindow.Best(eight.Take(count).ToArray(), (from, to) => 7, Rho, out var n);
				Assert.That(n, Is.EqualTo(orders), count + " fields");
			}

			Assert.That(CrawlWindow.Best(Array.Empty<CrawlWindowCandidate>(), (from, to) => 7, Rho, out var zero), Is.Null);
			Assert.That(zero, Is.EqualTo(0));
		}

		[Test]
		public void EqualScoresAreDecidedByTheLowerIndicesWhateverTheOrderOfTheInput()
		{
			var a = new CrawlWindowCandidate(7, 5);
			var b = new CrawlWindowCandidate(3, 5);
			var c = new CrawlWindowCandidate(9, 5);
			foreach (var input in new[] { new[] { a, b, c }, new[] { c, b, a }, new[] { b, c, a } })
			{
				var plan = CrawlWindow.Best(input, (from, to) => 4, Rho, out _);
				Assert.That(plan.Order, Is.EqualTo(new[] { 3, 7, 9 }), "identical fields: the lowest index first");
			}
		}

		[Test]
		public void AFieldNoLegCanReachIsInNoWindow()
		{
			var candidates = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 99), new CrawlWindowCandidate(3, 8), new CrawlWindowCandidate(4, 6) };
			var plan = CrawlWindow.Best(candidates, (from, to) => from == 2 || to == 2 ? double.PositiveInfinity : 5, Rho, out var evaluated);

			Assert.That(evaluated, Is.EqualTo(24), "every order of the pool is looked at");
			Assert.That(plan.Order, Does.Not.Contain(2), "the richest field cannot be reached: it is not in the window");
			Assert.That(plan.Order.OrderBy(i => i), Is.EqualTo(new[] { 1, 3, 4 }));
		}

		// ---- 3. The book of measured legs ----

		[Test]
		public void AMeasuredLegIsTheSameBothWaysBetweenFieldsAndTheLegsFromTheFrontierAreForgottenWhenTheBaseMoves()
		{
			var book = new CrawlWindowBook();
			book.Set(2, 5, 40, 7);
			Assert.That(book.TryGet(5, 2, out var cost, out var links), Is.True, "between fields the leg is the same both ways");
			Assert.That((cost, links), Is.EqualTo((40.0, 7)));
			Assert.That(book.TryGet(-1, 2, out _, out _), Is.False);

			book.Set(-1, 2, 12, 3);
			Assert.That(book.TryGet(-1, 2, out cost, out links), Is.True);
			Assert.That((cost, links), Is.EqualTo((12.0, 3)));

			book.ForgetFrontier();
			Assert.That(book.TryGet(-1, 2, out _, out _), Is.False, "measured from the old frontier");
			Assert.That(book.TryGet(2, 5, out _, out _), Is.True, "the terrain between two fields did not change");
			Assert.That(book.Count, Is.EqualTo(1));
		}

		[Test]
		public void TheFirstEstimatedLegOfTheBestWindowIsTheNextToMeasureUntilTheWindowIsSettled()
		{
			var candidates = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 10), new CrawlWindowCandidate(3, 10) };
			Func<int, int, double> optimistic = (from, to) => from < 0 ? 10 * to : 5;
			var book = new CrawlWindowBook();

			var choice = book.Plan(candidates, optimistic, Rho, out _);
			Assert.That(choice.Settled, Is.False);
			Assert.That(choice.ExactLegs, Is.EqualTo(0));
			Assert.That(choice.NextLeg, Is.EqualTo((-1, choice.Plan.Order[0])), "the leg from the frontier to the head");

			var measured = 0;
			while (!choice.Settled && measured < 20)
			{
				var leg = choice.NextLeg.Value;
				book.Set(leg.From, leg.To, 12, 3);
				measured++;
				choice = book.Plan(candidates, optimistic, Rho, out _);
			}

			Assert.That(choice.Settled, Is.True);
			Assert.That(choice.ExactLegs, Is.EqualTo(choice.Plan.Order.Length));
			Assert.That(choice.NextLeg, Is.Null);
			Assert.That(measured, Is.LessThanOrEqualTo(6), "three fields have 3 legs from the frontier and 3 between them: each is measured at most once");
		}

		[Test]
		public void AFieldThatCannotBeReachedFromTheFrontierLeavesTheWindowForGood()
		{
			var candidates = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 99), new CrawlWindowCandidate(3, 8), new CrawlWindowCandidate(4, 6) };
			var book = new CrawlWindowBook();
			book.Set(-1, 2, double.PositiveInfinity, 0);

			var choice = book.Plan(candidates, (from, to) => 5, Rho, out var evaluated);
			Assert.That(evaluated, Is.EqualTo(6), "the pool is the three reachable fields: 3 x 2 x 1 orders");
			Assert.That(choice.Plan.Order, Does.Not.Contain(2));
		}

		[Test]
		public void MeasuringTheLegsOfTheBestWindowOneAtATimeEndsOnTheBestWindowByTheMeasuredCosts()
		{
			// Random fields on a plane. The estimate of a leg is the straight distance (never more than the route), the measure is the straight distance times a detour factor of 1 to 3 (a cliff, a river). The refinement
			// must end settled on exactly the best window by the measured costs of all of them.
			var random = new Random(20261209);
			for (var trial = 0; trial < 40; trial++)
			{
				var points = Enumerable.Range(0, 6).Select(_ => (X: random.NextDouble() * 100, Y: random.NextDouble() * 100)).ToArray();
				var factor = new double[6, 6];
				for (var i = 0; i < 6; i++)
					for (var j = i; j < 6; j++)
						factor[i, j] = factor[j, i] = 1 + 2 * random.NextDouble();

				double Straight(int a, int b)
				{
					var p = a < 0 ? (X: 0.0, Y: 0.0) : points[a - 1];
					var q = points[b - 1];
					return Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));
				}

				double Measured(int a, int b) => Straight(a, b) * (a < 0 ? 1.5 : factor[a - 1, b - 1]);

				var candidates = Enumerable.Range(1, 5).Select(i => new CrawlWindowCandidate(i, 5 + random.Next(0, 26))).ToArray();
				var book = new CrawlWindowBook();
				var choice = book.Plan(candidates, Straight, Rho, out _);
				var steps = 0;
				while (!choice.Settled && steps < 60)
				{
					var leg = choice.NextLeg.Value;
					book.Set(leg.From, leg.To, Measured(leg.From, leg.To), 1);
					steps++;
					choice = book.Plan(candidates, Straight, Rho, out _);
				}

				Assert.That(choice.Settled, Is.True, "trial " + trial);
				var bruteScore = BruteForceBest(candidates, Measured, Rho, out _);
				Assert.That(choice.Plan.Score, Is.EqualTo(bruteScore).Within(1e-9), "trial " + trial + ": the settled window is the best of all 60 orders by the measured costs");
				Assert.That(book.Count, Is.LessThanOrEqualTo(5 + 10), "never more legs than exist");
			}
		}

		[Test]
		public void AFieldTheMcvPlannerTakesLeavesTheCandidatesAndTheWindowIsReplanned()
		{
			// The window holds fields 1, 2, 3. The MCV planner takes field 2 (it is not reserved: only the head is), so it is no longer a candidate (CrawlLookaheadEligible) and the next plan has a different window.
			var positions = new Dictionary<int, double> { [1] = 10, [2] = 14, [3] = 18 };
			var all = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 12), new CrawlWindowCandidate(3, 11) };
			var book = new CrawlWindowBook();

			var before = book.Plan(all, OnALine(positions), Rho, out _);
			Assert.That(before.Plan.Order, Is.EqualTo(new[] { 1, 2, 3 }));

			var after = book.Plan(all.Where(c => c.Index != 2).ToArray(), OnALine(positions), Rho, out _);
			Assert.That(after.Plan.Order, Is.EqualTo(new[] { 1, 3 }), "the window of the fields that are left, the head unchanged");

			// And when the MCV planner takes the HEAD's neighbour but the head is the committed goal, the head stays: that is the active-crawl reservation of the commit (pinned below).
			Assert.That(after.Plan.Order[0], Is.EqualTo(before.Plan.Order[0]));
		}

		// ---- 4. The leg search over a map with a cliff ----

		[Test]
		public void AStraightLegCostsItsDistanceAndTheReadOnlyRouteCostAndLinksAreSetOnlyWhenFound()
		{
			var search = new CrawlRouteSearch(CrawlRoute.Stride, Step, Reach, new CPos(40, 20), Reach, new[] { new CPos(10, 20) }, Terrain());
			Assert.That(double.IsPositiveInfinity(search.RouteCost), Is.True, "no cost before a path is found");
			Assert.That(search.Links, Is.EqualTo(0));

			var leg = Leg(Terrain(), new CPos(10, 20), new CPos(40, 20));
			Assert.That(Run(leg), Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(leg.Links, Is.GreaterThan(0));
			Assert.That(leg.Cost, Is.GreaterThanOrEqualTo(24 + leg.Links), "30 cells to the goal less the 6 of its region, plus one cell per link");
			Assert.That(leg.Cost, Is.LessThan(60), "an open map: close to the straight distance of 30 cells");
		}

		[Test]
		public void ACliffMakesTheLegCostMoreThanTheStraightDistanceSoTheNearerFieldCanBeTheLaterOne()
		{
			var open = Leg(Terrain(), new CPos(10, 20), new CPos(40, 20));
			Assert.That(Run(open), Is.EqualTo(CrawlRouteVerdict.Found));

			// A cliff band 9 cells wide from the top edge down to y = 45: no link can hop it (a hop is at most 4 cells), the route goes round its foot.
			var cliff = Terrain((24, 0, 32, 45));
			var around = Leg(cliff, new CPos(10, 20), new CPos(40, 20));
			Assert.That(Run(around), Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(around.Cost, Is.GreaterThan(open.Cost + 30), "round the foot of the cliff and back: far more than the straight 30 cells");

			// The window therefore takes the field beyond the open ground first: A is behind the cliff (route 80), B is 40 cells away in the open; equal incomes.
			var candidates = new[] { new CrawlWindowCandidate(1, 10), new CrawlWindowCandidate(2, 10) };
			var book = new CrawlWindowBook();
			book.Set(-1, 1, around.Cost, around.Links);
			book.Set(-1, 2, 40, 10);
			book.Set(1, 2, around.Cost, around.Links);
			var choice = book.Plan(candidates, (from, to) => 0, Rho, out _);
			Assert.That(choice.Settled, Is.True);
			Assert.That(choice.Plan.Order, Is.EqualTo(new[] { 2, 1 }), "the open field first: the field that is nearer by the straight line is behind the cliff");
		}

		[Test]
		public void AWallAcrossTheWholeMapMakesTheLegUnreachableOnBothLatticesAndItsCostStaysInfinite()
		{
			var leg = Leg(Terrain((24, 0, 32, 63)), new CPos(10, 20), new CPos(40, 20));
			Assert.That(Run(leg), Is.EqualTo(CrawlRouteVerdict.Unreachable));
			Assert.That(leg.Stride, Is.EqualTo(CrawlRoute.FineStride), "the fine lattice was tried before the leg was called unreachable");
			Assert.That(double.IsPositiveInfinity(leg.Cost), Is.True);
			Assert.That(leg.Links, Is.EqualTo(0));
		}

		[Test]
		public void ALegSliceNeverGoesOverTheBudgetItIsGiven()
		{
			var leg = Leg(Terrain((24, 0, 32, 45)), new CPos(10, 20), new CPos(40, 20));
			var calls = 0;
			var verdict = CrawlRouteVerdict.Searching;
			while (verdict == CrawlRouteVerdict.Searching && calls < 2000)
			{
				verdict = leg.Step(1000);
				calls++;
				Assert.That(leg.LastCallLookups, Is.LessThanOrEqualTo(1000), $"call {calls}");
			}

			Assert.That(verdict, Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(calls, Is.GreaterThan(1), "a budget of 1000 lookups is several slices for a detour round a cliff");
		}

		// ---- 5. The planner: head only, one lookup budget per plan ----

		[Test]
		public void TheWindowOrdersTheLookaheadsCandidatesAfterTheReplanAndBeforeTheReachedPark()
		{
			var choose = Section(Planner(), "FieldScore? ChooseTarget(List<FieldScore> scores)", "string wantedFrontDefence;");
			Assert.That(choose, Does.Contain("var itinerary = CrawlFieldLookahead.Replan(crawlCandidates, crawlItinerary, Info.ReachCells, Info.LinkStepCells);\n\t\t\t\titinerary = CrawlWindowOrder(crawlCandidates, itinerary);\n\t\t\t\tvar reached ="),
				"the window orders the very candidates the lookahead was given (all eligible: not parked, not reserved by an MCV or an ally claim)");
			Assert.That(choose, Does.Contain("crawlItinerary, Info.ReachCells, Info.LinkStepCells);\n\t\t\t\t\titinerary = CrawlWindowOrder(crawlCandidates.Where(f => f.Index != reached).ToArray(), itinerary);"),
				"after a reached head is parked the window is ordered again without it");
			Assert.That(Regex.Matches(choose, @"CrawlWindowOrder\(").Count, Is.EqualTo(2));
			Assert.That(Regex.Matches(choose, @"LiveExpansionClaimCenters\(\)").Count, Is.EqualTo(1), "still one claim snapshot per plan");
			Assert.That(choose.IndexOf("itinerary = CrawlWindowOrder(crawlCandidates, itinerary);", StringComparison.Ordinal), Is.LessThan(choose.IndexOf("KeepCommittedGoal(scores, yards, teamClaimCenters, itinerary, out var flapPick)", StringComparison.Ordinal)),
				"the committed goal (L1) is judged after the window: it stays until reached, lost or beaten by the learned margin");
		}

		[Test]
		public void TheLegIsMeasuredAtTheEndOfThePlanAfterTheCrawlWant()
		{
			var planner = Planner();
			var want = planner.IndexOf("UpdateCrawlWant(crawlLink, defence, buildingTiles, buildingCells, guards, defences);", StringComparison.Ordinal);
			var leg = planner.IndexOf("StepCrawlWindowLeg(buildingTiles, crawlLink);", StringComparison.Ordinal);
			var claim = planner.IndexOf("(claimField, wantsRefinery) = ClaimSelection(lawClaims", StringComparison.Ordinal);
			Assert.That(want, Is.GreaterThan(0));
			Assert.That(leg, Is.GreaterThan(want), "the committed goal's route and waypoint scan come first");
			Assert.That(claim, Is.GreaterThan(leg));
			Assert.That(Regex.Matches(planner, @"StepCrawlWindowLeg\(").Count, Is.EqualTo(1), "one measuring step per plan");
		}

		[Test]
		public void TheLegSliceAndTheCommittedGoalsSearchAndWaypointScanShareOneLookupBudgetPerPlan()
		{
			var window = Window();
			var route = RouteRows();
			Assert.That(route, Does.Contain("CrawlPlanSpent(crawlRouteSearch.LastCallLookups, crawlRouteSearch.LastCallTests);"), "the committed goal's search slice is counted, lookups AND terrain tests");
			Assert.That(route, Does.Contain("CrawlPlanSpent(crawlRouteAimScan.LastCallLookups);"), "the waypoint scan is counted (it makes no terrain test)");
			Assert.That(window, Does.Contain("var left = CrawlPlanLookupsLeft();\n\t\t\tvar testsLeft = CrawlPlanTestsLeft();\n\t\t\tif (left < CrawlRoute.MinSliceLookups || testsLeft < CrawlRoute.MinSliceTests)\n\t\t\t\treturn;"),
				"a slice is only started with a node's worth of both budgets left");
			Assert.That(window, Does.Contain("var verdict = crawlWindowLeg.Step(left, testsLeft);\n\t\t\tCrawlPlanSpent(crawlWindowLeg.LastCallLookups, crawlWindowLeg.LastCallTests);"));
			Assert.That(Regex.Matches(window, @"crawlWindowLeg\.Step\(").Count, Is.EqualTo(1), "one slice per plan");
			Assert.That(window, Does.Contain("Math.Max(0, CrawlRoute.LookupsPerCall - (world.WorldTick == crawlPlanLookupsTick ? crawlPlanLookups : 0));"));
			Assert.That(window, Does.Contain("Math.Max(0, CrawlRoute.TerrainTestsPerCall - (world.WorldTick == crawlPlanLookupsTick ? crawlPlanTests : 0));"), "the terrain-test budget is per plan like the lookups");
			Assert.That(CrawlRoute.MinSliceLookups, Is.GreaterThanOrEqualTo(2 * CrawlRouteSearch.Offsets(CrawlRoute.FineStride, Reach).Length), "a node never costs more than the minimum slice");
			Assert.That(CrawlRoute.MinSliceTests, Is.GreaterThanOrEqualTo(CrawlRouteSearch.Offsets(CrawlRoute.FineStride, Reach).Length), "a node never tests more new cells than the minimum test slice");
		}

		[Test]
		public void ALegSliceNeverGoesOverTheTerrainTestBudgetItIsGiven()
		{
			var leg = Leg(Terrain((24, 0, 32, 45)), new CPos(10, 20), new CPos(40, 20));
			var calls = 0;
			var verdict = CrawlRouteVerdict.Searching;
			while (verdict == CrawlRouteVerdict.Searching && calls < 3000)
			{
				verdict = leg.Step(CrawlRoute.LookupsPerCall, CrawlRoute.MinSliceTests);
				calls++;
				Assert.That(leg.LastCallTests, Is.LessThanOrEqualTo(CrawlRoute.MinSliceTests), $"call {calls}");
			}

			Assert.That(verdict, Is.EqualTo(CrawlRouteVerdict.Found));
			Assert.That(calls, Is.GreaterThan(1), "a budget of the minimum test slice is several slices for a detour round a cliff");
		}

		[Test]
		public void ThePlansCommittedSearchAndItsLegSliceTogetherStayInsideOneBudgetOfLookupsAndTests()
		{
			// One plan = the committed goal's search slice, then (when a node's worth of both budgets is left) one leg slice with what is left: the sum of a plan is never over the budget of ONE call.
			var terrain = Terrain((24, 0, 32, 45), (10, 30, 18, 34));
			var committed = new CrawlRouteSearch(CrawlRoute.Stride, Step, Reach, new CPos(50, 10), Reach, new[] { new CPos(6, 20) }, terrain);
			var leg = Leg(terrain, new CPos(6, 20), new CPos(50, 50));
			var plans = 0;
			var legSlices = 0;
			var committedVerdict = CrawlRouteVerdict.Searching;
			var legVerdict = CrawlRouteVerdict.Searching;
			while ((committedVerdict == CrawlRouteVerdict.Searching || legVerdict == CrawlRouteVerdict.Searching) && plans < 4000)
			{
				plans++;
				var lookups = 0;
				var tests = 0;
				if (committedVerdict == CrawlRouteVerdict.Searching)
				{
					committedVerdict = committed.Step(CrawlRoute.Budget(CrawlRoute.Stride), CrawlRoute.TerrainTestsPerCall, CrawlRoute.LookupsPerCall);
					lookups += committed.LastCallLookups;
					tests += committed.LastCallTests;
				}

				var lookupsLeft = Math.Max(0, CrawlRoute.LookupsPerCall - lookups);
				var testsLeft = Math.Max(0, CrawlRoute.TerrainTestsPerCall - tests);
				if (legVerdict == CrawlRouteVerdict.Searching && lookupsLeft >= CrawlRoute.MinSliceLookups && testsLeft >= CrawlRoute.MinSliceTests)
				{
					legVerdict = leg.Step(lookupsLeft, testsLeft);
					legSlices++;
					lookups += leg.LastCallLookups;
					tests += leg.LastCallTests;
				}

				Assert.That(lookups, Is.LessThanOrEqualTo(CrawlRoute.LookupsPerCall), $"plan {plans}: lookups");
				Assert.That(tests, Is.LessThanOrEqualTo(CrawlRoute.TerrainTestsPerCall), $"plan {plans}: terrain tests");
			}

			Assert.That(legVerdict, Is.EqualTo(CrawlRouteVerdict.Found), "the leg is measured in the end");
			Assert.That(legSlices, Is.GreaterThan(0));
		}

		[Test]
		public void TheCoarseSliceThatEndsUnreachableIsCountedAndNotTheFreshFineSearch()
		{
			var leg = Leg(Terrain((24, 0, 32, 63)), new CPos(10, 20), new CPos(40, 20));
			var switched = false;
			for (var i = 0; i < 600 && !switched; i++)
			{
				var before = leg.Stride;
				var verdict = leg.Step();
				if (before > CrawlRoute.FineStride && leg.Stride == CrawlRoute.FineStride)
				{
					switched = true;
					Assert.That(verdict, Is.EqualTo(CrawlRouteVerdict.Searching), "the refinement takes its first slice at the next call");
					Assert.That(leg.LastCallLookups, Is.GreaterThan(0), "the coarse slice that found no path was work of this call");
				}
			}

			Assert.That(switched, Is.True);
		}

		[Test]
		public void AnEarlierPlansChoiceIsNeitherMeasuredNorLoggedAgain()
		{
			var window = Window();
			Assert.That(window, Does.Contain("crawlWindowChoice = choice;\n\t\t\tcrawlWindowChoiceTick = world.WorldTick;"), "the plan that orders the window stamps its choice");
			var step = Section(window, "void StepCrawlWindowLeg(", "StartCrawlWindowLeg(int from");
			var gate = step.IndexOf("if (crawlWindowChoiceTick != world.WorldTick)\n\t\t\t\treturn;", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0), "a plan that did not order the window measures nothing");
			Assert.That(gate, Is.LessThan(step.IndexOf("RecordCrawlWindow(choice, link);", StringComparison.Ordinal)), "and logs nothing");
			Assert.That(gate, Is.LessThan(step.IndexOf("crawlWindowLeg.Step(", StringComparison.Ordinal)));
		}

		[Test]
		public void OnlyTheHeadIsReservedAgainstTheMcvPlannerFieldsTwoAndThreeAreNot()
		{
			var planner = Planner();
			var active = Section(planner, "FieldScore? ActiveCrawlField()", "bool ActiveCrawlDestination(CPos center) =>");
			Assert.That(active, Does.Contain("Target is not FieldScore crawl"), "the reserved field is the crawl target (the committed goal), one field");
			Assert.That(active, Does.Not.Contain("crawlItinerary"), "never the itinerary (fields 2 and 3 of the window)");
			Assert.That(active, Does.Not.Contain("CrawlWindow"), "no second ledger and no reservation of the window");
			Assert.That(Window(), Does.Not.Contain("ExpansionClaims"), "the window writes no claim");
			Assert.That(Window(), Does.Not.Contain("mcvLeases"));

			// A field the MCV planner (or an ally claim) has taken leaves the candidates: the start gate refuses a reserved destination.
			var start = Section(planner, "bool CrawlStartEligible(", "FieldScore? ChooseTarget(");
			Assert.That(start, Does.Contain("CrawlDestinationReserved(field.Center, teamClaimCenters)"));
		}

		[Test]
		public void TheHeadOfTheWindowIsOnlyAPickTheCommitStillKeepsTheGoal()
		{
			var window = Window();
			Assert.That(window, Does.Contain("if (crawlWindowCommitSeen != crawlCommitIndex)\n\t\t\t{\n\t\t\t\tcrawlWindowCommitSeen = crawlCommitIndex;\n\t\t\t\tcrawlWindowBook.ForgetFrontier();"),
				"the legs from the frontier are measured again when the committed goal changes");
			Assert.That(window, Does.Not.Contain("crawlCommitIndex = "), "the window never sets or clears the committed goal");
			Assert.That(window, Does.Not.Contain("crawlItinerary ="), "the lookahead's own state is untouched");
			Assert.That(window, Does.Not.Contain("CrawlCommitMargin"), "the margin of the commit is untouched");
		}

		[Test]
		public void TheDecisionRowIsObservationOnlyWholeNumbersAndWrittenOncePerChange()
		{
			var window = Window();
			var record = Section(window, "void RecordCrawlWindow(", "\n\t\t}\n\t}\n}");
			Assert.That(record, Does.Contain("if (!CrawlDecisionLogOn)\n\t\t\t\treturn;"));
			Assert.That(record, Does.Contain("if (key == crawlWindowLogKey)\n\t\t\t\treturn;"));
			Assert.That(record, Does.Contain(".Str(\"decision\", \"crawl_window\")"));
			foreach (var column in new[] { "f1", "f2", "f3", "value1", "cells1", "cells2", "cells3", "eta1", "eta2", "eta3", "exact_legs", "score_milli", "discount_permille" })
				Assert.That(record, Does.Contain($".Int(\"{column}\""), column);

			Assert.That(record, Does.Contain(".Str(\"link\", link.Info?.Name ?? string.Empty)"), "U4/N5: the link type");
			Assert.That(record, Does.Not.Contain("CrawlWindowOn"), "the log reads the state, it never decides");
			Assert.That(record, Does.Not.Contain(".Dbl("), "whole numbers only");
		}

		[Test]
		public void TheDevBuildTimesTheLegSliceWithTheSameTickAfterTenRule()
		{
			var window = Window();
			Assert.That(window, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tvar begin = System.Diagnostics.Stopwatch.GetTimestamp();\n#endif"));
			Assert.That(window, Does.Contain("LogCrawlRouteWork(\"leg\", leg.To, begin, crawlWindowLeg.LastCallLookups);"), "the same CRAWL-ROUTE-01 line with work=leg (max_ms counts ticks after 10 only)");
		}

		// ---- 6. Registration ----

		[Test]
		public void TheRowIsArmedInTheGenericYamlAndHasItsSwitchGroupEffectClassAndDependencies()
		{
			var ai = Source("packaging/ai.yaml").Replace("\r\n", "\n");
			Assert.That(ai, Does.Contain("\t\tCrawlWindow: true\n"), "armed for the generic bots");
			Assert.That(ai.IndexOf("\t\tCrawlWindow: true\n", StringComparison.Ordinal), Is.GreaterThan(ai.IndexOf("\t\tCrawlRoute: true\n", StringComparison.Ordinal)), "after the route it needs");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_window:"), "the group");
			Assert.That(switches, Does.Contain("\n  crawl_window: capability"), "the effect class");
			Assert.That(switches, Does.Contain("      CrawlWindow: true"));
			Assert.That(switches, Does.Contain("\n  crawl_window: [crawl_route, crawl_goal_commit]"), "the co-arm dependencies the applier enforces: CrawlWindowOn needs the route (and with it the commit)");
		}

		[Test]
		public void TheRowIsOffInCodeAndOnlyWorksWithTheRouteAndHasItsAblationId()
		{
			Assert.That(AblationIds.CrawlWindow, Is.EqualTo("crawl_window"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_window"), "the dev ablation switch can name the row");
			Assert.That(Window(), Does.Contain("bool CrawlWindowOn => Info.CrawlWindow && CrawlRouteOn && !ablateCrawlWindow.Off(player, AblationIds.CrawlWindow);"));
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlWindow = false;"), "off in code, armed in ai.yaml");
			Assert.That(Planner(), Does.Contain("public readonly int CrawlRouteDiscountPermille = 15;"));
		}

		[Test]
		public void TheDiscountKnobIsRegisteredWithItsBoundsAndSeedAndReadThroughTheLearnedKnobSeam()
		{
			Assert.That(CrawlWindow.DiscountKnob, Is.EqualTo("crawl.route_discount_permille"));
			Assert.That(CrawlWindow.MinDiscountPermille, Is.EqualTo(1));
			Assert.That(CrawlWindow.MaxDiscountPermille, Is.EqualTo(100));
			Assert.That(CrawlWindow.ClampDiscountPermille(0), Is.EqualTo(1));
			Assert.That(CrawlWindow.ClampDiscountPermille(15), Is.EqualTo(15));
			Assert.That(CrawlWindow.ClampDiscountPermille(500), Is.EqualTo(100));
			Assert.That(Window(), Does.Contain("RefineryLearn.Resolve(RefineryKnobs, CrawlWindow.DiscountKnob, CrawlWindow.ClampDiscountPermille(Info.CrawlRouteDiscountPermille),"));

			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    crawl.route_discount_permille:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);

			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("\n        rank: 64\n"));
			Assert.That(row, Does.Contain("knob: CrawlRouteDiscountPermille"));
			Assert.That(row, Does.Contain("bounds: min=1,max=100,safety_floor=1,unit=per_mille_per_cell"));
			Assert.That(row, Does.Contain("\n        prior: 15\n"));
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(row, Does.Contain("scope_keys: faction,matchup,doctrine"));
			Assert.That(row, Does.Contain("state: wired_inert_without_provider"));
			Assert.That(Regex.Matches(registry, @"\n        rank: 64\n").Count, Is.EqualTo(1), "rank 64 is used once");
		}
	}
}
