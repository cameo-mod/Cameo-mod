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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// ALLIN-DEFEAT-TRIGGER-01: a defeated enemy is counted. The all-in scan asked the engine's relation, which answers Ally for a defeated player, so the Defeat
	/// trigger of ALLIN-TRIGGER-01 could never fire.
	/// </summary>
	[TestFixture]
	public class AllInDefeatTrigger01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void ADefeatedEnemyIsCounted()
		{
			// The win state is no input of the rule: a fallen enemy answers as it did alive.
			Assert.That(BotTeam.Opposes(false, true), Is.True, "an enemy combatant, alive or defeated");
			Assert.That(BotTeam.Opposes(false, false), Is.False, "not an enemy by the masks");
			Assert.That(BotTeam.Opposes(true, true), Is.False, "a non-combatant is no enemy seat");

			// The scan counts it under that rule, then reads the scoreboard.
			var scan = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.AllInAhead.cs");
			Assert.That(scan, Does.Contain("else if (BotTeam.IsEnemyTeam(Player, p))\n\t\t\t\t{\n\t\t\t\t\tif (p.WinState == WinState.Lost)\n\t\t\t\t\t\tv.Defeated++;"));
			Assert.That(scan, Does.Not.Contain("PlayerRelationship.Enemy"));

			// First enemy of a 6v6 falls: six team seats against five, once.
			Assert.That(AllInAhead.Defeat(1, 0, 6, 5, 0, 0, 120), Is.True);
			Assert.That(AllInAhead.Defeat(1, 1, 6, 5, 0, 0, 120), Is.False, "a defeat is answered once");
		}
	}
}
