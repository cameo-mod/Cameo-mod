#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class HarvSafeReturn01BTest
	{
		[TestCase("ai.yaml")]
		[TestCase("fransbot.yaml")]
		public void BothResourceMapTraitsUseTheDefaultStride(string file)
		{
			var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging", file));
			Assert.That(yaml, Does.Not.Contain("ResourceMapStrideRadius:"));
		}

		[Test]
		public void DuplicatePolicyOrdersDoNotChangeTheState()
		{
			var state = new HarvRegionOrders.HarvRegionOrderState();
			Assert.That(state.SetClosure(3, 400), Is.True);
			Assert.That(state.SetClosure(3, 400), Is.False);
			Assert.That(state.TryGrant(5, 3, 350), Is.True);
			Assert.That(state.TryGrant(5, 3, 350), Is.False);
			Assert.That(state.EndTrip(5, 4), Is.False);
			Assert.That(state.EndTrip(5, 3), Is.True);
		}

		[TestCase(750, 849, false)]
		[TestCase(750, 850, true)]
		[TestCase(1, 350, true)]
		[TestCase(4000, 2349, false)]
		[TestCase(4000, 2350, true)]
		public void WaitingEndsAtTheClampedDeadline(int wait, int tick, bool ready) =>
			Assert.That(HarvesterBotModuleCA.HarvReturnWaitReady(100, wait, tick), Is.EqualTo(ready));

		[TestCase(0, 0)]
		[TestCase(1, 1)]
		[TestCase(2, 1)]
		[TestCase(3, 2)]
		[TestCase(10, 2)]
		public void OnlyASoleTruckMayLeaveNoTruckAtHome(int trucks, int sends) =>
			Assert.That(HarvesterBotModuleCA.HarvReturnPilotLimit(trucks), Is.EqualTo(sends));

		[Test]
		public void PermitAdmitsAnyCellInItsRegionThroughTheTripDeadline()
		{
			var state = new HarvRegionOrders.HarvRegionOrderState();
			state.SetClosure(2, 3000);
			state.SetClosure(3, 3000);
			Assert.That(state.Allows(5, 2, 100), Is.False);
			Assert.That(state.TryGrant(5, 2, 2250), Is.True);
			Assert.That(state.Allows(5, 2, 100), Is.True);
			Assert.That(state.Allows(5, 3, 100), Is.False, "an order hint across the boundary does not grant another closure");
			Assert.That(state.Allows(6, 2, 100), Is.False);
			Assert.That(state.Allows(5, 2, 2249), Is.True);
			Assert.That(state.Allows(5, 2, 2250), Is.False);
		}

		[Test]
		public void ReplayOrdersAndClockGiveTheSamePolicyOnBothPeers()
		{
			static HarvRegionOrders.HarvRegionOrderState Replay()
			{
				var state = new HarvRegionOrders.HarvRegionOrderState();
				state.SetClosure(6, 380);
				state.SetClosure(3, 420);
				state.TryGrant(7, 3, 400);
				state.SetClosure(6, 0);
				state.Expire(400, out var opened);
				Assert.That(opened, Is.False, "expiry of a permit does not wake the rest of the fleet");
				return state;
			}

			var first = Replay();
			var second = Replay();
			Assert.That(first.StableHash(), Is.EqualTo(second.StableHash()));
			Assert.That(first.Allows(7, 3, 401), Is.False);
			Assert.That(second.Allows(7, 3, 401), Is.False);
			second.SetClosure(3, 0);
			Assert.That(first.StableHash(), Is.Not.EqualTo(second.StableHash()));
		}

		[Test]
		public void RestoredClosureExpiresEvenWithoutAnOpenOrderOrHostStamp()
		{
			var restored = new HarvRegionOrders.HarvRegionOrderState();
			restored.SetClosure(4, 750);
			Assert.That(restored.Allows(9, 4, 749), Is.False);
			Assert.That(restored.Allows(9, 4, 750), Is.True);
			Assert.That(restored.Expire(750, out var opened), Is.True);
			Assert.That(opened, Is.True);
			Assert.That(restored.HasClosures, Is.False);
			Assert.That(restored.StableHash(), Is.Zero);
		}

		[Test]
		public void AnOpenRetryEndsTheClosureAndItsTrip()
		{
			var state = new HarvRegionOrders.HarvRegionOrderState();
			state.SetClosure(4, 750);
			state.TryGrant(2, 4, 600);
			Assert.That(state.ClosureEnds(4), Is.EqualTo(750), "host sees that its open order was not delivered");
			state.SetClosure(4, 0);
			state.Expire(200, out _);
			Assert.That(state.ClosureEnds(4), Is.Zero);
			Assert.That(state.TryTrip(2, out _), Is.False);
		}
	}
}
