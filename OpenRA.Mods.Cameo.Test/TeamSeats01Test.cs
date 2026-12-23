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

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// TEAM-SEATS-01 part 1 (CA): a bot's team is what the alliance masks say. The engine's IsAlliedWith answers Ally for every defeated player, so a defeated
	/// enemy read as a team member (6v6 of 2026-12-22: both teams shared one team board after the first defeat).
	/// </summary>
	[TestFixture]
	public class TeamSeats01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheTeamIsTheMaskAndTheWinStateIsNoInput()
		{
			// The win state is not a parameter: a defeated player answers exactly as it did alive.
			Assert.That(BotTeam.Same(false, false, false), Is.False, "an enemy, alive or defeated: not the same team");
			Assert.That(BotTeam.Same(false, false, true), Is.True, "an ally, alive or defeated: the same team");
			Assert.That(BotTeam.Same(true, false, false), Is.True, "me");
			Assert.That(BotTeam.Same(false, true, true), Is.False, "a non-combatant is on no team");
			Assert.That(BotTeam.Same(false, true, false), Is.False);

			var helper = RepoFile(Bots + "BotModuleLogic/BotTeam.cs");
			Assert.That(helper, Does.Contain("Same(me == other, other.NonCombatant, me.AlliedPlayersMask.Overlaps(other.PlayerMask))"));
			Assert.That(helper, Does.Not.Contain("WinState").And.Not.Contain(".Spectating").And.Not.Contain("RelationshipWith"));
		}

		[Test]
		public void TheCaTeamSitesAskTheHelper()
		{
			foreach (var file in new[]
			{
				"SquadManagerBotModuleCA.TeamLead.cs", "SquadManagerBotModuleCA.TeamPushSync.cs", "SquadManagerBotModuleCA.AllInAhead.cs", "SquadManagerBotModuleCA.InfantryRush.cs",
				"SquadManagerBotModuleCA.RetreatRally.cs", "SquadManagerBotModuleCA.Aggression.cs", "IBotTeamMember.cs", "RepairDispatchCA.cs", "SquadManagerBotModuleCA.Pressure03.cs",
				"BotModuleLogic/BaseBuilderQueueManagerCA.ExpYardP1.cs"
			})
			{
				var text = RepoFile(Bots + file);
				Assert.That(text, Does.Not.Contain("IsAlliedWith("), file);
				Assert.That(text, Does.Contain("BotTeam.SameTeam("), file);
			}

			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs"),
				Does.Contain("if (!p.IsBot || p.NonCombatant || (p != Player && !BotTeam.SameTeam(Player, p)) || !TeamLeadSeatCapable(p))"), "the seat list: no defeated enemy");
		}
	}
}
