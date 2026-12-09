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
	/// <summary>
	/// PRESSURE-C4 P3 (PRESSURE_C4_DESIGN_02): the pressure director, the tank sneak, the infantry rush and the raider pick write decision rows so a game shows why a play
	/// did or did not start. Source pins: the topics exist, every row is gated on DecisionLogOn, and the log file changes no game state.
	/// </summary>
	[TestFixture]
	public class PressureLogTest
	{
		const string Dir = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheLogFileDefinesEveryTopic()
		{
			var log = RepoFile(Dir + "SquadManagerBotModuleCA.PressureLog.cs");
			foreach (var topic in new[] { "\"pd_scan\"", "\"pd_play\"", "\"ts\"", "\"ir\"", "\"raid_pick\"" })
				Assert.That(log, Does.Contain(topic), topic);
		}

		[Test]
		public void TheLineIsGatedOnTheDecisionLog()
		{
			var log = RepoFile(Dir + "SquadManagerBotModuleCA.PressureLog.cs");
			Assert.That(log, Does.Contain("DecisionLogOn"));
		}

		[Test]
		public void TheLogFileChangesNoGameState()
		{
			var log = RepoFile(Dir + "SquadManagerBotModuleCA.PressureLog.cs");
			foreach (var forbidden in new[] { "Random", "QueueOrder", "IssueOrder", "ResolveOrder", "RequestUnitProduction", "pressureLedger.Grant", "pressureLedger.Release" })
				Assert.That(log, Does.Not.Contain(forbidden), forbidden);
		}

		[Test]
		public void EveryCallSiteIsGuarded()
		{
			var sites = new[]
			{
				(Dir + "SquadManagerBotModuleCA.PressureDirector.cs", "PressureScanRow("),
				(Dir + "SquadManagerBotModuleCA.PressureDirector.cs", "PressurePlayRow(play, \"no_budget\""),
				(Dir + "SquadManagerBotModuleCA.PressureDirector.cs", "PressurePlayRow(play, \"start_attempt\""),
				(Dir + "SquadManagerBotModuleCA.PressureDirector.cs", "PressurePlayRow(play, \"ticking\""),
				(Dir + "SquadManagerBotModuleCA.PressureDirector.cs", "PressurePlayRow(play, \"idle\""),
				(Dir + "SquadManagerBotModuleCA.PressureDirector.cs", "PressurePlayRow(play, \"try_start_refused\""),
				(Dir + "SquadManagerBotModuleCA.TankSneak.cs", "TankSneakRow(\"form\""),
				(Dir + "SquadManagerBotModuleCA.TankSneak.cs", "TankSneakRow(\"travel\""),
				(Dir + "SquadManagerBotModuleCA.TankSneak.cs", "TankSneakRow(\"hunt\""),
				(Dir + "SquadManagerBotModuleCA.TankSneak.cs", "TankSneakRow(\"end\""),
				(Dir + "SquadManagerBotModuleCA.InfantryRush.cs", "InfantryRushRow(\"squad_formed\""),
				(Dir + "SquadManagerBotModuleCA.InfantryRush.cs", "InfantryRushRow(\"launched\""),
				(Dir + "SquadManagerBotModuleCA.RaidPackage.cs", "RaiderPickRow("),
			};

			foreach (var (file, call) in sites)
			{
				var src = RepoFile(file);
				var at = src.IndexOf(call, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(0), call);
				var before = src.Substring(Math.Max(0, at - 80), Math.Min(80, at));
				Assert.That(before, Does.Contain("DecisionLogOn"), call + " is not guarded");
			}
		}

		[Test]
		public void TheAdmittedPackageIsLoggedToo()
		{
			var src = RepoFile(Dir + "SquadManagerBotModuleCA.RaidPackage.cs");
			Assert.That(src, Does.Contain("allowed ? \"admit_package\" : \"cap_value_package\""));
		}
	}
}
