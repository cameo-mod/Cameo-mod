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
	/// ATTACK-POOL-01. USER games of 2026-12-22 on build 1 (1v1 3dc39282: 78 units entered the idle pool, 74 were claimed by the home defence, 0 were released, the guard was quiet
	/// in 2 of about 300 plan rows; the leader's pool read empty and no team order was published). A guard on a task keeps only the units that cover the threat and may lend the rest.
	/// </summary>
	[TestFixture]
	public class AttackPool01Test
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
		public void AnEmergencyOrAHeldRallyKeepsEveryUnit()
		{
			Assert.That(GuardLend.SizedHold(false, false), Is.True);
			Assert.That(GuardLend.SizedHold(true, false), Is.False, "home emergency");
			Assert.That(GuardLend.SizedHold(false, true), Is.False, "a rally for a predicted attack");
			Assert.That(GuardLend.SizedHold(true, true), Is.False);
		}

		[Test]
		public void TheNeedIsTheThreatWithItsMarginLessTheStaticDefencePlusTheRequest()
		{
			Assert.That(GuardLend.HoldNeed(0, 0, 150, 0), Is.EqualTo(0));
			Assert.That(GuardLend.HoldNeed(1500, 0, 150, 0), Is.EqualTo(2250), "one gunship, no static defence");
			Assert.That(GuardLend.HoldNeed(1500, 3000, 150, 0), Is.EqualTo(0), "the static defence covers it");
			Assert.That(GuardLend.HoldNeed(1500, 3000, 150, 800), Is.EqualTo(800), "a request is never paid by the static defence at home");
			Assert.That(GuardLend.HoldNeed(4000, 1000, 150, 500), Is.EqualTo(5500));
			Assert.That(GuardLend.HoldNeed(1000, 0, 50, 0), Is.EqualTo(1000), "the margin never goes below 100 percent");
			Assert.That(GuardLend.HoldNeed(1000, 0, 900, 0), Is.EqualTo(4000), "nor above 400");
			Assert.That(GuardLend.HoldNeed(-5, -5, 150, -5), Is.EqualTo(0));
		}

		[Test]
		public void TheGuardKeepsTheFirstUnitsThatCoverTheNeed()
		{
			var guard = new[] { 500, 700, 300, 1000, 400 };
			Assert.That(GuardLend.KeepUnits(guard, 0), Is.EqualTo(0), "nothing must stay");
			Assert.That(GuardLend.KeepUnits(guard, 1), Is.EqualTo(1));
			Assert.That(GuardLend.KeepUnits(guard, 500), Is.EqualTo(1));
			Assert.That(GuardLend.KeepUnits(guard, 501), Is.EqualTo(2));
			Assert.That(GuardLend.KeepUnits(guard, 2250), Is.EqualTo(4));
			Assert.That(GuardLend.KeepUnits(guard, 2900), Is.EqualTo(5));
			Assert.That(GuardLend.KeepUnits(guard, 99999), Is.EqualTo(5), "not covered: every unit stays");
			Assert.That(GuardLend.KeepUnits(Array.Empty<int>(), 100), Is.EqualTo(0));
			Assert.That(GuardLend.KeepUnits(new[] { 0, 0, 600 }, 100), Is.EqualTo(3), "units without a value cover nothing");
		}

		[Test]
		public void TheWiringSizesOnlyAGuardThatIsNotQuietAndKeepsTheOldLendContract()
		{
			var wiring = RepoFile(Bots + "SquadManagerBotModuleCA.GuardLend.cs");
			var quiet = wiring.IndexOf("if (!GuardLend.Quiet(guard.IsTargetValid, TryGetProtectionRally(out _), SelectProtectionRequest() != null, threatened)\n", StringComparison.Ordinal);
			var sized = wiring.IndexOf("\t\t\t\t&& !ArmyGuardSizedKeep(guard, out keep))\n\t\t\t\treturn false;", StringComparison.Ordinal);
			var skip = wiring.IndexOf("if (index++ < keep)\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			var share = wiring.IndexOf("var lend = GuardLend.Units(guard.Units.Count, armyGuardLend.Count, Info.ArmyGuardLendPercent, Info.TeamLeadJoinMinUnits);", StringComparison.Ordinal);
			Assert.That(quiet, Is.GreaterThan(0));
			Assert.That(sized, Is.GreaterThan(quiet), "asked only when the guard is not quiet");
			Assert.That(skip, Is.GreaterThan(sized), "the kept units never enter the lend list");
			Assert.That(share, Is.GreaterThan(skip), "share, late-push plan and guard floor read the reduced list, as before");

			Assert.That(wiring, Does.Contain("if (!Info.ArmyGuardSizedHoldEnabled || urgency == null || !GuardLend.SizedHold(urgency.StalemateHomeEmergency, TryGetProtectionRally(out _)))\n\t\t\t\treturn false;"),
				"row off, no provider, emergency or rally: every unit stays");
			Assert.That(wiring, Does.Contain("GuardLend.HoldNeed(threat, urgency.StalemateHomeDefenceValue, Info.ArbiterDefendMarginPercent, SelectProtectionRequest()?.Value ?? 0)"));
			Assert.That(wiring, Does.Contain("return keep < armyGuardValues.Count;"), "a need the guard cannot cover keeps every unit");

			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.GuardLend.cs");
			Assert.That(info, Does.Contain("public readonly bool ArmyGuardSizedHoldEnabled = true;"));

			// The release of the guard is untouched: the one release trigger stays ShouldReleaseDefenders.
			var sm = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(sm, Does.Not.Contain("ArmyGuardSized"));
		}
	}
}
