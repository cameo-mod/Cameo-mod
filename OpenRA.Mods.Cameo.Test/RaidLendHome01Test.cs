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
	// IDLE-ARMY-AFTER-RELEASE-01: a forming raid lends its units to the home defence.
	[TestFixture]
	public class RaidLendHome01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}

		[Test]
		public void ANeedAtHomeStartsTheLending()
		{
			Assert.That(RaidLendHomeCA.Lent(false, 1, true), Is.True);
			Assert.That(RaidLendHomeCA.Lent(false, 0, true), Is.False, "a threat the home defence can meet alone keeps the raid together");
			Assert.That(RaidLendHomeCA.Lent(false, 0, false), Is.False);
		}

		[Test]
		public void TheRaidDoesNotTakeTheUnitsBackWhileTheThreatIsThere()
		{
			// The lent units raise the home defence, so the need falls to 0 in the next scan.
			var lent = RaidLendHomeCA.Lent(false, 3000, true);
			foreach (var need in new long[] { 0, 0, 500, 0 })
			{
				lent = RaidLendHomeCA.Lent(lent, need, true);
				Assert.That(lent, Is.True, "need " + need);
			}

			Assert.That(RaidLendHomeCA.Lent(lent, 0, false), Is.False, "the threat is gone: the raid forms again");
		}

		[Test]
		public void AFormingRaidLendsBeforeItClaimsOrOrdersAnything()
		{
			var tick = Section(RepoFile(Bots + "SquadManagerBotModuleCA.SneakRaids.cs"), "void RaidTick(", "var leader = Leader();");
			var lend = tick.IndexOf("if (LendToHome(now, ctx))\n\t\t\t\t\t\treturn;", StringComparison.Ordinal);
			Assert.That(lend, Is.GreaterThan(tick.IndexOf("if (stage == TankSneak.Stage.Forming)", StringComparison.Ordinal)), "a raid on its way is never called back");
			Assert.That(lend, Is.LessThan(tick.IndexOf("ctx.Claim(", StringComparison.Ordinal)));
			Assert.That(lend, Is.LessThan(tick.IndexOf("requester.RequestUnitProduction(", StringComparison.Ordinal)));
		}

		[Test]
		public void NoRaidStartsWhileTheHomeIsShortAndNoTimerMoves()
		{
			var want = Section(RepoFile(Bots + "SquadManagerBotModuleCA.SneakRaids.cs"), "int WantRaid(", "bool UnderCap(");
			var wait = want.IndexOf("if (m.RaidWaitsForHome)\n\t\t\t\t\treturn 0;", StringComparison.Ordinal);
			Assert.That(wait, Is.GreaterThan(0));
			Assert.That(wait, Is.LessThan(want.IndexOf("nextBusyProbe = ", StringComparison.Ordinal)));
			Assert.That(wait, Is.LessThan(want.IndexOf("nextRaid = ", StringComparison.Ordinal)));
		}

		[Test]
		public void AnEndWhileLentIsNoLossAndTheNextRaidStartsClean()
		{
			var lend = RepoFile(Bots + "SquadManagerBotModuleCA.RaidLendHome01.cs");
			Assert.That(lend, Does.Contain("End(now, ctx, \"lent_home\");"));
			Assert.That(lend, Does.Not.Contain("aborted"), "the wait for the next raid is not doubled");
			Assert.That(Section(RepoFile(Bots + "SquadManagerBotModuleCA.SneakRaids.cs"), "void ResetRaid()", "void Report("), Does.Contain("lent = false;"));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndOnInTheSixGenericManagersOnly()
		{
			Assert.That(new SquadManagerBotModuleCAInfo().RaidLendHome, Is.False);
			var ai = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(ai.Split("\n\t\tRaidLendHome: true\n").Length - 1, Is.EqualTo(6));
			var classic = ai[ai.IndexOf("\n\tSquadManagerBotModuleCA@classic:", StringComparison.Ordinal)..];
			Assert.That(classic, Does.Not.Contain("RaidLendHome"));
		}
	}
}
