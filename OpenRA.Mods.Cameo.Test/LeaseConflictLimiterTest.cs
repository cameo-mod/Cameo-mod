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
	// BOT-DECISION-LOG-01 review fix round 2: lease_conflict rate limit (per lease, per-tick budget, dead-unit sweep).
	[TestFixture]
	public sealed class LeaseConflictLimiterTest
	{
		sealed class FakeUnit
		{
			public bool Live = true;
		}

		static bool IsLive(FakeUnit u) => u.Live;

		[Test]
		public void FirstConflictOfALeaseIsRecordedWithCountOne()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			Assert.That(limiter.TryRecord(1, 7, unit, 100, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out var count), Is.True);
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
				if (limiter.TryRecord(tick, 7, unit, 100, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out var count))
					recorded.Add(count);

			Assert.That(recorded, Is.EqualTo(new[] { 1, 50, 100 }));
		}

		[Test]
		public void CountsAreKeptSeparatelyPerIssuerAndVerdict()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			Assert.That(limiter.TryRecord(1, 7, unit, 100, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out var first), Is.True);
			Assert.That(limiter.TryRecord(2, 7, unit, 100, "Squad", "Harvest", BotOrderVerdict.Refuse, IsLive, out var other), Is.True);
			Assert.That(limiter.TryRecord(3, 7, unit, 100, "Squad", "Engineer", BotOrderVerdict.Preempt, IsLive, out var preempt), Is.True);

			Assert.That(first, Is.EqualTo(1));
			Assert.That(other, Is.EqualTo(1));
			Assert.That(preempt, Is.EqualTo(1));
		}

		[Test]
		public void ANewClaimOrANewHolderStartsTheCountAgain()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			Assert.That(limiter.TryRecord(1, 7, unit, 100, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _), Is.True);
			for (var tick = 2; tick <= 10; tick++)
				limiter.TryRecord(tick, 7, unit, 100, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _);

			Assert.That(limiter.TryRecord(11, 7, unit, 200, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out var reclaimed), Is.True);
			Assert.That(reclaimed, Is.EqualTo(1));

			Assert.That(limiter.TryRecord(12, 7, unit, 200, "Harvest", "Engineer", BotOrderVerdict.Refuse, IsLive, out var newHolder), Is.True);
			Assert.That(newHolder, Is.EqualTo(1));
		}

		[Test]
		public void AtMostPerTickRecordsLeaveInOneTick()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var units = Enumerable.Range(0, 6).Select(_ => new FakeUnit()).ToArray();

			var results = units.Select((u, i) => limiter.TryRecord(5, i + 1, u, 1, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _)).ToArray();

			Assert.That(results.Count(r => r), Is.EqualTo(LeaseConflictLimiter<FakeUnit>.PerTick));

			// The budget resets on the next tick.
			Assert.That(limiter.TryRecord(6, 99, new FakeUnit(), 1, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _), Is.True);
		}

		[Test]
		public void TheSweepDropsTalliesOfDeadUnitsOnlyEvery600Ticks()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var dead = new FakeUnit();
			var live = new FakeUnit();

			limiter.TryRecord(1, 1, dead, 1, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _);
			limiter.TryRecord(2, 2, live, 1, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _);
			Assert.That(limiter.Tracked, Is.EqualTo(2));

			dead.Live = false;
			limiter.TryRecord(599, 2, live, 1, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _);
			Assert.That(limiter.Tracked, Is.EqualTo(2), "no sweep before tick 600");

			limiter.TryRecord(600, 2, live, 1, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _);
			Assert.That(limiter.Tracked, Is.EqualTo(1), "the dead unit's tally is swept at tick 600; the live one stays");
		}

		[Test]
		public void ForgetEndsTheTallyWithTheLease()
		{
			var limiter = new LeaseConflictLimiter<FakeUnit>();
			var unit = new FakeUnit();

			for (var tick = 1; tick <= 3; tick++)
				limiter.TryRecord(tick, 7, unit, 100, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out _);

			limiter.Forget(7);

			Assert.That(limiter.Tracked, Is.EqualTo(0));
			Assert.That(limiter.TryRecord(4, 7, unit, 100, "Squad", "Engineer", BotOrderVerdict.Refuse, IsLive, out var count), Is.True);
			Assert.That(count, Is.EqualTo(1));
		}
	}
}
