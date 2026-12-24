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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// UPG-ARMY-BEHIND-01: a paid upgrade waits while the own army is weaker than the enemy army seen and the bank cannot pay for it on top of the queue.
	[TestFixture]
	public class UpgradeArmyBehind01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static bool Held(int cost, long army, long seenPeak, long bank, long queued, bool unlocks = false, int seats = 1) =>
			UpgradeArmyBehindCA.Holds(McvOnlyFactoryCA.ArmyBehind(army, seenPeak, seats), cost, UpgradeArmyBehindCA.BankPays(bank, queued, cost), unlocks, army);

		// The paid upgrades of the five build 4 games (upgrade_gate buy rows, and the highest enemy_seen_unit_value of the 1500 ticks before).
		[TestCase(5000, 4170, 6020, 545, 4436, true, TestName = "Game 1, t7677: waits")]
		[TestCase(5000, 4520, 14550, 2, 8044, true, TestName = "Game 1, t11427: waits")]
		[TestCase(2500, 3430, 6000, 293, 7535, true, TestName = "Game 5, t6738: waits")]
		[TestCase(5000, 5590, 6680, 6487, 8226, true, TestName = "Game 3, t7436: waits")]
		[TestCase(5000, 6783, 10140, 13263, 5058, false, TestName = "Game 4, t11823: the bank pays both")]
		[TestCase(5000, 5250, 0, 2441, 808, false, TestName = "Game 1, t4632: no enemy army seen")]
		[TestCase(5000, 7503, 6860, 16450, 2261, false, TestName = "Game 4, t8481: the army is the stronger one")]
		[TestCase(7500, 10623, 10020, 1047, 2800, false, TestName = "Game 3, t10652: the army is the stronger one")]
		public void ThePurchasesOfTheBuild4Games(int cost, long army, long seenPeak, long bank, long queued, bool held)
		{
			Assert.That(Held(cost, army, seenPeak, bank, queued), Is.EqualTo(held));
		}

		[Test]
		public void AnUnlockWaitsOnlyWithoutAnArmyAndWithoutTheMoney()
		{
			// Game 5, t8275: 5,000 credits for an unlock with no soldier left.
			Assert.That(Held(5000, 0, 6130, 4065, 3033, unlocks: true), Is.True);
			Assert.That(Held(5000, 100, 6130, 4065, 3033, unlocks: true), Is.False, "an army is left");
			Assert.That(Held(5000, 0, 6130, 8033, 3033, unlocks: true), Is.False, "the bank pays both");
			Assert.That(Held(5000, 0, 0, 0, 0, unlocks: true), Is.False, "no enemy army seen");
		}

		[Test]
		public void NoSeenEnemyAndNoCostHoldNothing()
		{
			Assert.That(Held(5000, 0, 0, 0, 9000), Is.False, "no enemy army seen");
			Assert.That(Held(0, 0, 9000, 0, 9000), Is.False, "a free item");
			Assert.That(Held(5000, 4000, 9000, 0, 0, seats: 3), Is.False, "a team seat answers its share");
			Assert.That(Held(5000, 2999, 9000, 0, 0, seats: 3), Is.True);
		}

		[Test]
		public void TheBankPaysOnTopOfTheQueue()
		{
			Assert.That(UpgradeArmyBehindCA.BankPays(8000, 3000, 5000), Is.True, "exactly");
			Assert.That(UpgradeArmyBehindCA.BankPays(7999, 3000, 5000), Is.False);
			Assert.That(UpgradeArmyBehindCA.BankPays(5000, -1, 5000), Is.True, "a bad queue figure counts as 0");
		}

		// One bot's two hold clocks, visit by visit, in the order of the gate: the floor ends its hold, this leg starts its visit, then the item is judged and the floor's exit asked.
		sealed class Clocks
		{
			const int Limit = 4500;
			const int Floor = 3000;
			int behindSince = -1;
			int floorSince = -1;

			public string Visit(int now, long army, long seenPeak, bool unlocks = false, bool pays = false)
			{
				var before = floorSince;
				if (army >= Floor)
					floorSince = -1;

				var behind = McvOnlyFactoryCA.ArmyBehind(army, seenPeak, 1);
				behindSince = UpgradeArmyBehindCA.SinceAtVisit(behind || army < Floor, behindSince, before);
				var verdict = UpgradeArmyBehindCA.Judge(army >= Floor ? UpgradeGateCA.Open : UpgradeGateCA.ArmyFloor, UpgradeArmyBehindCA.Holds(behind, 5000, pays, unlocks, army),
					unlocks, now, Limit, ref behindSince, ref floorSince, out _);
				if (verdict != UpgradeGateCA.ArmyFloor)
					return verdict;

				if (floorSince < 0)
					floorSince = now;

				return unlocks || UpgradeArmyFloorExitCA.HoldExpired(floorSince, now, Limit) ? UpgradeGateCA.Open : verdict;
			}

			public void PaidStart()
			{
				behindSince = -1;
				floorSince = -1;
			}
		}

		[Test]
		public void AHoldThatBecomesAFloorHoldKeepsItsStart()
		{
			var c = new Clocks();
			Assert.That(c.Visit(1000, 4000, 9000), Is.EqualTo(UpgradeArmyBehindCA.Held));
			Assert.That(c.Visit(5400, 2000, 9000), Is.EqualTo(UpgradeGateCA.ArmyFloor), "units lost: the floor holds now");
			Assert.That(c.Visit(5499, 2000, 9000), Is.EqualTo(UpgradeGateCA.ArmyFloor));
			Assert.That(c.Visit(5500, 2000, 9000), Is.EqualTo(UpgradeGateCA.Open), "4500 ticks after the first hold, not at t9900");
		}

		[Test]
		public void TheHandoverKeepsTheStartWhenThisReasonEndsOnTheSameVisit()
		{
			// The bank recovers on the visit on which the army drops under the floor.
			var c = new Clocks();
			Assert.That(c.Visit(1000, 4000, 9000), Is.EqualTo(UpgradeArmyBehindCA.Held));
			Assert.That(c.Visit(5400, 2000, 9000, pays: true), Is.EqualTo(UpgradeGateCA.ArmyFloor));
			Assert.That(c.Visit(5499, 2000, 9000, pays: true), Is.EqualTo(UpgradeGateCA.ArmyFloor));
			Assert.That(c.Visit(5500, 2000, 9000, pays: true), Is.EqualTo(UpgradeGateCA.Open));

			// The enemy army is no longer seen on that visit.
			c = new Clocks();
			c.Visit(1000, 4000, 9000);
			Assert.That(c.Visit(5400, 2000, 0), Is.EqualTo(UpgradeGateCA.ArmyFloor));
			Assert.That(c.Visit(5500, 2000, 0), Is.EqualTo(UpgradeGateCA.Open));

			// The floor alone, with a bank that pays: its own full limit, as without this row.
			c = new Clocks();
			Assert.That(c.Visit(5400, 2000, 9000, pays: true), Is.EqualTo(UpgradeGateCA.ArmyFloor));
			Assert.That(c.Visit(9899, 2000, 9000, pays: true), Is.EqualTo(UpgradeGateCA.ArmyFloor));
			Assert.That(c.Visit(9900, 2000, 9000, pays: true), Is.EqualTo(UpgradeGateCA.Open));
		}

		[Test]
		public void AFloorHoldThatBecomesThisHoldKeepsItsStart()
		{
			var c = new Clocks();
			Assert.That(c.Visit(1000, 2000, 0), Is.EqualTo(UpgradeGateCA.ArmyFloor), "no enemy army seen: only the floor holds");
			Assert.That(c.Visit(5400, 3500, 9000), Is.EqualTo(UpgradeArmyBehindCA.Held), "past the floor, but behind the army now seen");
			Assert.That(c.Visit(5499, 3500, 9000), Is.EqualTo(UpgradeArmyBehindCA.Held));
			Assert.That(c.Visit(5500, 3500, 9000), Is.EqualTo(UpgradeGateCA.Open));

			// The enemy army is seen while the floor still holds, and the army passes the floor later.
			c = new Clocks();
			c.Visit(1000, 2000, 0);
			c.Visit(3000, 2000, 9000);
			Assert.That(c.Visit(5499, 3500, 9000), Is.EqualTo(UpgradeArmyBehindCA.Held));
			Assert.That(c.Visit(5500, 3500, 9000), Is.EqualTo(UpgradeGateCA.Open));

			// There and back again.
			c = new Clocks();
			c.Visit(1000, 4000, 9000);
			c.Visit(2000, 2000, 9000);
			Assert.That(c.Visit(5499, 4000, 9000), Is.EqualTo(UpgradeArmyBehindCA.Held));
			Assert.That(c.Visit(5500, 4000, 9000), Is.EqualTo(UpgradeGateCA.Open));
		}

		[Test]
		public void APaidStartAndAnArmyThatCaughtUpStartANewHold()
		{
			var c = new Clocks();
			c.Visit(1000, 4000, 9000);
			c.Visit(5400, 2000, 9000);
			Assert.That(c.Visit(5500, 2000, 9000), Is.EqualTo(UpgradeGateCA.Open));
			c.PaidStart();
			Assert.That(c.Visit(5600, 2000, 9000), Is.EqualTo(UpgradeGateCA.ArmyFloor), "one start only");
			Assert.That(c.Visit(10099, 4000, 9000), Is.EqualTo(UpgradeArmyBehindCA.Held));
			Assert.That(c.Visit(10100, 4000, 9000), Is.EqualTo(UpgradeGateCA.Open));

			c = new Clocks();
			c.Visit(1000, 4000, 9000);
			Assert.That(c.Visit(3000, 9500, 9000), Is.EqualTo(UpgradeGateCA.Open), "caught up");
			Assert.That(c.Visit(5500, 4000, 9000), Is.EqualTo(UpgradeArmyBehindCA.Held), "a new hold");
			Assert.That(c.Visit(10000, 4000, 9000), Is.EqualTo(UpgradeGateCA.Open));
		}

		[Test]
		public void AnUnlockWithoutAnArmyPassesTheFloorAfterTheLimitWithTheTimeReason()
		{
			var c = new Clocks();
			Assert.That(c.Visit(1000, 0, 9000, unlocks: true), Is.EqualTo(UpgradeArmyBehindCA.Held));
			Assert.That(c.Visit(5500, 0, 9000, unlocks: true), Is.EqualTo(UpgradeGateCA.Open));

			int behindSince = 1000, floorSince = -1;
			var verdict = UpgradeArmyBehindCA.Judge(UpgradeGateCA.ArmyFloor, true, true, 5500, 4500, ref behindSince, ref floorSince, out var waived);
			Assert.That(verdict, Is.EqualTo(UpgradeGateCA.ArmyFloor), "the floor's exit still judges it");
			Assert.That(waived, Is.True);
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.UpgradeArmyFloorExit.cs"), Does.Contain("upgradeArmyFloorWaivers.TryAdd(name, waiver);"), "it keeps army_behind_time");
		}

		[Test]
		public void WithTheRowOffTheFloorClockIsLeftAlone()
		{
			int behindSince = UpgradeArmyBehindCA.SinceAtVisit(false, -1, 700), floorSince = 700;
			Assert.That(behindSince, Is.EqualTo(-1));
			foreach (var verdict in new[] { UpgradeGateCA.Open, UpgradeGateCA.ArmyFloor, UpgradeGateCA.OneAtATime, UpgradeGateCA.ArmyUnmeasured })
				Assert.That(UpgradeArmyBehindCA.Judge(verdict, false, false, 9000, 4500, ref behindSince, ref floorSince, out _), Is.EqualTo(verdict));

			Assert.That(behindSince, Is.EqualTo(-1));
			Assert.That(floorSince, Is.EqualTo(700));
		}

		[Test]
		public void OtherRefusalsStayWhileBehind()
		{
			int behindSince = -1, floorSince = -1;
			foreach (var verdict in new[] { UpgradeGateCA.OneAtATime, UpgradeGateCA.ArmyUnmeasured, UpgradeGateCA.CashFloor })
				Assert.That(UpgradeArmyBehindCA.Judge(verdict, true, false, 9000, 4500, ref behindSince, ref floorSince, out _), Is.EqualTo(verdict));

			Assert.That(behindSince, Is.EqualTo(-1), "no hold of this leg, no clock");
		}

		[Test]
		public void TheGateAsksItBeforeTheFloorExitsAndTheExitsStay()
		{
			var gate = Source(Dir + "UnitBuilderBotModuleCA.UpgradeGate.cs");
			var ask = gate.IndexOf("verdict = UpgradeArmyBehindHold(verdict, name, cost, tierUnlock);", StringComparison.Ordinal);
			Assert.That(ask, Is.GreaterThan(gate.IndexOf("if (tierUnlock && verdict == UpgradeGateCA.ArmyFloor && !UpgradeArmyFloorExitOn)", StringComparison.Ordinal)));
			Assert.That(ask, Is.LessThan(gate.IndexOf("verdict = UpgradeArmyFloorExit(verdict, name, cost);", StringComparison.Ordinal)));
			Assert.That(gate, Does.Contain("UpgradeArmyFloorExitBegin(upgradeGateKnobsTick == now);\n\t\t\tUpgradeArmyBehindBegin(floorSince);"), "the learned limit is read first");
			var before = gate.IndexOf("var floorSince = upgradeArmyFloorHeldSince;", StringComparison.Ordinal);
			Assert.That(before, Is.GreaterThan(0).And.LessThan(gate.IndexOf("UpgradeArmyFloorExitBegin(upgradeGateKnobsTick == now);", StringComparison.Ordinal)), "read before the floor ends its hold");
			Assert.That(gate, Does.Contain("upgradeGateBoughtThisVisit = true;\n\t\t\tupgradeArmyBehindSince = -1;"), "a paid start restarts the clock");

			var glue = Source(Dir + "UnitBuilderBotModuleCA.UpgradeArmyBehind01.cs");
			Assert.That(glue, Does.Contain("world.WorldTick, upgradeArmyFloorMaxHold, ref upgradeArmyBehindSince, ref upgradeArmyFloorHeldSince,"),
				"the learned limit of the army floor, no second knob, and both clocks");
			Assert.That(glue, Does.Contain("UpgradeArmyBehindCA.SinceAtVisit(UpgradeArmyBehindOn && (upgradeArmyBehindNow || !atFloor), upgradeArmyBehindSince, floorSince);"));
			Assert.That(glue, Does.Not.Contain("ActorsHavingTrait").And.Not.Contain("ActorsWithTrait"), "no world scan of its own");
			Assert.That(glue, Does.Not.Contain("ArmyShareTargetPermille"), "not the share target");
		}

		[Test]
		public void OneArmyTestServesTheMcvAndTheUpgrades()
		{
			var shared = Source(Dir + "UnitBuilderBotModuleCA.McvOnlyFactory01.cs");
			Assert.That(shared, Does.Contain("if (!(McvOnlyFactoryOn || UpgradeArmyBehindOn) || now - (long)mcvOnlyScanTick < McvOnlyFactoryScanTicks)"), "sampled when either row is on");
			Assert.That(shared, Does.Contain("var behind = SeenArmyBehind(out var seenPeak);"));
			Assert.That(Regex.Matches(shared, "McvOnlyFactoryCA\\.ArmyBehind\\(").Count, Is.EqualTo(1));
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.UpgradeArmyBehind01.cs"), Does.Contain("UpgradeArmyBehindOn && SeenArmyBehind(out upgradeArmyBehindPeak);"));
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedInTheGenericBot()
		{
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.cs"), Does.Contain("public readonly bool UpgradeArmyBehind = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), "\n\t\tUpgradeArmyBehind: true\n").Count, Is.EqualTo(1));
			Assert.That(AblationIds.UpgradeArmyBehind01, Is.EqualTo("upg_army_behind_01"));
		}
	}
}
