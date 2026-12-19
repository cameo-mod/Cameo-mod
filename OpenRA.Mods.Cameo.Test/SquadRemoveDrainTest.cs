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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// M2-e S3b-1 (restraint row squad_remove_drain): a unit that leaves its last squad on a drain keep keeps its squad lease (the door does not
	// release it; the lease expires on its own inside the window). Pure door tests plus the source pins of the callers and of the held check.
	[TestFixture]
	public sealed class SquadRemoveDrainTest
	{
		sealed class Rig
		{
			public readonly HashSet<string> Claimed = new();
			public readonly List<string> Released = new();
			public readonly SquadLeaseDoor<string> Door;

			public Rig(Func<string, bool> drainKeep)
			{
				Door = new SquadLeaseDoor<string>(Claimed, _ => true, k => Released.Add(k), null, null, drainKeep);
			}
		}

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void DrainKeepLeavesTheLeaseToExpire()
		{
			var rig = new Rig(k => k == "a");
			rig.Door.Entered("a");
			Assert.That(rig.Claimed.Contains("a"), Is.True);

			rig.Door.Left("a");

			Assert.That(rig.Released.Count, Is.EqualTo(0), "a drain keep is not released here");
			Assert.That(rig.Door.Releases, Is.EqualTo(0));
			Assert.That(rig.Door.DrainKept, Is.EqualTo(1));
			Assert.That(rig.Claimed.Contains("a"), Is.False, "the door no longer counts the unit as claimed");
		}

		[Test]
		public void NoDrainKeepReleasesAsBefore()
		{
			var rig = new Rig(_ => false);
			rig.Door.Entered("a");

			rig.Door.Left("a");

			Assert.That(rig.Released, Is.EqualTo(new[] { "a" }));
			Assert.That(rig.Door.Releases, Is.EqualTo(1));
			Assert.That(rig.Door.DrainKept, Is.EqualTo(0));
		}

		[Test]
		public void NullDrainKeepIsTheOldDoor()
		{
			var door = new SquadLeaseDoor<string>(new HashSet<string>(), _ => true, k => { }, null, null, null);
			door.Entered("a");
			door.Left("a");

			Assert.That(door.Releases, Is.EqualTo(1));
			Assert.That(door.DrainKept, Is.EqualTo(0));
		}

		[Test]
		public void KeepNeedsAHeldSquadLeaseAndOtherwiseIsAPlainRemoval()
		{
			// M1 (Fable, aad4ed0e): Renew falls back to TryClaim, so a unit with no squad lease (or an Idle lease) must not reach it on a keep.
			// Without a squad lease this manager holds, the function does the plain removal and returns false: no lease is created.
			var manager = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.RemoveFromSquad.cs");
			var start = manager.IndexOf("internal bool RemoveFromSquad(", StringComparison.Ordinal);
			var end = manager.IndexOf("drainingUnits.Add(actor);", start, StringComparison.Ordinal);

			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			Assert.That(end, Is.GreaterThan(start));

			var body = manager.Substring(start, end - start);
			var held = body.IndexOf("!claimedBySquads.Contains(actor)", StringComparison.Ordinal);
			var renew = body.IndexOf("BotMissionLease.Renew(", StringComparison.Ordinal);

			Assert.That(held, Is.GreaterThan(0), "the keep checks the squad lease this manager holds first");
			Assert.That(renew, Is.GreaterThan(held), "Renew is reached only for a held squad lease");
			Assert.That(body, Does.Contain("squad.Units.Remove(unit);\n\t\t\t\treturn false;"), "the plain removal returns false");
		}

		[Test]
		public void TheCallersGoThroughTheOneRemoveFunction()
		{
			var manager = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(manager, Does.Contain("RemoveFromSquad(squad, u, keepLease: false);"), "the heartbeat hand-off");
			Assert.That(manager, Does.Contain("SquadDoorRemovesRefused, SquadDrainKeeps);"), "the door asks the drain question");

			var aggTeam = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.AggTeam.cs");
			Assert.That(aggTeam, Does.Contain("var kept = RemoveFromSquad(s, u, keepLease: true);"));
			Assert.That(aggTeam, Does.Contain("if (!kept)"), "the explicit release is skipped when the lease was kept");

			var pressure = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(pressure, Does.Contain("var kept = m.RemoveFromSquad(squad, u, keepLease: true);"));
			Assert.That(pressure, Does.Contain("if (!kept)"));

			var guard = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.GuardLend.cs");
			Assert.That(guard, Does.Contain("RemoveFromSquad(guard, u, keepLease: true);"));
		}

		[Test]
		public void TheRowIsOffByDefaultArmedInSixAndNamedInTheSwitchFile()
		{
			var info = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.RemoveFromSquad.cs");
			Assert.That(info, Does.Contain("public readonly bool SquadRemoveDrain = false;"));
			Assert.That(RepoFile("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/AblationIds.SquadRemoveDrain.cs"), Does.Contain("\"squad_remove_drain\""));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(yaml.Split("\t\tSquadRemoveDrain: true").Length - 1, Is.EqualTo(6));

			var switches = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("  squad_remove_drain: restraint"));
		}
	}
}
