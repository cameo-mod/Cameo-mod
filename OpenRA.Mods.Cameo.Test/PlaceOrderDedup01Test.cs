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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PLACE-ORDER-DEDUP-01: the placement order gate. The gate reads world state (the pending request, the tick, the switch), so these
	// tests pin the world-free decision (BaseBuilderQueueEvalCA.PlaceOrderBlocked) and the pending lifecycle it depends on
	// (BotQueuePendingTerminal.Stale). They are seam tests, not world tests: the sweep and the refinery episode path run only in a game.
	[TestFixture]
	public class PlaceOrderDedup01Test
	{
		[Test]
		public void PendingPlacement_BlocksReorder_WhileArmed()
		{
			Assert.That(BaseBuilderQueueEvalCA.PlaceOrderBlocked(true, true, false), Is.True);
		}

		[Test]
		public void SwitchOff_NeverBlocks_ClassicStaysByteIdentical()
		{
			Assert.That(BaseBuilderQueueEvalCA.PlaceOrderBlocked(false, true, false), Is.False);
		}

		[Test]
		public void NoPendingPlacement_NeverBlocks()
		{
			Assert.That(BaseBuilderQueueEvalCA.PlaceOrderBlocked(true, false, false), Is.False);
		}

		[Test]
		public void StalePlacement_DoesNotBlock_SafetyReissue()
		{
			Assert.That(BaseBuilderQueueEvalCA.PlaceOrderBlocked(true, true, true), Is.False);
		}

		[Test]
		public void SweepAndEpisode_SameTick_OneOrderPerItem()
		{
			// Both paths consult the same pending request at tick 1000: the first order sets it, the second sees it and does nothing.
			var pending = new BotQueuePendingTerminal { Kind = BotQueueTransitionKind.Placed, IssuedTick = 1000 };
			var orders = 0;

			if (!BaseBuilderQueueEvalCA.PlaceOrderBlocked(true, pending.Kind == BotQueueTransitionKind.Placed, pending.Stale(1000)))
				orders++;   // the queue sweep orders

			if (!BaseBuilderQueueEvalCA.PlaceOrderBlocked(true, pending.Kind == BotQueueTransitionKind.Placed, pending.Stale(1000)))
				orders++;   // the refinery episode path tries the same item in the same tick

			Assert.That(orders, Is.EqualTo(1));
		}

		[Test]
		public void InFlight_OneOrder_ThenReissueAtFirstTickPastTimeout()
		{
			// The first order is issued at tick 1000 and stays pending while the item is still queued. Every tick up to the timeout
			// is blocked; the first tick past MaxInFlightTicks is the only safety re-issue, and it restarts the request.
			var pending = new BotQueuePendingTerminal { Kind = BotQueueTransitionKind.Placed, IssuedTick = 1000 };
			var orders = 1;
			var reissueTick = -1;
			var last = 1000 + BotQueuePendingTerminal.MaxInFlightTicks + 1;

			for (var tick = 1001; tick <= last; tick++)
			{
				if (BaseBuilderQueueEvalCA.PlaceOrderBlocked(true, pending.Kind == BotQueueTransitionKind.Placed, pending.Stale(tick)))
					continue;

				orders++;
				reissueTick = tick;
				pending = new BotQueuePendingTerminal { Kind = BotQueueTransitionKind.Placed, IssuedTick = tick };
			}

			Assert.That(orders, Is.EqualTo(2));
			Assert.That(reissueTick, Is.EqualTo(1000 + BotQueuePendingTerminal.MaxInFlightTicks + 1));
		}

		[Test]
		public void Timeout_IsTheStaleWindowOfThePendingRequest()
		{
			var pending = new BotQueuePendingTerminal { Kind = BotQueueTransitionKind.Placed, IssuedTick = 1000 };

			Assert.That(pending.Stale(1000 + BotQueuePendingTerminal.MaxInFlightTicks), Is.False);
			Assert.That(pending.Stale(1000 + BotQueuePendingTerminal.MaxInFlightTicks + 1), Is.True);
		}
	}
}
