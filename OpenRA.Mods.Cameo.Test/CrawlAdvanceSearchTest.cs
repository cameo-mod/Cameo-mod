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

namespace OpenRA.Mods.Cameo.Test
{
	// CR-013 (ChatGPT review 02, Orchestrator 11-29): the crawl search returned ONE candidate (the legal cell nearest the aim by origin) and only then tested the advance, on the nominal footprint
	// while findPos may have resolved a placement variant. A non-advancing first cell parked the field for 3000 ticks. Row crawl_advance_search: the forward test runs inside the candidate search.
	[TestFixture]
	public sealed class CrawlAdvanceSearchTest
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
			a.Fixed.SequenceEqual(b.Fixed) && a.Providers.SequenceEqual(b.Providers);

		static CPos? CachedVisit(BaseBuilderQueueEvalCA.CrawlStreamCache cache, string item, BaseBuilderQueueEvalCA.CrawlSearchKey key, IReadOnlyList<CPos> ordered, int partition, Func<CPos, bool> legal,
			Func<CPos, IEnumerable<CPos>> footprint, int budget, int[] builds, out BaseBuilderQueueEvalCA.CrawlSearchStats stats)
		{
			stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			stats.CacheHit = cache.Resolve(item, key, () =>
			{
				builds[0]++;
				return (ordered, partition);
			}, out var stream, out var streamPartition, out var start);
			stats.StartIndex = start;
			var found = BaseBuilderQueueEvalCA.AdvanceSearch(stream, streamPartition, Aim, BaseBuilderQueueEvalCA.FrontierDistanceSq(Frontier, Aim), true, 16, legal, footprint, stats, budget);
			cache.Finish(stats, found.HasValue);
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

		[Test]
		public void ExhaustionMeansBothRunsWereWalkedTwiceOnceTheCursorWasResumed()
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
			var sawConfirm = false;
			CPos? found;
			BaseBuilderQueueEvalCA.CrawlSearchStats stats;
			do
			{
				found = CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 10, builds, out stats);
				scanned += stats.Scanned;
				visits++;
				sawConfirm |= stats.Cause == "confirm_pass";
			}
			while (stats.Yielded);

			Assert.That(found, Is.Null);
			Assert.That(sawConfirm, Is.True, "the exhaustion of a resumed pass was not believed");
			Assert.That(scanned, Is.EqualTo(2 * expected), "every cell that can advance was examined, near run and rest run, in the pass and again in the confirming pass");
			Assert.That(visits, Is.EqualTo(2 * ((expected + 9) / 10)), "latency = 2 x candidates / budget");
			Assert.That(builds[0], Is.EqualTo(1), "the stream was ordered once for the whole generation, confirming pass included");
			Assert.That(cache.Has, Is.False, "the confirmed verdict drops the stream");
			Assert.That(cache.Confirming, Is.False);
			Assert.That(stats.Cause, Is.AnyOf("no_legal_cell", "exhausted_after_resume"));
#if CAMEO_DEV_LOGGING
			Assert.That(cache.Visits, Is.EqualTo(visits), "the DEV visits-to-exhaustion");
#endif
		}

		[Test]
		public void ACellBehindTheCursorThatBecomesLegalBetweenVisitsIsFoundAndNothingParks()
		{
			// units, harvesters or another queue's buildings are not in the key: a cell the cursor passed while it was blocked may be free visits later
			var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
			var behind = stream[2];
			var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
			var builds = new[] { 0 };
			var key = Key();

			// visit 1: everything blocked, the budget runs out after 5 candidates
			Assert.That(CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v1), Is.Null);
			Assert.That(v1.Yielded, Is.True);

			// the blocker on `behind` leaves. Visit 2 resumes at the cursor and walks the rest of the stream: nothing (the cell is behind it). Not believed: a yield, no park, the cursor back at 0
			Assert.That(CachedVisit(cache, "powr", key, stream, partition, c => c == behind, c => Footprint(c, (0, 0)), 1000, builds, out var v2), Is.Null);
			Assert.That(v2.StartIndex, Is.EqualTo(v1.NextIndex));
			Assert.That(v2.Yielded, Is.True, "an exhaustion from a resumed cursor is a yield, never the verdict that parks the target");
			Assert.That(v2.Cause, Is.EqualTo("confirm_pass"));
			Assert.That(cache.Has, Is.True);
			Assert.That(cache.Confirming, Is.True);

			// visit 3: the confirming pass from 0 finds it
			var foundBehind = CachedVisit(cache, "powr", key, stream, partition, c => c == behind, c => Footprint(c, (0, 0)), 1000, builds, out var v3);
			Assert.That(v3.StartIndex, Is.EqualTo(0));
			Assert.That(foundBehind, Is.EqualTo(behind), "found: no park");
			Assert.That(v3.Yielded, Is.False);
			Assert.That(cache.Has, Is.False);
			Assert.That(builds[0], Is.EqualTo(1), "the stream was not rebuilt");
		}

		[Test]
		public void OnlyAConfirmingPassThatAlsoComesUpEmptyIsTheVerdictThatParks()
		{
			var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
			var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
			var builds = new[] { 0 };
			var key = Key();
			CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out _);
			CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var resumed);
			Assert.That(resumed.Cause, Is.EqualTo("confirm_pass"));
			Assert.That(CachedVisit(cache, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var confirm), Is.Null);
			Assert.That(confirm.StartIndex, Is.EqualTo(0));
			Assert.That(confirm.Yielded, Is.False, "the verdict: the caller parks");
			Assert.That(cache.Has, Is.False);
			Assert.That(cache.Confirming, Is.False);

			// a pass that began at 0 and exhausted inside one visit needs no confirmation: nothing was resumed
			var fresh = new BaseBuilderQueueEvalCA.CrawlStreamCache();
			Assert.That(CachedVisit(fresh, "powr", key, stream, partition, _ => false, c => Footprint(c, (0, 0)), 1000, builds, out var whole), Is.Null);
			Assert.That(whole.StartIndex, Is.EqualTo(0));
			Assert.That(whole.Yielded, Is.False);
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

			// the same holds for a moved provider (equal count), another frontier distance, a removed provider and another item
			var changes = new[]
			{
				(Key(providers: new[] { new CPos(12, 10), new CPos(11, 10) }), "powr"),
				(Key(frontierSq: 81), "powr"),
				(Key(providers: new[] { new CPos(10, 10) }), "powr"),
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
		public void AnAddedProviderTileKeepsTheCursorSoAnAllyBuildingCannotKeepResettingTheSearch()
		{
			var stream = BaseBuilderQueueEvalCA.PartitionNearFirst(Grid(), NearTen(), out var partition);
			var cache = new BaseBuilderQueueEvalCA.CrawlStreamCache();
			var builds = new[] { 0 };
			CachedVisit(cache, "powr", Key(), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var v1);
			Assert.That(v1.Yielded, Is.True);

			// an ally places a building every visit: the provider set only grows, the stream and the cursor are kept and the search keeps advancing
			var grown = new List<CPos>(Providers10);
			var start = v1.NextIndex;
			for (var visit = 0; visit < 4; visit++)
			{
				grown.Add(new CPos(12 + visit, 10));
				CachedVisit(cache, "powr", Key(providers: grown.ToArray()), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var vn);
				Assert.That(vn.CacheHit, Is.True, "visit " + visit);
				Assert.That(vn.StartIndex, Is.EqualTo(start), "the cursor is kept over an added provider tile");
				start = vn.NextIndex;
			}

			Assert.That(builds[0], Is.EqualTo(1), "never rebuilt");
			Assert.That(start, Is.GreaterThan(v1.NextIndex + 15), "progress: the search was not reset to the same first candidates");

			// a provider tile that is gone (destroyed), or moved, is not an addition: a new generation
			CachedVisit(cache, "powr", Key(providers: grown.Skip(1).ToArray()), stream, partition, _ => false, c => Footprint(c, (0, 0)), 5, builds, out var removed);
			Assert.That(removed.CacheHit, Is.False);
			Assert.That(removed.StartIndex, Is.EqualTo(0));

			Assert.That(BaseBuilderQueueEvalCA.CrawlStreamCache.OnlyGrew(new[] { new CPos(1, 1) }, new[] { new CPos(1, 1), new CPos(2, 2) }), Is.True);
			Assert.That(BaseBuilderQueueEvalCA.CrawlStreamCache.OnlyGrew(new[] { new CPos(1, 1), new CPos(3, 3) }, new[] { new CPos(1, 1), new CPos(2, 2) }), Is.False);
			Assert.That(BaseBuilderQueueEvalCA.CrawlStreamCache.OnlyGrew(Array.Empty<CPos>(), new[] { new CPos(2, 2) }), Is.True, "from nothing to something is a growth");
			Assert.That(BaseBuilderQueueEvalCA.CrawlStreamCache.OnlyGrew(new[] { new CPos(1, 1) }, Array.Empty<CPos>()), Is.False);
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
			Assert.That(manager, Does.Contain("bi.Tiles(cell), advanceStats);"), "the footprint of the resolved variant");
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
			Assert.That(manager, Does.Contain("BaseBuilderQueueEvalCA.ProvidersInRange(OwnBuildableAreaTiles(true), center, maxRange + requiresArea.Adjacent + reach)"), "only the providers that can matter");
			Assert.That(manager, Does.Contain("BaseBuilderQueueEvalCA.NearBaseCells(providers, requiresArea.Adjacent + reach, crawlStream.NearBuffer)"), "the near-base expansion over those only, into a reused buffer");
			Assert.That(manager, Does.Contain("crawlStream.Resolve(actorType, searchKey,"));
			Assert.That(manager, Does.Contain("BaseBuilderQueueEvalCA.PartitionNearFirst(ordered, near, out var firstRun, crawlStream.StreamBuffer)"));
			Assert.That(manager, Does.Contain("crawlStream.Finish(advanceStats, found.HasValue);"), "an exhaustion from a resumed cursor becomes a confirming pass, not a park");
			AssertInDevBlock(manager, "advanceStats.Generation = crawlStream.Generation;");
			AssertInDevBlock(manager, "advanceStats.Visits = crawlStream.Visits;");
			var evalSource = Source(Dir + "BaseBuilderQueueEvalCA.cs");
			AssertInDevBlock(evalSource, "public int Generation { get; private set; }");
			AssertInDevBlock(evalSource, "public int Visits { get; private set; }");
			Assert.That(manager, Does.Not.Contain("cells.Where(nc =>"), "no exclusion prefilter");
			Assert.That(manager, Does.Not.Contain("CrawlCursorStart").And.Not.Contain("CrawlCursorStore"), "no count-keyed cursor");

			// DEV-only lines: the rejection cause and the engine acceptance
			AssertInDevBlock(manager, "CrawlSearchLine(searchStats)");
			AssertInDevBlock(manager, "CRAWL-SEARCH yield");
			AssertInDevBlock(manager, "var orderingStart = System.Diagnostics.Stopwatch.GetTimestamp();");
			AssertInDevBlock(manager, "CRAWL-ACCEPT");
			AssertInDevBlock(manager, "CRAWL-REFUSED");
			AssertInDevBlock(manager, "CrawlPlacementCheck();");
			AssertInDevBlock(manager, "CrawlPlacementNote(currentBuilding.Item, location.Value);");

			var node = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes.Single(n => n.Key == "ExpansionPlannerBotModule");
			Assert.That(node.Value.Nodes.Any(n => n.Key == "CrawlAdvanceSearch" && n.Value.Value == "true"), Is.True, "armed for the generic planner (genericbot-gated; classic has no planner)");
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
