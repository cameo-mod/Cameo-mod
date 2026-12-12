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
using System.IO;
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
			var limit = ranked ? 24 : 1;
			var expected = Rank(ordered.Where(Legal).Take(ranked ? limit : 1).ToArray());
			using var cursor = new PlacementSearchCursor(ordered, limit);
			var scanned = new HashSet<CPos>();
			for (var visit = 1; visit <= 8; visit++)
			{
				var tests = 0;
				bool Counted(CPos cell)
				{
					tests++;
					scanned.Add(cell);
					return Legal(cell);
				}

				if (cursor.Visit(Counted, Rank, out var selected, out var repicks))
				{
					Assert.That(selected, Is.EqualTo(expected));
					Assert.That(repicks, Is.Zero);
					Assert.That(visit, Is.GreaterThan(1));
					return;
				}

				Assert.That(tests, Is.LessThanOrEqualTo(PlacementSearchCursor.TestsPerVisit));
				Assert.That(scanned.Count, Is.EqualTo(visit * PlacementSearchCursor.TestsPerVisit));
			}

			Assert.Fail("The search did not complete.");
		}

		[Test]
		public void InvalidatedFirstPickResumesAtTheNextUntestedCell()
		{
			var cells = Enumerable.Range(0, 130).Select(i => new CPos(i, 0)).ToArray();
			using var cursor = new PlacementSearchCursor(cells, 1);
			CPos? Rank(IReadOnlyList<CPos> list) => list[0];
			var firstChecks = 0;
			bool Legal(CPos cell) => cell.X == 10 ? ++firstChecks == 1 : cell.X == 64;
			Assert.That(cursor.Visit(Legal, Rank, out _, out var repicks), Is.False);
			Assert.That(repicks, Is.EqualTo(1));
			Assert.That(cursor.Visit(Legal, Rank, out var chosen, out repicks), Is.True);
			Assert.That(chosen, Is.EqualTo(cells[64]));
			Assert.That(firstChecks, Is.EqualTo(2), "one initial check and one final check");
		}

		[Test]
		public void ExhaustionNeverRechecksAnEmptyShortlist()
		{
			var cells = Enumerable.Range(0, 70).Select(i => new CPos(i, 0)).ToArray();
			using var cursor = new PlacementSearchCursor(cells, 1);
			var seen = new HashSet<CPos>();
			bool Legal(CPos cell)
			{
				Assert.That(seen.Add(cell), Is.True);
				return false;
			}

			Assert.That(cursor.Visit(Legal, _ => null, out _, out _), Is.False);
			Assert.That(cursor.Visit(Legal, _ => null, out var selected, out _), Is.True);
			Assert.That(selected, Is.Null);
			Assert.That(seen.Count, Is.EqualTo(cells.Length));
		}

		[Test]
		public void PendingVisitsAdvanceTheStoredScanWithoutReenteringQueuePlanning()
		{
			var root = Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules", "BotModuleLogic");
			var resume = File.ReadAllText(Path.Combine(root, "BaseBuilderQueueManagerCA.PerfBbLaneB.cs"));
			var first = resume.IndexOf("bool ResumePlacement(IBot bot", StringComparison.Ordinal);
			var last = resume.IndexOf("PendingPlacement PlacementSearchFor", first, StringComparison.Ordinal);
			var body = resume[first..last];
			Assert.That(body, Does.Contain("AdvancePlacement(search, out cell)"));
			Assert.That(resume, Does.Contain("VersionOf(OwnAssetClass.Building)").And.Not.Contain("placementOwnAssets.Version;"));
			Assert.That(body, Does.Contain("world.WorldTick - search.StartedTick").And.Contain("ReadyWatchdogTicks"));
			Assert.That(body, Does.Not.Contain("TickQueue(").And.Not.Contain("BotRng").And.Not.Contain("AdvisedDefenseCell("));

			var manager = File.ReadAllText(Path.Combine(root, "BaseBuilderQueueManagerCA.cs"));
			foreach (var line in manager.Replace("\r\n", "\n").Split('\n').Select((text, index) => (text, index))
				.Where(line => line.text.Contains("= ChooseBuildLocation(currentBuilding.Item", StringComparison.Ordinal)))
			{
				var after = manager.Replace("\r\n", "\n").Split('\n').Skip(line.index + 1).Take(3).Select(text => text.Trim()).ToArray();
				// Lane C: NoteClassicScan(queue) records the scan before the yield check, so a yielded scan still counts for the tick.
				if (after[0] == "NoteClassicScan(queue);")
					after = after.Skip(1).ToArray();
				Assert.That(after.Take(2).ToArray(), Is.EqualTo(new[] { "if (placementYield)", "return false;" }));
			}
		}

		[Test]
		public void LazyOrderIsConsumedOnlyThroughTheFirstLegalCell()
		{
			var draws = 0;
			IEnumerable<CPos> Ordered()
			{
				for (var i = 0; i < 100; i++)
				{
					draws++;
					yield return new CPos(i, 0);
				}
			}

			using var cursor = new PlacementSearchCursor(Ordered(), 1);
			Assert.That(cursor.Visit(c => c.X == 2, list => list[0], out var selected, out _), Is.True);
			Assert.That(selected, Is.EqualTo(new CPos(2, 0)));
			Assert.That(draws, Is.EqualTo(3));
		}
	}
}
