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
	/// <summary>TEAM-WAVE-STALL-01: an open team order is not a stall. The numbers are those of the 6v6 game of 2026-12-23, where the reset pushed the second wave back.</summary>
	[TestFixture]
	public class TeamWaveStall01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";
		const int Stall = 4500;

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		static TeamLeadTeam TeamWithLeader(string leader, int since) => new() { Election = new TeamLeadCA.Election(leader, since) };

		[Test]
		public void AnOpenOrderNeverRestartsTheClockAndTheHeldRowComesOncePerOrder()
		{
			var team = TeamWithLeader("b", 5417);
			var order = team.Issue("b", default, default, 0, 4617);
			order.MakePersistent();
			order.PushTick = 7017;

			var heldAt = -1;
			var heldRows = 0;
			for (var now = 5417; now < 13117; now += 25)
			{
				Assert.That(order.Open(now, 0), Is.True);
				Assert.That(team.StallCheck(order, 0, Stall, now, out _, out var held), Is.False, "no stall at " + now);
				if (held)
				{
					heldRows++;
					heldAt = now;
				}
			}

			Assert.That(heldRows, Is.EqualTo(1));
			Assert.That(heldAt, Is.EqualTo(9917), "where the old check restarted the clock");
			Assert.That(team.LastOrderTick, Is.EqualTo(4617), "the order clock is untouched");

			order.Close("done_max_age");
			Assert.That(order.Open(13117, 0), Is.False);
			Assert.That(team.StallCheck(null, 0, Stall, 13117, out _, out var heldAfter), Is.False, "the end of a long order is not a stall");
			Assert.That(heldAfter, Is.False);
			Assert.That(TeamLeadCA.OrderDue(false, true, 13117, team.LastOrderTick, 1500), Is.True, "the next wave is due as soon as the blob is ready");
		}

		[Test]
		public void ARealStallStillFiresAfterTheFullWindowFromTheEndOfTheOrder()
		{
			var team = TeamWithLeader("b", 0);
			var order = team.Issue("b", default, default, 0, 100);
			Assert.That(team.StallCheck(order, 0, Stall, 6000, out _, out _), Is.False);
			order.Close("max_age");

			Assert.That(team.StallCheck(null, 0, Stall, 6000 + Stall - 1, out _, out _), Is.False);
			Assert.That(team.StallCheck(null, 0, Stall, 6000 + Stall, out var since, out var held), Is.True);
			Assert.That(since, Is.EqualTo(6000));
			Assert.That(held, Is.False);
		}

		[Test]
		public void ATeamWithoutAnyOrderStallsExactlyAsBefore()
		{
			var team = TeamWithLeader("a", 200);
			Assert.That(team.StallCheck(null, 1000, Stall, 1000 + Stall - 1, out _, out _), Is.False, "the first attack tick is the latest start");
			Assert.That(team.StallCheck(null, 1000, Stall, 1000 + Stall, out var since, out _), Is.True);
			Assert.That(since, Is.EqualTo(1000));

			team.LastOrderTick = 1000 + Stall;
			Assert.That(team.StallCheck(null, 1000, Stall, 1001 + Stall, out _, out _), Is.False, "the restart opens a new window");
			Assert.That(new TeamLeadTeam().StallCheck(null, 0, Stall, 99999, out _, out _), Is.False, "no leader, no stall");
		}

		[Test]
		public void ASecondOrderGetsItsOwnHeldRow()
		{
			var team = TeamWithLeader("a", 0);
			var first = team.Issue("a", default, default, 0, 0);
			team.StallCheck(first, 0, Stall, Stall, out _, out var held);
			Assert.That(held, Is.True);
			first.Close("max_age");

			var second = team.Issue("a", default, default, 0, 6000);
			team.StallCheck(second, 0, Stall, 6000 + Stall - 1, out _, out held);
			Assert.That(held, Is.False);
			team.StallCheck(second, 0, Stall, 6000 + Stall, out _, out held);
			Assert.That(held, Is.True);
		}

		[Test]
		public void TheTeamCheckAsksForTheOpenOrderBeforeItRestartsTheClockAndLogsBothOutcomes()
		{
			var lead = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var check = lead.IndexOf("team.StallCheck(openOrder, initialAttackDelay, Info.TeamLeadStallTicks, now,", StringComparison.Ordinal);
			var guard = lead.IndexOf("if (stalled)", StringComparison.Ordinal);
			var reset = lead.IndexOf("team.LastOrderTick = now;", StringComparison.Ordinal);
			Assert.That(check, Is.GreaterThan(0));
			Assert.That(guard, Is.GreaterThan(check));
			Assert.That(reset, Is.GreaterThan(guard), "the clock restarts only behind the check");
			Assert.That(lead.IndexOf("team.LastOrderTick = now;", reset + 1, StringComparison.Ordinal), Is.EqualTo(-1), "one restart");
			Assert.That(lead, Does.Contain("\"reset=0 open=1 why=order_open seq=\""));
			Assert.That(lead, Does.Contain("\"reset=1 open=0 why=no_order since=\""));
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.TeamDecisionLog.cs"), Does.Contain("or \"team_stall\""), "the row reaches the decision log");
		}
	}
}
