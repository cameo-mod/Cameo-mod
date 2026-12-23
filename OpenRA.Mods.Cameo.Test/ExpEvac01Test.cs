using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ExpEvac01Test
	{
		[Test]
		public void ExposureAndRecentHitsVetoPacking()
		{
			var e = new YardEvacuation { LastHit = 20 };
			Assert.That(e.TooLate(270, 250, false), Is.True);
			Assert.That(e.TooLate(271, 250, false), Is.False);
			Assert.That(e.TooLate(271, 250, true), Is.True);
		}

		[Test]
		public void ParkEndsOnlyWhenObservedThreatAgesOut()
		{
			Assert.That(YardEvacuation.ParkUntil(1, 900), Is.EqualTo(int.MaxValue));
			Assert.That(YardEvacuation.ParkUntil(0, 900), Is.EqualTo(900));
		}

		[Test]
		public void RefusedMoveAllowsOnlyOneRetryUntilThreatBreaks()
		{
			var e = new YardEvacuation { Status = YardEvacuation.State.Lost };
			e.Commit(new CPos(1, 2), 0);
			Assert.That(e.Refused(249, 250, false), Is.False);
			Assert.That(e.Refused(250, 250, true), Is.False);
			Assert.That(e.Refused(500, 250, false), Is.True);
			e.Observe(750, 2000, 0, 250);
			Assert.That(e.Observe(1000, 2000, 0, 250), Is.True);
			e.Commit(new CPos(1, 2), 1000);
			Assert.That(e.Refused(1250, 250, false), Is.True);
			Assert.That(e.Observe(2000, 2000, 0, 250), Is.False);
			e.Observe(2250, 0, 0, 250);
			e.Observe(2500, 2000, 0, 250);
			Assert.That(e.Observe(2750, 2000, 0, 250), Is.True);
		}

		[Test]
		public void LostWaitsForLearnedDelayAndOrdersOnce()
		{
			var e = new YardEvacuation();
			Assert.That(e.Observe(100, 2000, 100, 500), Is.False);
			Assert.That(e.Observe(599, 2000, 100, 500), Is.False);
			Assert.That(e.Observe(600, 2000, 100, 500), Is.True);
			var site = new CPos(5, 6);
			Assert.That(e.Commit(site, 600), Is.True);
			Assert.That(e.Observe(850, 0, 0, 500), Is.False);
			Assert.That(e.Observe(1100, 4000, 0, 500), Is.False);
			Assert.That(e.Commit(new CPos(7, 8), 1100), Is.False);
			Assert.That(e.Destination, Is.EqualTo(site));
		}

		[TestCase(0, 0, "Quiet")]
		[TestCase(2000, 2000, "Holdable")]
		[TestCase(500, 0, "Holdable")]
		public void UnknownOrDefendedSiteBreaksTheLossWindow(int observed, int cover, string expected)
		{
			var e = new YardEvacuation();
			e.Observe(0, 2000, 0, 500);
			Assert.That(e.Observe(500, observed, cover, 500), Is.False);
			Assert.That(e.Status.ToString(), Is.EqualTo(expected));
			Assert.That(e.Observe(750, 2000, 0, 500), Is.False);
		}

		[TestCase(0, 250)]
		[TestCase(5000, 750)]
		public void NoSafeSiteNeverPacksAndClampBoundsTheClock(int requested, int expected)
		{
			var e = new YardEvacuation();
			e.Observe(0, 3000, 0, requested);
			Assert.That(e.Observe(expected - 1, 3000, 0, requested), Is.False);
			Assert.That(e.Observe(expected, 3000, 0, requested), Is.True);
			Assert.That(e.Commit(null, expected), Is.False);
			Assert.That(e.Status, Is.EqualTo(YardEvacuation.State.Lost));
			Assert.That(e.Observe(expected + 250, 3000, 0, requested), Is.True);
			Assert.That(e.Commit(new CPos(9, 3), expected + 250), Is.True);
		}
	}
}
