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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// RAID-LAUNCH-FIRE-HELD-01: a raid launch sends one grouped move to every member of every quiet raid squad of the seat. A squad that is answering fire is not quiet.
	[TestFixture]
	public sealed class RaidLaunchFireHeld01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Quiet(string run)
		{
			var start = run.IndexOf("bool RaidSquadQuiet(SquadCA s) =>", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			return run[start..run.IndexOf("internal bool RaidHarvLaunched(", start, StringComparison.Ordinal)];
		}

		[Test]
		public void ASquadThatAnswersFireIsNotQuiet()
		{
			var quiet = Quiet(Source(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs"));
			Assert.That(quiet, Does.Contain("\n\t\t\t&& !FireSquadHeld(s, ArmyDuty.Raid);\n"), "the last condition, asked of the squad itself");
		}

		[Test]
		public void ThePickerAndEverySquadThatJoinsAreAskedTheSameQuestion()
		{
			var run = Source(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs");
			Assert.That(run, Does.Contain("|| !RaidSquadQuiet(squad) ||"), "the squad that picks the target");
			Assert.That(run, Does.Contain("if (!RaidSquadQuiet(s) || (!ReferenceEquals(s, picker) && s.IsTargetValid))\n\t\t\t\t\tcontinue;"), "the other squads of the package");
		}

		[Test]
		public void AFireResponseOutranksARaidAndTheHoldEndsWithTheResponse()
		{
			Assert.That(SquadFireRulesCA.RankBlocks(ArmyDuty.Raid, false), Is.True, "a raid may not take a unit that answers fire");

			// The hold has no state of its own: FireSquadHeld reads the live responses, so the squad is quiet again when its response ends or expires.
			var fire = Source(Bots + "SquadManagerBotModuleCA.SquadFire.cs");
			Assert.That(fire, Does.Contain("bool FireUnitsOwn(Actor unit) => fireUnits.TryGetValue(unit, out var response) && World.WorldTick < response.Expiry;"));
			Assert.That(fire, Does.Contain("fireResponses.Count > 0 && squad.Units.Any(u => FireTakeBlocks(u.Actor, claimant, false));"));
			Assert.That(Quiet(Source(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs")), Does.Not.Contain("Tick"), "no timer and no remembered flag in the check");
		}
	}
}
