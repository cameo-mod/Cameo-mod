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
	[TestFixture]
	public class SneakRaidsMore01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void FormTimeoutUsesOnlyTheExistingCounts()
		{
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.SneakRaids.cs");
			foreach (var call in new[] { "requester.RequestedProductionCount(", "m.CensusInFlight(choice.Name)" })
				Assert.That(play.IndexOf(call, StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0).And.EqualTo(play.LastIndexOf(call, StringComparison.Ordinal)));

			Assert.That(play, Does.Contain("formNeed = formRequested = formFlight = -1;").And.Contain("formNeed = count;"));
			Assert.That(play, Does.Contain("if (phase == \"end\" && reason == \"form_timeout\")"));
			foreach (var key in new[] { "form_stop", "claimed", "requested", "in_flight", "minimum", "needed", "remaining_budget" })
				Assert.That(play, Does.Contain("(\"" + key + "\", "));
		}

		[Test]
		public void BothCapReadersUseTheWholeArmy()
		{
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs"), Does.Contain("MoreRaidsOn ? WholeRaidArmy(candidate, out _)"));
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.SneakRaids.cs");
			Assert.That(play, Does.Contain("var total = m.WholeRaidArmy(null, out raidValue);"));
			Assert.That(play, Does.Contain("if (group.Type == SquadCAType.Support)").And.Contain("return counted ? total : total + UnitValue(candidate);"));
		}

		[Test]
		public void OnlyValueGrowsBeforeSharingTheCap()
		{
			Assert.That(TankSneak.RaidGrowth(1499, 2000, 3, 10, 9000), Is.EqualTo((0, 2000, 2000, 3)));
			Assert.That(TankSneak.RaidGrowth(15000, 2000, 3, 10, 3500), Is.EqualTo((10, 4000, 3500, 3)));
			Assert.That(TankSneak.RaidGrowth(30000, 2000, 3, 10, 9000), Is.EqualTo((20, 6000, 6000, 3)));
			Assert.That(TankSneak.RaidGrowth(1500, 2000, 3, 50, -1), Is.EqualTo((1, 3000, 0, 3)));
			Assert.That(TankSneak.RaidGrowth(15000, 2000, 8, 0, 9000), Is.EqualTo((10, 2000, 2000, 8)));
		}

		[TestCase(2000, 3, 300, 2100)]
		[TestCase(2000, 3, 1200, 3600)]
		[TestCase(2000, 3, 500, 2000)]
		public void BothFloorsBeforeLaunch(int budget, int minimum, int cost, int grant)
		{
			Assert.That(TankSneak.RaidGrant(budget, minimum, cost), Is.EqualTo(grant));
			Assert.That(TankSneak.RaidReady(grant / cost, grant, minimum, budget, cost, grant), Is.True);
			Assert.That(TankSneak.RaidReady(grant / cost - 1, grant - cost, minimum, budget, cost, grant), Is.False);
		}

		[Test]
		public void MixedPricesRespectExactRoom()
		{
			Assert.That(TankSneak.RaidReady(3, 400 + 400 + 700, 3, 2000, 500, 2000), Is.False);
			Assert.That(TankSneak.RaidReady(3, 400 + 500 + 700, 3, 2000, 500, 2000), Is.True);
			Assert.That(TankSneak.RaidReady(2, 1600, 3, 2000, 500, 2000), Is.False);
		}

		[Test]
		public void RecoveryNeedsObservedCredit()
		{
			Assert.That(TankSneak.NextWait(1500, 0, 200, true, false), Is.EqualTo(3000));
			Assert.That(TankSneak.NextWait(1500, 6000, 200, true, false), Is.EqualTo(9000));
			Assert.That(TankSneak.NextWait(1500, 6000, 200, false, false), Is.EqualTo(6000));
			Assert.That(TankSneak.NextWait(1500, 6000, 200, true, true), Is.EqualTo(1500));
		}

		[Test]
		public void LegAndSiteMustBothClearEvenAtZero()
		{
			Assert.That(TankSneak.LegSafe(1, 0, 0), Is.False);
			Assert.That(TankSneak.LegSafe(0, 1, 0), Is.False);
			Assert.That(TankSneak.LegSafe(0, 0, 0), Is.True);
			Assert.That(TankSneak.LegSafe(1000, 1000, 1000), Is.True);
			Assert.That(TankSneak.LegSafe(1001, 1, 1000), Is.False);
			Assert.That(TankSneak.AbortDue(2000, 2000, 40, 2001, 100), Is.True);
		}
	}
}
