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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// PRESSURE-03 (USER playtest 12-09: no early pressure). (a) the raid cap never falls below the first raid of the cheapest raider (the 900 > 425 refusal at tick 3686);
	/// (b) a raid does not take a target inside its own base (the guerrilla squad that only moved within its base from 4214 to 8114).
	/// </summary>
	[TestFixture]
	public class Pressure03Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		[Test]
		public void TheFloorIsTheMinimumRaidAtTheCheapestPrice()
		{
			Assert.That(RaidPackage.CapFloor(3, 300, 0), Is.EqualTo(900), "floor units 0 = the minimum raid");
			Assert.That(RaidPackage.CapFloor(0, 300, 0), Is.EqualTo(300), "never less than one raider");
			Assert.That(RaidPackage.CapFloor(3, 300, 2), Is.EqualTo(600), "a learned floor of two raiders");
			Assert.That(RaidPackage.CapFloor(3, 0, 0), Is.EqualTo(0), "no raider the seat can build = no floor");
		}

		[Test]
		public void TheObservedRefusalIsAdmittedWithTheFloorAndTheShareStaysTheSame()
		{
			// Playtest 12-09 tick 3686: a package of 900 against a share of 425 of a 1700 army.
			Assert.That(RaidPackage.Allows(0, 0, 1700, 300, 25, 3, 300, out var package, out var cap), Is.False, "the percent share alone");
			Assert.That(package, Is.EqualTo(900));
			var share = cap;

			Assert.That(RaidPackage.Allows(0, 0, 1700, 300, 25, 3, 300, out _, out var floored, RaidPackage.CapFloor(3, 300, 0)), Is.True);
			Assert.That(floored, Is.EqualTo(900));
			Assert.That(share, Is.LessThan(floored));

			// A large army keeps its own (higher) share: the floor only lifts a cap that is below it.
			Assert.That(RaidPackage.Allows(0, 0, 9000, 300, 25, 3, 300, out _, out var big, RaidPackage.CapFloor(3, 300, 0)), Is.True);
			Assert.That(big, Is.EqualTo((9000 + 600) * 25 / 100));
		}

		[Test]
		public void TheFloorNeverAdmitsABiggerPackageThanItself()
		{
			Assert.That(RaidPackage.Allows(0, 0, 1700, 400, 25, 3, 300, out var package, out _, RaidPackage.CapFloor(3, 300, 0)), Is.False);
			Assert.That(package, Is.EqualTo(1000));
		}

		[Test]
		public void ABaseIsARadiusInCells()
		{
			Assert.That(RaidPackage.InsideBase(14 * 14, 14), Is.True);
			Assert.That(RaidPackage.InsideBase(14 * 14 + 1, 14), Is.False);
			Assert.That(RaidPackage.InsideBase(0, 14), Is.True);
			Assert.That(RaidPackage.InsideBase(0, 0), Is.False, "no radius = no base");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInYamlAndHasItsRow()
		{
			Assert.That(new SquadManagerBotModuleCAInfo().PressureEarly03, Is.False);
			Assert.That(AblationIds.Pressure03, Is.EqualTo("pressure_03"));
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tPressureEarly03: true$").Count, Is.EqualTo(6), "the six personality squad blocks");
			Assert.That(RepoFile("tools/ai/increment_switches.yaml"), Does.Contain("pressure_03: capability").And.Contain("PressureEarly03: true"));
		}

		[Test]
		public void TheKnobsAreLearnedAndRegistered()
		{
			var learnables = RepoFile("tools/ai/learnables.yaml");
			Assert.That(learnables, Does.Contain("pd.raid_floor_units:").And.Contain("pd.base_radius_cells:").And.Contain("knob: PressureRaidFloorUnits").And.Contain("knob: PressureBaseRadiusCells"));

			var src = RepoFile(Bots + "SquadManagerBotModuleCA.Pressure03.cs");
			Assert.That(src, Does.Contain("\"pd.raid_floor_units\"").And.Contain("\"pd.base_radius_cells\""));
			Assert.That(src, Does.Contain("RefineryLearn.Resolve(pressureKnobs, key, prior, min, max)"));
		}

		[Test]
		public void TheCapFloorIsWiredIntoTheRaidAdmissionAndOffMeansZero()
		{
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.RaidPackage.cs"), Does.Contain("out var cap, RaidCapFloorValue(minRaid, cheapest))"));
			var src = RepoFile(Bots + "SquadManagerBotModuleCA.Pressure03.cs");
			Assert.That(src, Does.Contain("internal bool PressureEarly03On => Info.PressureEarly03 && !ablatePressure03.Off(Player, AblationIds.Pressure03);"));
			Assert.That(src, Does.Contain("if (!PressureEarly03On)\n\t\t\t\treturn 0;"));
		}

		[Test]
		public void TheGuardOnlyBindsRaidsAndOnlyExemptsASeenEnemy()
		{
			var pick = RepoFile(Bots + "SquadManagerBotModuleCA.TargetPick.cs");
			Assert.That(pick, Does.Contain("var raidGuard = purpose == TargetPurpose.Harass && PressureEarly03On;"));
			Assert.That(pick, Does.Contain("PickTier(t) && !(raidGuard && RejectOwnBaseRaidTarget(squad, t))"));

			var src = RepoFile(Bots + "SquadManagerBotModuleCA.Pressure03.cs");
			Assert.That(src, Does.Contain("TargetObserved(target.Actor)"), "an enemy actor exempts the target only while it is observed (fog-honest)");
			Assert.That(src, Does.Contain("squad.Target = Target.Invalid;"), "a refused pick is cleared so the next tier is tried");
			Assert.That(src, Does.Contain("if (initialBaseCenter == default)").And.Contain("nothing is \"inside the base\""), "no known base = nothing is inside it");
			Assert.That(src, Does.Contain("DiagnosticSquadEvent(squad, \"target_pick_own_base\"").And.Contain("#if CAMEO_DEV_LOGGING"));
		}

		[Test]
		public void TankSneakIsRegisteredWithTheDirectorAndArmed()
		{
			var squad = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(squad, Does.Contain("TankSneakRegister("));
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^		PressureDirector: true$").Count, Is.EqualTo(6), "the director is armed in the same six blocks as TankSneak");
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tTankSneak: true$").Count, Is.EqualTo(6));
		}
	}
}
