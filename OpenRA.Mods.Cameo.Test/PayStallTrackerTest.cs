// M8-0b G3 (addendum 04): arithmetic of the per-item payment-stall tracker. Pure; no world.
using System;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PayStallTrackerTest
	{
		static void Step(PayStallTracker t, long tick, object key, bool atHead, bool done, int paid)
		{
			t.BeginTick(tick);
			t.Observe(key, 1, "e1", atHead, done, paid);
			t.EndTick();
		}

		[Test]
		public void FirstObservationOnlySetsTheBaseline()
		{
			var t = new PayStallTracker();
			var k = new object();
			Step(t, 0, k, true, false, 0);
			Assert.That(t.Drain(), Is.Empty);
			Assert.That(t.Live, Is.EqualTo(1));
		}

		[Test]
		public void AHeadTickWithNoPaymentMovementIsAStall()
		{
			var t = new PayStallTracker();
			var k = new object();
			Step(t, 0, k, true, false, 0);
			Step(t, 1, k, true, false, 0);
			Step(t, 2, k, true, false, 0);
			Step(t, 3, k, true, false, 50);
			Step(t, 4, k, true, true, 50);
			var r = t.Drain();
			Assert.That(r.Count, Is.EqualTo(1));
			Assert.That(r[0], Is.EqualTo(new PayStallRecord(1, "e1", 3, 2, true)));
		}

		[Test]
		public void ANotAtHeadItemCountsNoHeadTicks()
		{
			var t = new PayStallTracker();
			var k = new object();
			Step(t, 0, k, false, false, 0);
			Step(t, 1, k, false, false, 0);
			Step(t, 2, k, false, true, 0);
			Assert.That(t.Drain()[0], Is.EqualTo(new PayStallRecord(1, "e1", 0, 0, true)));
		}

		[Test]
		public void AnItemThatLeavesUnfinishedIsRecordedNotDone()
		{
			var t = new PayStallTracker();
			var k = new object();
			Step(t, 0, k, true, false, 0);
			Step(t, 1, k, true, false, 0);
			t.BeginTick(2);
			t.EndTick();
			var r = t.Drain();
			Assert.That(r.Count, Is.EqualTo(1));
			Assert.That(r[0], Is.EqualTo(new PayStallRecord(1, "e1", 1, 1, false)));
			Assert.That(t.Live, Is.EqualTo(0));
		}

		[Test]
		public void QueuesAreTrackedSeparately()
		{
			var t = new PayStallTracker();
			var a = new object();
			var b = new object();
			t.BeginTick(0);
			t.Observe(a, 1, "x", true, false, 0);
			t.Observe(b, 2, "y", true, false, 0);
			t.EndTick();
			t.BeginTick(1);
			t.Observe(a, 1, "x", true, true, 0);
			t.Observe(b, 2, "y", true, false, 0);
			t.EndTick();
			var r = t.Drain();
			Assert.That(r.Count, Is.EqualTo(1));
			Assert.That(r[0].Queue, Is.EqualTo(1));
			Assert.That(r[0].Item, Is.EqualTo("x"));
			Assert.That(t.Live, Is.EqualTo(1));
		}

		[Test]
		public void BackwardsTicksAreRefused()
		{
			var t = new PayStallTracker();
			t.BeginTick(5);
			Assert.Throws<ArgumentOutOfRangeException>(() => t.BeginTick(4));
		}

		[Test]
		public void NullKeyIsRefused()
		{
			var t = new PayStallTracker();
			t.BeginTick(0);
			Assert.Throws<ArgumentNullException>(() => t.Observe(null, 1, "x", true, false, 0));
		}
	}
}
