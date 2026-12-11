#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PerfBbLaneBTest
	{
		[TestCase(5, false, false)]
		[TestCase(19, true, false)]
		[TestCase(31, false, true)]
		[TestCase(77, true, true)]
		public void UnchangedLayoutMatchesTheUnbudgetedPick(int seed, bool descending, bool ranked)
		{
			var random = new Random(seed);
			var cells = Enumerable.Range(0, 360).Select(i => new CPos(i % 30, i / 30)).OrderBy(_ => random.Next()).ToArray();
			var ordered = descending ? cells.OrderByDescending(c => c.X).ThenBy(c => c.Y % 3).ToArray() : cells;
			var legalCells = ordered.Skip(100 + seed / 2).Where(_ => random.Next(3) != 0).ToHashSet();
			bool Legal(CPos cell) => legalCells.Contains(cell);
			CPos? Rank(IReadOnlyList<CPos> candidates) => ranked ? candidates.OrderByDescending(c => c.Y).First() : candidates[0];
			var limit = ranked ? 24 : 4;
			var expected = Rank(ordered.Where(Legal).Take(ranked ? limit : 1).ToArray());
			var cursor = new PlacementSearchCursor(ordered, limit, ranked);
			var scanned = new HashSet<CPos>();
			for (var visit = 1; visit <= PlacementSearchCursor.VisitCap; visit++)
			{
				var tests = 0;
				bool Counted(CPos cell)
				{
					tests++;
					scanned.Add(cell);
					return Legal(cell);
				}

				if (cursor.Visit(Counted, Rank, visit, out var selected, out var repicks, out var fallback))
				{
					Assert.That(selected, Is.EqualTo(expected));
					Assert.That(repicks, Is.Zero);
					Assert.That(fallback, Is.False);
					Assert.That(visit, Is.GreaterThan(1));
					return;
				}

				Assert.That(tests, Is.LessThanOrEqualTo(PlacementSearchCursor.TestsPerVisit));
				Assert.That(scanned.Count, Is.EqualTo(visit * PlacementSearchCursor.TestsPerVisit));
			}

			Assert.Fail("The search did not complete.");
		}

		[Test]
		public void AnInvalidShortlistPickMovesToTheNextLegalCandidate()
		{
			var cells = Enumerable.Range(0, 70).Select(i => new CPos(i, 0)).ToArray();
			var cursor = new PlacementSearchCursor(cells, 4, false);
			CPos? Rank(IReadOnlyList<CPos> list) => list[0];
			Assert.That(cursor.Visit(c => c.X == 10, Rank, 1, out _, out _, out _), Is.False);
			Assert.That(cursor.Visit(c => c.X >= 64, Rank, 2, out var chosen, out var repicks, out var fallback), Is.True);
			Assert.That(chosen, Is.EqualTo(cells[64]));
			Assert.That(repicks, Is.EqualTo(1));
			Assert.That(fallback, Is.False);
		}

		[TestCase(2)]
		[TestCase(PlacementSearchCursor.VisitCap)]
		public void EmptyShortlistOrVisitCapUsesTheExactCurrentSearch(int finalVisit)
		{
			var cells = Enumerable.Range(0, 70).Select(i => new CPos(i, 0)).ToArray();
			var cursor = new PlacementSearchCursor(cells, 4, false);
			CPos? Rank(IReadOnlyList<CPos> list) => list[0];
			Assert.That(cursor.Visit(_ => false, Rank, 1, out _, out _, out _), Is.False);
			Assert.That(cursor.Visit(c => c.X == 2, Rank, finalVisit, out var chosen, out _, out var fallback), Is.True);
			Assert.That(chosen, Is.EqualTo(cells[2]));
			Assert.That(fallback, Is.True);
		}
	}
}
