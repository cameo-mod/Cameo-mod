// M8-0b G2 (addendum 03 section 5): arithmetic of the per-queue paid meter. Pure; no world. Every case ticks: BeginTick, Observe, Close.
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
			m.BeginTick(0);
			m.Observe(a, 1, 0);
			m.Observe(b, 1, 0);
			Assert.That(m.Close(0), Is.Null, "the first close opens the window");
			m.BeginTick(50);
			m.Observe(a, 1, 40);
			m.Observe(b, 1, 30);
			Assert.That(m.Close(50), Is.Null, "the window is still open");
			m.BeginTick(100);
			m.Observe(a, 1, 40);
			m.Observe(b, 1, 30);
			Assert.That(m.Close(100)[1].Paid, Is.EqualTo(70));
		}

		[Test]
		public void ARefundLowersTheQueueTotal()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			m.BeginTick(0);
			m.Observe(a, 1, 0);
			m.Close(0);
			m.BeginTick(10);
			m.Observe(a, 1, 40);
			m.Close(10);
			m.BeginTick(20);
			m.Observe(a, 1, 10);
			m.Close(20);
			Assert.That(m.Close(100)[1].Paid, Is.EqualTo(10));
		}

		[Test]
		public void QueuesAreSummedSeparately()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			var c = new object();
			m.BeginTick(0);
			m.Observe(a, 1, 0);
			m.Observe(c, 2, 0);
			m.Close(0);
			m.BeginTick(50);
			m.Observe(a, 1, 25);
			m.Observe(c, 2, 20);
			var closed = m.Close(100);
			Assert.That(closed[1].Paid, Is.EqualTo(25));
			Assert.That(closed[2].Paid, Is.EqualTo(20));
		}

		[Test]
		public void ANonzeroFirstObservationIsABaselineThatMakesTheWindowIncomplete()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			m.BeginTick(0);
			m.Observe(a, 1, 500);
			m.Close(0);
			m.BeginTick(100);
			m.Observe(a, 1, 500);
			var closed = m.Close(100);
			Assert.That(closed[1].Paid, Is.EqualTo(0));
			Assert.That(closed[1].Incomplete, Is.True, "the cash before the first sight is unknown: not guessed");
		}

		[Test]
		public void AZeroFirstObservationKeepsTheWindowComplete()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			m.BeginTick(0);
			m.Observe(a, 1, 0);
			m.Close(0);
			m.BeginTick(100);
			m.Observe(a, 1, 0);
			Assert.That(m.Close(100)[1].Incomplete, Is.False);
		}

		[Test]
		public void AnItemThatLeavesUnfinishedIsCountedAndMarksTheWindowIncomplete()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			m.BeginTick(0);
			m.Observe(a, 1, 0);
			m.Close(0);
			m.BeginTick(10);
			m.Observe(a, 1, 40);
			m.Close(10);
			m.BeginTick(20);
			m.Close(20);
			var closed = m.Close(100);
			Assert.That(closed[1].LeftUnfinished, Is.EqualTo(1));
			Assert.That(closed[1].Incomplete, Is.True, "a cancelled or replaced item cannot be attributed to a tick");
			Assert.That(closed[1].Paid, Is.EqualTo(40), "its paid cash up to its last sample still counts");
		}

		[Test]
		public void AnItemThatLeavesDoneIsNotUnfinished()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			m.BeginTick(0);
			m.Observe(a, 1, 0);
			m.Close(0);
			m.BeginTick(10);
			m.Observe(a, 1, 40, done: true);
			m.Close(10);
			m.BeginTick(20);
			m.Close(20);
			var closed = m.Close(100);
			Assert.That(closed[1].LeftUnfinished, Is.EqualTo(0));
			Assert.That(closed[1].Incomplete, Is.False);
		}

		[Test]
		public void ASecondObservationInOneTickIsIgnored()
		{
			var m = new PaidCashPerQueue(100);
			var a = new object();
			m.BeginTick(0);
			m.Observe(a, 1, 0);
			m.Observe(a, 1, 40);
			m.Close(0);
			m.BeginTick(10);
			m.Observe(a, 1, 40);
			m.Close(10);
			Assert.That(m.Close(100)[1].Paid, Is.EqualTo(40));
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
