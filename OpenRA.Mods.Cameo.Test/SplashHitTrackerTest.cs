#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion


using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// SPLASH-SPREAD-01 step 0: which part of the losses comes from hits on two or more own units at once.
	[TestFixture]
	public class SplashHitTrackerTest
	{
		readonly List<(int Tick, SplashHitTracker.GroupRow Row)> rows = new();
		readonly List<(int Tick, int Kind, SplashHitTracker.Total Total)> sums = new();

		SplashHitTracker Tracker()
		{
			rows.Clear();
			sums.Clear();
			return new SplashHitTracker((t, r) => rows.Add((t, r)), (t, k, s) => sums.Add((t, k, s)));
		}

		static SplashHitTracker.Hit On(uint attacker, uint victim, int kind, long damage, bool dead = false, int x = 0, int y = 0) =>
			new(attacker, "artillery", victim, kind, kind == SplashHitTracker.NoSquad ? 0 : 12, x, y, damage, dead, 500);

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TwoVictimsOfOneAttackerInOneTickAreOneRow()
		{
			var t = Tracker();
			t.Add(1000, On(7, 1, SplashHitTracker.Push, 200000, x: 10, y: 10));
			t.Add(1000, On(7, 2, SplashHitTracker.Push, 500000, dead: true, x: 12, y: 9));
			Assert.That(rows, Is.Empty, "the group is open until the next tick with a hit");

			t.Add(1010, On(7, 1, SplashHitTracker.Push, 100000));
			Assert.That(rows, Has.Count.EqualTo(1));
			Assert.That(rows[0], Is.EqualTo((1010, new SplashHitTracker.GroupRow(1000, 7, "artillery", SplashHitTracker.Push, 2, 12, 2, 700000, 1, 500))));
		}

		[Test]
		public void OneVictimHitTwiceAndTwoAttackersAreNoRow()
		{
			var t = Tracker();
			t.Add(1000, On(7, 1, SplashHitTracker.Push, 1000));
			t.Add(1000, On(7, 1, SplashHitTracker.Push, 1000));
			t.Add(1000, On(8, 2, SplashHitTracker.Push, 1000));
			t.Flush(1001);
			Assert.That(rows, Is.Empty);
			Assert.That(sums, Has.Count.EqualTo(1));
			Assert.That(sums[0].Total.Groups, Is.EqualTo(2));
			Assert.That(sums[0].Total.MultiGroups, Is.EqualTo(0));
			Assert.That(sums[0].Total.Damage, Is.EqualTo(3000));
			Assert.That(sums[0].Total.MultiDamage, Is.EqualTo(0));
		}

		[Test]
		public void ABlastOverTwoKindsSplitsItsDamageAndCountsOnceWhereMostFell()
		{
			var t = Tracker();
			t.Add(1000, On(7, 1, SplashHitTracker.Guard, 300, dead: true));
			t.Add(1000, On(7, 2, SplashHitTracker.NoSquad, 200));
			t.Flush(1001);
			Assert.That(rows.Single().Row.Kind, Is.EqualTo(SplashHitTracker.Guard));

			var guard = sums.Single(s => s.Kind == SplashHitTracker.Guard).Total;
			var none = sums.Single(s => s.Kind == SplashHitTracker.NoSquad).Total;
			Assert.That((guard.MultiGroups, guard.MultiDamage, guard.MultiLost, guard.MultiDeaths), Is.EqualTo((1, 300L, 500L, 1)));
			Assert.That((none.MultiGroups, none.MultiDamage, none.MultiLost, none.MultiDeaths), Is.EqualTo((0, 200L, 0L, 0)));
		}

		[Test]
		public void TheTotalsCountEveryGroupAlsoWithoutARow()
		{
			var t = Tracker();
			for (var tick = 1000; tick < 1010; tick++)
			{
				t.Add(tick, On(7, 1, SplashHitTracker.Push, 10));
				t.Add(tick, On(7, 2, SplashHitTracker.Push, 10));
			}

			t.Flush(1010);
			Assert.That(rows, Has.Count.EqualTo(1), "one row per 25 ticks");
			Assert.That(sums.Single().Total.MultiGroups, Is.EqualTo(10));
			Assert.That(sums.Single().Total.MultiDamage, Is.EqualTo(200));
		}

		[Test]
		public void TotalsAreCumulativeWrittenEvery1500TicksAndASecondFlushWritesNothing()
		{
			var t = Tracker();
			t.Add(100, On(7, 1, SplashHitTracker.Push, 10));
			t.Add(1600, On(7, 1, SplashHitTracker.Push, 20));
			Assert.That(sums.Single().Total.Damage, Is.EqualTo(10), "the hit of this tick is still open");
			t.Flush(1601);
			Assert.That(sums.Last().Total.Damage, Is.EqualTo(30));
			var count = sums.Count;
			t.Flush(1602);
			Assert.That(sums, Has.Count.EqualTo(count));
		}

		[Test]
		public void TheHitIsTakenAtTheNoticeInDevBuildsOnly()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");
			var damaged = bot.IndexOf("void INotifyDamage.Damaged(Actor self, AttackInfo e)", StringComparison.Ordinal);
			var note = bot.IndexOf("\t\t\tNoteSplashHit(self, e);\n#endif\n", damaged, StringComparison.Ordinal);
			var gate = bot.IndexOf("if (seat == null || !seat.Gated)", damaged, StringComparison.Ordinal);
			Assert.That(note, Is.GreaterThan(damaged));
			Assert.That(gate, Is.GreaterThan(note), "before the notice is queued: a queued notice of a dead unit is dropped");
			Assert.That(bot, Does.Contain("\t\tpublic void FlushGameOverModules()\n\t\t{\n\t\t\tsplashHits?.Flush(world.WorldTick);\n"), "the last totals");

			foreach (var file in new[] { "mods/Cameo/Traits/ModularBot.SplashHit.cs", "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.SplashSquad.cs" })
				Assert.That(Source(file), Does.Contain("#endregion\n\n#if CAMEO_DEV_LOGGING\n").And.EndWith("#endif\n"), file);
		}
	}
}
