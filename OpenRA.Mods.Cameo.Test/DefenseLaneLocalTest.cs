#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class DefenseLaneLocalTest
	{
		[TestCase(false, false, "hard")]
		[TestCase(true, true, "hard")]
		[TestCase(true, false, "classic")]
		public void InactiveDispatchKeepsCellAndDrawStream(bool armed, bool replay, string bot)
		{
			var baseline = new Random(1219);
			var actual = new Random(1219);
			var expected = new CPos(baseline.Next(100), baseline.Next(100));
			var calls = 0;
			CPos? local = DefenseCoveragePlanner.LocalEnabled(armed, replay, bot) ? new CPos(1, 1) : null;
			var result = DefenseSiteDispatch.Support(local, () =>
			{
				calls++;
				return (new CPos(actual.Next(100), actual.Next(100)), false);
			});

			Assert.That(result.Cell, Is.EqualTo(expected));
			Assert.That(calls, Is.EqualTo(1));
			Assert.That(actual.Next(), Is.EqualTo(baseline.Next()));
		}

		[TestCase(DefenseSiteKind.DeployedYard)]
		[TestCase(DefenseSiteKind.CrawlFront)]
		public void LocalWinnerBypassesSupportAndExhaustionRestoresIt(DefenseSiteKind kind)
		{
			var local = new CPos(25, 16);
			var ally = new CPos(100, 50);
			var calls = 0;
			(CPos?, bool) Support()
			{
				calls++;
				return (ally, false);
			}

			Assert.That(DefenseSiteDispatch.Support(local, Support).Cell, Is.EqualTo(local), kind.ToString());
			Assert.That(calls, Is.Zero);
			Assert.That(DefenseSiteDispatch.Support(null, Support).Cell, Is.EqualTo(ally));
			Assert.That(calls, Is.EqualTo(1));
		}

		[Test]
		public void WideningKeepsTheOriginalFrontAndRejectsTheOtherYard()
		{
			var site = new CPos(30, 30);
			var yards = new[] { site, new CPos(44, 30) };
			var north = new CPos(30, 14);
			Assert.That(DefenseCoveragePlanner.InSite(north, site, yards, 12), Is.False);
			Assert.That(DefenseCoveragePlanner.InSite(north, site, yards, 20), Is.True);
			Assert.That(DefenseCoveragePlanner.InSite(new CPos(42, 30), site, yards, 20), Is.False);
			Assert.That(DefenseCoveragePlanner.EntryValue(1, 0), Is.GreaterThan(DefenseCoveragePlanner.EntryValue(0, 100)));
		}

		static DefenseReceipt Order(int x, int tick = 10) =>
			new DefenseReceipt("tower", x, 20, 10, 20, 15, 20, tick, "owner", 0);

		[Test]
		public void OnlyMatchingConstructionCanConsumeAnOrderOnce()
		{
			var pending = new DefenseReceipts();
			var cell = new CPos(12, 20);
			pending.Order(Order(12));
			Assert.That(pending.Take("tower", new CPos(11, 20), 11), Is.Null);
			Assert.That(pending.Take("tower", cell, 12), Is.EqualTo(Order(12)));
			Assert.That(pending.Take("tower", cell, 13), Is.Null);

			pending.Order(Order(12, 14));
			Assert.That(pending.Take("other", cell, 15), Is.Null);
			Assert.That(pending.Take("tower", cell, 16), Is.Null);
		}

		[Test]
		public void ReplacementAndExpirySurviveSnapshot()
		{
			var pending = new DefenseReceipts();
			pending.Order(Order(12));
			pending.Order(Order(12, 11));
			pending.Order(Order(14, 12));
			var restored = new DefenseReceipts();
			foreach (var receipt in pending.Snapshot(13))
				restored.Order(receipt);

			Assert.That(restored.Take("tower", new CPos(12, 20), 14), Is.EqualTo(Order(12, 11)));
			Assert.That(restored.Take("tower", new CPos(14, 20), 12 + DefenseReceipts.Lifetime), Is.Null);
		}

		[Test]
		public void LocalJsonRoundTripRestoresPendingOrderAndObservedBearing()
		{
			var pending = new DefenseReceipts();
			var original = Order(12, 14);
			pending.Order(original);
			var victim = new CPos(17, 21);
			var source = new CPos(19, 9);
			var encoded = DefenseCoveragePlanner.SaveLocal(pending, new[] { (victim, source, 13) }, 15);

			var restored = new DefenseReceipts();
			var observations = 0;
			DefenseCoveragePlanner.RestoreLocal(encoded, restored, (target, attacker, tick) =>
			{
				observations++;
				Assert.That(target, Is.EqualTo(victim));
				Assert.That(attacker, Is.EqualTo(source));
				Assert.That(tick, Is.EqualTo(13));
			});

			Assert.That(observations, Is.EqualTo(1));
			Assert.That(restored.Take("tower", new CPos(12, 20), 16), Is.EqualTo(original));
			Assert.That(restored.Snapshot(16), Is.Empty);
		}

		[Test]
		public void FullLedgerEvictsOldestAndCountsIt()
		{
			var pending = new DefenseReceipts();
			for (var i = 0; i <= DefenseReceipts.Capacity; i++)
				pending.Order(Order(i));

			Assert.That(pending.Dropped, Is.EqualTo(1));
			Assert.That(pending.Take("tower", new CPos(0, 20), 11), Is.Null);
			Assert.That(pending.Snapshot(11), Has.Length.EqualTo(DefenseReceipts.Capacity));
		}

		[Test]
		public void HiddenAndShadowHitsCannotAddLocalPressure()
		{
			Assert.That(DefenseCoveragePlanner.UseObservation(false, false), Is.False);
			Assert.That(DefenseCoveragePlanner.UseObservation(true, true), Is.False);
			Assert.That(DefenseCoveragePlanner.UseObservation(true, false), Is.True);
		}
	}
}
