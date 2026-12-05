#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-DECISION-LOG-01 lease_conflict (review fix round 3): the real lease table drives the limiter's identity.
	[TestFixture]
	public sealed class LeaseLifecycleIntegrationTest
	{
		sealed class FakeUnit
		{
			public bool Dead;
		}

		[Test]
		public void SameTickReleaseAndReclaimStartsANewLeaseIdentity()
		{
			var table = new BotLeaseTable<int>();
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			Assert.That(table.TryClaim(1, "Squad", BotLeasePurpose.Squad, 10, 500), Is.True);
			var first = table.LeaseOf(1, 10).Value.Serial;
			Assert.That(limiter.TryRecord(10, 1, unit, first, "Engineer", BotOrderVerdict.Refuse, out var before), Is.True);
			Assert.That(before, Is.EqualTo(1));

			// Release and reclaim in the same tick: the old code keyed on (tick, holder) and would have kept the count.
			table.Release(1, "Squad");
			Assert.That(table.TryClaim(1, "Squad", BotLeasePurpose.Squad, 10, 500), Is.True);
			var second = table.LeaseOf(1, 10).Value.Serial;

			Assert.That(second, Is.Not.EqualTo(first));
			Assert.That(limiter.TryRecord(10, 1, unit, second, "Engineer", BotOrderVerdict.Refuse, out var after), Is.True);
			Assert.That(after, Is.EqualTo(1), "the reclaimed lease starts its own count");
		}

		[Test]
		public void SameOwnerRenewalKeepsTheSerial()
		{
			var table = new BotLeaseTable<int>();

			Assert.That(table.TryClaim(1, "Squad", BotLeasePurpose.Squad, 10, 500), Is.True);
			var first = table.LeaseOf(1, 10).Value.Serial;

			Assert.That(table.TryClaim(1, "Squad", BotLeasePurpose.Squad, 20, 500), Is.True);
			Assert.That(table.LeaseOf(1, 20).Value.Serial, Is.EqualTo(first));
		}

		[Test]
		public void EndedLeaseIsReconciledWithoutAnyFurtherConflict()
		{
			var table = new BotLeaseTable<int>();
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			Assert.That(table.TryClaim(2, "Squad", BotLeasePurpose.Squad, 100, 300), Is.True);
			var serial = table.LeaseOf(2, 100).Value.Serial;
			limiter.TryRecord(100, 2, unit, serial, "Engineer", BotOrderVerdict.Refuse, out _);

			// The first reconcile runs at once and the lease is still live, so the tally stays.
			long? Live(int now) => table.LeaseOf(2, now)?.Serial;
			limiter.Reconcile(100, _ => Live(100));
			Assert.That(limiter.Tracked, Is.EqualTo(1));

			// The lease ends. No conflict arrives. Inside the period the tally is kept.
			table.Release(2, "Squad");
			limiter.Reconcile(699, _ => Live(699));
			Assert.That(limiter.Tracked, Is.EqualTo(1), "no sweep before the period");

			// The bot's own clock reaches the period: the ended lease's tally is dropped with no conflict.
			limiter.Reconcile(700, _ => Live(700));
			Assert.That(limiter.Tracked, Is.EqualTo(0));
		}

		[Test]
		public void DeadUnitIsReconciledOnItsPeriod()
		{
			var table = new BotLeaseTable<int>();
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			Assert.That(table.TryClaim(3, "Squad", BotLeasePurpose.Squad, 50, 1000), Is.True);
			limiter.TryRecord(50, 3, unit, table.LeaseOf(3, 50).Value.Serial, "Engineer", BotOrderVerdict.Refuse, out _);

			unit.Dead = true;
			limiter.Reconcile(50, u => u.Dead ? null : table.LeaseOf(3, 50)?.Serial);
			Assert.That(limiter.Tracked, Is.EqualTo(0), "a dead unit's tally goes at once when the first reconcile runs");
		}
	}
}
