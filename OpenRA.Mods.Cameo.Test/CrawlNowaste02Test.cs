#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CrawlNowaste02Test
	{
		[Test]
		public void RollAtEdgeAndProjectBeyondTheNextFrontier()
		{
			Assert.That(CrawlPlacementOrder.Saturated(0, 1), Is.True);
			Assert.That(CrawlPlacementOrder.Saturated(int.MaxValue, 1), Is.True);
			Assert.That(CrawlPlacementOrder.Saturated(1, 1), Is.False);
			var pad = new CVec(3, 3);
			Assert.That(CrawlPlacementOrder.ForwardOrigin(new CPos(55, 24), new CPos(50, 24), pad, 0),
				Is.EqualTo(new CPos(52, 23)));
			Assert.That(CrawlPlacementOrder.ForwardOrigin(new CPos(39, 31), new CPos(42, 31), pad, 0),
				Is.EqualTo(new CPos(40, 30)));
		}

		[Test]
		public void OrderedBranchesBeforeBase()
		{
			var second = CrawlPlacementOrder.Preference(1, 1, 80, false, false);
			var third = CrawlPlacementOrder.Preference(1, 2, 20, false, false);
			var lane = CrawlPlacementOrder.Preference(1, 3, 10, false, false);
			Assert.That(second, Is.LessThan(third));
			Assert.That(third, Is.LessThan(lane));
			Assert.That(lane, Is.LessThan(CrawlPlacementOrder.Preference(2, 0, 0, false, false)));
		}

		[Test]
		public void AccessibleFrontAndSaferRebuild()
		{
			var front = CrawlPlacementOrder.Preference(0, 0, 8, false, false);
			Assert.That(front, Is.LessThan(CrawlPlacementOrder.Preference(0, 0, 90, false, false)));
			Assert.That(front, Is.LessThan(CrawlPlacementOrder.Preference(0, 0, 1, false, true)));
			Assert.That(front, Is.LessThan(CrawlPlacementOrder.Preference(0, 0, 0, true, false)));
			Assert.That(CrawlPlacementOrder.Preference(2, 0, 0, true, true), Is.LessThan(long.MaxValue));
			Assert.That(CrawlPlacementOrder.Preference(3, 0, 0, false, false), Is.EqualTo(long.MaxValue));
		}

		[Test]
		public void EqualServicePenalizesDeathButPreservesSpacing()
		{
			var lost = CrawlPlacementOrder.SaferService(0, true);
			Assert.That(CrawlPlacementOrder.SaferService(0, false), Is.LessThan(lost));
			Assert.That(lost, Is.LessThan(CrawlPlacementOrder.SaferService(1, false)));
			Assert.That(CrawlPlacementOrder.Preference(1, 3, 90, true, false),
				Is.LessThan(CrawlPlacementOrder.Preference(2, 0, 0, false, false)));
			Assert.That(CrawlPlacementOrder.SiteOrder(false, CrawlPlacementOrder.SaferService(3, true), 1),
				Is.LessThan(CrawlPlacementOrder.SiteOrder(true, 0, 0)));
			var advanced = CrawlPlacementOrder.SaferService(CrawlPlacementOrder.ReleasedOrder(true, 0, 1), true);
			var baseCell = CrawlPlacementOrder.SaferService(CrawlPlacementOrder.ReleasedOrder(true, 0, 2), false);
			Assert.That(advanced, Is.LessThan(baseCell));
			Assert.That(baseCell, Is.LessThan(CrawlPlacementOrder.SaferService(CrawlPlacementOrder.ReleasedOrder(true, 1, 0), false)));
		}

		[Test]
		public void IncompleteRefineryTakesBestLegalCellOnOriginalClock()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(0, 0, 500, 1) };
			var cursor = default(PlaceAnywhereCA.Cursor);
			CPos? best = null;
			var score = int.MaxValue;
			CPos? selected = null;
			for (var now = 9593; now <= 9669; now += 4)
			{
				var step = PlaceAnywhereCA.Scan(rects, cursor, 9, null, cell =>
				{
					if (cell.X == 1)
					{
						best = cell;
						score = CrawlPlacementOrder.ReleasedOrder(false, 0, 2);
					}

					return false;
				});
				cursor = step.Next;
				Assert.That(step.Complete, Is.False);
				var expired = CrawlPlacementOrder.Deadline(true, now, 9593, 75);
				Assert.That(CrawlPlacementOrder.ContinueRanking(expired, false, false, 126, 4, true, score),
					Is.EqualTo(now < 9668));
				if (CrawlPlacementOrder.TakeRefinery(score, int.MaxValue, expired))
					selected = best;
				Assert.That(selected.HasValue, Is.EqualTo(now >= 9668));
			}

			Assert.That(selected, Is.EqualTo(new CPos(1, 0)));
		}

		[Test]
		public void NewFieldEndsNoGainHoldWithoutExtendingDeadline()
		{
			Assert.That(CrawlPlacementOrder.WaitForGain(true, true, false, 2), Is.True);
			var gain = CrawlPlacementOrder.Rank(false, 0, 1);
			Assert.That(CrawlPlacementOrder.WaitForGain(true, true, false, gain), Is.False);
			Assert.That(CrawlPlacementOrder.WaitForGain(true, true, CrawlPlacementOrder.Deadline(true, 85, 10, 75), 2), Is.False);
		}

		[Test]
		public void NoLegalCandidateGoesToUnrestrictedAndCanRetry()
		{
			Assert.That(CrawlPlacementOrder.TakeRefinery(int.MaxValue, int.MaxValue, true), Is.False);
			Assert.That(CrawlPlacementOrder.NeedsUnrestricted(true, true, false), Is.True);
			Assert.That(CrawlPlacementOrder.NeedsUnrestricted(true, true, true), Is.False);
			var domain = new[] { new PlaceAnywhereCA.Rect(0, 0, 2, 1) };
			var miss = PlaceAnywhereCA.Scan(domain, default, 2, null, _ => false);
			Assert.That(miss.Complete && miss.Found == null, Is.True);
			var retry = PlaceAnywhereCA.Scan(domain, default, 2, null, c => c.X == 1);
			Assert.That(retry.Found, Is.EqualTo(new CPos(1, 0)));
		}
	}
}
