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
	/// <summary>TEAM-SEATS-01 part 2 (Cameo mod): the team sites of the Cameo bot modules ask BotTeam.SameTeam; the sites whose argument is the bot itself keep IsAlliedWith.</summary>
	[TestFixture]
	public class TeamSeats01CameoTest
	{
		const string Bots = "OpenRA.Mods.Cameo/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheCameoTeamSitesAskTheHelper()
		{
			foreach (var file in new[]
			{
				"TeamBrain.cs", "ArmyStagingBotModule.cs", "ExpansionPlannerBotModule.McvSafe.cs", "BotSituation.cs", "DefenseCoveragePlanner.Lanes.cs",
				"RadarContactsBotModule.cs", "CombatAnalysisBotModule.AirSortie.cs", "DeployBotModule.cs", "ExpansionPlannerBotModule.RefDemand.cs"
			})
			{
				var text = RepoFile(Bots + file);
				Assert.That(text, Does.Not.Contain("IsAlliedWith("), file);
				Assert.That(text, Does.Contain("BotTeam.SameTeam("), file);
			}

			Assert.That(RepoFile(Bots + "TeamBrain.cs"), Does.Contain("p == player || (!p.NonCombatant && OpenRA.Mods.CA.Traits.BotTeam.SameTeam(player, p))"), "the team key: no defeated enemy");
			Assert.That(RepoFile(Bots + "RadarContactsBotModule.cs"), Does.Contain("if (p != player && !BotTeam.SameTeam(player, p))\n\t\t\t\t\tcontinue;"), "a defeated enemy's GPS watcher gives nothing");
		}
	}
}
