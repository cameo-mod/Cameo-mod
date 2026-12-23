#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>BWM step 5 slice 8a (row fog_resource_view): the team ore board is world-free, so its rules run for real.</summary>
	[TestFixture]
	public class TeamResourceBoardCapacityTest
	{
		[Test]
		public void BeliefChangedFiresForANewCellAndForAChangedValueButNotForAnAgeOnlyOrIdenticalSighting()
		{
			var b = Seeded();
			var raised = new List<CPos>();
			b.BeliefChanged += raised.Add;

			b.Note(new CPos(10, 10), "Ore", 100, 20); // same value, newer sighting: the age changes, the belief does not
			Assert.That(raised, Is.Empty);

			b.Note(new CPos(10, 10), "Ore", 60, 40);
			Assert.That(raised, Is.EqualTo(new[] { new CPos(10, 10) }), "the amount changed");

			b.Note(new CPos(10, 10), "Ore", 60, 60);
			Assert.That(raised.Count, Is.EqualTo(1), "identical sighting: no event");

			b.Note(new CPos(40, 40), null, 0, 70);
			Assert.That(raised[^1], Is.EqualTo(new CPos(40, 40)), "a seen-empty cell of the table changes the belief");

			b.Note(new CPos(77, 77), "Ore", 30, 80);
			Assert.That(raised[^1], Is.EqualTo(new CPos(77, 77)), "ore grown on a cell the table did not hold");

			b.Note(new CPos(99, 99), null, 0, 90);
			Assert.That(raised.Count, Is.EqualTo(3), "a seen-empty cell that was never in the table adds nothing");
		}

		static TeamResourceBoard Seeded()
		{
			var b = new TeamResourceBoard();
			Assert.That(b.Seed(new[] { (new CPos(10, 10), "Ore", 100), (new CPos(11, 10), "Ore", 50), (new CPos(40, 40), "Gems", 200) }), Is.True);
			return b;
		}

		[Test]
		public void SeedFillsTheAuthoredCellsAsNeverSeenAndIgnoresASecondSeed()
		{
			var b = Seeded();
			Assert.That(b.Count, Is.EqualTo(3));
			Assert.That(b.TryAt(new CPos(10, 10), 500, out var type, out var amount, out var age), Is.True);
			Assert.That((type, amount, age), Is.EqualTo(("Ore", 100, 500)), "never seen: the authored value, aged from tick 0");
			Assert.That(b.NeverSeen(new CPos(10, 10)), Is.True);
			Assert.That(b.Seed(new[] { (new CPos(1, 1), "Ore", 9) }), Is.False, "the table is the team's: a second member's seed is ignored");
			Assert.That(b.Count, Is.EqualTo(3));
		}

		[Test]
		public void SeedSkipsCellsWithNoTypeOrNoAmount()
		{
			var b = new TeamResourceBoard();
			b.Seed(new[] { (new CPos(1, 1), (string)null, 5), (new CPos(2, 2), "Ore", 0), (new CPos(3, 3), "Ore", 7) });
			Assert.That(b.Count, Is.EqualTo(1));
		}

		[Test]
		public void NoteReplacesTheValueOfASeenCellAndResetsItsAge()
		{
			var b = Seeded();
			Assert.That(b.Note(new CPos(10, 10), "Ore", 60, 300), Is.True);
			b.TryAt(new CPos(10, 10), 350, out _, out var amount, out var age);
			Assert.That((amount, age), Is.EqualTo((60, 50)));
			Assert.That(b.NeverSeen(new CPos(10, 10)), Is.False);
			Assert.That(b.NeverSeen(new CPos(11, 10)), Is.True, "an unseen neighbour keeps its authored value");
			b.TryAt(new CPos(11, 10), 350, out _, out amount, out _);
			Assert.That(amount, Is.EqualTo(50), "no live value leaks into an unseen cell");
		}

		[Test]
		public void ASeenEmptyCellIsRememberedAsZeroAndANeverKnownEmptyCellAddsNothing()
		{
			var b = Seeded();
			Assert.That(b.Note(new CPos(40, 40), null, 0, 200), Is.True, "the gem field was mined out in plain sight");
			b.TryAt(new CPos(40, 40), 210, out var type, out var amount, out _);
			Assert.That((type, amount), Is.EqualTo(("Gems", 0)));
			var before = b.Count;
			Assert.That(b.Note(new CPos(99, 99), null, 0, 200), Is.False);
			Assert.That(b.Count, Is.EqualTo(before));
		}

		[Test]
		public void GenerationGrowsOnlyWhenTheContentChanges()
		{
			var b = Seeded();
			var g = b.Generation;
			Assert.That(b.Note(new CPos(10, 10), "Ore", 100, 20), Is.True, "same value, newer sighting: the age changes");
			Assert.That(b.Generation, Is.EqualTo(g), "a refresh of the age alone does not invalidate cached summaries");
			b.Note(new CPos(10, 10), "Ore", 90, 40);
			Assert.That(b.Generation, Is.EqualTo(g + 1));
			Assert.That(b.Note(new CPos(10, 10), "Ore", 90, 40), Is.False, "an identical sighting changes nothing");
		}

		// Fill an in-range grid off the seed row so the 12-bit CPos axes never alias.
		static CPos CapacityCell(int index) => new(index % 128, 1 + index / 128);

		[Test]
		public void NewOreCellsAreBoundedByTheExtraCap()
		{
			var b = new TeamResourceBoard();
			b.Seed(new[] { (new CPos(0, 0), "Ore", 1) });
			for (var i = 0; i < TeamResourceBoard.MaxExtraCells; i++)
				Assert.That(b.Note(CapacityCell(i), "Ore", 5, 10), Is.True);

			Assert.That(b.Note(CapacityCell(TeamResourceBoard.MaxExtraCells), "Ore", 5, 10), Is.False, "a full table refuses a new cell");
			Assert.That(b.FullRefusals, Is.EqualTo(1));
			Assert.That(b.Note(CapacityCell(0), "Ore", 6, 11), Is.True, "an existing cell is still updated");
			Assert.That(b.Count, Is.EqualTo(1 + TeamResourceBoard.MaxExtraCells));
		}

		[Test]
		public void SummarizeCountsRememberedAmountsCentreOldestAgeAndNeverSeen()
		{
			var b = Seeded();
			b.Note(new CPos(10, 10), "Ore", 80, 400);
			var cells = new List<CPos> { new CPos(10, 10), new CPos(11, 10), new CPos(12, 10) };
			var s = b.Summarize(cells, 500);
			Assert.That(s.Cells, Is.EqualTo(2), "the cell with no record does not count");
			Assert.That(s.Amount, Is.EqualTo(130));
			Assert.That(s.Centre, Is.EqualTo(new CPos(10, 10)));
			Assert.That(s.OldestAgeTicks, Is.EqualTo(500), "the never-seen cell ages from the start");
			Assert.That(s.AnyNeverSeen, Is.True);
			b.Note(new CPos(10, 10), "Ore", 0, 450);
			b.Note(new CPos(11, 10), "Ore", 0, 450);
			Assert.That(b.Summarize(cells, 500).Cells, Is.EqualTo(0), "a field seen empty reads as no field");
		}

		[Test]
		public void SummarizeEverFieldsAlsoCoverSeenEmptyCellsSoAnEmptiedFieldStillAges()
		{
			var b = Seeded();
			var cells = new List<CPos> { new CPos(10, 10), new CPos(11, 10), new CPos(12, 10) };
			var before = b.Summarize(cells, 500);
			Assert.That(before.EverCells, Is.EqualTo(2), "the two authored ore cells; the cell with no record is not remembered");
			Assert.That(before.OldestEverAgeTicks, Is.EqualTo(500));

			b.Note(new CPos(10, 10), "Ore", 0, 450);
			b.Note(new CPos(11, 10), "Ore", 0, 450);
			var emptied = b.Summarize(cells, 500);
			Assert.That(emptied.Cells, Is.EqualTo(0), "no ore known");
			Assert.That(emptied.EverCells, Is.EqualTo(2), "but the team remembers the field");
			Assert.That(emptied.OldestEverAgeTicks, Is.EqualTo(50), "and the memory of it is 50 ticks old");
			Assert.That(b.Summarize(cells, 1450).OldestEverAgeTicks, Is.EqualTo(1000), "the age grows while nobody looks");
			Assert.That(b.Summarize(cells, 500, t => t == "Gems").EverCells, Is.EqualTo(0), "the type filter applies to seen-empty cells too");
		}

		[Test]
		public void SummarizeTakesTheCountedCellNearestTheMeanAndHonoursTheTypeFilter()
		{
			var b = new TeamResourceBoard();
			Assert.That(b.Seed(new[] { (new CPos(0, 0), "Ore", 10), (new CPos(10, 0), "Ore", 10), (new CPos(11, 0), "Ore", 10), (new CPos(5, 5), "Gems", 99) }), Is.True);
			var cells = new List<CPos> { new CPos(0, 0), new CPos(10, 0), new CPos(11, 0), new CPos(5, 5) };
			var ore = b.Summarize(cells, 10, t => t == "Ore");
			Assert.That(ore.Cells, Is.EqualTo(3), "the Gems cell is refused by the filter");
			Assert.That(ore.Amount, Is.EqualTo(30));
			Assert.That(ore.Centre, Is.EqualTo(new CPos(10, 0)), "mean (7,0): the counted cell nearest to it, a cell that holds ore");
			Assert.That(b.Summarize(cells, 10).Cells, Is.EqualTo(4), "no filter counts every type");
			Assert.That(b.Summarize(cells, 10, t => t == "None").Cells, Is.EqualTo(0));
		}

		static TeamResourceBoard Grid(int n)
		{
			var b = new TeamResourceBoard();
			var cells = new List<(CPos, string, int)>();
			for (var i = 0; i < n; i++)
				cells.Add((new CPos(i, 0), "Ore", 10));

			b.Seed(cells);
			return b;
		}

		[Test]
		public void SweepReadsTheLiveValueOnlyForCellsASeatSeesNow()
		{
			var b = Grid(4);
			var liveReads = new List<CPos>();
			var visited = b.Sweep(100, 10, c => c.X < 2, c =>
			{
				liveReads.Add(c);
				return ("Ore", 3);
			});

			Assert.That(visited, Is.EqualTo(4));
			Assert.That(liveReads, Is.EquivalentTo(new[] { new CPos(0, 0), new CPos(1, 0) }), "the live value of an unseen cell is never fetched");
			b.TryAt(new CPos(0, 0), 100, out _, out var seenAmount, out _);
			b.TryAt(new CPos(3, 0), 100, out _, out var unseenAmount, out _);
			Assert.That((seenAmount, unseenAmount), Is.EqualTo((3, 10)), "a seen cell takes the live value, an unseen one keeps its authored value");
		}

		[Test]
		public void SweepRunsOncePerTickAndRotatesThroughTheTableWithinTheBudget()
		{
			var b = Grid(10);
			var seen = new List<int>();
			Func<CPos, bool> visit = c => { seen.Add(c.X); return false; };
			Assert.That(b.Sweep(1, 4, visit, c => (null, 0)), Is.EqualTo(4));
			Assert.That(b.Sweep(1, 4, visit, c => (null, 0)), Is.EqualTo(0), "the second member in the same tick does nothing");
			b.Sweep(2, 4, visit, c => (null, 0));
			b.Sweep(3, 4, visit, c => (null, 0));
			Assert.That(seen, Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 0, 1 }), "the cursor wraps and no cell is skipped");
		}

		[Test]
		public void DirtyCellsAreVisitedFirstAndOnlyTheEventIsKept()
		{
			var b = Grid(10);
			b.MarkDirty(new CPos(7, 0));
			b.MarkDirty(new CPos(8, 0));
			var order = new List<int>();
			b.Sweep(5, 3, c => { order.Add(c.X); return false; }, c => (null, 0));
			Assert.That(order, Is.EqualTo(new[] { 7, 8, 0 }), "dirty cells first, then the rotating chunk");
			order.Clear();
			b.Sweep(6, 3, c => { order.Add(c.X); return false; }, c => (null, 0));
			Assert.That(order, Is.EqualTo(new[] { 1, 2, 3 }), "a visited dirty cell is cleared");
		}

		[Test]
		public void ASpreadCellEntersOnlyWhenSeenAndTheDirtySetIsBounded()
		{
			var b = Grid(2);
			var spread = new CPos(50, 50);
			b.MarkDirty(spread);
			b.Sweep(1, 5, c => false, c => ("Ore", 4));
			Assert.That(b.TryAt(spread, 1, out _, out _, out _), Is.False, "an unseen new cell is not recorded and its value was not read");
			b.MarkDirty(spread);
			b.Sweep(2, 5, c => c == spread, c => ("Ore", 4));
			Assert.That(b.TryAt(spread, 2, out _, out var amount, out _), Is.True);
			Assert.That(amount, Is.EqualTo(4));

			for (var i = 0; i < TeamResourceBoard.MaxDirty + 5; i++)
				b.MarkDirty(CapacityCell(i));

			Assert.That(b.DirtyOverflows, Is.EqualTo(5));
		}

		[Test]
		public void AnUnseenNewCellStaysQueuedUntilAMemberSeesItAndThenIsLearned()
		{
			var b = Grid(2);
			var spread = new CPos(50, 50);
			var reads = 0;
			b.MarkDirty(spread);
			for (var tick = 1; tick <= 6; tick++)
				b.Sweep(tick, 8, c => false, c => { reads++; return ("Ore", 4); });

			Assert.That(reads, Is.EqualTo(0), "while nobody sees it the live value is never read");
			Assert.That(b.TryAt(spread, 6, out _, out _, out _), Is.False);
			b.Sweep(7, 8, c => c == spread, c => ("Ore", 4));
			Assert.That(b.TryAt(spread, 7, out _, out var amount, out _), Is.True, "a harvester that stands there later teaches the table the cell");
			Assert.That(amount, Is.EqualTo(4));
			b.Sweep(8, 8, c => c == spread, c => ("Ore", 4));
			Assert.That(b.TryAt(spread, 8, out _, out _, out _), Is.True);
			Assert.That(b.DirtyOverflows, Is.EqualTo(0));
		}

		[Test]
		public void AQueueOfUnseenCellsStarvesNeitherTheRotatingChunkNorALaterEvent()
		{
			var b = Grid(10);
			for (var i = 0; i < 20; i++)
				b.MarkDirty(new CPos(500 + i, 0));

			var late = new CPos(900, 0);
			b.MarkDirty(late);
			var tableVisits = new HashSet<int>();
			for (var tick = 1; tick <= 10; tick++)
				b.Sweep(tick, 4, c => { if (c.X < 10) tableVisits.Add(c.X); return c == late; }, c => ("Ore", 6));

			Assert.That(tableVisits.Count, Is.EqualTo(10), "budget 4: at most 3 queue pops, so the chunk visits one table cell every tick: all 10 in 10 ticks");
			Assert.That(b.TryAt(late, 10, out _, out _, out _), Is.True, "21 entries at 3 pops per tick: the last one is reached in tick 7");
		}

		[Test]
		public void AFullDirtyQueueEvictsItsOldestEntryForANewEvent()
		{
			var b = Grid(2);
			for (var i = 0; i < TeamResourceBoard.MaxDirty; i++)
				b.MarkDirty(CapacityCell(i));

			var fresh = CapacityCell(TeamResourceBoard.MaxDirty);
			b.MarkDirty(fresh);
			Assert.That(b.DirtyOverflows, Is.EqualTo(1));
			b.MarkDirty(fresh);
			Assert.That(b.DirtyOverflows, Is.EqualTo(1), "a repeated event for a queued cell is not a new entry");
			b.Sweep(1, 8, c => c == fresh, c => ("Ore", 2));
			Assert.That(b.TryAt(fresh, 1, out _, out _, out _), Is.False, "6 pops per sweep of 8: the fresh entry is at the back of a full queue");
			for (var tick = 2; tick < 2 + TeamResourceBoard.MaxDirty / 6 + 2; tick++)
				b.Sweep(tick, 8, c => c == fresh, c => ("Ore", 2));

			Assert.That(b.TryAt(fresh, 5000, out _, out _, out _), Is.True, "reached after the queue ahead of it was rotated");
		}

		[Test]
		public void TheBoardReadsNoWorldAndNoLiveResourceLayer()
		{
			var src = System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/TeamResourceBoard.cs")).Replace("\r\n", "\n");
			foreach (var banned in new[] { "GetResource", "IResourceLayer", "World ", "Shroud", "Map.Resources" })
				Assert.That(src, Does.Not.Contain(banned), "the board is fed by its writer; it never reads the world itself (" + banned + ")");
		}
	}
}
