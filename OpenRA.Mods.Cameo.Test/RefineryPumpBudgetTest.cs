#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class RefineryPumpBudgetTest
	{
		[TestCase(64, 512, false, 64)]
		[TestCase(64, 512, true, 128)]
		[TestCase(64, 75, true, 75)]
		[TestCase(1, 1, true, 1)]
		public void OneGrantAcrossEpisodes(int normal, int deadline, bool ready, int limit)
		{
			var b = new RefinerySiteSearch.PumpBudget(normal, deadline, ready);
			Assert.That(b.Left, Is.EqualTo(limit));
			var used = 0;
			for (var remaining = 17; remaining > 0; remaining--)
			{
				var share = b.Share(remaining, deadline);
				var unused = remaining % 2 == 0 ? share / 2 : 0;
				used += share - unused;
				b.Settle(share, unused);
				Assert.That(b.Left, Is.EqualTo(limit - used));
				Assert.That(b.Left, Is.GreaterThanOrEqualTo(0));
			}

			Assert.That(b.Share(1, deadline), Is.Zero);
		}

		[TestCase(false, 3, true, 0, true)]
		[TestCase(true, 0, false, 3, false)]
		[TestCase(false, 1, false, 2, true)]
		[TestCase(true, 2, true, 2, false)]
		public void DispatchPreservesSpacingThenServiceThenStableOrder(bool relaxed, int rank, bool bestRelaxed, int bestRank, bool wins)
		{
			Assert.That(RefinerySiteSearch.BetterForPlacement(relaxed, rank, bestRelaxed, bestRank), Is.EqualTo(wins));
		}

		[Test]
		public void TerminalSweepIsSharedAndRenewsOnNextPump()
		{
			for (var call = 0; call < 2; call++)
			{
				var b = new RefinerySiteSearch.PumpBudget(64, 512, true);
				Assert.That(b.AllowPoll(false), Is.True);
				Assert.That(b.AllowPoll(true), Is.True);
				Assert.That(b.AllowPoll(false), Is.True);
				Assert.That(b.AllowPoll(true), Is.False);
			}
		}

		[Test]
		public void FieldReplacementBetweenChunksDiscardsPreparedSites()
		{
			var work = new RefinerySiteSearch.AnchorWork();
			var anchor = new CPos(12, 14);
			var oldCells = Enumerable.Range(1, 36).Select(x => new CPos(x, 14)).ToArray();
			var moved = Enumerable.Range(1, 36).Select(x => new CPos(x, 24)).ToArray();
			var claim = new RefineryAnchorClaim(anchor, anchor, 0, 1, oldCells);
			work.Begin(anchor, new[] { anchor }, oldCells);
			work.Step();
			Assert.That(work.Preparing, Is.True);
			Assert.That(work.Inner, Is.Not.Empty);
			Assert.That(work.Resume(claim.MatchesField(oldCells)), Is.True);
			Assert.That(work.Resume(claim.MatchesField(moved)), Is.False);
			Assert.That(work.Preparing, Is.False);
			Assert.That(work.Inner, Is.Empty);
			Assert.That(work.Outer, Is.Empty);
			Assert.That(work.Cells.Count, Is.Zero);

			var tiles = new List<CPos> { anchor };
			tiles[0] = new CPos(12, 22);
			work.Begin(anchor, tiles, moved);
			while (work.Preparing)
				work.Step();
			Assert.That(work.Outer.Contains(tiles[0]), Is.True);
			Assert.That(work.Outer.Contains(anchor), Is.False);
		}

		[Test]
		public void FirstReadyVisitOrdersLegalCurrentClaimEvenOnMinedOutGround()
		{
			var search = System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory,
				"source/mods/CA/Traits/BotModules/BotModuleLogic/RefinerySiteSearch.cs")).Replace("\r\n", "\n");
			var start = search.IndexOf("bool TryPlace(", System.StringComparison.Ordinal);
			var end = search.IndexOf("void Revalidate(", start, System.StringComparison.Ordinal);
			var place = search[start..end];
			// A depleted field retains its published cells. Only samples need a new gap check.
			Assert.That(place, Does.Contain("if (c.Claim is { } claim\n\t\t\t\t\t? !law.RefineryClaimCurrent(claim)\n\t\t\t\t\t: RefinerySiteSearchLogic.NeedsGapCheck"));
			Assert.That(search, Does.Not.Contain("ResourcePresent("));
			var legal = place.IndexOf("if (!LegalFor(e, c))", System.StringComparison.Ordinal);
			var stale = place.IndexOf("!law.RefineryClaimCurrent(claim)", System.StringComparison.Ordinal);
			var discard = place.IndexOf("e.Best.Remove(c);", stale, System.StringComparison.Ordinal);
			var emit = place.IndexOf("qm.EmitEpisodePlacement(bot, e.Queue, e.Item, c.Cell, c.Claim,", System.StringComparison.Ordinal);
			Assert.That(legal, Is.GreaterThanOrEqualTo(0));
			Assert.That(stale, Is.GreaterThan(legal));
			Assert.That(discard, Is.GreaterThan(stale));
			Assert.That(emit, Is.GreaterThan(discard));
			Assert.That(place[discard..emit], Does.Contain("continue;"));
			Assert.That(place[legal..emit], Does.Not.Contain("return").And.Not.Contain("break;"));
		}

		[Test]
		public void SlicedPreparationKeepsOrderAndBothFootprintGaps()
		{
			var work = new RefinerySiteSearch.AnchorWork();
			var anchor = new CPos(12, 14);
			var cells = (from x in Enumerable.Range(5, 15)
				from y in Enumerable.Range(7, 15)
				select new CPos(x, y)).Reverse().ToArray();
			var field = new[] { anchor, new CPos(13, 14), new CPos(15, 16) };
			work.Begin(anchor, cells, field);
			work.Step();
			Assert.That(work.Preparing, Is.True);
			for (var i = 0; i < 32 && work.Preparing; i++)
				work.Step();

			Assert.That(work.Preparing, Is.False);
			var expected = cells.OrderBy(c => (c - anchor).LengthSquared).ThenBy(c => c.X).ThenBy(c => c.Y);
			var actual = new List<CPos>();
			while (work.Cells.TryDequeue(out var cell, out _))
			{
				actual.Add(cell);
				var distance = field.Min(f => System.Math.Max(System.Math.Abs(f.X - cell.X), System.Math.Abs(f.Y - cell.Y)));
				var gap = BaseBuilderQueueEvalCA.FootprintGap(new[] { cell }, work.Inner, work.Outer);
				Assert.That(gap, Is.EqualTo(distance <= 1 ? 0 : distance == 2 ? 1 : -1));
			}

			Assert.That(actual, Is.EqualTo(expected));
			work.Begin(anchor, cells, field);
			work.Step();
			work.Begin(anchor, new[] { anchor }, null);
			work.Step();
			Assert.That(work.Cells.Count, Is.EqualTo(1));
			Assert.That(work.Inner, Is.Empty);
			Assert.That(work.Outer, Is.Empty);
			work.Reset();
		}
	}
}
