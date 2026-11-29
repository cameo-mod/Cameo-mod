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
			BaseBuilderQueueEvalCA.AdvanceSearch(cells, aim, BaseBuilderQueueEvalCA.FrontierDistanceSq(frontier, aim), sorted, reachSq, legal, footprint, stats);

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
					result = BaseBuilderQueueEvalCA.AdvanceSearch(sorted, aim, frontierSq, true, reachSq, legalSet.Contains, c => Footprint(c, offsetArray), stats, budget);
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
				var once = BaseBuilderQueueEvalCA.AdvanceSearch(sorted, aim, frontierSq, true, reachSq, legalSet.Contains, c => Footprint(c, offsetArray), new BaseBuilderQueueEvalCA.CrawlSearchStats(), int.MaxValue);
				Assert.That(once, Is.EqualTo(expected), "round " + round);
			}
		}

		[Test]
		public void TheNearBaseStreamKeepsEveryCellTheEngineAdjacencyRuleCanAccept()
		{
			// the engine (BuildingInfo.IsCloseEnoughToBase): some footprint tile within `adjacent` (Chebyshev, or circular) of a tile of a buildable-area building. The stream may drop only cells that rule rejects.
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
			Assert.That(manager, Does.Contain("StartIndex = CrawlCursorStart(actorType, anchor, crawlAim.Value, frontierTiles.Count)"), "the search resumes from the stored cursor");
			Assert.That(manager, Does.Contain("CrawlCursorStore(searchStats, actorType, anchor, crawlAim.Value, frontierTiles.Count);"));

			// the stream keeps only cells the engine adjacency rule can accept, filtered BEFORE the sort and only under the row, only when the base distance matters
			Assert.That(manager, Does.Contain("if (advanceFrontier != null && advanceStats != null && distanceToBaseIsImportant)\n\t\t\t\tcells = cells.Where(nc => advanceNear == null || advanceNear.Contains(nc));"));
			Assert.That(manager, Does.Contain("NearBaseCells(OwnBuildableAreaTiles(true), buildableArea.Adjacent + BaseBuilderQueueEvalCA.FootprintReach(bi.Tiles(origin), origin))"));
			Assert.That(manager.IndexOf("cells = cells.Where(nc =>", StringComparison.Ordinal), Is.LessThan(manager.IndexOf("cells = sortMax ? cells.OrderByDescending", StringComparison.Ordinal)), "filter before the sort");

			// DEV-only lines: the rejection cause and the engine acceptance
			AssertInDevBlock(manager, "CrawlSearchLine(searchStats)");
			AssertInDevBlock(manager, "CRAWL-SEARCH yield");
			AssertInDevBlock(manager, "Stopwatch.GetTimestamp()");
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
