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
	// Orchestrator 12-13 (per-candidate scans): BuildLimitCountFor and CanBuildMoreOfAircraft run once per candidate; their world
	// walks are read once per world tick instead. Source pins only: the admit/reject equivalence on a fixture is not compiled here.
	[TestFixture]
	public sealed class PerfUbScanTickTest
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		[Test]
		public void BuildLimitCountForReadsTheTallyAndWalksNoWorldPerCandidate()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var count = Section(u, "int BuildLimitCountFor(ActorInfo item)", "Dictionary<string, int> BuildLimitTallyNow()");
			Assert.That(count, Does.Not.Contain("world."), "no world walk per candidate");
			Assert.That(count, Does.Contain("BuildLimitTallyNow()"));
		}

		[Test]
		public void TheBuildLimitTallyIsBuiltOncePerWorldTick()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var tally = Section(u, "Dictionary<string, int> BuildLimitTallyNow()", "void ServeUpgradeQueues(IBot bot)");
			Assert.That(tally, Does.Contain("if (buildLimitTallyTick == world.WorldTick)"));
			Assert.That(tally, Does.Contain("foreach (var a in world.ActorsHavingTrait<Buildable>())"));
			Assert.That(tally, Does.Contain("foreach (var pair in AIUtils.SharedQueues(world))"));
			Assert.That(tally, Does.Contain("world.ActorsWithTrait<IBuildLimitReservations>()"));
		}

		[Test]
		public void CanBuildMoreOfAircraftReadsTheTickCachesNotTheWorld()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("var alliedAircraft = AlliedAircraftNow();"));
			Assert.That(u, Does.Contain("var queued = CountQueued ? QueuedAircraftNow(!Info.MaintainAirSuperiority || !isAirToAir) : null;"));
			Assert.That(u, Does.Contain("var numEnemyAirThreatUnits = EnemyAirThreatCountNow();"));
			Assert.That(u, Does.Not.Contain("var alliedAircraft = AIUtils.GetActorsWithTrait<Aircraft>(player.World)"));
		}

		[Test]
		public void TheAircraftCachesRollOncePerWorldTick()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var roll = Section(u, "void AircraftScanTickRoll()", "List<Actor> AlliedAircraftNow()");
			Assert.That(roll, Does.Contain("if (aircraftScanTick == world.WorldTick)"));
			Assert.That(roll, Does.Contain("queuedAircraftNow.Clear();"));
		}

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), "section start: " + from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}
	}
}
