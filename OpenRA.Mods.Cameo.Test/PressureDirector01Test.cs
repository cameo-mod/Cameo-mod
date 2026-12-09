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
		public void TheBudgetIsAClampedShareOfTheArmyWithAFloorThatFitsTheFirstSneak()
		{
			Assert.That(PressureDirectorRules.Total(0, 25, 2000, 6000), Is.EqualTo(2000), "floor: the first sneak fits with no army");
			Assert.That(PressureDirectorRules.Total(10000, 25, 2000, 6000), Is.EqualTo(2500));
			Assert.That(PressureDirectorRules.Total(100000, 25, 2000, 6000), Is.EqualTo(6000), "capped");
			Assert.That(PressureDirectorRules.Total(-5, 25, 2000, 6000), Is.EqualTo(2000));
			Assert.That(PressureDirectorRules.Total(10000, 25, 0, 0), Is.EqualTo(0), "a zero cap closes the budget");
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
		public void ThePayoffScoreIsDamageOverLossAndWasteWithAPulledTicksTerm()
		{
			var p = new PressurePayoff { EnemyEconDamage = 1200, OwnValueLost = 400 };
			Assert.That(p.Score(200, 0), Is.EqualTo(2.0).Within(1e-9));
			p.EnemyArmyPulledTicks = 2000;
			Assert.That(p.Score(200, 0.5), Is.EqualTo(3.0).Within(1e-9));
			Assert.That(new PressurePayoff().Score(0, 1), Is.EqualTo(0.0), "no event, no payoff, no divide by zero");
			Assert.That(new PressurePayoff { EnemyEconDamage = 500 }.Score(0, 0), Is.EqualTo(500.0), "no loss: the denominator floors at 1");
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
