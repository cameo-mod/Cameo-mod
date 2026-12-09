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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// PRESSURE-02 D0a (pure rules): the one early-pressure budget ledger, the director's ask/tick/release rules, the payoff arithmetic and the fog
	/// contract of the play interface. The bot-module wiring (director scan, context, switch, ablation row) is D0b.
	/// </summary>
	[TestFixture]
	public class PressureDirector01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheLedgerGrantsTheSmallerOfWantedAndFreeAndNeverGoesNegative()
		{
			var l = new PressureLedger();
			l.SetTotal(3000);
			Assert.That(l.Free, Is.EqualTo(3000));
			Assert.That(l.Grant("tank_sneak", 2000), Is.EqualTo(2000));
			Assert.That(l.Free, Is.EqualTo(1000));
			Assert.That(l.Grant("infantry_rush", 1500), Is.EqualTo(1000), "min(wanted, free)");
			Assert.That(l.Free, Is.EqualTo(0));
			Assert.That(l.Grant("guerrilla", 300), Is.EqualTo(0), "nothing free");
			l.SetTotal(500);
			Assert.That(l.Free, Is.EqualTo(0), "a falling total never makes Free negative");
			Assert.That(l.Held, Is.EqualTo(3000), "held grants are not clawed back");
		}

		[Test]
		public void AGrantReturnsToFreeWhenThePlayIsDoneAndOnlyOnceAndOnePerPlay()
		{
			var l = new PressureLedger();
			l.SetTotal(2500);
			Assert.That(l.Grant("tank_sneak", 2000), Is.EqualTo(2000));
			Assert.That(l.Grant("tank_sneak", 2000), Is.EqualTo(0), "one grant per play at a time");
			Assert.That(l.GrantOf("tank_sneak"), Is.EqualTo(2000));
			Assert.That(l.Release("tank_sneak"), Is.EqualTo(2000));
			Assert.That(l.Release("tank_sneak"), Is.EqualTo(0), "a second release gives nothing back");
			Assert.That(l.Free, Is.EqualTo(2500));
			Assert.That(l.Grant("none", 0), Is.EqualTo(0));
			Assert.That(l.Grant("neg", -5), Is.EqualTo(0));
		}

		[Test]
		public void TheOpeningBudgetComesFromTheLearnedFloorNotFromAnArmyThatDoesNotExistYet()
		{
			var opening = MilitaryAllocation.Divide(0, 0, 0, 25, 2000, 6000);
			Assert.That(opening.Pressure, Is.EqualTo(2000), "N2: the floor funds the first play with no army");
			Assert.That(opening.Protection, Is.EqualTo(0));
			Assert.That(opening.Main, Is.EqualTo(0));
		}

		[Test]
		public void OneSharedAllocationDividesTheArmyBetweenProtectionTheMainWaveAndPressure()
		{
			// 20000 army, 6000 needed at home, 9000 kept for the main wave: 5000 is free, 25% of the army is 5000.
			var s = MilitaryAllocation.Divide(20000, 6000, 9000, 25, 2000, 6000);
			Assert.That(s.Protection, Is.EqualTo(6000));
			Assert.That(s.Pressure, Is.EqualTo(5000));
			Assert.That(s.Main, Is.EqualTo(9000));
			Assert.That(s.Protection + s.Main + s.Pressure, Is.EqualTo(20000), "nothing is counted twice");

			// Protection eats the army: the share is 0 but the learned floor keeps the pressure budget above 0.
			var starved = MilitaryAllocation.Divide(20000, 19000, 9000, 25, 2000, 6000);
			Assert.That(starved.Protection, Is.EqualTo(19000));
			Assert.That(starved.Pressure, Is.EqualTo(2000));
			Assert.That(starved.Main, Is.EqualTo(0));

			Assert.That(MilitaryAllocation.Divide(100000, 0, 0, 25, 2000, 6000).Pressure, Is.EqualTo(6000), "capped");
			Assert.That(MilitaryAllocation.Divide(-5, -1, -1, 25, 2000, 6000).Pressure, Is.EqualTo(2000), "negative inputs are 0");
			Assert.That(MilitaryAllocation.Divide(10000, 0, 0, 25, 0, 0).Pressure, Is.EqualTo(0), "a zero cap closes the budget");
		}

		[Test]
		public void OnlyAnIdleEnabledPlayIsAskedAndOnlyAnActiveEnabledPlayTicks()
		{
			Assert.That(PressureDirectorRules.AsksForBudget(PressurePhase.Idle, true), Is.True);
			Assert.That(PressureDirectorRules.AsksForBudget(PressurePhase.Idle, false), Is.False);
			Assert.That(PressureDirectorRules.AsksForBudget(PressurePhase.Done, true), Is.False, "Done = spent for this game, never restarts");
			Assert.That(PressureDirectorRules.AsksForBudget(PressurePhase.Underway, true), Is.False);
			Assert.That(PressureDirectorRules.Ticks(PressurePhase.Forming, true), Is.True);
			Assert.That(PressureDirectorRules.Ticks(PressurePhase.Underway, true), Is.True);
			Assert.That(PressureDirectorRules.Ticks(PressurePhase.Idle, true), Is.False);
			Assert.That(PressureDirectorRules.Ticks(PressurePhase.Done, true), Is.False);
			Assert.That(PressureDirectorRules.Ticks(PressurePhase.Underway, false), Is.False);
			Assert.That(PressureDirectorRules.ReleasesGrant(PressurePhase.Done), Is.True);
			Assert.That(PressureDirectorRules.ReleasesGrant(PressurePhase.Idle), Is.True, "a refused start gives the grant back");
			Assert.That(PressureDirectorRules.ReleasesGrant(PressurePhase.Forming), Is.False);
			Assert.That(PressureDirectorRules.ReleasesGrant(PressurePhase.Underway), Is.False);
		}

		[Test]
		public void ThePayoffScoreIsDamageOverLossAndWasteWithAPulledTicksTermAndAnUnknownOutcomeIsNeverScored()
		{
			var p = new PressurePayoff { EnemyEconDamage = 1200, OwnValueLost = 400, Outcome = PressureOutcome.Success };
			Assert.That(p.Score(200, 0), Is.EqualTo(2.0).Within(1e-9));
			p.EnemyArmyPulledTicks = 2000;
			Assert.That(p.Score(200, 0.5), Is.EqualTo(3.0).Within(1e-9));
			Assert.That(new PressurePayoff { Outcome = PressureOutcome.Failed }.Score(0, 1), Is.EqualTo(0.0), "a failed play with no event scores 0 and does not divide by zero");
			Assert.That(new PressurePayoff { EnemyEconDamage = 500, Outcome = PressureOutcome.Retreated }.Score(0, 0), Is.EqualTo(500.0), "no loss: the denominator floors at 1");

			// N1: not observed yet, or censored by the fog = no score at all (never a 0, never a failure).
			Assert.That(new PressurePayoff().Outcome, Is.EqualTo(PressureOutcome.Unknown), "the default is Unknown");
			Assert.That(new PressurePayoff { EnemyEconDamage = 900 }.Score(0, 0), Is.Null);
		}

		[Test]
		public void OneEnemyEconomyKillIsCountedOnceForTheFirstPlayThatWasSeenToCauseIt()
		{
			var book = new PressureDamageBook();
			var sneak = new PressurePayoff();
			var rush = new PressurePayoff();
			Assert.That(book.Credit(77, "tank_sneak", 1400, sneak), Is.EqualTo(1400));
			Assert.That(book.Credit(77, "infantry_rush", 1400, rush), Is.EqualTo(0), "N4: the same target, a second play");
			Assert.That(book.Credit(77, "tank_sneak", 1400, sneak), Is.EqualTo(0), "N4: the same target, a repeat event");
			Assert.That(book.Credit(78, "infantry_rush", 700, rush), Is.EqualTo(700));
			Assert.That(book.Credit(79, "infantry_rush", 0, rush), Is.EqualTo(0), "no value, no credit");
			Assert.That(book.Credit(80, "infantry_rush", 300, null), Is.EqualTo(0));
			Assert.That(sneak.EnemyEconDamage, Is.EqualTo(1400));
			Assert.That(rush.EnemyEconDamage, Is.EqualTo(700));
			Assert.That(book.CreditedTo(77), Is.EqualTo("tank_sneak"));
			Assert.That(book.CreditedTo(999), Is.Null);
			Assert.That(book.Count, Is.EqualTo(2));
		}

		[Test]
		public void ThePlayInterfaceKeepsIdsAndSightingsOnlyAndNeverAnActorOrAHiddenRead()
		{
			var api = RepoFile("OpenRA.Mods.CA/Traits/BotModules/Squads/IPressurePlay.cs");
			var rules = RepoFile("OpenRA.Mods.CA/Traits/BotModules/Squads/PressureDirector.cs");
			foreach (var text in new[] { api, rules })
			{
				Assert.That(text, Does.Not.Contain("GetActorById"));
				Assert.That(text, Does.Not.Contain("HomeLocation"));
				Assert.That(text, Does.Not.Contain("QueueOrder"));
				Assert.That(text, Does.Not.Contain("ActorMap"));
			}

			Assert.That(api, Does.Not.Contain("Actor "), "plays keep ids, never actor references");
			Assert.That(api, Does.Contain("IReadOnlyList<uint> Claim(string playId, PressureUnitCategory category, int count, int maxUnitValue);"), "R1");
			Assert.That(api, Does.Contain("bool AirThreatObserved"), "R2");
			Assert.That(api, Does.Contain("NeutralEconomy"), "R3");
			Assert.That(api, Does.Contain("Done = spent for this game, never restarts"), "R4");
		}
	}
}
