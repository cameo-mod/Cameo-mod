using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class DefenseLaneCrawlIntegrationTest
	{
		static string Logic(string suffix) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
			"mods", "CA", "Traits", "BotModules", "BotModuleLogic", "BaseBuilderQueueManagerCA" + suffix + ".cs")).Replace("\r\n", "\n");

		[TestCase(FootprintCellType.Occupied)]
		[TestCase(FootprintCellType.OccupiedPassable)]
		[TestCase(FootprintCellType.OccupiedUntargetable)]
		[TestCase(FootprintCellType.OccupiedPassableTransitOnly)]
		public void APlannedTailBlocksOnlyTheOverlappingVariant(FootprintCellType tail)
		{
			var origin = new CPos(7, 9);
			var shape = new Dictionary<CVec, FootprintCellType>
			{
				[new CVec(0, 0)] = FootprintCellType.Occupied,
				[new CVec(1, 0)] = FootprintCellType.Empty,
				[new CVec(2, 0)] = tail
			}.ToFrozenDictionary();
			var plan = new HashSet<CPos> { new CPos(8, 9) };
			Assert.That(BaseBuilderBotModuleCA.OverlapsCrawlPlan(plan, shape, origin), Is.False);
			plan.Add(new CPos(9, 9));
			Assert.That(BaseBuilderBotModuleCA.OverlapsCrawlPlan(plan, shape, origin), Is.True);
			Assert.That(BaseBuilderBotModuleCA.OverlapsCrawlPlan(plan, shape, new CPos(7, 8)), Is.False);
			plan.Clear();
			Assert.That(BaseBuilderBotModuleCA.OverlapsCrawlPlan(plan, shape, origin), Is.False);
		}

		[Test]
		public void ATemporaryExclusionSurvivesYieldButCannotProveSaturation()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(4, 5, 2, 1) };
			var seen = new HashSet<CPos>();
			var plan = new HashSet<CPos> { new CPos(4, 5) };
			var rejected = false;
			bool Legal(CPos cell)
			{
				if (cell.X != 4)
					return false;

				rejected |= plan.Contains(cell);
				return !plan.Contains(cell);
			}

			var first = PlaceAnywhereCA.Scan(rects, default, 1, seen, Legal);
			Assert.That(rejected, Is.True);
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(first, true, rejected), Is.False);
			plan.Clear();
			var end = PlaceAnywhereCA.Scan(rects, first.Next, 1, seen, Legal);
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(end, true, rejected), Is.True);
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(end, false, rejected), Is.False);
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(end, true, false), Is.False);
			seen.Clear();
			rejected = false;
			var retry = PlaceAnywhereCA.Scan(rects, default, 1, seen, Legal);
			Assert.That(retry.Found, Is.EqualTo(new CPos(4, 5)));
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(retry, true, rejected), Is.False);
		}

		[Test]
		public void DeferredPlacementRechecksBeforeFailureOrCredit()
		{
			var manager = Logic("");
			Assert.That(Logic(".PerfBbLaneC"), Does.Contain("BeginDefenseMask(entry.Type, info);"));
			Assert.That(Logic(".PerfBbLaneB"), Does.Contain("BeginDefenseMask(search.Type, info);"));
			var start = manager.IndexOf("bool FinishReadyPlacement(", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			var finish = manager[start..];
			Assert.That(finish, Does.Contain("type == BuildingType.Defense && !defenseMaskActive"));
			var veto = finish.IndexOf("if (location == null && defenseMaskActive && defenseCrawlRejected)", StringComparison.Ordinal);
			Assert.That(veto, Is.GreaterThanOrEqualTo(0));
			Assert.That(finish.IndexOf("PlaceAnywhereCA.MayCancel(", StringComparison.Ordinal), Is.GreaterThan(veto));
			// CRAWL-LASTRESORT-01: every winner is re-read, except the last resort on a planned cell.
			var last = finish.IndexOf("if ((objectivePlacement || !placeAnywhereLastResort) && defenseMaskActive\n\t\t\t\t\t&& DefenseWinnerMasked(", StringComparison.Ordinal);
			Assert.That(last, Is.GreaterThan(veto));
			Assert.That(finish.IndexOf("NotifyPlacement(currentBuilding.Item", StringComparison.Ordinal), Is.GreaterThan(last));
			Assert.That(finish.IndexOf("if (placeAnywhereLastResort)\n\t\t\t\t\tLogCrawlLastResort(", StringComparison.Ordinal), Is.GreaterThan(last));

			// The exemption is given only to a cell of the last-resort pass that is on the plan now, and never to a claimed front objective.
			var anywhere = Logic(".PlaceAnywhere01");
			Assert.That(anywhere, Does.Contain("placeAnywhereLastResort = objectivePlan == null && step.Found is CPos winner && Planned(winner);"));
			Assert.That(anywhere.Split("placeAnywhereLastResort = ").Length - 1, Is.EqualTo(2), "set there and reset once per visit");
			Assert.That(anywhere, Does.Contain("if (objectiveProvider?.TryGetClaimedFrontDefense(producer, item.Item, out var claimed) == true)\n\t\t\t\tclaim = claimed;"));
			Assert.That(anywhere, Does.Contain("var key = new PlaceAnywhereCA.PassKey(item, bi, claim, law?.CrawlPlanRevision ?? 0);"));
			Assert.That(anywhere, Does.Contain("pass.LastResort.Scan(pass.Domain, pass.Cursor, budget, Legal, Planned, key);"));
			Assert.That(anywhere, Does.Contain("if ((pass.LastResort.ClaimSpent || ReleaseObjectiveAfterPass(step, objectivePlan != null))\n\t\t\t\t&& objectiveProvider?.ReleaseFrontDefensePlacement(producer, item) == true)"));
			Assert.That(anywhere, Does.Contain("placeAnywhereStepTested = step.Tested;\n#endif\n\t\t\tpass.Tested += step.Tested;"), "every check is counted");
			Assert.That(anywhere.Split(".Int(\"pass\", placeAnywherePass)").Length - 1, Is.EqualTo(2), "the row of the placement and the row of the last resort name the pass");
			Assert.That(anywhere, Does.Contain("?? (defenseMaskActive ? defenseProvider : pass.ObjectiveReleased ?"), "only defences have planned cells to avoid");
		}

		// ---- CRAWL-LASTRESORT-01: the last-resort pass

		// A strip of six cells, two per visit.
		static readonly PlaceAnywhereCA.Rect[] Strip = [new PlaceAnywhereCA.Rect(1, 1, 6, 1)];

		static CPos Cell(int x) => new(x, 1);

		// What a pass is bound to: the revision of the plan, and the asset of the front objective that claims the building (0 = none).
		static PlaceAnywhereCA.PassKey Key(int revision, uint asset = 0) =>
			new(null, null, asset != 0 ? new FrontDefenseObjective(1, asset, Cell(1), false) : (FrontDefenseObjective?)null, revision);

		// As the queue manager does it. The answer of the world may depend on the visit. No visit checks more cells than its grant, and all are reported.
		static (CPos? Found, int Visits, int Checks, int Pass) Search(Func<int, CPos, bool> legal, HashSet<CPos> plan)
		{
			var memory = new PlaceAnywhereCA.LastResort();
			var cursor = default(PlaceAnywhereCA.Cursor);
			var checks = 0;
			for (var visit = 1; visit <= 20; visit++)
			{
				var before = checks;
				var step = memory.Scan(Strip, cursor, 2, cell => ++checks > 0 && legal(visit, cell), plan.Contains, Key(1));
				Assert.That(step.Tested, Is.EqualTo(checks - before));
				Assert.That(step.Tested, Is.LessThanOrEqualTo(2));
				cursor = step.Next;
				if (step.Found != null || step.Complete)
					return (step.Found, visit, checks, memory.Pass);
			}

			throw new InvalidOperationException("the search did not end");
		}

		[Test]
		public void AnyLegalCellOffThePlanComesFirst()
		{
			var plan = new HashSet<CPos> { Cell(1), Cell(2), Cell(3) };
			var result = Search((_, cell) => cell.X is 2 or 3 or 6, plan);
			Assert.That(result, Is.EqualTo(((CPos?)Cell(6), 3, 6, 1)), "the last cell of the area, after two legal planned ones");
		}

		[Test]
		public void APlannedCellIsUsedOnlyWhenThePassFoundNoOtherAndWithoutASecondScan()
		{
			var plan = new HashSet<CPos> { Cell(2), Cell(3), Cell(5) };
			var result = Search((_, cell) => plan.Contains(cell), plan);
			Assert.That(result, Is.EqualTo(((CPos?)Cell(2), 4, 7, 1)), "every cell once in three visits, then the first legal one again before it is used");
		}

		[Test]
		public void TheLastCheckNeverGoesBeyondAFullGrant()
		{
			var memory = new PlaceAnywhereCA.LastResort();
			var plan = new HashSet<CPos> { Cell(6) };
			var checks = 0;
			bool Legal(CPos cell) => ++checks > 0 && plan.Contains(cell);

			var last = memory.Scan(Strip, default, 6, Legal, plan.Contains, Key(1));
			Assert.That((last.Found, last.Tested, last.Complete, checks), Is.EqualTo(((CPos?)null, 6, false, 6)));
			var next = memory.Scan(Strip, last.Next, 6, Legal, plan.Contains, Key(1));
			Assert.That((next.Found, next.Tested, checks), Is.EqualTo(((CPos?)Cell(6), 1, 7)));
		}

		[Test]
		public void TheSecondPassStillPrefersCellsOffThePlan()
		{
			// The first pass is visits 1 to 3. After it the first planned cell is blocked and a cell off the plan opens behind another planned one.
			var plan = new HashSet<CPos> { Cell(2), Cell(3) };
			var result = Search((visit, cell) => cell.X == 3 || (visit <= 3 ? cell.X == 2 : cell.X == 6), plan);
			Assert.That(result.Found, Is.EqualTo(Cell(6)), "not the planned cell 3, although it is legal and comes first");
			Assert.That(result.Visits, Is.EqualTo(7), "visit 4 finds the cell lost, visits 5 to 7 rank again");
			Assert.That(result.Pass, Is.EqualTo(2));
		}

		[Test]
		public void OnlyTheThirdPassTakesAnyLegalCell()
		{
			// Cell 2 is legal whenever a ranked pass comes by and blocked whenever it is to be used.
			var plan = new HashSet<CPos> { Cell(2), Cell(3) };
			var result = Search((visit, cell) => cell.X == 3 || (cell.X == 2 && visit is 1 or 5), plan);
			Assert.That(result.Found, Is.EqualTo(Cell(3)));
			Assert.That(result.Visits, Is.EqualTo(10), "two passes of three visits, each with a lost cell after it, then the third pass");
			Assert.That(result.Pass, Is.EqualTo(3));
		}

		[Test]
		public void AnAreaWithoutALegalCellStillEndsWithoutOne()
		{
			Assert.That(Search((_, _) => false, new HashSet<CPos> { Cell(2) }), Is.EqualTo(((CPos?)null, 3, 6, 1)));
		}

		[Test]
		public void WithoutAPlanTheFirstLegalCellIsTakenAtOnce()
		{
			Assert.That(Search((_, cell) => cell.X >= 2, []), Is.EqualTo(((CPos?)Cell(2), 1, 2, 1)));
		}

		[Test]
		public void AChangedPlanThrowsTheResultAway()
		{
			var memory = new PlaceAnywhereCA.LastResort();
			var plan = new HashSet<CPos> { Cell(2), Cell(3), Cell(5) };
			static bool Legal(CPos cell) => cell.X is 2 or 3 or 5;
			Assert.That(memory.Scan(Strip, default, 6, Legal, plan.Contains, Key(1)).Found, Is.Null);

			// The same set gives up cell 5 between the visits. The remembered cell 2 is not used although it is legal.
			plan.Remove(Cell(5));
			var fresh = memory.Scan(Strip, default, 6, Legal, plan.Contains, Key(2));
			Assert.That((fresh.Found, fresh.Tested, memory.Pass), Is.EqualTo(((CPos?)Cell(5), 5, 2)));
		}

		[Test]
		public void APlanThatChangesAndComesBackNeverEndsAPassOfMixedPlans()
		{
			// Two cells per visit, only 2 and 3 are legal. Plan A holds cell 2, plan B holds both.
			var a = new HashSet<CPos> { Cell(2) };
			var b = new HashSet<CPos> { Cell(2), Cell(3) };
			static bool Legal(CPos cell) => cell.X is 2 or 3;

			// B came and went between two visits: the cells are the same again, the revision is not. The second pass finds the cell off the plan.
			var unseen = new PlaceAnywhereCA.LastResort();
			Assert.That(unseen.Scan(Strip, default, 2, Legal, a.Contains, Key(1)).Next, Is.EqualTo(new PlaceAnywhereCA.Cursor(0, 2)));
			var again = unseen.Scan(Strip, new PlaceAnywhereCA.Cursor(0, 2), 2, Legal, a.Contains, Key(3));
			Assert.That((again.Found, again.Next, unseen.Pass), Is.EqualTo(((CPos?)null, new PlaceAnywhereCA.Cursor(0, 2), 2)), "from the first cell");
			var off = unseen.Scan(Strip, again.Next, 2, Legal, a.Contains, Key(3));
			Assert.That((off.Found, unseen.Pass), Is.EqualTo(((CPos?)Cell(3), 2)));

			// B is seen by a visit: both preferring passes are thrown away and the third takes the first legal cell. No pass goes on from cell 3.
			var seen = new PlaceAnywhereCA.LastResort();
			var first = seen.Scan(Strip, default, 2, Legal, a.Contains, Key(1));
			var second = seen.Scan(Strip, first.Next, 2, Legal, b.Contains, Key(2));
			Assert.That((second.Found, second.Next, seen.Pass), Is.EqualTo(((CPos?)null, new PlaceAnywhereCA.Cursor(0, 2), 2)));
			var third = seen.Scan(Strip, second.Next, 2, Legal, a.Contains, Key(3));
			Assert.That((third.Found, third.Tested, seen.Pass), Is.EqualTo(((CPos?)Cell(2), 2, 3)));
		}

		[Test]
		public void APlanThatNeverRestsCannotHoldUpTheBuilding()
		{
			var memory = new PlaceAnywhereCA.LastResort();
			var plan = new HashSet<CPos> { Cell(6) };
			var cursor = default(PlaceAnywhereCA.Cursor);
			CPos? found = null;
			var visit = 0;
			while (found == null && visit < 20)
			{
				var step = memory.Scan(Strip, cursor, 2, cell => cell.X == 6, plan.Contains, Key(++visit));
				cursor = step.Next;
				found = step.Found;
			}

			Assert.That((found, visit, memory.Pass), Is.EqualTo(((CPos?)Cell(6), 5, 3)), "two visits lost, then one whole pass");
		}

		[Test]
		public void AnotherFrontObjectiveStartsAtTheFirstCell()
		{
			var memory = new PlaceAnywhereCA.LastResort();
			var plan = new HashSet<CPos> { Cell(2) };
			var first = memory.Scan(Strip, default, 2, cell => cell.X == 2, plan.Contains, Key(1, 7));
			Assert.That((first.Found, first.Next), Is.EqualTo(((CPos?)null, new PlaceAnywhereCA.Cursor(0, 2))));

			// The claim goes straight from asset 7 to asset 8. Cell 1 has opened behind the old cursor.
			var other = memory.Scan(Strip, first.Next, 2, cell => cell.X <= 2, plan.Contains, Key(1, 8));
			Assert.That((other.Found, memory.Pass), Is.EqualTo(((CPos?)Cell(1), 2)));
		}

		[Test]
		public void AReleasedFrontObjectiveStartsFresh()
		{
			var memory = new PlaceAnywhereCA.LastResort();
			var plan = new HashSet<CPos> { Cell(2) };
			static bool Legal(CPos cell) => cell.X == 2;

			// The claimed objective never gets a planned cell, however often it asks.
			for (var visit = 0; visit < 5; visit++)
			{
				var claimed = memory.Scan(Strip, default, 6, Legal, plan.Contains, Key(1, 7));
				Assert.That((claimed.Found, claimed.Tested, claimed.Complete), Is.EqualTo(((CPos?)null, 6, true)), "this releases it");
			}

			// Released: a ranked pass from the first cell whatever the cursor says, and only then the planned cell.
			var released = memory.Scan(Strip, new PlaceAnywhereCA.Cursor(0, 4), 6, Legal, plan.Contains, Key(1));
			Assert.That((released.Found, released.Tested, released.Complete), Is.EqualTo(((CPos?)null, 6, false)));
			var used = memory.Scan(Strip, released.Next, 6, Legal, plan.Contains, Key(1));
			Assert.That((used.Found, used.Tested, memory.Pass), Is.EqualTo(((CPos?)Cell(2), 1, 2)));
		}

		[Test]
		public void AnObjectiveLostInTheThirdPassStillStartsAtTheFirstCell()
		{
			var memory = new PlaceAnywhereCA.LastResort();
			var plan = new HashSet<CPos> { Cell(2) };
			static bool Legal(CPos cell) => cell.X == 2;
			var cursor = default(PlaceAnywhereCA.Cursor);
			for (var revision = 1; revision <= 3; revision++)
				cursor = memory.Scan(Strip, cursor, 2, Legal, plan.Contains, Key(revision, 7)).Next;

			Assert.That((cursor, memory.Pass), Is.EqualTo((new PlaceAnywhereCA.Cursor(0, 2), 3)), "the claimed search has passed over cell 2");
			Assert.That(memory.Scan(Strip, cursor, 2, Legal, plan.Contains, Key(3)).Found, Is.EqualTo(Cell(2)));
		}

		[TestCase(7u)]
		[TestCase(8u)]
		public void AClaimedThirdPassThatChangesProvesNothingAndGivesUpTheClaim(uint asset)
		{
			// Cell 2 is the only legal cell and planned for three revisions. The claimed third pass has passed over it.
			var memory = new PlaceAnywhereCA.LastResort();
			var plan = new HashSet<CPos> { Cell(2) };
			static bool Legal(CPos cell) => cell.X == 2;
			var cursor = default(PlaceAnywhereCA.Cursor);
			for (var revision = 1; revision <= 3; revision++)
			{
				cursor = memory.Scan(Strip, cursor, 2, Legal, plan.Contains, Key(revision, 7)).Next;
				Assert.That(memory.ClaimSpent, Is.False);
			}

			// The plan gives up cell 2, for the same objective or for another one. That is no completed pass, and the caller is told to release.
			plan.Clear();
			var changed = memory.Scan(Strip, cursor, 2, Legal, plan.Contains, Key(4, asset));
			Assert.That((changed.Found, changed.Tested, changed.Complete, memory.ClaimSpent), Is.EqualTo(((CPos?)null, 0, false, true)));
			Assert.That(changed.Next, Is.EqualTo(default(PlaceAnywhereCA.Cursor)));

			// Without the claim the search starts at the first cell and finds it.
			var free = memory.Scan(Strip, changed.Next, 2, Legal, plan.Contains, Key(4));
			Assert.That((free.Found, memory.Pass, memory.ClaimSpent), Is.EqualTo(((CPos?)Cell(2), 3, false)));
		}

		[Test]
		public void AClaimedThirdPassOfOneKeyStillEndsAsACompletePass()
		{
			var memory = new PlaceAnywhereCA.LastResort();
			var plan = new HashSet<CPos> { Cell(2) };
			var cursor = default(PlaceAnywhereCA.Cursor);
			var step = default(PlaceAnywhereCA.Step);
			for (var visit = 1; visit <= 5; visit++)
			{
				step = memory.Scan(Strip, cursor, 2, cell => cell.X == 2, plan.Contains, Key(Math.Min(visit, 3), 7));
				cursor = step.Next;
			}

			Assert.That((step.Found, step.Complete, memory.Pass, memory.ClaimSpent), Is.EqualTo(((CPos?)null, true, 3, false)));
		}

		[Test]
		public void ThePlanRevisionMovesWithEveryChangeOfThePlannedCells()
		{
			var route = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules",
				"ExpansionPlannerBotModule.CrawlRoute.cs")).Replace("\r\n", "\n");
			Assert.That(route, Does.Contain("if (crawlPlannedFootprintCells.Count != 0)\n\t\t\t\tcrawlPlanRevision++;\n\n\t\t\tcrawlPlannedFootprintCells.Clear();"));
			Assert.That(route, Does.Contain("crawlPlannedFootprintCells.Add(path[i] + offset);\n\n\t\t\tcrawlPlanRevision++;"));
			Assert.That(route.Split("crawlPlannedFootprintCells.Clear()").Length - 1, Is.EqualTo(1), "no other place empties the plan");
			Assert.That(route.Split("crawlPlannedFootprintCells.Add(").Length - 1, Is.EqualTo(1), "no other place fills it");
			Assert.That(route, Does.Contain("CrawlPlannedFootprintCells != null ? crawlPlanRevision : 0;"));
		}
	}
}
