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

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-DECISION-LOG-01 lease_conflict limiter (review fix round 3): per lease serial, per-tick budget, bounded reconcile.
	[TestFixture]
	public sealed class LeaseConflictLimiterTest
	{
		sealed class FakeUnit
		{
			public bool Dead;
		}

		[Test]
		public void FirstConflictOfALeaseIsRecordedWithCountOne()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();

			Assert.That(limiter.TryRecord(1, 7, new FakeUnit(), 1, "Engineer", BotOrderVerdict.Refuse, out var count), Is.True);
			Assert.That(count, Is.EqualTo(1));
		}

		[Test]
		public void RepeatsAreRecordedOnlyEveryFiftyWithTheRunningCount()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();
			var recorded = new List<int>();

			// One conflict per tick, so the per-tick budget never interferes with the cadence.
			for (var tick = 1; tick <= 100; tick++)
				if (limiter.TryRecord(tick, 7, unit, 1, "Engineer", BotOrderVerdict.Refuse, out var count))
					recorded.Add(count);

			Assert.That(recorded, Is.EqualTo(new[] { 1, 50, 100 }));
		}

		[Test]
		public void CountsAreKeptSeparatelyPerIssuerAndVerdict()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			Assert.That(limiter.TryRecord(1, 7, unit, 1, "Engineer", BotOrderVerdict.Refuse, out var first), Is.True);
			Assert.That(limiter.TryRecord(2, 7, unit, 1, "Harvest", BotOrderVerdict.Refuse, out var other), Is.True);
			Assert.That(limiter.TryRecord(3, 7, unit, 1, "Engineer", BotOrderVerdict.Preempt, out var preempt), Is.True);

			Assert.That(first, Is.EqualTo(1));
			Assert.That(other, Is.EqualTo(1));
			Assert.That(preempt, Is.EqualTo(1));
		}

		[Test]
		public void ANewLeaseSerialStartsTheCountAgain()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			Assert.That(limiter.TryRecord(1, 7, unit, 1, "Engineer", BotOrderVerdict.Refuse, out _), Is.True);
			for (var tick = 2; tick <= 10; tick++)
				limiter.TryRecord(tick, 7, unit, 1, "Engineer", BotOrderVerdict.Refuse, out _);

			Assert.That(limiter.TryRecord(11, 7, unit, 2, "Engineer", BotOrderVerdict.Refuse, out var reclaimed), Is.True);
			Assert.That(reclaimed, Is.EqualTo(1));
		}

		[Test]
		public void AtMostPerTickRecordsLeaveInOneTick()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var units = Enumerable.Range(0, 6).Select(_ => new FakeUnit()).ToArray();

			var results = units.Select((u, i) => limiter.TryRecord(5, i + 1, u, 1, "Engineer", BotOrderVerdict.Refuse, out _)).ToArray();

			Assert.That(results.Count(r => r), Is.EqualTo(LeaseConflictLimiter<FakeUnit>.PerTick));

			// The budget resets on the next tick.
			Assert.That(limiter.TryRecord(6, 99, new FakeUnit(), 1, "Engineer", BotOrderVerdict.Refuse, out _), Is.True);
		}

		[Test]
		public void ReconcileDropsTalliesWhoseLeaseSerialIsGoneOrChangedOnlyOnItsPeriod()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var dead = new FakeUnit { Dead = true };
			var live = new FakeUnit();
			limiter.TryRecord(1, 1, dead, 5, "Engineer", BotOrderVerdict.Refuse, out _);
			limiter.TryRecord(2, 2, live, 9, "Engineer", BotOrderVerdict.Refuse, out _);

			// The first reconcile runs at once: the live unit still holds serial 9, the dead unit has no live lease.
			limiter.Reconcile(2, u => u.Dead ? null : 9L);
			Assert.That(limiter.Tracked, Is.EqualTo(1));

			// Re-recording the live unit under its own serial keeps the tally.
			limiter.TryRecord(3, 2, live, 9, "Engineer", BotOrderVerdict.Refuse, out _);
			Assert.That(limiter.Tracked, Is.EqualTo(1));

			// Inside the period nothing is swept, even if the live unit's lease changed.
			limiter.Reconcile(500, u => 10L);
			Assert.That(limiter.Tracked, Is.EqualTo(1), "no reconcile before SweepTicks have passed");

			// At the period: the live unit now holds serial 10, so its old tally goes.
			limiter.Reconcile(602, u => 10L);
			Assert.That(limiter.Tracked, Is.EqualTo(0));
		}

		[Test]
		public void ForgetEndsTheTallyWithTheLease()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			for (var tick = 1; tick <= 3; tick++)
				limiter.TryRecord(tick, 7, unit, 1, "Engineer", BotOrderVerdict.Refuse, out _);

			limiter.Forget(7);

			Assert.That(limiter.Tracked, Is.EqualTo(0));
			Assert.That(limiter.TryRecord(4, 7, unit, 1, "Engineer", BotOrderVerdict.Refuse, out var count), Is.True);
			Assert.That(count, Is.EqualTo(1));
		}
	}
}
