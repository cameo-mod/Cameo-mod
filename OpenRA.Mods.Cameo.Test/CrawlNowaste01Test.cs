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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CrawlNowaste01Test
	{
		[Test]
		public void EdgeOfFootprintWinsAndEqualityDoesNot()
		{
			var goal = new CPos(10, 4);
			var nearest = System.Math.Min((new CPos(4, 4) - goal).LengthSquared, (new CPos(6, 4) - goal).LengthSquared);
			Assert.That(CrawlPlacementOrder.Gain(goal, 25, nearest), Is.EqualTo(9));
			Assert.That(CrawlPlacementOrder.Gain(goal, 16, nearest), Is.Zero);
			Assert.That(CrawlPlacementOrder.Gain(goal, 9, nearest), Is.EqualTo(-7));
			Assert.That(CrawlPlacementOrder.Gain(null, 25, nearest), Is.Zero);
			Assert.That(CrawlPlacementOrder.Gain(goal, int.MaxValue, nearest), Is.Zero);
		}

		[TestCase(false, 1, 2, 0)]
		[TestCase(false, 0, 1, 1)]
		[TestCase(false, -1, 0, 2)]
		[TestCase(true, 5, 6, 3)]
		public void ProtectedTilesCannotWinAsProgress(bool planned, int current, int other, int rank)
		{
			Assert.That(CrawlPlacementOrder.Rank(planned, current, other), Is.EqualTo(rank));
		}

		[TestCase(true, true, 0, 1)]
		[TestCase(true, true, 1, 1)]
		[TestCase(true, true, 2, 2)]
		[TestCase(true, false, 0, 3)]
		[TestCase(true, false, 2, 4)]
		[TestCase(false, false, 1, 2)]
		[TestCase(false, false, 3, 3)]
		public void ServingBeatsProgress(bool refinery, bool serves, int rank, int tier)
		{
			Assert.That(CrawlPlacementOrder.Tier(refinery, serves, rank), Is.EqualTo(tier));
		}

		[Test]
		public void DuplicateBeforeWinningSiteConsumesGrantAndResumes()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(1, 1, 1, 1), new PlaceAnywhereCA.Rect(1, 1, 2, 1) };
			var seen = new HashSet<CPos>();
			var step = PlaceAnywhereCA.Scan(rects, default, 2, seen, c => c.X == 2);
			Assert.That(step.Complete, Is.False);
			Assert.That(step.Tested, Is.EqualTo(1));
			Assert.That(step.Found, Is.Null);
			var resumed = PlaceAnywhereCA.Scan(rects, step.Next, 1, seen, c => c.X == 2);
			Assert.That(resumed.Found, Is.EqualTo(new CPos(2, 1)));
		}

		[Test]
		public void LinkCanUseItsOwnPlanButAnotherBuildingCannot()
		{
			Assert.That(CrawlPlacementOrder.Rank(true, 5, 0, true, 5), Is.Zero);
			Assert.That(CrawlPlacementOrder.Rank(true, 5, 0, false, 5), Is.EqualTo(3));
			Assert.That(CrawlPlacementOrder.Rank(true, 4, 0, true, 5), Is.EqualTo(2));
			Assert.That(CrawlPlacementOrder.Rank(false, 4, 5, false, 5), Is.EqualTo(1));
		}

		[Test]
		public void SpacingPrecedesAdvanceAndServicePrecedesSpacing()
		{
			Assert.That(CrawlPlacementOrder.SiteOrder(false, 3, 1),
				Is.LessThan(CrawlPlacementOrder.SiteOrder(true, 0, 0)));
			Assert.That(CrawlPlacementOrder.SiteOrder(false, 0, 1),
				Is.LessThan(CrawlPlacementOrder.SiteOrder(false, 2, 0)));
			Assert.That(CrawlPlacementOrder.ReleasedOrder(true, 2, 3),
				Is.LessThan(CrawlPlacementOrder.ReleasedOrder(false, 0, 0)));
			Assert.That(CrawlPlacementOrder.ReleasedOrder(true, 0, 2),
				Is.LessThan(CrawlPlacementOrder.ReleasedOrder(true, 1, 0)));
		}

		[TestCase(8)]
		[TestCase(32)]
		[TestCase(64)]
		public void VisitsReserveRoomForRevalidation(int grant)
		{
			Assert.That(CrawlPlacementOrder.CursorSlots(grant, true) * 3 + 4, Is.LessThanOrEqualTo(grant));
			Assert.That(CrawlPlacementOrder.CursorSlots(grant, false) + 4, Is.LessThanOrEqualTo(grant));
			Assert.That(CrawlPlacementOrder.CursorSlots(grant, true), Is.Positive);
		}

		[Test]
		public void DeadlineEndsPreferenceButNeverCertifiesNoService()
		{
			Assert.That(CrawlPlacementOrder.PreferRefinery(1, 2, 3, 4), Is.True);
			Assert.That(CrawlPlacementOrder.PreferRefinery(1, 2, 4, 4), Is.False);
			Assert.That(CrawlPlacementOrder.PreferRefinery(2, 4, 4, 4), Is.True);
			Assert.That(CrawlPlacementOrder.PreferRefinery(6, 12, 4, 4), Is.True);
			Assert.That(CrawlPlacementOrder.EndPreference(3, 4, false, 2), Is.False);
			Assert.That(CrawlPlacementOrder.EndPreference(4, 4, false, 2), Is.True);
			Assert.That(CrawlPlacementOrder.EndPreference(4, 4, true, 2), Is.True);
			Assert.That(CrawlPlacementOrder.EndPreference(4, 4, true, 4), Is.False);
			Assert.That(CrawlPlacementOrder.EndPreference(5, 4, true, 12), Is.False);
		}
	}
}
