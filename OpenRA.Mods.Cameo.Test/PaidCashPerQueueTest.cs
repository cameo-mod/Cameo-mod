// M8-0b G2 (addendum 03 section 5): arithmetic of the per-queue paid-cash meter. Pure; no world.
using System;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PaidCashPerQueueTest
	{
		[Test]
		public void SumsThePaidDeltasOfEachQueueInAWindow()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			var b = new object();
			m.Observe(a, 1, 0);
			m.Observe(a, 1, 40);
			m.Observe(b, 1, 0);
			m.Observe(b, 1, 30);
			Assert.That(m.Close(99), Is.Null, "the window is still open");
			var closed = m.Close(100);
			Assert.That(closed[1], Is.EqualTo(70));
		}

		[Test]
		public void ARefundLowersTheQueueTotal()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			m.Observe(a, 1, 0);
			m.Observe(a, 1, 40);
			m.Observe(a, 1, 10);
			Assert.That(m.Close(100)[1], Is.EqualTo(10));
		}

		[Test]
		public void QueuesAreSummedSeparately()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			var c = new object();
			m.Observe(a, 1, 0);
			m.Observe(a, 1, 25);
			m.Observe(c, 2, 0);
			m.Observe(c, 2, 20);
			var closed = m.Close(100);
			Assert.That(closed[1], Is.EqualTo(25));
			Assert.That(closed[2], Is.EqualTo(20));
		}

		[Test]
		public void AnItemsFirstObservationIsOnlyABaseline()
		{
			var m = new PaidCashPerQueue(100);
			m.Observe(new object(), 1, 500);
			Assert.That(m.Close(100)[1], Is.EqualTo(0));
		}

		[Test]
		public void AnItemUnseenInAWindowIsForgottenAndRebaselines()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			m.Observe(a, 1, 0);
			m.Observe(a, 1, 40);
			m.Close(100);
			m.Close(200);
			m.Observe(a, 1, 90);
			Assert.That(m.Close(300)[1], Is.EqualTo(0), "after being forgotten, the next observation is a new baseline");
		}

		[Test]
		public void TheWindowOpensAtTheFirstCloseCall()
		{
			var m = new PaidCashPerQueue(100);
			Assert.That(m.Close(50), Is.Null);
			Assert.That(m.Close(149), Is.Null);
			Assert.That(m.Close(150), Is.Not.Null);
		}

		[Test]
		public void NonPositiveWindowAndNullKeyAreRefused()
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => new PaidCashPerQueue(0));
			var m = new PaidCashPerQueue(100);
			Assert.Throws<ArgumentNullException>(() => m.Observe(null, 1, 0));
		}
	}
}
