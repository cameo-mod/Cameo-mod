// M8-0b G3 / N3: producer-paused head ticks (every production trait of the queue paused, so the engine skips the head) are a bucket of their own, never a stall.
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PayStallProducerPausedTest
	{
		static void Step(PayStallTracker t, long tick, object key, int remaining, bool producerPaused, bool done = false)
		{
			t.BeginTick(tick);
			t.Observe(key, 1, "e1", true, true, done, false, true, remaining, producerPaused);
			t.EndTick();
		}

		[Test]
		public void ProducerPausedTicksAreCountedApartAndAreNotStalls()
		{
			var t = new PayStallTracker();
			var k = new object();
			Step(t, 0, k, 10, producerPaused: false);
			Step(t, 1, k, 10, producerPaused: true);
			Step(t, 2, k, 10, producerPaused: true);
			Step(t, 3, k, 9, producerPaused: false);
			Step(t, 4, k, 9, producerPaused: false, done: true);
			var r = t.Drain()[0];
			Assert.That(r.PausedProducerTicks, Is.EqualTo(2));
			Assert.That(r.StallTicks, Is.EqualTo(0), "time did not fall while the producer was paused: that is not a payment stall");
			Assert.That(r.HeadTicks, Is.EqualTo(1));
			Assert.That(r.Done, Is.True);
		}

		[Test]
		public void AProducerPausedTickSetsTheBaselineWithoutCountingAHead()
		{
			var t = new PayStallTracker();
			var k = new object();
			Step(t, 0, k, 10, producerPaused: false);
			Step(t, 1, k, 10, producerPaused: true);
			Step(t, 2, k, 10, producerPaused: true, done: true);
			var r = t.Drain()[0];
			Assert.That(r.PausedProducerTicks, Is.EqualTo(1));
			Assert.That(r.HeadTicks, Is.EqualTo(0));
			Assert.That(r.StallTicks, Is.EqualTo(0));
		}
	}
}
