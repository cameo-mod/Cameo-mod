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
	/// <summary>
	/// PRESSURE-02 D0b-2 (source pins; the pure rules are in PressureDirector01Test): the director's switch and ablation row, its arming, its call site, and the
	/// N3 contract (claims and moves go through the existing lease, membership book and order path; no hidden read; no play registered by the director itself).
	/// </summary>
	[TestFixture]
	public class PressureDirector02Test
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

		static int Count(string text, string needle) => Regex.Matches(text, Regex.Escape(needle)).Count;

		[Test]
		public void TheSwitchIsOffInCodeArmedForEveryPersonalityWithItsRaidPackageAndHasItsOwnRow()
		{
			Assert.That(AblationIds.PressureDirector, Is.EqualTo("pd_director"));
			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.PressureDirector.cs");
			Assert.That(info, Does.Contain("public readonly bool PressureDirector = false;"));
			Assert.That(info, Does.Contain("public readonly int PressureBudgetFloor = 2000;"), "N2: the floor prior is above 0");

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Count(yaml, "\t\tPressureDirector: true\n"), Is.EqualTo(Count(yaml, "\t\tPressureRaidPackage: true\n")), "armed wherever the raid package is armed");
			Assert.That(Count(yaml, "\t\tPressureDirector: true\n"), Is.GreaterThan(0));
		}

		[Test]
		public void TheDirectorIsInertWithoutARegisteredPlayAndRegistersNoneItself()
		{
			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("internal bool PressureDirectorOn => Info.PressureDirector && !ablatePressureDirector.Off(Player, AblationIds.PressureDirector);"));
			Assert.That(dir, Does.Contain("if (!PressureDirectorOn || pressurePlays.Count == 0)\n\t\t\t\treturn;"), "row off or no play = the scan does nothing");
			Assert.That(Count(dir, "PressureRegister("), Is.EqualTo(1), "only the definition: the plays register themselves");
			Assert.That(Count(RepoFile(Bots + "SquadManagerBotModuleCA.cs"), "PressureDirectorScan(bot);"), Is.EqualTo(1), "one call site");
		}

		[Test]
		public void TheSharedAllocationIsTheOnlySourceOfTheBudgetAndTheLedgerOnlyGrants()
		{
			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("MilitaryAllocation.Divide(army, protectionNeed,"), "N2: one split of the army value");
			Assert.That(dir, Does.Contain("pressureLedger.SetTotal(split.Pressure);"));
			Assert.That(dir, Does.Contain("var started = play.TryStart(view, granted, pressureContext);").And.Contain("if (!started)\n\t\t\t\t{\n\t\t\t\t\tpressureLedger.Release(play.Id);"), "a refused start gives the grant back");
			Assert.That(dir, Does.Contain("var phase = play.Phase;\n\t\t\t\tif (PressureDirectorRules.ReleasesGrant(phase) && pressureLedger.GrantOf(play.Id) > 0)"), "Done returns the grant");
			Assert.That(dir, Does.Contain("PressureAirThreat()"), "R2");
		}

		[Test]
		public void ClaimsMovesAndReleasesGoThroughTheExistingLeaseMembershipAndOrderAuthority()
		{
			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("BotUnitLeases.IsClaimedByOther(leases, a, SquadManagerBotModuleCA.LeaseOwner)"), "N3: a unit another module leases is never claimed");
			Assert.That(dir, Does.Contain("squad = m.RegisterNewSquad(m.pressureBot, SquadCAType.Guerrilla, null, false);"), "the squad book, not a second owner list");
			Assert.That(dir, Does.Contain("squad.Units.Add(u);\n\t\t\t\t\tm.unitsHangingAroundTheBase.Remove(u);"), "a claimed unit leaves the idle pool");
			Assert.That(dir, Does.Contain("BotMissionLease.EndOwned(leases, u.Actor, SquadManagerBotModuleCA.LeaseOwner, BotLeasePurpose.Squad)"), "release ends the lease as DismissSquad does");
			Assert.That(dir, Does.Contain("m.DismissSquad(squad);"), "an emptied squad goes through the ordinary dismissal");
			Assert.That(Count(dir, ".QueueOrder("), Is.EqualTo(2), "Move and the Stop of Release: the existing order path only");
			Assert.That(dir, Does.Contain("m.RaidObservedEconomy()"), "R3: sightings come from the observed-economy seam");
			Assert.That(dir, Does.Contain("m.RaidSharedTargetResolve(actorId, out var visible) != RaidSharedTargetStatus.Visible"), "a target resolves only while visible");
			Assert.That(dir, Does.Not.Contain("GetActorById"));
			Assert.That(dir, Does.Not.Contain("HomeLocation"));
			Assert.That(RepoFile(Bots + "Squads/States/PressureHoldState.cs"), Does.Not.Contain("QueueOrder"), "the hold state issues nothing");
		}
	}
}
