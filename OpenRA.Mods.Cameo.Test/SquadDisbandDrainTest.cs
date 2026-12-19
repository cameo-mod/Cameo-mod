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

namespace OpenRA.Mods.Cameo.Test
{
	// M2-e S3b-2 (restraint row squad_remove_drain, disband route): DismissSquad keeps a held unit's squad lease through the drain window, the same
	// way the S3b-1 removals do, and DisbandRemove ends that lease when the keep does not take. Source pins only; the runtime proof needs a real run.
	[TestFixture]
	public sealed class SquadDisbandDrainTest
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
		public void DismissSquadLeavesAHeldUnitsLeaseToTheDrainWindow()
		{
			var manager = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(manager, Does.Contain("var drainHeld = leases != null && squadLeaseDoor != null && SquadRemoveDrainOn();"));
			Assert.That(manager, Does.Contain("if (drainHeld && u.Actor != null && claimedBySquads.Contains(u.Actor))\n\t\t\t\t\t\tcontinue;"),
				"the first loop skips a held unit, so its lease is not ended here");
			Assert.That(manager, Does.Contain("if (drainHeld)\n\t\t\t\tforeach (var u in squad.Units.ToArray())\n\t\t\t\t\tDisbandRemove(squad, u);\n\t\t\telse\n\t\t\t\tsquad.Units.Clear();"),
				"the disband removes through DisbandRemove with the row on; off, the Clear as before");
			Assert.That(manager, Does.Contain("if (u.Actor != null && (claimedBySquads.Remove(u.Actor) | BotMissionLease.ReleasesUnlisted(leases)))"),
				"the S1 release line is kept for the units that are not held");
		}

		[Test]
		public void DisbandRemoveEndsTheLeaseOnlyWhenTheKeepDoesNotTake()
		{
			var partial = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.RemoveFromSquad.cs");
			Assert.That(partial, Does.Contain("void DisbandRemove(SquadCA squad, UnitWposWrapper unit)"));
			Assert.That(partial, Does.Contain("var kept = RemoveFromSquad(squad, unit, keepLease: true);"));
			Assert.That(partial, Does.Contain("if (unit.Actor != null && claimedBySquads.Remove(unit.Actor) && !kept && leases != null)\n\t\t\t\tBotMissionLease.EndOwned(leases, unit.Actor, LeaseOwner, BotLeasePurpose.Squad);"),
				"a held unit whose keep did not take is released; a kept one is not");
		}
	}
}
