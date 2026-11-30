#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ZERG-SPAM-01: the plug spawner issues one StartProduction per plug until that order is refused or done.
	// A silently refused order (no queue item appears) backs off exponentially; it used to re-order every bot tick.
	[TestFixture]
	public sealed class PlugOrderGateTest
	{
		const string Lair = "zerg_lair";
		const int Base = 25;
		const int Cap = 1500;
		const int Settle = 24;

		// Runs the gate the way BotTick does: one check per tick, one order when allowed.
		// accept = the engine queues the item and keeps it pending for acceptedTicks, then it leaves (done).
		// Returns the orders issued and how many were issued while the item was still pending (must stay 0).
		static (int Orders, int OrdersWhilePending) Run(bool accept, int ticks)
		{
			var gate = new PlugOrderGate(Base, Cap, Settle);
			var orders = 0;
			var ordersWhilePending = 0;
			var pendingUntil = -1;
			const int AcceptedTicks = 100;

			for (var t = 0; t < ticks; t++)
			{
				var pending = t < pendingUntil;
				if (gate.MayIssue(Lair, t, pending))
				{
					if (pending)
						ordersWhilePending++;

					orders++;
					gate.Issued(Lair, t);
					if (accept)
						pendingUntil = t + 1 + AcceptedTicks;
				}
			}

			return (orders, ordersWhilePending);
		}

		[Test]
		public void TheFirstOrderIsAllowedWhenNothingIsPending()
		{
			var gate = new PlugOrderGate(Base, Cap, Settle);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
		}

		[Test]
		public void NothingIsOrderedWhileTheItemIsPending()
		{
			var gate = new PlugOrderGate(Base, Cap, Settle);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);

			for (var t = 1; t <= 1000; t++)
				Assert.That(gate.MayIssue(Lair, t, pending: true), Is.False, "tick " + t);
		}

		[Test]
		public void AnAcceptedItemIsOrderedOnceNotOncePerTick()
		{
			var result = Run(accept: true, ticks: 100);
			Assert.That(result.Orders, Is.EqualTo(1));
			Assert.That(result.OrdersWhilePending, Is.Zero);
		}

		[Test]
		public void AnAcceptedItemThatLeavesTheQueueIsDoneAndIsOrderedAgainAtOnce()
		{
			// Success carries no backoff: done at tick 50, the plug is ordered again at tick 50.
			var gate = new PlugOrderGate(Base, Cap, Settle);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);
			Assert.That(gate.MayIssue(Lair, 1, pending: true), Is.False);
			Assert.That(gate.MayIssue(Lair, 50, pending: false), Is.True, "done at tick 50, ordered again at once");
		}

		[Test]
		public void ASilentlyRefusedOrderIsNotRepeatedEveryTick()
		{
			// Refused: the item never reaches a queue. Old behaviour re-ordered on every tick (60 in 60 ticks).
			var result = Run(accept: false, ticks: 60);
			Assert.That(result.Orders, Is.EqualTo(2), "orders at tick 0 and after the first backoff at tick 49");
		}

		[Test]
		public void ALateAcceptResetsTheRefusalBackoff()
		{
			// Judged refused at tick 24 (no item yet), then the item appears at tick 30: a late accept, not a refusal.
			var gate = new PlugOrderGate(Base, Cap, Settle);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);
			Assert.That(gate.MayIssue(Lair, 24, pending: false), Is.False, "refusal judged, backoff 25");
			Assert.That(gate.MayIssue(Lair, 30, pending: true), Is.False, "late accept observed");
			Assert.That(gate.MayIssue(Lair, 129, pending: true), Is.False, "still in the queue");
			Assert.That(gate.MayIssue(Lair, 130, pending: false), Is.True, "left the queue: done, ordered again at once");

			// The next refusal starts at the first backoff (25), not a doubled one: the late accept reset the count.
			gate.Issued(Lair, 130);
			Assert.That(gate.MayIssue(Lair, 153, pending: false), Is.False, "not judged inside the settle window");
			Assert.That(gate.MayIssue(Lair, 154, pending: false), Is.False, "second refusal judged at 154, backoff 25");
			Assert.That(gate.MayIssue(Lair, 178, pending: false), Is.False);
			Assert.That(gate.MayIssue(Lair, 179, pending: false), Is.True, "not 154 + 50");
		}

		[Test]
		public void RefusalsBackOffExponentiallyAndStayBounded()
		{
			// Orders at 0, 49, 123, 247, 471, 895; the next would be at 1719, beyond the window.
			var result = Run(accept: false, ticks: 1000);
			Assert.That(result.Orders, Is.EqualTo(6));
		}

		[Test]
		public void TheBackoffDoublesPerRefusalAndIsCapped()
		{
			var gate = new PlugOrderGate(Base, Cap, Settle);
			Assert.That(gate.BackoffFor(1), Is.EqualTo(25));
			Assert.That(gate.BackoffFor(2), Is.EqualTo(50));
			Assert.That(gate.BackoffFor(3), Is.EqualTo(100));
			Assert.That(gate.BackoffFor(7), Is.EqualTo(Cap), "1600 would exceed the cap");
			Assert.That(gate.BackoffFor(60), Is.EqualTo(Cap), "large counts must not overflow");
		}

		[Test]
		public void PlugTypesAreGatedIndependently()
		{
			var gate = new PlugOrderGate(Base, Cap, Settle);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);
			Assert.That(gate.MayIssue("zerg_hive", 1, pending: false), Is.True, "another plug is not blocked by lair's order");
		}

		[Test]
		public void ASuccessfulOrderIsNotDuplicatedWhileTheNextOneIsOutstanding()
		{
			// Done at tick 11 and ordered again at once; the new order is outstanding (not yet seen), so no second one.
			var gate = new PlugOrderGate(Base, Cap, Settle);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);
			Assert.That(gate.MayIssue(Lair, 1, pending: true), Is.False);
			Assert.That(gate.MayIssue(Lair, 11, pending: false), Is.True, "done at 11, ordered again at once");
			gate.Issued(Lair, 11);
			Assert.That(gate.MayIssue(Lair, 12, pending: false), Is.False, "outstanding, not yet seen in a queue");
			Assert.That(gate.MayIssue(Lair, 13, pending: true), Is.False, "seen and still pending: no second order");
		}

		[Test]
		public void ALateAcceptThatLeavesTheQueueIsNotDuplicatedWhileTheNextIsOutstanding()
		{
			// Judged refused at 24, late accept at 30, left the queue at 130: ordered again at once, once only.
			var gate = new PlugOrderGate(Base, Cap, Settle);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);
			Assert.That(gate.MayIssue(Lair, 24, pending: false), Is.False);
			Assert.That(gate.MayIssue(Lair, 30, pending: true), Is.False);
			Assert.That(gate.MayIssue(Lair, 130, pending: false), Is.True, "left the queue: ordered again at once");
			gate.Issued(Lair, 130);
			Assert.That(gate.MayIssue(Lair, 131, pending: false), Is.False, "outstanding, no duplicate");
			Assert.That(gate.MayIssue(Lair, 132, pending: true), Is.False, "seen and pending: no duplicate");
		}

	}
}
