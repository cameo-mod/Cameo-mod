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

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>BWM step 5 slice 8a (row fog_resource_view): the team ore board is world-free, so its rules run for real.</summary>
	[TestFixture]
	public class TeamResourceBoardTest
	{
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

		[Test]
		public void NewOreCellsAreBoundedByTheExtraCap()
		{
			var b = new TeamResourceBoard();
			b.Seed(new[] { (new CPos(0, 0), "Ore", 1) });
			for (var i = 1; i <= TeamResourceBoard.MaxExtraCells; i++)
				Assert.That(b.Note(new CPos(i, 0), "Ore", 5, 10), Is.True);

			Assert.That(b.Note(new CPos(-1, 0), "Ore", 5, 10), Is.False, "a full table refuses a new cell");
			Assert.That(b.FullRefusals, Is.EqualTo(1));
			Assert.That(b.Note(new CPos(1, 0), "Ore", 6, 11), Is.True, "an existing cell is still updated");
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
		public void TheBoardReadsNoWorldAndNoLiveResourceLayer()
		{
			var src = System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/TeamResourceBoard.cs")).Replace("\r\n", "\n");
			foreach (var banned in new[] { "GetResource", "IResourceLayer", "World ", "Shroud", "Map.Resources" })
				Assert.That(src, Does.Not.Contain(banned), "the board is fed by its writer; it never reads the world itself (" + banned + ")");
		}
	}
}
