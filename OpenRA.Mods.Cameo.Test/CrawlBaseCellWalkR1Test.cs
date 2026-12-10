#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// Crawl R1 (Fable f0ac74cf; Leader GO): K1's base-cell walk is bounded to CrawlProbeCA.BaseCellWalkBudget cells per call and resumes where it stopped; the answer is kept only when the
	// pass ends. The DEV row crawl_link_probe carries cells_scanned and base_cell_us.
	[TestFixture]
	public sealed class CrawlBaseCellWalkR1Test
	{
		static List<CPos> Cells(int n) => Enumerable.Range(0, n).Select(i => new CPos(i, 0)).ToList();

		[Test]
		public void TheBudgetIsANamedPriorOf400()
		{
			Assert.That(CrawlProbeCA.BaseCellWalkBudget, Is.EqualTo(400));
		}

		[Test]
		public void AnEarlyLegalCellEndsThePassAtOnce()
		{
			var step = CrawlProbeCA.WalkBaseCells(Cells(1000), 0, 400, c => c.X == 7);
			Assert.That(step.Ended, Is.True);
			Assert.That(step.Ok, Is.True);
			Assert.That(step.Tested, Is.EqualTo(8));
			Assert.That(step.Cursor, Is.EqualTo(0), "an ended pass starts over next time");
		}

		[Test]
		public void ALongWalkStopsAtTheBudgetAndResumesWhereItStopped()
		{
			var cells = Cells(1000);
			var tested = new List<int>();
			var first = CrawlProbeCA.WalkBaseCells(cells, 0, 400, c => { tested.Add(c.X); return c.X == 950; });
			Assert.That(first.Ended, Is.False, "an unfinished pass is not an answer");
			Assert.That(first.Ok, Is.False);
			Assert.That(first.Tested, Is.EqualTo(400));
			Assert.That(first.Cursor, Is.EqualTo(400));

			var second = CrawlProbeCA.WalkBaseCells(cells, first.Cursor, 400, c => { tested.Add(c.X); return c.X == 950; });
			Assert.That(second.Ended, Is.False);
			Assert.That(second.Cursor, Is.EqualTo(800));

			var third = CrawlProbeCA.WalkBaseCells(cells, second.Cursor, 400, c => { tested.Add(c.X); return c.X == 950; });
			Assert.That(third.Ended, Is.True);
			Assert.That(third.Ok, Is.True);
			Assert.That(third.Tested, Is.EqualTo(151));
			Assert.That(tested, Is.EqualTo(Enumerable.Range(0, 951).ToList()), "every cell is tested once, in order, across the calls");
		}

		[Test]
		public void AnAnnulusWithNoLegalCellEndsWithNoAfterItsLastWindow()
		{
			var cells = Cells(800);
			var first = CrawlProbeCA.WalkBaseCells(cells, 0, 400, _ => false);
			Assert.That(first.Ended, Is.False);
			var second = CrawlProbeCA.WalkBaseCells(cells, first.Cursor, 400, _ => false);
			Assert.That(second.Ended, Is.True, "exactly the budget left: the pass ends on this call");
			Assert.That(second.Ok, Is.False);
			Assert.That(second.Tested, Is.EqualTo(400));
			Assert.That(second.Cursor, Is.EqualTo(0));
		}

		[Test]
		public void ANewProbeKeyRestartsTheWalk()
		{
			var record = new CrawlProbeCA.Record();
			record.Set("powr", new CPos(1, 1), new CPos(0, 0), CrawlProbeCA.Verdict.Exhausted, null, 0, 0, 10);
			record.BaseCellCursor = 400;
			record.Set("powr", new CPos(1, 1), new CPos(0, 0), CrawlProbeCA.Verdict.Exhausted, null, 0, 0, 20);
			Assert.That(record.BaseCellCursor, Is.EqualTo(400), "the same key keeps the walk in progress");
			record.Set("powr", new CPos(2, 2), new CPos(0, 0), CrawlProbeCA.Verdict.Exhausted, null, 0, 0, 30);
			Assert.That(record.BaseCellCursor, Is.EqualTo(0), "a new key restarts the walk");
		}

		[Test]
		public void ANewProbeKeyClearsTheLastStepAndAnOldWalkStartsOver()
		{
			// Fable 2194e410 N2/N3.
			var record = new CrawlProbeCA.Record();
			record.Set("powr", new CPos(1, 1), new CPos(0, 0), CrawlProbeCA.Verdict.Exhausted, null, 0, 0, 10);
			record.BaseCellWalkTick = 10;
			record.BaseCellScanned = 400;
			record.BaseCellUs = 900;
			record.Set("powr", new CPos(2, 2), new CPos(0, 0), CrawlProbeCA.Verdict.Exhausted, null, 0, 0, 30);
			Assert.That(record.BaseCellWalkTick, Is.EqualTo(-1));
			Assert.That(record.BaseCellScanned, Is.EqualTo(-1));
			Assert.That(record.BaseCellUs, Is.EqualTo(-1));

			Assert.That(CrawlProbeCA.BaseCellWalkStale(-1, 100), Is.True, "never stepped");
			Assert.That(CrawlProbeCA.BaseCellWalkStale(100, 100 + CrawlProbeCA.BaseCellRecheckTicks - 1), Is.False);
			Assert.That(CrawlProbeCA.BaseCellWalkStale(100, 100 + CrawlProbeCA.BaseCellRecheckTicks), Is.True);
		}

		[Test]
		public void AnUnfinishedWalkNeverYieldsRescueMissedFeasible()
		{
			// Fable d96dd32d F1: the link passed feasibility before K1's cell test, so the empty-sweep counts would read it feasible. While its walk runs, no row is written.
			var buildable = new HashSet<string> { "powr", "barr" };
			Assert.That(CrawlProbeCA.EmptyRowWaits("powr", buildable.Contains), Is.True, "the walking link is buildable: the row waits");
			Assert.That(CrawlProbeCA.EmptyRowWaits(null, buildable.Contains), Is.False, "no walk running: the row is written as before");
			Assert.That(CrawlProbeCA.EmptyRowWaits("weap", buildable.Contains), Is.False, "a walk for a link not on offer does not silence the row");

			var counts = new QueueBusyCA.Counts(1, 0, 0, 0, 0, 0, null);
			Assert.That(QueueBusyCA.Classify(counts).Gate, Is.EqualTo("rescue_missed_feasible"), "what the row would have said without the wait");
		}

		[Test]
		public void TheProbeRowCarriesTheWalkStep()
		{
			var line = CrawlDecisionLog.LinkProbeLine(3, 700, "powr", new CPos(60, 61), "exhausted", 128, "keep_cash", "", 40, 400, 1234).Build();
			Assert.That(line, Does.Contain("\"cells_scanned\":400,\"base_cell_us\":1234"));
			var none = CrawlDecisionLog.LinkProbeLine(3, 700, "powr", new CPos(60, 61), "found", 9, "start", null, 0).Build();
			Assert.That(none, Does.Contain("\"cells_scanned\":-1,\"base_cell_us\":-1"), "no walk ran");
		}
	}
}
