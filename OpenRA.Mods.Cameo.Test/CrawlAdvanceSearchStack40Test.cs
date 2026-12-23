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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;
using Outcome = OpenRA.Mods.CA.Traits.BaseBuilderQueueEvalCA.CrawlOutcome;

namespace OpenRA.Mods.Cameo.Test
{
	// CR-013 (ChatGPT review 02, Orchestrator 11-29): the crawl search returned ONE candidate (the legal cell nearest the aim by origin) and only then tested the advance, on the nominal footprint
	// while findPos may have resolved a placement variant. A non-advancing first cell parked the field for 3000 ticks. Row crawl_advance_search: the forward test runs inside the candidate search.
	[TestFixture]
	public sealed class CrawlAdvanceSearchTest02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static readonly CPos Aim = new(20, 10);
		static readonly CPos[] Frontier = { new(10, 10) };

		static List<CPos> SortedByAim(IEnumerable<CPos> cells, CPos aim) => cells.OrderBy(c => (c - aim).LengthSquared).ToList();

		static IEnumerable<CPos> Footprint(CPos c, params (int X, int Y)[] offsets) => offsets.Select(o => new CPos(c.X + o.X, c.Y + o.Y));

		static CPos? Search(IEnumerable<CPos> cells, CPos aim, IReadOnlyList<CPos> frontier, Func<CPos, bool> legal, Func<CPos, IEnumerable<CPos>> footprint,
			BaseBuilderQueueEvalCA.CrawlSearchStats stats, bool sorted = true, int reachSq = 16) =>
			BaseBuilderQueueEvalCA.AdvanceSearch(cells.ToList(), 0, aim, BaseBuilderQueueEvalCA.FrontierDistanceSq(frontier, aim), sorted, reachSq, legal, footprint, stats);

		[Test]
		public void ASearchWalksPastALegalNearestCellThatDoesNotAdvance()
		{
			// footprint {(0,0),(4,0)}: A (15,0) is the legal cell nearest the aim by origin (125) but its tiles stay at 125 and 101 (frontier 100): no advance.
			// B (12,2) is farther by origin (128) and its far tile is at 80: it advances. The single-candidate search tested A and parked the field.
			var a = new CPos(15, 0);
			var b = new CPos(12, 2);
			var cells = SortedByAim(new[] { a, b, new CPos(0, 0) }, Aim);
			Assert.That(cells[0], Is.EqualTo(a), "A is first in the distance order");

			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			var found = Search(cells, Aim, Frontier, c => c == a || c == b, c => Footprint(c, (0, 0), (4, 0)), stats);
			Assert.That(found, Is.EqualTo(b));
			Assert.That(stats.Cause, Is.EqualTo("advance"));
			Assert.That(stats.Legal, Is.EqualTo(2));
			Assert.That(stats.NonAdvancing, Is.EqualTo(1));
			Assert.That(stats.FirstLegal, Is.EqualTo(a), "the nearest legal cell is reported for the DEV line");

			// the old rule: only the first legal cell, advance tested on it
			Assert.That(BaseBuilderQueueEvalCA.AdvancesFrontier(Footprint(a, (0, 0), (4, 0)), Frontier, Aim), Is.False);
		}

		[Test]
		public void ABlockedNearestCellLeavesTheNextLegalAdvancingOneToWin()
		{
			var blocked = new CPos(13, 10);
			var second = new CPos(12, 10);
			var cells = SortedByAim(new[] { blocked, second }, Aim);
			var found = Search(cells, Aim, Frontier, c => c == second, c => Footprint(c, (0, 0)), new BaseBuilderQueueEvalCA.CrawlSearchStats());
			Assert.That(found, Is.EqualTo(second));
		}

		[Test]
		public void TheResolvedVariantFootprintDecidesNotTheNominalOne()
		{
			// the cell findPos admitted for the resolved variant: (12,2). Nominal {(0,0)}: 128 >= 100 = no advance (the old outer test would reject it).
			// The resolved variant {(0,0),(4,0)} reaches 80 < 100: it advances.
			var cell = new CPos(12, 2);
			Assert.That(Search(new[] { cell }, Aim, Frontier, _ => true, c => Footprint(c, (0, 0)), new BaseBuilderQueueEvalCA.CrawlSearchStats()), Is.Null, "nominal footprint");
			Assert.That(Search(new[] { cell }, Aim, Frontier, _ => true, c => Footprint(c, (0, 0), (4, 0)), new BaseBuilderQueueEvalCA.CrawlSearchStats()), Is.EqualTo(cell), "resolved variant footprint");
		}

		[Test]
		public void TheRejectionCauseNamesWhatWasMissing()
		{
			var cells = SortedByAim(new[] { new CPos(15, 0), new CPos(14, 1) }, Aim);

			var none = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			Assert.That(Search(cells, Aim, Frontier, _ => false, c => Footprint(c, (0, 0)), none), Is.Null);
			Assert.That(none.Cause, Is.EqualTo("no_legal_cell"));
			Assert.That(none.Legal, Is.EqualTo(0));

			var legalOnly = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			Assert.That(Search(cells, Aim, Frontier, _ => true, c => Footprint(c, (0, 0)), legalOnly), Is.Null);
			Assert.That(legalOnly.Cause, Is.EqualTo("legal_no_advance"), "legal cells exist, none strictly forward");
			Assert.That(legalOnly.NonAdvancing, Is.EqualTo(1), "the first legal cell settles the cause");
			Assert.That(legalOnly.SkippedNonForward, Is.EqualTo(1), "a cell that cannot advance is not tested for legality once the cause is known: it cannot win");

			var atAim = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			Assert.That(Search(cells, Aim, new[] { Aim }, _ => true, c => Footprint(c, (0, 0)), atAim), Is.Null);
			Assert.That(atAim.Cause, Is.EqualTo("at_aim"), "the frontier already stands on the aim");
			Assert.That(atAim.Scanned, Is.EqualTo(0));
		}

		[Test]
		public void NoFrontierEvidenceIsNoVeto()
		{
			var cells = SortedByAim(new[] { new CPos(15, 0), new CPos(14, 1) }, Aim);
			var found = Search(cells, Aim, Array.Empty<CPos>(), c => true, c => Footprint(c, (0, 0)), new BaseBuilderQueueEvalCA.CrawlSearchStats());
			Assert.That(found, Is.EqualTo(cells[0]), "the same as AdvancesFrontier: no tiles, no veto");
		}

		[Test]
		public void ASortedWalkStopsWhereNoLaterCellCanAdvance()
		{
			// frontier 100 (10 cells), reach 4: an origin farther than 14 cells from the aim cannot bring a tile inside 10
			var near = new CPos(15, 10);
			var far = new CPos(0, 10);
			var calls = new List<CPos>();
			var cells = SortedByAim(new[] { near, far }, Aim);
			Search(cells, Aim, Frontier, c =>
			{
				calls.Add(c);
				return false;
			}, c => Footprint(c, (0, 0)), new BaseBuilderQueueEvalCA.CrawlSearchStats());
			Assert.That(calls, Is.EqualTo(new[] { near }), "the cell 20 cells out was never tested");

			// unsorted input (shuffled annulus when anchor == aim) is walked in full: no cutoff without the order
			calls.Clear();
			Search(new[] { far, near }, Aim, Frontier, c =>
			{
				calls.Add(c);
				return false;
			}, c => Footprint(c, (0, 0)), new BaseBuilderQueueEvalCA.CrawlSearchStats(), sorted: false);
			Assert.That(calls, Is.EqualTo(new[] { far, near }));
		}

		[Test]
		public void ASpentBudgetYieldsAndTheNextVisitResumesWhereItStopped()
		{
			// candidate 0 is legal and not forward; the next budget + 44 candidates cannot advance; the advancing legal cell is the one after them, 45 candidates past the budget. Order is given (not sorted).
			var budget = BaseBuilderQueueEvalCA.CrawlSearchBudget;
			var legalNonForward = new CPos(15, 0);
			var winner = new CPos(12, 9);
			var cells = new List<CPos> { legalNonForward };
			for (var i = 0; i < budget + 44; i++)
				cells.Add(new CPos(11, -i));

			cells.Add(winner);
			Assert.That(cells, Has.Count.EqualTo(budget + 46));
			Func<CPos, bool> legal = c => c == legalNonForward || c == winner;
			Func<CPos, IEnumerable<CPos>> tiles = c => Footprint(c, (0, 0));

			var visit1 = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			Assert.That(Search(cells, Aim, Frontier, legal, tiles, visit1, sorted: false), Is.Null, "no verdict this visit");
			Assert.That(visit1.Yielded, Is.True, "a spent budget is a yield, not exhaustion");
			Assert.That(visit1.Cause, Is.EqualTo("legal_no_advance_budget_yield"));
			Assert.That(visit1.Scanned, Is.EqualTo(BaseBuilderQueueEvalCA.CrawlSearchBudget), "every candidate spends the budget, the skipped untested ones too");
			Assert.That(visit1.NextIndex, Is.EqualTo(BaseBuilderQueueEvalCA.CrawlSearchBudget), "the cursor is the first candidate not yet examined");

			var visit2 = new BaseBuilderQueueEvalCA.CrawlSearchStats { StartIndex = visit1.NextIndex };
			Assert.That(Search(cells, Aim, Frontier, legal, tiles, visit2, sorted: false), Is.EqualTo(winner), "the advancing candidate just past the budget is found on the resume");
			Assert.That(visit2.Yielded, Is.False);
			Assert.That(visit2.Cause, Is.EqualTo("advance"));
			Assert.That(visit2.Scanned, Is.EqualTo(budget + 46 - visit1.NextIndex), "the 46 candidates from the cursor to the winner");
		}

		[Test]
		public void TheBudgetCountsEveryCandidateFromTheFirstOneAndATrueExhaustionEndsTheResumes()
		{
			// 1000 candidates that could advance but are all illegal: no legal cell is ever found, the pre-first-legal work is bounded too
			var cells = Enumerable.Range(0, 1000).Select(i => new CPos(i, 3)).ToList();
			var legalCalls = 0;
			Func<CPos, bool> legal = _ =>
			{
				legalCalls++;
				return false;
			};

			var start = 0;
			var visits = 0;
			BaseBuilderQueueEvalCA.CrawlSearchStats stats;
			do
			{
				stats = new BaseBuilderQueueEvalCA.CrawlSearchStats { StartIndex = start };
				var before = legalCalls;
				Assert.That(Search(cells, Aim, Frontier, legal, _ => new[] { new CPos(19, 10) }, stats, sorted: false), Is.Null);
				Assert.That(legalCalls - before, Is.LessThanOrEqualTo(BaseBuilderQueueEvalCA.CrawlSearchBudget), "one visit never tests more than the budget");
				start = stats.NextIndex;
				visits++;
			}
			while (stats.Yielded && visits < 100);

			Assert.That(visits, Is.EqualTo((1000 + BaseBuilderQueueEvalCA.CrawlSearchBudget - 1) / BaseBuilderQueueEvalCA.CrawlSearchBudget), "1000 candidates over the budget, rounded up");
			Assert.That(legalCalls, Is.EqualTo(1000), "every candidate examined exactly once across the visits");
			Assert.That(stats.Yielded, Is.False);
			Assert.That(stats.Cause, Is.EqualTo("exhausted_after_resume"), "true exhaustion: the caller parks only now");
		}

		[Test]
		public void ResumedVisitsEqualOneUnboundedSearchWhateverTheBudget()
		{
			// property: over random frontiers, aims, footprints and legal sets the visits (random budget, resumed from the cursor) end on exactly the first legal advancing cell of the full sorted list
			var rng = new Random(13013);
			for (var round = 0; round < 400; round++)
			{
				var aim = new CPos(rng.Next(5, 35), rng.Next(5, 35));
				var frontier = Enumerable.Range(0, rng.Next(1, 5)).Select(_ => new CPos(rng.Next(0, 40), rng.Next(0, 40))).ToArray();
				var offsets = new List<(int X, int Y)> { (0, 0) };
				for (var k = rng.Next(0, 4); k > 0; k--)
					offsets.Add((rng.Next(-4, 5), rng.Next(-4, 5)));

				var offsetArray = offsets.ToArray();
				var reachSq = offsetArray.Max(o => o.X * o.X + o.Y * o.Y);
				var legalSet = new HashSet<CPos>();
				var all = new List<CPos>();
				for (var x = 0; x < 20; x++)
					for (var y = 0; y < 20; y++)
					{
						var c = new CPos(x + rng.Next(0, 2) * 20, y + rng.Next(0, 2) * 20);
						all.Add(c);
						if (rng.Next(0, 4) == 0)
							legalSet.Add(c);
					}

				var sorted = SortedByAim(all.Distinct(), aim);
				var frontierSq = BaseBuilderQueueEvalCA.FrontierDistanceSq(frontier, aim);
				CPos? expected = null;
				foreach (var c in sorted)
				{
					if (legalSet.Contains(c) && BaseBuilderQueueEvalCA.AdvancesFrontier(Footprint(c, offsetArray), frontier, aim))
					{
						expected = c;
						break;
					}
				}

				var budget = rng.Next(1, 40);
				var start = 0;
				var visits = 0;
				CPos? result;
				bool yielded;
				do
				{
					var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats { StartIndex = start };
					result = BaseBuilderQueueEvalCA.AdvanceSearch(sorted, 0, aim, frontierSq, true, reachSq, legalSet.Contains, c => Footprint(c, offsetArray), stats, budget);
					yielded = stats.Yielded;
					if (yielded)
					{
						Assert.That(stats.NextIndex, Is.GreaterThan(start), "every yield makes progress, round " + round);
						Assert.That(result, Is.Null, "a yield carries no cell");
						start = stats.NextIndex;
					}

					visits++;
				}
				while (yielded && visits < 2000);

				Assert.That(result, Is.EqualTo(expected), "round " + round + ", budget " + budget);

				// the unbounded single visit agrees, and repeats
				var once = BaseBuilderQueueEvalCA.AdvanceSearch(sorted, 0, aim, frontierSq, true, reachSq, legalSet.Contains, c => Footprint(c, offsetArray), new BaseBuilderQueueEvalCA.CrawlSearchStats(), int.MaxValue);
				Assert.That(once, Is.EqualTo(expected), "round " + round);
			}
		}

		[Test]
		public void TheNearBaseRunCoversEveryCellTheAdjacencyRuleAcceptsForTheKnownTiles()
		{
			// the engine (BuildingInfo.IsCloseEnoughToBase): some footprint tile within `adjacent` (Chebyshev, or circular) of a tile of a buildable-area building. The near-base run is the PREFERRED run for the known base tiles;
			// it is not a completeness claim (see TheEngineLegalCellOutsideTheNearRunIsStillFound).
			var rng = new Random(4242);
			for (var round = 0; round < 300; round++)
			{
				var adjacent = rng.Next(1, 6);
				var circular = rng.Next(0, 2) == 0;
				var offsets = new List<(int X, int Y)> { (0, 0) };
				for (var k = rng.Next(0, 5); k > 0; k--)
					offsets.Add((rng.Next(-2, 4), rng.Next(-2, 4)));

				var offsetArray = offsets.ToArray();
				var baseTiles = Enumerable.Range(0, rng.Next(1, 7)).Select(_ => new CPos(rng.Next(0, 30), rng.Next(0, 30))).ToArray();
				var origin = new CPos(0, 0);
				var reach = BaseBuilderQueueEvalCA.FootprintReach(Footprint(origin, offsetArray), origin);
				var near = BaseBuilderQueueEvalCA.NearBaseCells(baseTiles, adjacent + reach);
				for (var x = -8; x < 40; x++)
					for (var y = -8; y < 40; y++)
					{
						var cell = new CPos(x, y);
						var accepted = Footprint(cell, offsetArray).Any(b => baseTiles.Any(a => circular
							? (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) <= adjacent * adjacent
							: Math.Abs(a.X - b.X) <= adjacent && Math.Abs(a.Y - b.Y) <= adjacent));
						if (accepted)
							Assert.That(near.Contains(cell), Is.True, $"round {round}: {cell} passes the engine rule but is not in the near-base stream");
					}
			}

			Assert.That(BaseBuilderQueueEvalCA.FootprintReach(new[] { new CPos(3, 1), new CPos(0, 0), new CPos(-2, 4) }, new CPos(0, 0)), Is.EqualTo(4), "per-axis reach");
		}

		static List<CPos> Grid() => SortedByAim(Enumerable.Range(0, 31).SelectMany(x => Enumerable.Range(0, 21).Select(y => new CPos(x, y))), Aim);

		static HashSet<CPos> NearTen() => BaseBuilderQueueEvalCA.NearBaseCells(new[] { new CPos(10, 10) }, 3);

		static readonly CPos[] Providers10 = { new(10, 10), new(11, 10) };

		static BaseBuilderQueueEvalCA.CrawlSearchKey Key(int variant = 0, int footprintX = 0, CPos[] providers = null, int frontierSq = 100, CPos? aim = null, CPos? anchor = null, int min = 0, int max = 50, int flags = 3) =>
			BaseBuilderQueueEvalCA.SearchKey(variant, new[] { new CPos(footprintX, 0), new CPos(1, 1) }, providers ?? Providers10, frontierSq, aim ?? Aim, anchor ?? new CPos(10, 10), min, max, flags);

		static bool SameKey(BaseBuilderQueueEvalCA.CrawlSearchKey a, BaseBuilderQueueEvalCA.CrawlSearchKey b) =>
			a.Fixed.SequenceEqual(b.Fixed) && a.VariantPart.SequenceEqual(b.VariantPart) && a.Providers.SequenceEqual(b.Providers);

		// One visit as the manager runs it: resolve (provider reach = adjacent 3 + footprint reach 1), search with the cache's state, finish.
		static CPos? CachedVisit(BaseBuilderQueueEvalCA.CrawlStreamCache cache, string item, BaseBuilderQueueEvalCA.CrawlSearchKey key, IReadOnlyList<CPos> ordered, int partition, Func<CPos, bool> legal,
			Func<CPos, IEnumerable<CPos>> footprint, int budget, int[] builds, out BaseBuilderQueueEvalCA.CrawlSearchStats stats, Func<CPos, bool> dynamicRefusal = null, int providerReach = 4)
		{
			stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			stats.CacheHit = cache.Resolve(item, key, providerReach, () =>
			{
				builds[0]++;
				return (ordered, partition);
			}, out var stream, out var streamPartition, out var start);
			stats.StartIndex = start;
			var found = BaseBuilderQueueEvalCA.AdvanceSearch(stream, streamPartition, Aim, BaseBuilderQueueEvalCA.FrontierDistanceSq(Frontier, Aim), true, 16, legal, footprint, stats, budget, dynamicRefusal, cache.State);
			cache.Finish(stats);
			return found;
		}

		// One visit at tick `now`, as the manager runs it with the liveness bound the planner passes (CrawlNoAdvanceParkTicks); bound 0 = none.
		static CPos? TimedVisit(BaseBuilderQueueEvalCA.CrawlStreamCache cache, BaseBuilderQueueEvalCA.CrawlSearchKey key, IReadOnlyList<CPos> ordered, int partition, Func<CPos, bool> legal,
			int budget, int[] builds, long now, long bound, out BaseBuilderQueueEvalCA.CrawlSearchStats stats, Func<CPos, bool> dynamicRefusal = null)
		{
			stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			stats.CacheHit = cache.Resolve("powr", key, 4, () =>
			{
				builds[0]++;
				return (ordered, partition);
			}, out var stream, out var streamPartition, out var start);
			stats.StartIndex = start;
			var found = BaseBuilderQueueEvalCA.AdvanceSearch(stream, streamPartition, Aim, BaseBuilderQueueEvalCA.FrontierDistanceSq(Frontier, Aim), true, 16, legal, c => Footprint(c, (0, 0)), stats, budget, dynamicRefusal, cache.State);
			cache.Finish(stats, now, bound);
			return found;
		}

		[Test]
		public void PartitionNearFirstKeepsEveryCellAndTheOrderOfEachRun()
		{
			var rng = new Random(31);
			for (var round = 0; round < 200; round++)
			{
				var cells = SortedByAim(Enumerable.Range(0, rng.Next(0, 120)).Select(_ => new CPos(rng.Next(0, 30), rng.Next(0, 30))).Distinct(), Aim);
				var near = new HashSet<CPos>(cells.Where(_ => rng.Next(0, 3) == 0));
				var result = BaseBuilderQueueEvalCA.PartitionNearFirst(cells, near, out var partition);
				Assert.That(result, Has.Count.EqualTo(cells.Count), "no cell dropped");
				Assert.That(result.OrderBy(c => c.X).ThenBy(c => c.Y), Is.EqualTo(cells.OrderBy(c => c.X).ThenBy(c => c.Y)), "the same cells");
				Assert.That(partition, Is.EqualTo(near.Count));
				Assert.That(result.Take(partition), Is.EqualTo(cells.Where(near.Contains)), "the preferred run, in the given order");
				Assert.That(result.Skip(partition), Is.EqualTo(cells.Where(c => !near.Contains(c))), "the rest run, in the given order");

				// the reused buffer gives the same stream, whatever it held before
				var buffer = new List<CPos> { new(999, 999) };
				var again = BaseBuilderQueueEvalCA.PartitionNearFirst(cells, near, out var againPartition, buffer);
				Assert.That(again, Is.SameAs(buffer));
				Assert.That(again, Is.EqualTo(result));
				Assert.That(againPartition, Is.EqualTo(partition));
			}

			var list = Grid();
			var one = BaseBuilderQueueEvalCA.PartitionNearFirst(list, null, out var none);
			Assert.That(none, Is.EqualTo(0), "no near set = one run");
			Assert.That(one, Is.EqualTo(list));

			var nearBuffer = new HashSet<CPos> { new(999, 999) };
			var refilled = BaseBuilderQueueEvalCA.NearBaseCells(new[] { new CPos(10, 10) }, 3, nearBuffer);
			Assert.That(refilled, Is.SameAs(nearBuffer));
			Assert.That(refilled.SetEquals(NearTen()), Is.True, "the buffer is cleared before it is refilled");
		}

		[Test]
		public void TheEngineLegalCellOutsideTheNearRunIsStillFound()
		{
			// a non-Building provider, an unseen ally or BuildAnywhere makes a cell legal that no known base tile explains: the preferred run does not hold it, the rest run does
			var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
			var legalFar = new CPos(19, 10);
			Assert.That(NearTen().Contains(legalFar), Is.False);
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			var found = BaseBuilderQueueEvalCA.AdvanceSearch(stream, partition, Aim, BaseBuilderQueueEvalCA.FrontierDistanceSq(Frontier, Aim), true, 16, c => c == legalFar, c => Footprint(c, (0, 0)), stats);
			Assert.That(found, Is.EqualTo(legalFar));
			Assert.That(stats.Yielded, Is.False);
		}

		[Test]
		public void ARunPastTheCutoffHandsOverToTheRestRunWithoutSpendingTheBudget()
		{
			// both near cells are too far from the aim to advance (past the geometric cutoff): they cost nothing and the rest run is searched from its start
			var cells = Grid();
			var near = new HashSet<CPos> { new(0, 0), new(1, 0) };
			var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(cells, near, out var partition);
			Assert.That(partition, Is.EqualTo(2));
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			var found = BaseBuilderQueueEvalCA.AdvanceSearch(stream, partition, Aim, BaseBuilderQueueEvalCA.FrontierDistanceSq(Frontier, Aim), true, 16, c => c == new CPos(19, 10), c => Footprint(c, (0, 0)), stats);
			Assert.That(found, Is.EqualTo(new CPos(19, 10)));
			Assert.That(stats.Scanned, Is.LessThanOrEqualTo(3), "the far near-run cells were not examined");
		}

		[Test]
		public void TheCutoffIsIntegerMathThatNeverExcludesACellThatCanAdvance()
		{
			// frontier 10 from the aim, footprint reach 4: an origin 13 away with a tile 4 closer advances (tile at 9 < 10); the floor roots + 2 give a cutoff of 16 (256) that holds it
			var origin = new CPos(Aim.X - 13, Aim.Y);
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			var found = BaseBuilderQueueEvalCA.AdvanceSearch(new[] { origin }, 0, Aim, 100, true, 16, _ => true, c => Footprint(c, (0, 0), (4, 0)), stats);
			Assert.That(found, Is.EqualTo(origin));

			var eval = Source(Dir + "BaseBuilderQueueEvalCA.cs");
			var start = eval.IndexOf("public static CPos? AdvanceSearch(", StringComparison.Ordinal);
			var body = eval.Substring(start, eval.IndexOf("CB1: the opening's barracks-first policy window", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Not.Contain("Math.Pow").And.Not.Contain("Math.Sqrt").And.Not.Contain("double"), "a sim decision: no floating point");
			Assert.That(body, Does.Contain("Exts.ISqrt(frontierSq) + Exts.ISqrt(reachSq) + 2"));
			Assert.That(body, Does.Contain("(long)cutoffRoot * cutoffRoot"));
		}

			static bool AdvancesAtAim(CPos cell) => BaseBuilderQueueEvalCA.AdvancesFrontierSq(Footprint(cell, (0, 0)), 100, Aim);

			// the verdict the caller parks on: the whole stream was walked and every refusal is static
			[Test]
			public void ExhaustionIsOneFullWalkOfBothRunsAndIsProvenWhenEveryRefusalIsStatic()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var root = Exts.ISqrt(100) + Exts.ISqrt(16) + 2;
				var cutoffSq = (long)root * root;
				var expected = stream.Count(c => (c - Aim).LengthSquared <= cutoffSq);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				var scanned = 0;
				var visits = 0;
				CPos? found;
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				do
				{
					found = CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 10, builds, out stats);
					scanned += stats.Scanned;
					visits++;
					if (stats.Yielded)
						Assert.That(stats.Outcome, Is.EqualTo(Outcome.YieldBudget), "nothing was refused dynamically: the only reason to come back is the budget");
				}
				while (stats.Yielded);

				Assert.That(found, Is.Null);
				Assert.That(stats.Outcome, Is.EqualTo(Outcome.ProvenExhausted));
				Assert.That(scanned, Is.EqualTo(expected), "every cell that can advance was examined once, near run and rest run: no confirming second pass");
				Assert.That(visits, Is.EqualTo((expected + 9) / 10), "latency = candidates / budget");
				Assert.That(builds[0], Is.EqualTo(1), "the stream was ordered once for the whole generation");
				Assert.That(cache.Has, Is.False, "the verdict drops the stream");
				Assert.That(cache.State.Blocked, Is.Empty);
				Assert.That(cache.State.Pending, Is.Empty);
		#if CAMEO_DEV_LOGGING
				Assert.That(cache.Visits, Is.EqualTo(visits), "the DEV visits-to-exhaustion");
		#endif
			}

			[Test]
			public void AHarvesterThatVacatesARejectedCellLetsALaterVisitFindItAndNothingParksMeanwhile()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var blocked = stream[2];
				Assert.That(AdvancesAtAim(blocked), Is.True, "a cell that can advance");
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				Func<CPos, bool> dynamicRefusal = c => c == blocked;

				// visit 1 walks the whole stream: a harvester stands on `blocked` (a refusal that can lift), every other refusal is static (terrain)
				Assert.That(CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v1, dynamicRefusal), Is.Null);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked), "no verdict: the target is not parked");
				Assert.That(v1.Yielded, Is.True);
				Assert.That(cache.Has, Is.True);
				Assert.That(cache.State.Blocked, Is.EqualTo(new[] { 2 }));

				// visit 2: it is still there; only that cell is tested again, not the stream
				var calls = 0;
				Assert.That(CachedVisit(cache, "powr", key, stream, partition, c =>
				{
					calls++;
					return false;
				}, c => Footprint(c, (0, 0)), 1000, builds, out var v2, dynamicRefusal), Is.Null);
				Assert.That(v2.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked));
				Assert.That(calls, Is.EqualTo(1));
				Assert.That(v2.Revalidated, Is.EqualTo(1));

				// visit 3: the harvester left
				var found = CachedVisit(cache, "powr", key, stream, partition, c => c == blocked, c => Footprint(c, (0, 0)), 1000, builds, out var v3, dynamicRefusal);
				Assert.That(found, Is.EqualTo(blocked));
				Assert.That(v3.Outcome, Is.EqualTo(Outcome.Found));
				Assert.That(v3.Scanned, Is.EqualTo(1));
				Assert.That(cache.Has, Is.False);
				Assert.That(builds[0], Is.EqualTo(1), "the stream was never rebuilt");
			}

			[Test]
			public void ARefusalThatStopsBeingDynamicEndsInTheVerdictOnlyThen()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var blocked = stream[2];
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v1, c => c == blocked);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked));

				// the cell is now refused for a static reason (an own building's footprint changed the terrain test): nothing is left that could still turn legal
				Assert.That(CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v2, _ => false), Is.Null);
				Assert.That(v2.Outcome, Is.EqualTo(Outcome.ProvenExhausted));
				Assert.That(v2.Yielded, Is.False, "the verdict: the caller may park");
				Assert.That(cache.Has, Is.False);
			}

			// Opus F1(b) (CR-013 successor 4): a temporary obstruction holds WITHOUT a verdict for CrawlNoAdvanceParkTicks after the first full walk, and then ends in the proven verdict (the target parks, which recovers).
			// Visits every 25 ticks; the caller does nothing else (no READY watchdog, no base-cell fallback: see also the ablated-watchdog test).
			[Test]
			public void AnObstructionHoldsWithoutAVerdictForTheBoundAfterTheFirstFullWalkAndThenParks()
			{
				const int Bound = 3000;
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();

				// a parked army on ten cells that can advance; a unit also stands on a cell that cannot (never recorded: it cannot win anyway)
				var obstructed = stream.Where(AdvancesAtAim).Take(10).ToHashSet();
				var nonAdvancing = stream.First(c => !AdvancesAtAim(c));
				obstructed.Add(nonAdvancing);

				long now = 1000;
				long walkEnd = -1;
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				var heldVisits = 0;
				do
				{
					Assert.That(TimedVisit(cache, key, stream, partition, _ => false, 128, builds, now, Bound, out stats, obstructed.Contains), Is.Null);
					if (walkEnd < 0 && stats.Outcome == Outcome.TemporarilyBlocked)
						walkEnd = now;

					if (stats.Yielded)
					{
						heldVisits++;
						Assert.That(walkEnd < 0 || now - walkEnd < Bound, Is.True, "no verdict before the bound: tick " + now);
						now += 25;
					}
				}
				while (stats.Yielded && heldVisits < 1000);

				Assert.That(stats.Outcome, Is.EqualTo(Outcome.ProvenExhausted), "the bound turns the hold into the proven verdict");
				Assert.That(stats.Cause, Is.EqualTo("blocked_timeout"));
				Assert.That(now - walkEnd, Is.InRange(Bound, Bound + 25), "at the bound, not a visit later");
				Assert.That(cache.Has, Is.False, "the verdict drops the stream: after the park the next search is a fresh generation");
				Assert.That(cache.State.Blocked, Is.Empty);
				Assert.That(builds[0], Is.EqualTo(1));
			}

			[Test]
			public void ABlockedCellThatFreesBeforeTheBoundIsStillFound()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				var blocked = stream.Where(AdvancesAtAim).First();
				long now = 0;
				for (var visit = 0; visit < 100; visit++, now += 25)
					Assert.That(TimedVisit(cache, key, stream, partition, _ => false, 128, builds, now, 3000, out _, c => c == blocked), Is.Null);

				Assert.That(TimedVisit(cache, key, stream, partition, c => c == blocked, 128, builds, now, 3000, out var last, c => c == blocked), Is.EqualTo(blocked));
				Assert.That(last.Outcome, Is.EqualTo(Outcome.Found));
			}

			[Test]
			public void MoreBlockedCellsThanTheStateHoldsCannotBeProvenSoThePassRestartsUntilTheBoundParks()
			{
				const int Bound = 3000;
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				Assert.That(stream.Count(AdvancesAtAim), Is.GreaterThan(BaseBuilderQueueEvalCA.CrawlSearchState.BlockedCap), "the fixture overflows the cap");
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				var sawOverflow = false;
				long now = 0;
				long overflowAt = -1;
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				var visits = 0;
				do
				{
					Assert.That(TimedVisit(cache, key, stream, partition, _ => false, 128, builds, now, Bound, out stats, _ => true), Is.Null);
					Assert.That(cache.State.Blocked.Count, Is.LessThanOrEqualTo(BaseBuilderQueueEvalCA.CrawlSearchState.BlockedCap));
					if (stats.Cause == "blocked_overflow" && overflowAt < 0)
					{
						overflowAt = now;
						sawOverflow = true;
					}

					if (stats.Yielded)
					{
						Assert.That(overflowAt < 0 || now - overflowAt < Bound, Is.True, "no verdict before the bound: visit " + visits);
						now += 25;
					}

					visits++;
				}
				while (stats.Yielded && visits < 2000);

				Assert.That(sawOverflow, Is.True, "an overflowed pass is reset, not believed");
				Assert.That(stats.Outcome, Is.EqualTo(Outcome.ProvenExhausted));
				Assert.That(stats.Cause, Is.EqualTo("overflow_timeout").Or.EqualTo("pass_timeout"), "the overflow clock ends it");
				Assert.That(now - overflowAt, Is.InRange(Bound, Bound + 25));
				Assert.That(cache.Has, Is.False);
			}

			// Opus F2: with ready_watchdog_all ablated nothing else ends a perpetual yield, so the bound alone must. Every visit holds (the sweep returns CrawlHold); count the held visits and require a verdict.
			[Test]
			public void WithTheReadyWatchdogAblatedAPermanentObstructionStillReachesAVerdictWithinTheBound()
			{
				const int Bound = 3000;
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				var obstructed = stream.Where(AdvancesAtAim).Take(3).ToHashSet();
				long now = 0;
				var held = 0;
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				do
				{
					TimedVisit(cache, key, stream, partition, _ => false, 128, builds, now, Bound, out stats, obstructed.Contains);
					if (stats.Yielded)
						held++;

					now += 25;
				}
				while (stats.Yielded && held < 100000);

				Assert.That(stats.Outcome, Is.EqualTo(Outcome.ProvenExhausted));
				Assert.That(held, Is.LessThanOrEqualTo(Bound / 25 + 30), "a bounded number of held visits: the queue is never stalled for ever");
			}

			[Test]
			public void TheFirstPassIsNeverCutAndAnIdleGapRestartsTheClock()
			{
				const int Bound = 50;
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				var blocked = stream.Where(AdvancesAtAim).First();

				// a slow first pass (budget 5, one visit per 25 ticks) lasts far longer than the bound, and no visit of it may end in a verdict
				long now = 0;
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				var passVisits = 0;
				do
				{
					TimedVisit(cache, key, stream, partition, _ => false, 5, builds, now, Bound, out stats, c => c == blocked);
					Assert.That(stats.Outcome, Is.Not.EqualTo(Outcome.ProvenExhausted), "first pass, tick " + now);
					now += 25;
					passVisits++;
				}
				while (stats.Outcome == Outcome.YieldBudget && passVisits < 1000);

				Assert.That(passVisits * 25, Is.GreaterThan(Bound), "the fixture's first pass outlasts the bound");
				Assert.That(stats.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked));

				// the crawl is not asked for for a long time: that idle gap is not blocked time, the clock restarts
				now += 10 * Bound;
				TimedVisit(cache, key, stream, partition, _ => false, 128, builds, now, Bound, out stats, c => c == blocked);
				Assert.That(stats.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked), "after the idle gap");
				now += Bound;
				TimedVisit(cache, key, stream, partition, _ => false, 128, builds, now, Bound, out stats, c => c == blocked);
				Assert.That(stats.Outcome, Is.EqualTo(Outcome.ProvenExhausted), "the bound after the restart");
			}

			[Test]
			public void NoBoundMeansTheEarlierBehaviourAndRowOffNeverTimesOut()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				var obstructed = stream.Where(AdvancesAtAim).Take(10).ToHashSet();
				for (var visit = 0; visit < 300; visit++)
				{
					CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 128, builds, out var stats, obstructed.Contains);
					Assert.That(stats.Outcome, Is.Not.EqualTo(Outcome.ProvenExhausted), "bound 0: " + visit);
				}

				Assert.That(cache.Has, Is.True);
				Assert.That(cache.State.Blocked.Count, Is.EqualTo(10));
			}

			// Opus F1(a)/(c) (successor 4): a Building-trait obstacle (tree, rock, civilian or enemy building) far from the base is STATIC: the first full walk is already the proven verdict.
			[Test]
			public void AStaticBuildingObstacleOnTheWayEndsInTheProvenVerdictOnTheFirstFullWalk()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				var obstructed = stream.Where(AdvancesAtAim).Take(100).ToHashSet();
				Assert.That(obstructed.Count, Is.GreaterThan(BaseBuilderQueueEvalCA.CrawlSearchState.BlockedCap), "more than the state could hold: a temporary reading would overflow");

				// the placement test refuses on those cells (refusedBy 1), the terrain accepts, but a building stands there
				Func<CPos, bool> dynamicRefusal = c => obstructed.Contains(c) && BaseBuilderQueueEvalCA.RefusalCanLift(1, () => true, () => true, () => true);
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				var visits = 0;
				do
				{
					CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 128, builds, out stats, dynamicRefusal);
					visits++;
				}
				while (stats.Yielded && visits < 100);

				Assert.That(stats.Outcome, Is.EqualTo(Outcome.ProvenExhausted));
				Assert.That(stats.Cause, Is.Not.EqualTo("blocked_overflow"));
				Assert.That(cache.State.Blocked, Is.Empty);
				Assert.That(cache.Has, Is.False);
			}

			[Test]
			public void ARefusalLiftsOnlyForAGapOrAnOccupantThatCanLeaveOnACellThatWouldOtherwiseBeLegal()
			{
				var calls = new List<string>();
				bool Probe(int refusedBy, bool terrain, bool building, bool others)
				{
					calls.Clear();
					return BaseBuilderQueueEvalCA.RefusalCanLift(refusedBy,
						() =>
						{
							calls.Add("terrain");
							return terrain;
						},
						() =>
						{
							calls.Add("building");
							return building;
						},
						() =>
						{
							calls.Add("others");
							return others;
						});
				}

				Assert.That(Probe(3, false, true, false), Is.True, "the own-building gap lifts when an own building goes");
				Assert.That(calls, Is.Empty);
				Assert.That(Probe(1, true, false, true), Is.True, "a unit on clear terrain, adjacency and distance fine: it leaves");
				Assert.That(calls, Is.EqualTo(new[] { "terrain", "building", "others" }), "lazy, cheapest test first");
				Assert.That(Probe(1, false, false, true), Is.False, "terrain never lifts");
				Assert.That(calls, Is.EqualTo(new[] { "terrain" }));
				Assert.That(Probe(1, true, true, true), Is.False, "a building stands there: static");
				Assert.That(calls, Is.EqualTo(new[] { "terrain", "building" }), "the adjacency test (the engine's, the costly one) is not run for it");
				Assert.That(Probe(1, true, false, false), Is.False, "the cell fails adjacency or the distance requirement anyway: the blocker leaving would not legalise it");
				Assert.That(Probe(2, true, false, true), Is.False, "an adjacency refusal lifts only through a provider event");
				Assert.That(Probe(0, true, false, true), Is.False);
			}

			[Test]
			public void AProviderIsTrackedLikeTheEnginesAdjacencyRuleCountsIt()
			{
				Assert.That(BaseBuilderQueueEvalCA.CountsAsProvider(true, false, false, false), Is.True, "an own actor of any kind: allybuild and view are irrelevant");
				Assert.That(BaseBuilderQueueEvalCA.CountsAsProvider(false, true, true, true), Is.True, "an allied one with allybuild on and in view");
				Assert.That(BaseBuilderQueueEvalCA.CountsAsProvider(false, true, false, true), Is.False, "allybuild off: the engine ignores it (Opus F5)");
				Assert.That(BaseBuilderQueueEvalCA.CountsAsProvider(false, true, true, false), Is.False, "an unseen ally building is never read (fog); the engine test still counts it");
				Assert.That(BaseBuilderQueueEvalCA.CountsAsProvider(false, false, true, true), Is.False, "an enemy or neutral actor never");
			}

			[Test]
			public void AStaticRefusalBehindTheCursorIsNeverRetriedSoTheResumedExhaustionIsProvenAndParks()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var key = Key();
				CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v1);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.YieldBudget));

				Assert.That(CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v2), Is.Null);
				Assert.That(v2.StartIndex, Is.EqualTo(v1.NextIndex));
				Assert.That(v2.Outcome, Is.EqualTo(Outcome.ProvenExhausted), "the resumed walk found only static refusals: proven, no second pass");
				Assert.That(v2.Cause, Is.EqualTo("exhausted_after_resume"));
				Assert.That(v2.Yielded, Is.False);
				Assert.That(cache.Has, Is.False);

				// the frontier already stands on the aim: for good
				var atAim = new BaseBuilderQueueEvalCA.CrawlSearchStats();
				Assert.That(BaseBuilderQueueEvalCA.AdvanceSearch(stream, partition, Aim, 0, true, 16, _ => true, c => Footprint(c, (0, 0)), atAim), Is.Null);
				Assert.That(atAim.Outcome, Is.EqualTo(Outcome.ProvenExhausted));
			}

			[Test]
			public void ASpentBudgetIsAYieldAndNeverTheVerdictThatParks()
			{
				var cells = Enumerable.Range(0, 300).Select(i => new CPos(i, 3)).ToList();
				var start = 0;
				var outcomes = new List<Outcome>();
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				do
				{
					stats = new BaseBuilderQueueEvalCA.CrawlSearchStats { StartIndex = start };
					Assert.That(BaseBuilderQueueEvalCA.AdvanceSearch(cells, 0, Aim, 100, false, 16, _ => false, _ => new[] { new CPos(19, 10) }, stats), Is.Null);
					outcomes.Add(stats.Outcome);
					start = stats.NextIndex;
				}
				while (stats.Yielded);

				Assert.That(outcomes, Is.EqualTo(new[] { Outcome.YieldBudget, Outcome.YieldBudget, Outcome.ProvenExhausted }), "128 + 128 + the rest: only the last visit may park");
			}

		[Test]
		public void TheSearchKeyChangesWithEveryInputAndIgnoresTheOrderOfTheTileLists()
		{
			var baseKey = Key();
			Assert.That(SameKey(Key(), baseKey), Is.True);
			Assert.That(SameKey(Key(variant: 1), baseKey), Is.False, "variant");
			Assert.That(SameKey(Key(footprintX: 1), baseKey), Is.False, "footprint");
			Assert.That(SameKey(Key(providers: new[] { new CPos(12, 10), new CPos(11, 10) }), baseKey), Is.False, "a moved provider with an equal count");
			Assert.That(SameKey(Key(frontierSq: 81), baseKey), Is.False, "the frontier distance");
			Assert.That(SameKey(Key(aim: new CPos(21, 10)), baseKey), Is.False, "aim");
			Assert.That(SameKey(Key(anchor: new CPos(9, 10)), baseKey), Is.False, "centre");
			Assert.That(SameKey(Key(min: 1), baseKey), Is.False, "min radius");
			Assert.That(SameKey(Key(max: 51), baseKey), Is.False, "max radius");
			Assert.That(SameKey(Key(flags: 1), baseKey), Is.False, "flags");

			var a = BaseBuilderQueueEvalCA.SearchKey(0, new[] { new CPos(0, 0) }, new[] { new CPos(1, 2), new CPos(3, 4) }, 100, Aim, Aim, 0, 5, 3);
			var b = BaseBuilderQueueEvalCA.SearchKey(0, new[] { new CPos(0, 0) }, new[] { new CPos(3, 4), new CPos(1, 2) }, 100, Aim, Aim, 0, 5, 3);
			Assert.That(SameKey(b, a), Is.True, "the same set in another order is the same generation");

			// the search reads the frontier only through its distance to the aim: another tile set with the same distance is the same key
			Assert.That(BaseBuilderQueueEvalCA.FrontierDistanceSq(new[] { new CPos(10, 10), new CPos(0, 0) }, Aim), Is.EqualTo(BaseBuilderQueueEvalCA.FrontierDistanceSq(Frontier, Aim)));
		}

		[Test]
		public void OnlyTheProviderTilesInRangeCountAndAFarAllyChangesNothing()
		{
			var centre = new CPos(10, 10);
			var radius = 20;
			var tiles = new[] { new CPos(30, 10), new CPos(31, 10), new CPos(10, 30), new CPos(-10, -10), new CPos(-11, 10), new CPos(10, -10), new CPos(10, 10), new CPos(10, 10) };
			var inRange = BaseBuilderQueueEvalCA.ProvidersInRange(tiles, centre, radius);
			Assert.That(inRange, Is.EqualTo(new[] { new CPos(-10, -10), new CPos(10, -10), new CPos(10, 10), new CPos(10, 30), new CPos(30, 10) }), "Chebyshev radius 20, sorted by X then Y, no duplicates");

			var near = BaseBuilderQueueEvalCA.ProvidersInRange(Providers10, centre, 60);
			var withFarAlly = BaseBuilderQueueEvalCA.ProvidersInRange(Providers10.Append(new CPos(500, 500)), centre, 60);
			Assert.That(SameKey(BaseBuilderQueueEvalCA.SearchKey(0, new[] { new CPos(0, 0) }, near, 100, Aim, centre, 0, 50, 3),
				BaseBuilderQueueEvalCA.SearchKey(0, new[] { new CPos(0, 0) }, withFarAlly, 100, Aim, centre, 0, 50, 3)), Is.True, "an ally far across the map is not in the key");
		}

		[Test]
		public void TheStreamCacheResumesOnlyTheSameGenerationAndNeverSkipsAcrossAChange()
		{
			var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
			var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
			var builds = new[] { 0 };
			var key = Key();

			// visit 1: nothing legal, the budget runs out: a yield, the stream and the cursor are kept
			Assert.That(CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v1), Is.Null);
			Assert.That(v1.Yielded, Is.True);
			Assert.That(v1.StartIndex, Is.EqualTo(0));
			Assert.That(v1.CacheHit, Is.False);
			Assert.That(cache.Has, Is.True);
#if CAMEO_DEV_LOGGING
			Assert.That(cache.Generation, Is.EqualTo(1));
#endif

			// visit 2, same inputs: the cached stream, resumed at the cursor, no re-ordering
			CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v2);
			Assert.That(v2.CacheHit, Is.True);
			Assert.That(v2.StartIndex, Is.EqualTo(v1.NextIndex));
			Assert.That(builds[0], Is.EqualTo(1));

			// a cell AHEAD of the cursor that becomes legal between visits is found on the resume
			var ahead = stream[v2.NextIndex + 3];
			var foundAhead = CachedVisit(cache, "powr", key, stream, partition, c => c == ahead, c => Footprint(c, (0, 0)), 128, builds, out var v3);
			Assert.That(foundAhead, Is.EqualTo(ahead));
			Assert.That(v3.StartIndex, Is.EqualTo(v2.NextIndex));
			Assert.That(cache.Has, Is.False, "a verdict drops the stream");

			// a changed variant (another footprint, hence another key) starts over at 0: the cell the old cursor had passed is found
			CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out _);
			var first = stream[0];
			var foundAgain = CachedVisit(cache, "powr", Key(variant: 1, footprintX: 1), stream, partition, c => c == first, c => Footprint(c, (0, 0)), 5, builds, out var v4);
			Assert.That(v4.CacheHit, Is.False);
			Assert.That(v4.StartIndex, Is.EqualTo(0), "never skips across a changed key");
			Assert.That(foundAgain, Is.EqualTo(first));

			// the same holds for another frontier distance, another footprint, another aim and another item (provider tiles are events, see the provider tests)
			var changes = new[]
			{
				(Key(frontierSq: 81), "powr"),
				(Key(footprintX: 2), "powr"),
				(Key(aim: new CPos(21, 10)), "powr"),
				(Key(), "barr"),
			};
			foreach (var changed in changes)
			{
				CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var seed);
				Assert.That(seed.Yielded, Is.True);
				CachedVisit(cache, changed.Item2, changed.Item1, stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var after);
				Assert.That(after.CacheHit, Is.False);
				Assert.That(after.StartIndex, Is.EqualTo(0), "a changed input resets the cursor");
			}
		}

			[Test]
			public void AnAlliedBuildingThatCannotReachAnyExaminedCellRestartsNothing()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v1);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.YieldBudget));

				// an ally's tile far from every candidate: an event, nothing within reach of an examined cell, the generation and the cursor stay
				var far = new CPos(60, 60);
				CachedVisit(cache, "powr", Key(providers: Providers10.Append(far).ToArray()), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v2);
				Assert.That(v2.CacheHit, Is.True);
				Assert.That(v2.StartIndex, Is.EqualTo(v1.NextIndex));
				Assert.That(v2.Revalidated, Is.EqualTo(0));
				Assert.That(builds[0], Is.EqualTo(1));

				// and it is gone again: still the same generation
				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v3);
				Assert.That(v3.CacheHit, Is.True);
				Assert.That(v3.StartIndex, Is.EqualTo(v2.NextIndex));
				Assert.That(builds[0], Is.EqualTo(1));
			}

			[Test]
			public void AnAlliedProviderTileThatLegalisesAnEarlierCellIsFoundWithoutRestartingTheSearch()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v1);
				Assert.That(v1.NextIndex, Is.EqualTo(5));

				// the ally's new building leaves a provider tile on a cell the cursor already passed; the engine now accepts that cell (adjacency was the refusal, which is static: only the event can lift it)
				var early = stream[1];
				Assert.That(AdvancesAtAim(early), Is.True);
				var found = CachedVisit(cache, "powr", Key(providers: Providers10.Append(early).ToArray()), stream, partition, c => c == early, c => Footprint(c, (0, 0)), 5, builds, out var v2);
				Assert.That(found, Is.EqualTo(early));
				Assert.That(v2.StartIndex, Is.EqualTo(v1.NextIndex), "the cursor was kept");
				Assert.That(v2.Revalidated, Is.GreaterThan(0));
				Assert.That(builds[0], Is.EqualTo(1));
				Assert.That(cache.Has, Is.False);
			}

			[Test]
			public void AnAllyThatKeepsBuildingNeitherRestartsNorStarvesTheSearch()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var providers = new List<CPos>(Providers10);
				var starts = new List<int>();
				var visits = 0;
				CPos? found;
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				do
				{
					// a new allied tile every visit for 40 visits, each inside the already examined near run
					if (visits < 40)
					{
						var tile = new CPos(7 + visits % 7, 7 + visits / 7 % 7);
						if (!providers.Contains(tile))
							providers.Add(tile);
					}

					found = CachedVisit(cache, "powr", Key(providers: providers.ToArray()), stream, partition, _ => false, c => Footprint(c, (0, 0)), 10, builds, out stats);
					starts.Add(stats.StartIndex);
					visits++;
				}
				while (stats.Yielded && visits < 600);

				Assert.That(found, Is.Null);
				Assert.That(stats.Outcome, Is.EqualTo(Outcome.ProvenExhausted), "the search finishes: revalidation spends at most half the budget while the walk is unfinished");
				Assert.That(visits, Is.LessThan(400));
				Assert.That(builds[0], Is.EqualTo(1), "one generation for the whole time");
				Assert.That(starts, Is.Ordered, "the cursor only moves forward");
			}

			// Terra FIX_STATIC (successor 4): the tracked provider tiles are only what the bot may read. A removed tracked tile never drops a Blocked cell: an untracked provider (a non-Building actor of the engine's
			// rule, an unseen ally building) or BuildAnywhere can still serve it, and the engine's own test, which the retest runs, decides. Counterexample of ee891b8f: a BuildAnywhere cell blocked by a moving unit,
			// the tracked provider removed, the entry dropped, the unit leaves, the exhausted walk parked although a legal cell existed.
			[Test]
			public void ARemovedTrackedProviderNeverDropsABlockedCellSoAnUntrackedProviderOrBuildAnywhereStillServesIt()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var blocked = stream[0];
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v1, c => c == blocked);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked));
				Assert.That(cache.State.Blocked, Is.EqualTo(new[] { 0 }));

				// the tracked base next to it is destroyed: no tracked tile is left. The unit is still on the cell and the engine would still accept it once the unit leaves
				// (an untracked provider serves it): the entry is RETAINED and tested again, not dropped
				var noProviders = Array.Empty<CPos>();
				Assert.That(CachedVisit(cache, "powr", Key(providers: noProviders), stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v2, c => c == blocked), Is.Null);
				Assert.That(v2.CacheHit, Is.True, "a removed tile is no new generation");
				Assert.That(v2.Revalidated, Is.EqualTo(1), "retained and tested by the engine, not dropped");
				Assert.That(v2.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked), "no verdict while a legal cell may appear");

				// the unit leaves: the cell is found although no tracked provider reaches it
				var found = CachedVisit(cache, "powr", Key(providers: noProviders), stream, partition, c => c == blocked, c => Footprint(c, (0, 0)), 1000, builds, out var v3, c => c == blocked);
				Assert.That(found, Is.EqualTo(blocked));
				Assert.That(v3.Outcome, Is.EqualTo(Outcome.Found));
				Assert.That(builds[0], Is.EqualTo(1));
			}

			// ... and a retained cell the engine no longer accepts for a static reason (the adjacency rule now fails: nothing serves it) leaves the list on its own at the retest, so retention costs no stall.
			[Test]
			public void ARetainedCellThatTheEngineNowRefusesForAStaticReasonLeavesTheListOnItsOwn()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var blocked = stream[0];
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v1, c => c == blocked);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked));

				Assert.That(CachedVisit(cache, "powr", Key(providers: Array.Empty<CPos>()), stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v2, _ => false), Is.Null);
				Assert.That(v2.Revalidated, Is.EqualTo(1));
				Assert.That(v2.Outcome, Is.EqualTo(Outcome.ProvenExhausted), "tested once, refused for a static reason, not recorded again: the proven verdict");
			}

			// Terra FIX_STATIC: an OMITTED provider (a non-Building own actor, now tracked like the engine counts it) that ADDS a tile after the whole stream was walked requeues the cells it may serve,
			// including a cell the walk had refused for adjacency (static, never in Blocked): there is an event to find it, and the search is not restarted.
			[Test]
			public void AnOmittedProviderTileAddedAfterTheFullWalkRequeuesTheAdjacencyRefusedCellItServes()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var parkedUnit = stream.Where(AdvancesAtAim).First();
				var early = stream.Where(AdvancesAtAim).Skip(40).First();

				// the whole stream is walked in one visit: `early` is refused for adjacency (static), `parkedUnit` is a unit (dynamic); the generation stays alive, Walked
				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var v1, c => c == parkedUnit);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.TemporarilyBlocked));
				Assert.That(cache.State.Walked, Is.True);
				Assert.That(cache.State.Blocked, Does.Not.Contain(stream.IndexOf(early)), "an adjacency refusal is not a blocked cell");

				// a provider the key did not know appears next to `early`: the engine accepts it now
				var found = CachedVisit(cache, "powr", Key(providers: Providers10.Append(early).ToArray()), stream, partition, c => c == early, c => Footprint(c, (0, 0)), 1000, builds, out var v2, c => c == parkedUnit);
				Assert.That(found, Is.EqualTo(early));
				Assert.That(v2.CacheHit, Is.True, "an event, not a restart");
				Assert.That(builds[0], Is.EqualTo(1));
			}

			// Terra FIX_STATIC: BuildAnywhere bypasses the adjacency rule, so its toggle is part of the generation key (flag bit 3): every adjacency verdict of the old generation is void.
			[Test]
			public void ABuildAnywhereToggleStartsANewGeneration()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v1);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.YieldBudget));
				CachedVisit(cache, "powr", Key(flags: 3 | 8), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v2);
				Assert.That(v2.CacheHit, Is.False);
				Assert.That(v2.StartIndex, Is.EqualTo(0), "never skips across the toggle");
				Assert.That(builds[0], Is.EqualTo(2));
			}

			// Opus F3: the watchdog and the base-cell fallback never touch the crawl state, proven at runtime on the cache: a yield, the fallback places the building elsewhere (the cache is not called),
			// the next visit resumes at the same cursor with the same blocked set and the same stream.
			[Test]
			public void AYieldThenTheBaseCellFallbackThenTheNextVisitResumesAtTheSameCursorWithTheSameBlockedSet()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var blocked = stream[1];
				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v1, c => c == blocked);
				Assert.That(v1.Outcome, Is.EqualTo(Outcome.YieldBudget));
				var blockedBefore = cache.State.Blocked.ToArray();
				Assert.That(blockedBefore, Is.EqualTo(new[] { 1 }));

				// (the watchdog placed the READY building at a base cell: findPos for BuildingType.Building ran, which never reaches the crawl cache)
				Assert.That(cache.Has, Is.True);
				Assert.That(cache.State.Blocked.ToArray(), Is.EqualTo(blockedBefore));

				CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v2, c => c == blocked);
				Assert.That(v2.CacheHit, Is.True);
				Assert.That(v2.StartIndex, Is.EqualTo(v1.NextIndex), "the same cursor");
				Assert.That(cache.State.Blocked.ToArray(), Is.EqualTo(blockedBefore));
				Assert.That(builds[0], Is.EqualTo(1), "the same stream");
			}

			// One visit as the manager runs it: the variant is DRAWN every visit, a live generation pins its own (TryPinVariant), only a new generation takes the draw.
			static CPos? PinnedVisit(BaseBuilderQueueEvalCA.CrawlStreamCache cache, IReadOnlyList<CPos> stream, int partition, int draw, Func<CPos, bool> legal, int budget, int[] builds, bool pin,
				out BaseBuilderQueueEvalCA.CrawlSearchStats stats, out int usedVariant)
			{
				var key = Key(variant: draw, footprintX: draw);
				usedVariant = draw;
				if (pin && cache.TryPinVariant("powr", key, out var pinned) && pinned != draw)
				{
					usedVariant = pinned;
					key = Key(variant: pinned, footprintX: pinned);
				}

				return CachedVisit(cache, "powr", key, stream, partition, legal, c => Footprint(c, (0, 0)), budget, builds, out stats);
			}

			[Test]
			public void AlternatingVariantDrawsStillReachALateSiteBecauseTheGenerationPinsItsVariant()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var late = stream[partition + 20]; // a legal, advancing cell in the rest run, several 5-candidate visits in
				Assert.That(AdvancesAtAim(late), Is.True);
				var draws = new[] { 0, 1, 0, 1, 1, 0, 1, 0, 0, 1 };

				// without the pin every visit whose draw differs from the last restarts at the first candidates: the starvation Terra named
				var unpinnedCache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var unpinnedBuilds = new[] { 0 };
				CPos? unpinnedFound = null;
				for (var visit = 0; visit < 30; visit++)
				{
					unpinnedFound = PinnedVisit(unpinnedCache, stream, partition, visit % 2, c => c == late, 5, unpinnedBuilds, false, out var u, out _) ?? unpinnedFound;
					Assert.That(u.StartIndex, Is.EqualTo(0), "alternating draws restart the scan at the first candidates (visit " + visit + ")");
				}

				Assert.That(unpinnedFound, Is.Null, "never reaches the late site");

				// with the pin the generation keeps its variant, the cursor only moves forward and the late site is reached
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var starts = new List<int>();
				var used = new List<int>();
				CPos? found = null;
				for (var visit = 0; visit < 30 && found == null; visit++)
				{
					found = PinnedVisit(cache, stream, partition, draws[visit % draws.Length], c => c == late, 5, builds, true, out var stats, out var variant);
					starts.Add(stats.StartIndex);
					used.Add(variant);
				}

				Assert.That(found, Is.EqualTo(late));
				Assert.That(builds[0], Is.EqualTo(1), "one generation, the stream ordered once");
				Assert.That(starts, Is.Ordered, "the cursor only moves forward");
				Assert.That(starts.Last(), Is.GreaterThan(partition), "it walked into the rest run");
				Assert.That(used.Distinct().Count(), Is.EqualTo(1), "the whole generation used ONE variant, whatever was drawn");
				Assert.That(used[0], Is.EqualTo(draws[0]), "the first draw started the generation");
				Assert.That(cache.Has, Is.False, "found: the generation ends");

				// the next generation takes a fresh draw again
				PinnedVisit(cache, stream, partition, 1, _ => false, 5, builds, true, out _, out var next);
				Assert.That(next, Is.EqualTo(1), "nothing live: the draw is taken");
			}

			[Test]
			public void AlternatingVariantDrawsStillReachTheProvenVerdict()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				var visits = 0;
				CPos? found;
				BaseBuilderQueueEvalCA.CrawlSearchStats stats;
				do
				{
					found = PinnedVisit(cache, stream, partition, visits % 2, _ => false, 5, builds, true, out stats, out _);
					visits++;
				}
				while (stats.Yielded && visits < 400);

				Assert.That(found, Is.Null);
				Assert.That(stats.Outcome, Is.EqualTo(Outcome.ProvenExhausted), "the verdict is reached: the target may park");
				Assert.That(visits, Is.LessThan(400));
				Assert.That(builds[0], Is.EqualTo(1));
			}

			[Test]
			public void AnotherChangedInputEndsThePinSoTheNewGenerationTakesTheFreshDraw()
			{
				var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
				var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
				var builds = new[] { 0 };
				CachedVisit(cache, "powr", Key(variant: 0, footprintX: 0), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out _);

				Assert.That(cache.TryPinVariant("powr", Key(variant: 1, footprintX: 1), out var pinned), Is.True);
				Assert.That(pinned, Is.EqualTo(0));
				Assert.That(cache.TryPinVariant("powr", Key(variant: 1, footprintX: 1, aim: new CPos(21, 10)), out var other), Is.False, "another aim: not this generation");
				Assert.That(other, Is.EqualTo(1), "the fresh draw");
				Assert.That(cache.TryPinVariant("powr", Key(variant: 1, footprintX: 1, frontierSq: 81), out _), Is.False, "another frontier distance");
				Assert.That(cache.TryPinVariant("barr", Key(variant: 1, footprintX: 1), out _), Is.False, "another item");
				Assert.That(cache.TryPinVariant("powr", Key(variant: 1, footprintX: 1, providers: new[] { new CPos(10, 10), new CPos(11, 10), new CPos(12, 10) }), out var grown), Is.True, "an added provider tile keeps the generation");
				Assert.That(grown, Is.EqualTo(0));
				Assert.That(cache.TryPinVariant("powr", Key(variant: 1, footprintX: 1, providers: new[] { new CPos(10, 10) }), out var shrunk), Is.True, "so does a removed one: provider tiles are events, not identity");
				Assert.That(shrunk, Is.EqualTo(0));

				// the manager keeps drawing every visit (the RNG stream is unchanged) and pins only after the draw
				var manager = Source(Dir + "BaseBuilderQueueManagerCA.cs");
				var draw = manager.IndexOf("actorVariant = BotRng.For(player, nameof(BaseBuilderQueueManagerCA)).Next(buildingVariantInfo.Actors.Length + 1);", StringComparison.Ordinal);
				var pin = manager.IndexOf("crawlStream.TryPinVariant(actorType, inputs.Key, out var pinnedVariant) && pinnedVariant != actorVariant", StringComparison.Ordinal);
				Assert.That(draw, Is.GreaterThan(0));
				Assert.That(pin, Is.GreaterThan(draw), "the draw happens first and its result is replaced by the pin");
				Assert.That(manager, Does.Contain("buildingVariantInfo?.Actors != null && crawlStream.TryPinVariant("), "only a building with variants is re-resolved");
			}

			[Test]
			public void TheCutoffNeverExcludesACellThatCanAdvanceAndSurvivesTheLargestInts()
			{
				// boundary inclusion: over random frontiers, aims and footprints every cell that can advance lies inside the integer cutoff (the exact bound is F + R, the floor roots plus 2 over-include it)
				var rng = new Random(2013);
				for (var round = 0; round < 300; round++)
				{
					var aim = new CPos(rng.Next(5, 35), rng.Next(5, 35));
					var frontier = new[] { new CPos(rng.Next(0, 40), rng.Next(0, 40)) };
					var offsets = new List<(int X, int Y)> { (0, 0) };
					for (var k = rng.Next(0, 4); k > 0; k--)
						offsets.Add((rng.Next(-4, 5), rng.Next(-4, 5)));

					var offsetArray = offsets.ToArray();
					var frontierSq = BaseBuilderQueueEvalCA.FrontierDistanceSq(frontier, aim);
					var reachSq = offsetArray.Max(o => o.X * o.X + o.Y * o.Y);
					var root = Exts.ISqrt(frontierSq) + Exts.ISqrt(reachSq) + 2;
					var cutoffSq = (long)root * root;
					for (var x = -5; x < 46; x++)
						for (var y = -5; y < 46; y++)
						{
							var cell = new CPos(x, y);
							if (BaseBuilderQueueEvalCA.AdvancesFrontierSq(Footprint(cell, offsetArray), frontierSq, aim))
								Assert.That((cell - aim).LengthSquared, Is.LessThanOrEqualTo(cutoffSq), $"round {round}: {cell} can advance but lies outside the cutoff");
						}
				}

				// no overflow: a frontier of 2e9 and a reach of 2e9 (the roots add up to 89444, whose square needs a long); the far cell is still found, nothing throws
				var far = new CPos(40000, 0);
				var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
				Assert.That(BaseBuilderQueueEvalCA.AdvanceSearch(new[] { far }, 0, new CPos(0, 0), 2_000_000_000, true, 2_000_000_000, _ => true, c => Footprint(c, (0, 0)), stats), Is.EqualTo(far));
				Assert.That(stats.Outcome, Is.EqualTo(Outcome.Found));

				// no frontier evidence: no cutoff at all
				Assert.That(BaseBuilderQueueEvalCA.AdvanceSearch(new[] { far }, 0, new CPos(0, 0), int.MaxValue, true, int.MaxValue, _ => true, c => Footprint(c, (0, 0)), new BaseBuilderQueueEvalCA.CrawlSearchStats()), Is.EqualTo(far));
			}

			[Test]
			public void TheWatchdogAndTheBaseCellFallbackNeverTouchTheCrawlState()
			{
				// the READY watchdog places the building at a base cell: that is NOT crawl progress. It neither drops the stream, nor resets the cursor, nor parks the target.
				var manager = Source(Dir + "BaseBuilderQueueManagerCA.cs");
				var hold = manager.IndexOf("// BASE-06: after the watchdog ticks the READY building is placed at a base cell", StringComparison.Ordinal);
				Assert.That(hold, Is.GreaterThan(0));
				var holdEnd = manager.IndexOf("type = BuildingType.Building;", hold, StringComparison.Ordinal);
				Assert.That(holdEnd, Is.GreaterThan(hold));
				Assert.That(manager.Substring(hold, holdEnd - hold), Does.Not.Contain("crawlStream").And.Not.Contain("CrawlLinkNoAdvance").And.Not.Contain("crawlSearchYield"));

				var yieldHold = manager.IndexOf("if (crawlSearchYield)\n", StringComparison.Ordinal);
				// The removed REFSCAN comment is replaced by the following placement-return anchor.
				var yieldEnd = manager.IndexOf("return FinishReadyPlacement(bot, queue, currentBuilding, actorInfo, plugInfo, type, location,", yieldHold, StringComparison.Ordinal);
				Assert.That(yieldHold, Is.GreaterThan(0));
				Assert.That(yieldEnd, Is.GreaterThan(yieldHold));
				var watchdogBlock = manager.Substring(yieldHold, yieldEnd - yieldHold);
				Assert.That(watchdogBlock, Does.Contain("type = BuildingType.Building;"));
				Assert.That(watchdogBlock, Does.Not.Contain("crawlStream").And.Not.Contain("CrawlLinkNoAdvance"), "the watchdog placement leaves the cached stream, the cursor and the park state alone");

				// the plain Building placement the watchdog re-chooses with never reads the crawl search
				var building = manager.IndexOf("case BuildingType.Building:", manager.IndexOf("case BuildingType.BaseCrawl:", StringComparison.Ordinal), StringComparison.Ordinal);
				var buildingEnd = manager.IndexOf("// Can't find a build location", building, StringComparison.Ordinal);
				Assert.That(manager.Substring(building, buildingEnd - building), Does.Not.Contain("crawlStream").And.Not.Contain("CrawlLinkNoAdvance"));
			}

			[Test]
			public void SwitchOffIsTheMasterPathAndAReleaseBuildCarriesNoDevCounters()
			{
				var manager = Source(Dir + "BaseBuilderQueueManagerCA.cs");

				// row off: no stats object, so findPos takes the plain loop that never touches the stream cache, the refusal classification or the counters
				Assert.That(manager, Does.Contain("else if (advanceFrontier != null && advanceStats != null)"));
				var elseIf = manager.IndexOf("else if (advanceFrontier != null && advanceStats != null)", StringComparison.Ordinal);
				var plain = manager.IndexOf("foreach (var cell in cells)\n\t\t\t\t{\n\t\t\t\t\tif (!BaseBuilderQueueEvalCA.PlacementCellAdmitted(", elseIf, StringComparison.Ordinal);
				var plainEnd = manager.IndexOf("return (cell, center, actorVariant);", plain, StringComparison.Ordinal);
				Assert.That(plain, Is.GreaterThan(elseIf));
				Assert.That(plainEnd, Is.GreaterThan(plain));
				Assert.That(manager.Substring(plain, plainEnd - plain), Does.Not.Contain("crawlStream").And.Not.Contain("refusedBy").And.Not.Contain("Missed(").And.Not.Contain("advanceStats"));
				Assert.That(manager, Does.Contain("var searchStats = advanceSearch\n"));
				Assert.That(manager, Does.Contain("? new BaseBuilderQueueEvalCA.CrawlSearchStats()\n"));

				// every counter lives in a DEV-logging block: an official release has none of them
				var eval = Source(Dir + "BaseBuilderQueueEvalCA.cs");
				foreach (var field in new[] { "public int Generation;", "public int Visits;", "public long OrderingUs;", "public long ElapsedUs;", "public long SortUs;", "public long PartitionUs;",
					"public long GenerationUs;", "public long KeyCompareUs;", "public long LegalityUs;", "public long RevalidationUs;", "public int Generation { get; private set; }", "public int Visits { get; private set; }",
					"public long KeyCompareUs { get; private set; }", "public long GenerationUs { get; private set; }" })
					AssertInDevBlock(eval, field);

				foreach (var use in new[] { "advanceStats.SortUs = ", "advanceStats.PartitionUs = ", "advanceStats.KeyCompareUs = ", "advanceStats.GenerationUs = ", "advanceStats.Generation = ", "advanceStats.Visits = ", "advanceStats.OrderingUs = ",
					"static string CrawlSearchLine(" })
					AssertInDevBlock(manager, use);

		#if !CAMEO_DEV_LOGGING
				foreach (var name in new[] { "Generation", "Visits", "OrderingUs", "ElapsedUs", "SortUs", "PartitionUs", "GenerationUs", "KeyCompareUs", "LegalityUs", "RevalidationUs" })
					Assert.That(typeof(BaseBuilderQueueEvalCA.CrawlSearchStats).GetField(name), Is.Null, "stats." + name + " exists only in a DEV build");

				foreach (var name in new[] { "Generation", "Visits", "KeyCompareUs", "GenerationUs" })
					Assert.That(typeof(BaseBuilderQueueEvalCA.CrawlStreamCache).GetProperty(name), Is.Null, "cache." + name + " exists only in a DEV build");
		#endif
			}

		[Test]
		public void ThePrecomputedAdvanceTestIsTheOriginalOne()
		{
			var rng = new Random(77);
			for (var i = 0; i < 300; i++)
			{
				var aim = new CPos(rng.Next(0, 40), rng.Next(0, 40));
				var frontier = Enumerable.Range(0, rng.Next(0, 4)).Select(_ => new CPos(rng.Next(0, 40), rng.Next(0, 40))).ToArray();
				var tiles = Enumerable.Range(0, rng.Next(1, 4)).Select(_ => new CPos(rng.Next(0, 40), rng.Next(0, 40))).ToArray();
				Assert.That(BaseBuilderQueueEvalCA.AdvancesFrontierSq(tiles, BaseBuilderQueueEvalCA.FrontierDistanceSq(frontier, aim), aim),
					Is.EqualTo(BaseBuilderQueueEvalCA.AdvancesFrontier(tiles, frontier, aim)), "case " + i);
			}
		}

		[Test]
		public void TheRowIsOffByDefaultWiredAndArmedOnlyForTheGenericPlanner()
		{
			var info = new ExpansionPlannerBotModuleInfo();
			Assert.That(info.CrawlAdvanceSearch, Is.False, "off in code");
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_advance_search"));
			Assert.That(Source(Dir + "AblationIds.CrawlSearch.cs"), Does.Contain("\"crawl_advance_search\""));

			var provider = Source("mods/CA/Traits/BotModules/IBotExpansionTargetProvider.cs");
			Assert.That(provider, Does.Contain("bool CrawlAdvanceSearch => false;"), "fakes and the classic provider keep the single-candidate search");

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("bool CrawlAdvanceSearchOn => Info.CrawlAdvanceSearch && CrawlAdvanceOnlyOn && !ablateCrawlSearch.Off(player, AblationIds.CrawlAdvanceSearch);"), "needs crawl_advance_only");
			Assert.That(planner, Does.Contain("bool IBotExpansionTargetProvider.CrawlAdvanceSearch => CrawlAdvanceSearchOn;"));

			var manager = Source(Dir + "BaseBuilderQueueManagerCA.cs");
			Assert.That(manager, Does.Contain("var advanceSearch = advanceOnly && frontierTiles.Count > 0 && crawlLaw.CrawlAdvanceSearch;"));
			Assert.That(manager, Does.Contain("advanceFrontier: frontierTiles, advanceStats: searchStats)"), "the predicate goes INTO the candidate search");
			Assert.That(manager, Does.Contain("if (!actorInfo.HasTraitInfo<GivesBuildableAreaInfo>())"), "evaluated on the resolved variant (actorInfo is reassigned for a variant above)");
			Assert.That(manager, Does.Contain("cell => bi.Tiles(cell), advanceStats, BaseBuilderQueueEvalCA.CrawlSearchBudget,"), "the footprint of the resolved variant");
			Assert.That(manager, Does.Contain("advanceOnly && frontierTiles.Count > 0 ? 0 : baseBuilder.Info.MinBaseRadius, baseBuilder.Info.BaseCrawlRadius, bypassAdvisor: crawlLaw != null);"), "row off = the old call, unchanged");

			// the park fires only when the search found nothing: the same no-advance branch, which the search now reaches only when no legal cell advances
			var crawlCase = manager.IndexOf("case BuildingType.BaseCrawl:", StringComparison.Ordinal);
			var parkBranch = manager.IndexOf("if (advanceOnly && !(advanceSearch ? toward.Location != null :", crawlCase, StringComparison.Ordinal);
			Assert.That(parkBranch, Is.GreaterThan(crawlCase));

			// a yield returns BEFORE the park branch (and its base-cell fallback): no CrawlLinkNoAdvance on a spent budget; the sweep holds the building
			var yieldBranch = manager.IndexOf("if (searchStats.Yielded)", crawlCase, StringComparison.Ordinal);
			Assert.That(yieldBranch, Is.GreaterThan(crawlCase));
			Assert.That(yieldBranch, Is.LessThan(parkBranch), "the yield returns before the park");
			Assert.That(manager.Substring(yieldBranch, parkBranch - yieldBranch), Does.Contain("crawlSearchYield = true;").And.Contain("return (null, null, 0);").And.Not.Contain("CrawlLinkNoAdvance"));
			Assert.That(manager, Does.Contain("if (crawlSearchYield)\n\t\t\t\t\t\t{"), "the sweep holds a yielded building");
			Assert.That(manager, Does.Contain("BotQueueTransitionKind.Held, BotQueueTransitionReason.CrawlHold);\n\t\t\t\t\t\t\t\treturn false;"), "no failure budget is spent on a yield");
			Assert.That(manager, Does.Contain("crawlSearchYield = false;"), "reset per placement attempt");
			// successor 2 (Terra FIX on 480ea102): the cursor and the sorted, partitioned stream live in one per-generation cache keyed by the FULL search inputs; the near-base cells are a priority run, never a filter
			Assert.That(manager, Does.Contain("readonly BaseBuilderQueueEvalCA.CrawlStreamCache crawlStream = new();"));
			Assert.That(manager, Does.Contain("BaseBuilderQueueEvalCA.SearchKey(actorVariant, bi.Tiles(origin), providers, frontierSq, target, center, minRange, maxRange,"));
			Assert.That(manager, Does.Contain("BaseBuilderQueueEvalCA.ProvidersInRange(CrawlProviderTiles(area, producer), center, maxRange + area.Adjacent + reach)"), "only the providers that can matter, the engine's rule");
			Assert.That(manager, Does.Contain("BaseBuilderQueueEvalCA.NearBaseCells(providers, requiresArea.Adjacent + reach, crawlStream.NearBuffer)"), "the near-base expansion over those only, into a reused buffer");
			Assert.That(manager, Does.Contain("crawlStream.Resolve(actorType, searchKey,"));
			Assert.That(manager, Does.Contain("BaseBuilderQueueEvalCA.PartitionNearFirst(ordered, near, out var firstRun, crawlStream.StreamBuffer)"));
			Assert.That(manager, Does.Contain("crawlStream.Finish(advanceStats, world.WorldTick, baseBuilder.RefineryLawProvider()?.CrawlSearchBoundTicks ?? 0);"), "only a cell, the proven exhaustion or the liveness bound drops the stream; every other outcome keeps it");
			// successor (Orchestrator ruling, option b): the pinned text "crawlStream.State);" was replaced by 3fa1d1e7 (clear-plan hold). Assert the intent: the cache state and the clear-plan hold ride one AdvanceSearch call.
				var clearPlanHold = manager.IndexOf("ClearPlanHold(cell, bi.Tiles(cell))", StringComparison.Ordinal);
				var clearPlanStart = manager.LastIndexOf("BaseBuilderQueueEvalCA.AdvanceSearch(", clearPlanHold, StringComparison.Ordinal);
				var clearPlanCall = manager.Substring(clearPlanStart, manager.IndexOf(");", clearPlanHold, StringComparison.Ordinal) - clearPlanStart);
				Assert.That(clearPlanCall, Does.Contain("crawlStream.State,").And.Contain("ClearPlanHold(cell, bi.Tiles(cell))"), "the cache owns the blocked and pending lists, and the clear-plan hold reaches the same search");
			Assert.That(manager, Does.Contain("cell => BaseBuilderQueueEvalCA.RefusalCanLift(refusedBy,"), "only a refusal that can lift with no change of the key is dynamic");
			Assert.That(manager, Does.Contain("() => StaticallyPlaceable(cell, bi),").And.Contain("() => BuildingStands(cell, bi),"));
			Assert.That(manager, Does.Contain("requiresArea != null ? requiresArea.Adjacent + reach : -1,"), "the provider reach of the resolved variant");
			AssertInDevBlock(manager, "advanceStats.Generation = crawlStream.Generation;");
			AssertInDevBlock(manager, "advanceStats.Visits = crawlStream.Visits;");
			var evalSource = Source(Dir + "BaseBuilderQueueEvalCA.cs");
			AssertInDevBlock(evalSource, "public int Generation { get; private set; }");
			AssertInDevBlock(evalSource, "public int Visits { get; private set; }");
			Assert.That(manager, Does.Not.Contain("cells.Where(nc =>"), "no exclusion prefilter");
			Assert.That(manager, Does.Not.Contain("CrawlCursorStart").And.Not.Contain("CrawlCursorStore"), "no count-keyed cursor");

			// DEV-only lines: the rejection cause and the engine acceptance
			AssertInDevBlock(manager, "CrawlSearchLine(searchStats)");
			AssertInDevBlock(manager, "CRAWL-SEARCH {searchStats.Outcome}");
			AssertInDevBlock(manager, "var orderingStart = System.Diagnostics.Stopwatch.GetTimestamp();");
			AssertInDevBlock(manager, "CRAWL-ACCEPT");
			AssertInDevBlock(manager, "CRAWL-REFUSED");
			AssertInDevBlock(manager, "CrawlPlacementCheck();");
			AssertInDevBlock(manager, "CrawlPlacementNote(currentBuilding.Item, location.Value);");

			var node = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes.Single(n => n.Key == "ExpansionPlannerBotModule");
			Assert.That(node.Value.Nodes.Any(n => n.Key == "CrawlAdvanceSearch" && n.Value.Value == "true"), Is.True, "armed for the generic planner (genericbot-gated; classic has no planner)");
		}

		// CR-013 successor 4 wiring pins (the behaviour itself is tested on the cache above): the tracked providers follow the engine's rule, the liveness bound is the park knob, no hidden state decides a class.
		[Test]
		public void TheProviderSetFollowsTheEnginesRuleTheBoundIsTheParkKnobAndNoHiddenActorClassifiesACell()
		{
			var manager = Source(Dir + "BaseBuilderQueueManagerCA.cs");
			var start = manager.IndexOf("List<CPos> CrawlProviderTiles(RequiresBuildableAreaInfo rba, Actor producer)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var providerFn = manager.Substring(start, manager.IndexOf("// Cameo (building spacing): every cell within", start, StringComparison.Ordinal) - start);
			Assert.That(providerFn, Does.Contain("foreach (var a in world.ActorsHavingTrait<GivesBuildableArea>())"), "every actor with the trait, not only the buildings of the sweep's cache");
			Assert.That(providerFn, Does.Contain("g.Info.OnlyAllowPlacementFromSelf && a != producer"), "the engine's producer rule");
			Assert.That(providerFn, Does.Contain("rba.AreaTypes.Overlaps(g.AreaTypes)"));
			Assert.That(providerFn, Does.Contain("a.OccupiesSpace?.OccupiedCells()"), "a non-Building provider counts, by its occupied cells");
			Assert.That(providerFn, Does.Contain("mapBuildRadius.AllyBuildRadiusEnabled"), "allied tiles only with allybuild on (Opus F5)");
			Assert.That(providerFn, Does.Contain("ally && allyBuild && a.CanBeViewedByPlayer(player)"), "an unseen ally building is never read");
			Assert.That(manager, Does.Contain("var buildAnywhere = player.PlayerActor.Trait<DeveloperMode>().BuildAnywhere;"));
			Assert.That(manager, Does.Contain("| (buildAnywhere ? 8 : 0));"), "a BuildAnywhere toggle is a key flag");
			Assert.That(manager, Does.Contain("distanceToBaseIsImportant && !buildAnywhere ? actorInfo.TraitInfoOrDefault<RequiresBuildableAreaInfo>() : null"), "no provider is relevant while it is on");

			var stands = manager.Substring(manager.IndexOf("bool BuildingStands(CPos cell, BuildingInfo bi)", StringComparison.Ordinal), 900);
			Assert.That(stands, Does.Contain("a.Owner != player && a.CanBeViewedByPlayer(player)"), "an own building is no static obstacle; a building out of view is never classified from hidden state");

			var eval = Source(Dir + "BaseBuilderQueueEvalCA.cs");
			Assert.That(eval, Does.Not.Contain("DropUnserved"), "no cell is dropped for lack of a tracked provider");
			Assert.That(Source("mods/CA/Traits/BotModules/IBotExpansionTargetProvider.cs"), Does.Contain("int CrawlSearchBoundTicks => 0;"), "fakes and the classic provider have no bound");
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"),
				Does.Contain("int IBotExpansionTargetProvider.CrawlSearchBoundTicks => CrawlAdvanceSearchOn ? Math.Max(1, Info.CrawlNoAdvanceParkTicks) : 0;"), "the bound is the park knob, only with the row on");
		}

		// every occurrence of the marker lies between an "#if CAMEO_DEV_LOGGING" and its "#endif"
		static void AssertInDevBlock(string text, string marker)
		{
			var at = text.IndexOf(marker, StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0), marker);
			while (at >= 0)
			{
				var open = text.LastIndexOf("#if CAMEO_DEV_LOGGING", at, StringComparison.Ordinal);
				var close = text.LastIndexOf("#endif", at, StringComparison.Ordinal);
				Assert.That(open, Is.GreaterThan(close), marker + " at " + at + " must sit inside a DEV-logging block");
				at = text.IndexOf(marker, at + 1, StringComparison.Ordinal);
			}
		}
	}
}
