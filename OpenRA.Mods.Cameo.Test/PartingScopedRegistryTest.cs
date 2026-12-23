#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PartingScopedRegistryTest
	{
		const string Owner = "GarrisonContestBotModule";
		const string Other = "LoadCargoBotModuleAS";

		sealed class Seat : IBotUnitLeases, IBotOrderDisposition
		{
			public readonly BotLeaseTable<int> Table = new(true) { StrictParting = true };
			public string CallbackOwner;
			public int Calls;
			public bool ScopedParting(Actor actor, string owner) => Table.Marked(1, owner);
			public PartingReleaseResult ReleaseExpected(Actor actor, string owner, long token, int revision) =>
				Table.ReleaseExpected(1, owner, token, revision, 10);
			public bool ExactReleases => true;
			public bool MissionCallers => true;
			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(1, 10);
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) =>
				Table.TryClaim(1, owner, purpose, 10, durationTicks);
			public bool Release(Actor actor, string owner, long token) => Table.Release(1, owner, token, 10);
			public void Release(Actor actor, string owner) => throw new InvalidOperationException();
			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(1, owner, 10);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => throw new InvalidOperationException();
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => throw new InvalidOperationException();

			public void OrderDisposition(Order order, BotOrderOutcome outcome)
			{
				Assert.That(outcome, Is.EqualTo(BotOrderOutcome.RefusedLocally));
				Calls++;
				if (LeaseOf(null) is BotLease old)
					Assert.That(ReleaseExpected(null, Owner, old.Token, old.Revision), Is.EqualTo(PartingReleaseResult.Released));
				Assert.That(TryClaim(null, CallbackOwner, BotLeasePurpose.Garrison, 100), Is.True);
			}
		}

		sealed class OldProvider : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table = new();
			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(1, 10);
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) =>
				Table.TryClaim(1, owner, purpose, 10, durationTicks);
			public bool Release(Actor actor, string owner, long token) => Table.Release(1, owner, token, 10);
			public void Release(Actor actor, string owner) => throw new InvalidOperationException();
			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(1, owner, 10);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => throw new InvalidOperationException();
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => throw new InvalidOperationException();
		}

		[Test]
		public void DefaultInterfaceCannotRelease()
		{
			IBotUnitLeases old = new OldProvider();
			Assert.That(old.TryClaim(null, Owner, Job, 10), Is.True);
			var held = old.LeaseOf(null).Value;
			Assert.That(old.ReleaseExpected(null, Owner, held.Token, held.Revision), Is.EqualTo(PartingReleaseResult.Refused));
			Assert.That(old.LeaseOf(null), Is.EqualTo(held));
		}

		const BotLeasePurpose Job = BotLeasePurpose.Garrison;

		[TestCase(false)]
		[TestCase(true)]
		public void Terra08EvictionCounters(bool original)
		{
			var seat = new Seat { CallbackOwner = Owner };
			var fifo = new Queue<Order>();
			var tracker = new BotOrderDispositionTracker();
			var oldest = new Order("StartProduction", null, false);
			var part = new Order("Stop", null, false);
			Assert.That(tracker.Register(oldest, seat), Is.True);
			fifo.Enqueue(oldest);
			long token = 0;
			if (original)
				Assert.That(seat.Table.TryClaim(1, Owner, Job, 10, 100, out token), Is.True);

			// Synchronous capacity-one eviction before AddLast. P-a exercises the real FIFO.
			void Queue(Order order)
			{
				tracker.NotifyTerminal(fifo.Dequeue(), BotOrderOutcome.RefusedLocally);
				fifo.Enqueue(order);
			}

			if (original)
			{
				Queue(part);
				Assert.That(seat.ReleaseExpected(null, Owner, token, 0), Is.EqualTo(PartingReleaseResult.NoLease));
			}
			else
				BotMissionLease.OrderThenRelease(Queue, seat, null, Owner, part, Job);

			Assert.That(seat.Calls, Is.EqualTo(1));
			Assert.That(seat.LeaseOf(null).Value.Token, Is.GreaterThan(token));
			Assert.That(fifo.Dequeue(), Is.SameAs(part));
#if CAMEO_DEV_LOGGING
			Assert.That(seat.Table.TicketlessEndRefused, Is.EqualTo(original ? 0 : 1));
			Assert.That(seat.Table.ReleaseNoopNolease, Is.EqualTo(original ? 1 : 0));
#endif
		}

		[TestCase(false)]
		[TestCase(true)]
		public void ReleaseExpectedMatrix(bool enforce)
		{
			var t = new BotLeaseTable<int>(enforce) { StrictParting = true };
			Assert.That(t.TryClaim(1, Owner, Job, 10, 100, out var a), Is.True);
			Assert.That(t.BeginMission(1, Owner, a, 11, 100, out var rev), Is.True);
			Assert.That(t.ReleaseExpected(1, Owner, a, 0, 12), Is.EqualTo(PartingReleaseResult.NoLease));
			Assert.That(t.ReleaseExpected(1, Other, a, rev, 12), Is.EqualTo(PartingReleaseResult.NoLease));
			Assert.That(t.ReleaseExpected(1, Owner, 0, rev, 12), Is.EqualTo(PartingReleaseResult.Refused));
			Assert.That(t.ReleaseExpected(1, Owner, a, rev, 12), Is.EqualTo(PartingReleaseResult.Released));
#if CAMEO_DEV_LOGGING
			Assert.That(t.ReleaseNoopNolease, Is.EqualTo(2));
			Assert.That(t.TicketlessEndRefused, Is.EqualTo(1));
#endif
			Assert.That(t.ReleaseExpected(1, Owner, a, rev, 12), Is.EqualTo(PartingReleaseResult.NoLease));
#if CAMEO_DEV_LOGGING
			Assert.That(t.ReleaseNoopNolease, Is.EqualTo(3));
#endif
			Assert.That(t.TryClaim(1, Owner, Job, 12, 1, out var b), Is.True);
			Assert.That(t.ReleaseExpected(1, Owner, b, 0, 13), Is.EqualTo(PartingReleaseResult.NoLease));
			var exhausted = new BotLeaseTable<int>(true, long.MaxValue) { StrictParting = true };
			Assert.That(exhausted.TryClaim(1, Owner, Job, 0, 1), Is.False);
		}

		[Test]
		public void ScopedAndLegacyEnds()
		{
			foreach (var enabled in new[] { false, true })
			{
				var t = new BotLeaseTable<int> { StrictParting = enabled };
				Assert.That(t.TryClaim(1, Owner, Job, 0, 10, out var token), Is.True);
				t.Release(1, Owner);
				Assert.That(t.LeaseOf(1, 0).HasValue, Is.EqualTo(enabled));
				Assert.That(t.Release(1, Owner, token, 0), Is.False);
				Assert.That(t.LeaseOf(1, 0).HasValue, Is.EqualTo(enabled));
				Assert.That(t.TryClaim(2, "Scout", Job, 0, 0), Is.True);
				Assert.That(t.LeaseOf(2, 0).Value.ExpiresTick, Is.EqualTo(int.MaxValue));
				t.Release(2, "Scout");
				Assert.That(t.LeaseOf(2, 0), Is.Null);
			}
		}

		[Test]
		public void AdoptLegacyOnEnabledRenewal()
		{
			var ready = false;
			var t = new BotLeaseTable<int> { StrictParting = true, PartingReady = () => ready };
			Assert.That(t.TryClaim(1, Owner, Job, 0, 0, out var a), Is.True);
			Assert.That(t.Marked(1, Owner), Is.False);
			ready = true;
			Assert.That(t.TryClaim(1, Owner, Job, 1, 0, out var b), Is.True);
			Assert.That(b, Is.EqualTo(a));
			t.Release(1, Owner);
			Assert.That(t.LeaseOf(1, 1).Value.ExpiresTick, Is.EqualTo(3201));
			Assert.That(t.LeaseOf(1, 3201), Is.Null);
		}

		[Test]
		public void ProvenanceFollowsTokenAcrossPutDropAndRestore()
		{
			var generation = 1;
			var t = new BotLeaseTable<int> { StrictParting = true, Stamp = _ => generation };
			Assert.That(t.TryClaim(1, Owner, Job, 0, 50, out var a), Is.True);
			generation++;
			Assert.That(t.ReleaseExpected(1, Owner, a, 0, 1), Is.EqualTo(PartingReleaseResult.NoLease));
			Assert.That(t.Transfer(1, "Scout", Job, 1, 0), Is.GreaterThan(a));
			Assert.That(t.Marked(1, Owner), Is.False);
			t.Release(1, "Scout");
			Assert.That(t.LeaseOf(1, 1), Is.Null);
			Assert.That(t.Restore(8, new[] { (1, new BotLease(Owner, Job, 0, 50, 8)) }, 2), Is.Zero);
			Assert.That(t.TryClaim(1, Owner, Job, 2, 10, out var next), Is.True);
			Assert.That(next, Is.GreaterThan(8));
			t.IsGone = _ => true;
			Assert.That(t.ReleaseExpected(1, Owner, next, 0, 2), Is.EqualTo(PartingReleaseResult.NoLease));
		}

		[Test]
		public void RestoredPerpetualNeverStrands()
		{
			var t = new BotLeaseTable<int> { StrictParting = true };
			var old = new BotLease(Owner, Job, 0, int.MaxValue, 7);
			Assert.That(t.Restore(7, new[] { (1, old) }, 1), Is.Zero);
			Assert.That(t.TryClaim(1, Owner, Job, 1, 50, out var token), Is.True);
			var field = typeof(BotLeaseTable<int>).GetField("leases",
				System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
			var map = (Dictionary<int, BotLease>)field.GetValue(t);
			map[1] = old with { Token = token };
			Assert.That(t.ReleaseExpected(1, Owner, 0, -1, 5), Is.EqualTo(PartingReleaseResult.Refused));
			Assert.That(t.ReleaseExpected(1, Owner, 0, -1, 6), Is.EqualTo(PartingReleaseResult.Refused));
			Assert.That(t.LeaseOf(1, 6).Value.ExpiresTick, Is.EqualTo(3205));
			Assert.That(t.LeaseOf(1, 3205), Is.Null);
		}

		[TestCase(Owner)]
		[TestCase(Other)]
		[TestCase("LoadGarrisonerBotModuleCA")]
		[TestCase("EngineerBotModule")]
		[TestCase("GarrisonDefenseBotModule")]
		[TestCase("FransTransportCommanderBotModule")]
		[TestCase("Scout")]
		public void ClampOwnerByMutation(string owner)
		{
			foreach (var d in new[] { -1, 0, 1, 3196, 3200, 3201 })
			{
				var t = new BotLeaseTable<int> { StrictParting = true };
				var ttl = owner != "Scout" && (d <= 0 || d > 3200) ? 3200 : d;
				void Check(int now) => Assert.That(t.LeaseOf(1, now).Value.ExpiresTick,
					Is.EqualTo(ttl <= 0 ? int.MaxValue : now + ttl));

				Assert.That(t.TryClaim(1, owner, Job, 0, d, out var token), Is.True);
				Check(0);
				Assert.That(t.TryRenewExpected(1, owner, token, Job, 0, d), Is.True);
				Check(0);
				Assert.That(t.BeginMission(1, owner, token, 0, d, out _), Is.True);
				Check(0);
				Assert.That(t.TryPreempt(1, owner, Job, 1, d, out _), Is.True);
				Check(1);
				Assert.That(t.TryPreemptAll(new[] { 1, 2 }, owner, Job, 2, d, out _), Is.True);
				Check(2);
				var moved = t.Transfer(1, owner, Job, 3, d);
				Assert.That(moved, Is.Positive);
				Check(3);
				var next = t.Transfer(1, owner, moved, owner, Job, 3, d);
				Assert.That(next, Is.GreaterThan(moved));
				Check(3);
				Assert.That(t.TransferExact(1, owner, next, owner, Job, 3, d, out _), Is.EqualTo(BotLeaseOutcome.Done));
				Check(3);
			}
		}

		[Test]
		public void LeaseClampedCountsOnlyEffectiveClamps()
		{
			var t = new BotLeaseTable<int> { StrictParting = true };
			Assert.That(t.TryClaim(1, Owner, Job, 0, 3200), Is.True);
			Assert.That(t.TryClaim(2, Owner, Job, 0, 3201), Is.True);
			Assert.That(t.TryPreemptAll(new[] { 3, 4 }, Owner, Job, int.MaxValue - 1, 0, out _), Is.False);
			Assert.That(t.Count, Is.EqualTo(2));
#if CAMEO_DEV_LOGGING
			Assert.That(t.LeaseClamped, Is.EqualTo(1));
#endif
		}
	}
}
