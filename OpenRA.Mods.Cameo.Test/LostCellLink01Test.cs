// SPDX-License-Identifier: GPL-3.0-or-later
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class LostCellLink01Test
	{
		[TestCase(8987, true, true, 49)]
		[TestCase(9736, true, true, 49)]
		[TestCase(9737, true, true, 46)]
		[TestCase(8987, false, true, 46)]
		[TestCase(8987, true, false, 46)]
		public void RepeatedLossKeepsALegalExit(int now, bool alternate, bool enabled, int expected)
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(46, 31, 4, 1) };
			var latest = 8730;
			bool Lost(CPos c) => c.X == 46 && now - latest <= 750;
			Assert.That(Lost(new CPos(46, 31)), Is.EqualTo(now <= 9480));
			latest = 8986;
			var step = LostCellLinkCA.Scan(rects, default, 4, null, enabled ? Lost : null,
				c => c.X == 46 || (alternate && c.X == 49));
			Assert.That(step.Found, Is.EqualTo(new CPos(expected, 31)));
			Assert.That(step.Tested, Is.LessThanOrEqualTo(4));
		}

		[TestCase(true, 49)]
		[TestCase(false, 46)]
		public void SpreadKeepsNonForwardCleanGoalOverLostForwardNative(bool enabled, int expected)
		{
			var first = new CrawlSiteCA(new CPos(49, 31), 0, 0, 0, false, false);
			var next = new CrawlSiteCA(new CPos(46, 31), 1000000, 0, 1, true, true);
			Assert.That(CrawlSpreadCA.Forward(first), Is.False);
			Assert.That(CrawlSpreadCA.Forward(next), Is.True);
			Assert.That((LostCellLinkCA.KeepEarlier(enabled, first, next) ? first : next).Cell.X, Is.EqualTo(expected));
		}

		[TestCase(46, true, 49)]
		[TestCase(50, true, 50)]
		[TestCase(46, false, 46)]
		[TestCase(-1, true, 49)]
		public void HoldRechecksRefusedRankTwo(int nearest, bool legal, int expected)
		{
			Assert.That(CrawlHoldCA.UseRank(2, false), Is.False);
			CPos? scanned = nearest < 0 ? null : new CPos(nearest, 31);
			var kept = new CPos(49, 31);
			var use = LostCellLinkCA.UseKept(scanned, kept, _ => legal, c => c.X == 46);
			Assert.That(use ? kept.X : nearest, Is.EqualTo(expected));
		}

		[Test]
		public void CleanFallbackBeatsLostForwardButNeverUsesBlockedCell()
		{
			var lost = CrawlPlacementOrder.Preference(0, 0, 0, true, false);
			var clean = CrawlPlacementOrder.Preference(2, 0, 0, false, false);
			Assert.That(LostCellLinkCA.Merit(lost, true), Is.GreaterThan(clean));
			Assert.That(LostCellLinkCA.Merit(long.MaxValue, true), Is.EqualTo(long.MaxValue));
		}
	}
}
