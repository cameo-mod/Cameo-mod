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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class ProtectLeash01Test
	{
		// PROTECT-LEASH-01, the pure half (ProtectLeashCA). Every number here is a test input; the production values are learned knobs with priors and safety clamps.

		static readonly int[] Xs = { 10, 20, 14 };
		static readonly int[] Ys = { 10, 10, 18 };

		[Test]
		public void CoreIsTheSpreadOfTheHomeCluster()
		{
			// Mean cell (14, 12); the farthest member is (20, 10): dx 6, dy -2 -> 40 -> 6 cells; (14,18): dy 6 -> 36 -> 6; (10,10): dx -4, dy -2 -> 20.
			Assert.That(ProtectLeashCA.CoreCells(Xs, Ys), Is.EqualTo(6));
			Assert.That(ProtectLeashCA.CoreCells(new[] { 5 }, new[] { 5 }), Is.EqualTo(0), "one building: no spread");
			Assert.That(ProtectLeashCA.CoreCells(Array.Empty<int>(), Array.Empty<int>()), Is.EqualTo(0), "no cluster: no core");
		}

		[Test]
		public void HomeDistanceIsTheNearestMemberAndFollowsTheCrawl()
		{
			Assert.That(ProtectLeashCA.NearestCells(20, 14, Xs, Ys), Is.EqualTo(4), "nearest is (20,10)");
			Assert.That(ProtectLeashCA.NearestCells(0, 0, Array.Empty<int>(), Array.Empty<int>()), Is.EqualTo(-1), "no home");

			// The crawl adds a forward building: the cell far from the old base is now near a home building.
			var xs = new[] { 10, 20, 14, 60 };
			var ys = new[] { 10, 10, 18, 40 };
			Assert.That(ProtectLeashCA.NearestCells(58, 40, xs, ys), Is.EqualTo(2));
			Assert.That(ProtectLeashCA.NearestCells(58, 40, Xs, Ys), Is.GreaterThan(30));
		}

		[Test]
		public void LeashIsAPermilleOfTheCoreWithinSafetyClamps()
		{
			Assert.That(ProtectLeashCA.LeashCells(10, 1800, 200), Is.EqualTo(18));
			Assert.That(ProtectLeashCA.LeashCells(10, 0, 200), Is.EqualTo(11), "permille clamps to 1000 and the leash never sits inside the core (core + 1)");
			Assert.That(ProtectLeashCA.LeashCells(10, 99999, 200), Is.EqualTo(40), "permille clamps to 4000");
			Assert.That(ProtectLeashCA.LeashCells(100, 4000, 150), Is.EqualTo(150), "never beyond the map");
			Assert.That(ProtectLeashCA.LeashCells(0, 1800, 200), Is.EqualTo(1), "a one-building base: 1 cell");
			Assert.That(ProtectLeashCA.LeashCells(-5, 1800, 200), Is.EqualTo(1));
			Assert.That(ProtectLeashCA.LeashCells(10, 1800, 3), Is.EqualTo(11), "a map clamp below the core cannot put the leash inside it");
		}

		[Test]
		public void BeyondLeashAndInsideCoreHandleAnUnknownHome()
		{
			Assert.That(ProtectLeashCA.BeyondLeash(18, 18), Is.False);
			Assert.That(ProtectLeashCA.BeyondLeash(19, 18), Is.True);
			Assert.That(ProtectLeashCA.BeyondLeash(-1, 18), Is.False, "no home, no leash");
			Assert.That(ProtectLeashCA.InsideCore(10, 10), Is.True);
			Assert.That(ProtectLeashCA.InsideCore(11, 10), Is.False);
			Assert.That(ProtectLeashCA.InsideCore(-1, 10), Is.True, "an unknown home counts as the core: fight");
		}

		[Test]
		public void VerdictAlwaysFightsInsideTheCore()
		{
			Assert.That(ProtectLeashCA.Judge(5, 10, 100, 1, 1000000, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Core), "one weak unit, huge enemy, still the core");
			Assert.That(ProtectLeashCA.Judge(-1, 10, 0, 0, 1000000, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Core));
		}

		[Test]
		public void VerdictOutsideTheCoreNeedsUnitsAndCover()
		{
			// Outside the core: fewer units than the minimum commit refuses, whatever the value.
			Assert.That(ProtectLeashCA.Judge(15, 10, 9000, 2, 100, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseSmall));
			Assert.That(ProtectLeashCA.Judge(15, 10, 9000, 3, 100, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));

			// Cover at the margin: own x 1000 >= enemy x milli. Enemy 5000 at 1200 milli needs own 6000.
			Assert.That(ProtectLeashCA.Judge(15, 10, 6000, 5, 5000, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));
			Assert.That(ProtectLeashCA.Judge(15, 10, 5999, 5, 5000, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseWeak));

			// Nothing known or seen that can fight: engage (a lone truck is not a threat).
			Assert.That(ProtectLeashCA.Judge(15, 10, 100, 3, 0, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));
		}

		[Test]
		public void VerdictKnobsAreClampedAndProductsSaturate()
		{
			// engageMilli below its clamp (800) behaves as 800: enemy 5000 needs own 4000.
			Assert.That(ProtectLeashCA.Judge(15, 10, 4000, 5, 5000, 1, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));
			Assert.That(ProtectLeashCA.Judge(15, 10, 3999, 5, 5000, 1, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseWeak));

			// minCommit above its clamp (8) behaves as 8.
			Assert.That(ProtectLeashCA.Judge(15, 10, 9000, 7, 100, 1200, 99), Is.EqualTo(ProtectLeashCA.Verdict.RefuseSmall));

			// No wrap on huge inputs.
			Assert.That(ProtectLeashCA.Judge(15, 10, long.MaxValue, 5, long.MaxValue, 4000, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));
			Assert.That(ProtectLeashCA.Judge(15, 10, 1, 5, long.MaxValue, 4000, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseWeak));
			Assert.That(ProtectLeashCA.Judge(15, 10, -5, 5, 10, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseWeak), "negative own value reads as 0");
		}

		[Test]
		public void KeepCountCoversTheKnownThreatThenReleasesTheRest()
		{
			var values = new long[] { 3000, 2000, 1000, 500, 500 };

			// Threat 2000 at 1500 milli needs 3000: the first unit covers it, the floor (3) keeps three.
			Assert.That(ProtectLeashCA.KeepCount(values, 2000, 1500, 3), Is.EqualTo(3));

			// Threat 6000 at 1500 milli needs 9000: nothing covers it, keep all five.
			Assert.That(ProtectLeashCA.KeepCount(values, 6000, 1500, 3), Is.EqualTo(5));

			// Threat 4000 needs 6000: 3000 + 2000 + 1000 = 6000 at the third unit.
			Assert.That(ProtectLeashCA.KeepCount(values, 4000, 1500, 1), Is.EqualTo(3));

			// No known threat: only the minimum commit stays.
			Assert.That(ProtectLeashCA.KeepCount(values, 0, 1500, 2), Is.EqualTo(2));

			// A squad smaller than the floor keeps what it has; an empty squad keeps 0.
			Assert.That(ProtectLeashCA.KeepCount(new long[] { 700 }, 0, 1500, 3), Is.EqualTo(1));
			Assert.That(ProtectLeashCA.KeepCount(Array.Empty<long>(), 5000, 1500, 3), Is.EqualTo(0));

			// keepMilli below its clamp (1000) behaves as 1000: threat 3000 needs exactly 3000.
			Assert.That(ProtectLeashCA.KeepCount(values, 3000, 1, 1), Is.EqualTo(1));
		}

		[Test]
		public void PriorsAreInsideTheirClamps()
		{
			Assert.That(ProtectLeashCA.LeashPrior, Is.InRange(ProtectLeashCA.MinLeash, ProtectLeashCA.MaxLeash));
			Assert.That(ProtectLeashCA.EngagePrior, Is.InRange(ProtectLeashCA.MinEngage, ProtectLeashCA.MaxEngage));
			Assert.That(ProtectLeashCA.CommitPrior, Is.InRange(ProtectLeashCA.MinCommit, ProtectLeashCA.MaxCommit));
			Assert.That(ProtectLeashCA.KeepPrior, Is.InRange(ProtectLeashCA.MinKeep, ProtectLeashCA.MaxKeep));
		}
	}
}
