using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class DefenseDeadlineTest
	{
		[Test]
		public void PersistentReservationCannotRestartTheItemClock()
		{
			var state = new DefenseDeadline { Rejected = new CPos(3, 5) };
			state.Observe(false, 99, 10);
			state.Observe(true, 100, 10);
			Assert.That(state.CanWait(109), Is.True);
			Assert.That(state.TakeFinal(109), Is.False);
			Assert.That(state.CanWait(110), Is.False);
			Assert.That(state.TakeFinal(110), Is.True);

			for (var interval = 0; interval < 5; interval++)
			{
				var now = 110 + interval * 10;
				state.ClosedAt = now;
				state.Observe(true, now, 1000);
				state.Anchor = new CPos(interval, 5);
				Assert.That(state.Cooling(now + 9), Is.True);
				Assert.That(state.Cooling(now + 10), Is.False);
				Assert.That(state.CanWait(now), Is.False);
				Assert.That(state.TakeFinal(now), Is.False);
				Assert.That(state.Ready, Is.EqualTo(100));
			}

			var replacement = new DefenseDeadline();
			replacement.Observe(false, 159, 10);
			replacement.Observe(true, 160, 10);
			Assert.That(replacement.CanWait(160), Is.True);
		}

		[TestCase(0)]
		[TestCase(-1)]
		public void DisabledDurationCannotDefer(int ticks)
		{
			var state = new DefenseDeadline();
			state.Observe(false, 10, ticks);
			state.Observe(true, 11, ticks);
			Assert.That(state.CanWait(11), Is.False);
		}

		[Test]
		public void RestoredReadyHeadCannotGainTimeAndMissedTicksAreCharged()
		{
			var restored = new DefenseDeadline { Rejected = new CPos(4, 5) };
			restored.Observe(true, 800, 75);
			Assert.That(restored.CanWait(800), Is.False);
			Assert.That(restored.TakeFinal(800), Is.False);

			var paused = new DefenseDeadline();
			paused.Observe(false, 10, 75);
			paused.Observe(true, 100, 75);
			Assert.That(paused.Ready, Is.EqualTo(11));
			Assert.That(paused.CanWait(100), Is.False);
		}
	}
}
