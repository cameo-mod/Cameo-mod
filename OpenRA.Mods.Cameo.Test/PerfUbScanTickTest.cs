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
	// Orchestrator 12-13 (per-candidate scans): BuildLimitCountFor and CanBuildMoreOfAircraft run once per candidate. Their world walks
	// are read once per world tick through BuildLimitTallyCA and TickCacheCA. The admit/reject equivalence is in ScanTickEquivalenceTest.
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
			Assert.That(count, Does.Contain("BuildLimitTallyCA.CountFor(tally, item.Name, reserved)"));
		}

		[Test]
		public void TheBuildLimitTallyIsBuiltOncePerWorldTick()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var tally = Section(u, "Dictionary<string, int> BuildLimitTallyNow()", "void ServeUpgradeQueues(IBot bot)");
			Assert.That(tally, Does.Contain("if (buildLimitTallyTick == world.WorldTick)"));
			Assert.That(tally, Does.Contain("foreach (var a in world.ActorsHavingTrait<Buildable>())"));
			Assert.That(tally, Does.Contain("BuildLimitTallyCA.CountOwned(buildLimitTally, a.Info.Name);"));
			Assert.That(tally, Does.Contain("foreach (var pair in AIUtils.SharedQueues(world))"));
			Assert.That(tally, Does.Contain("BuildLimitTallyCA.CountOwned(buildLimitTally, queued.Item);"));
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
		public void TheAircraftReadsGoThroughTheTickCaches()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("readonly TickCacheCA<List<Actor>> alliedAircraftCache = new();"));
			var allied = Section(u, "List<Actor> AlliedAircraftNow()", "List<string> QueuedAircraftNow(bool ownOnly)");
			Assert.That(allied, Does.Contain("alliedAircraftCache.Get(world.WorldTick"));
			var queued = Section(u, "List<string> QueuedAircraftNow(bool ownOnly)", "int EnemyAirThreatCountNow()");
			Assert.That(queued, Does.Contain("(ownOnly ? queuedOwnAircraftCache : queuedAllAircraftCache).Get(world.WorldTick"));
			Assert.That(u, Does.Contain("int EnemyAirThreatCountNow() => enemyAirThreatCache.Get(world.WorldTick, EnemyAirThreatCount);"));
			Assert.That(u, Does.Not.Contain("AircraftScanTickRoll"), "the hand-rolled tick fields are gone");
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
