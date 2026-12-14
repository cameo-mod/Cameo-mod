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
			Assert.That(u, Does.Contain("foreach (var a in AlliedAircraftNow(live))"));
			Assert.That(u, Does.Contain("foreach (var n in QueuedAircraftNow(true, live))"));
			Assert.That(u, Does.Contain("var numEnemyAirThreatUnits = EnemyAirThreatCountNow(live);"));
			Assert.That(u, Does.Not.Contain("var alliedAircraft = AIUtils.GetActorsWithTrait<Aircraft>(player.World)"));
		}

		[Test]
		public void TheAircraftReadsGoThroughTheTickCaches()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("readonly TickCacheCA<List<Actor>> alliedAircraftCache = new();"));
			var allied = Section(u, "List<Actor> AlliedAircraftNow(bool live)", "List<string> QueuedAircraftNow(bool ownOnly, bool live)");
			Assert.That(allied, Does.Contain("live ? WalkAlliedAircraft() : alliedAircraftCache.Get(world.WorldTick, walkAlliedAircraftFn ??= new Func<List<Actor>>(WalkAlliedAircraft));"));
			var queued = Section(u, "List<string> QueuedAircraftNow(bool ownOnly, bool live)", "int EnemyAirThreatCountNow(bool live)");
			Assert.That(queued, Does.Contain("live ? QueuedAircraft(ownOnly) :"));
			Assert.That(queued, Does.Contain("queuedOwnAircraftCache.Get(world.WorldTick, queuedOwnAircraftFn ??= new Func<List<string>>(() => QueuedAircraft(true)))"));
			Assert.That(queued, Does.Contain("queuedAllAircraftCache.Get(world.WorldTick, queuedAllAircraftFn ??= new Func<List<string>>(() => QueuedAircraft(false)))"));
			Assert.That(u, Does.Contain("int EnemyAirThreatCountNow(bool live) => live ? EnemyAirThreatCount() : enemyAirThreatCache.Get(world.WorldTick, enemyAirThreatFn ??= new Func<int>(EnemyAirThreatCount));"));
			Assert.That(u, Does.Not.Contain("AircraftScanTickRoll"), "the hand-rolled tick fields are gone");
		}

		// B1 (Orchestrator 12-13): the caches are dropped at the start of UB's own tick, so a read made earlier in the world tick cannot stand in.
		[Test]
		public void UbsOwnTickDropsTheAircraftCachesBeforeItsPass()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var tick = Section(u, "void IBotTick.BotTick(IBot bot)", "void BotTickVisit(IBot bot)");
			Assert.That(tick, Does.Contain("ResetAircraftTickCaches();"));
			Assert.That(tick.IndexOf("ResetAircraftTickCaches();", StringComparison.Ordinal),
				Is.LessThan(tick.IndexOf("UbVisitBegin();", StringComparison.Ordinal)), "the reset comes before the visit");
			var reset = Section(u, "void ResetAircraftTickCaches()", "List<Actor> WalkAlliedAircraft()");
			foreach (var cache in new[] { "alliedAircraftCache", "queuedOwnAircraftCache", "queuedAllAircraftCache", "enemyAirThreatCache", "fleetTallyCache" })
				Assert.That(reset, Does.Contain(cache + ".Reset();"), cache);
		}

		// B1: the outside entry (SquadManager, AirStatesCA) reads live; only UB's own calls (live: false) use the tick caches.
		[Test]
		public void TheOutsideAircraftEntryReadsLiveNotThroughTheTickCaches()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var entry = Section(u, "bool IBotAircraftBuilder.CanBuildMoreOfAircraft(ActorInfo actorInfo)", "bool CanBuildMoreOfAircraft(ActorInfo actorInfo) =>");
			Assert.That(entry, Does.Contain("return CanBuildMoreOfAircraft(actorInfo, 0, live: true);"));
			Assert.That(entry, Does.Not.Contain("Cache"));
			Assert.That(u, Does.Contain("bool CanBuildMoreOfAircraft(ActorInfo actorInfo, int pendingDelta, bool live = false)"));
		}

		[Test]
		public void CanBuildMoreOfAircraftCountsWithPlainLoopsAndTypeFacts()
		{
			// UB-PICK-FU-01 (b, c) with PERF-HOT-01: the candidate body reads one fleet tally; the loops and the Buildable fact live in FleetTally.
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var body = Section(u, "bool CanBuildMoreOfAircraft(ActorInfo actorInfo, int pendingDelta, bool live = false)", "// Names of aircraft sitting in production queues");
			Assert.That(body, Does.Not.Contain(".Where("), "no per-candidate LINQ");
			Assert.That(body, Does.Not.Contain(".ToList()"));
			Assert.That(body, Does.Not.Contain(".Count("), "the counts are loops");
			Assert.That(body, Does.Not.Contain("foreach"), "the candidate body walks no list; the tally does");
			Assert.That(body, Does.Not.Contain("HasTraitInfo<BuildableInfo>()"), "the Buildable fact comes from the type table");
			Assert.That(body, Does.Contain("var fleet = live ? FleetTally(true) : fleetTallyCache.Get(world.WorldTick, fleetTallyFn ??= new Func<AircraftFleetTally>(() => FleetTally(false)));"));
			Assert.That(body, Does.Contain("FactsOf(actorInfo).IsAircraft"));

			var fleet = Section(u, "AircraftFleetTally FleetTally(bool live)", "List<Actor> WalkAlliedAircraft()");
			Assert.That(fleet, Does.Not.Contain(".Where("), "no LINQ in the tally");
			Assert.That(fleet, Does.Not.Contain(".Count("), "the tally counts are loops");
			Assert.That(fleet, Does.Contain("foreach (var a in AlliedAircraftNow(live))"));
			Assert.That(fleet, Does.Contain("FactsOf(a.Info).IsBuildable"));
			Assert.That(fleet, Does.Contain("foreach (var n in QueuedAircraftNow(true, live))"));
		}

		// PERF-HOT-01 equivalence (source pin): the candidate formulas read the tally fields with the arithmetic the per-candidate walk used.
		[Test]
		public void FleetTallyFeedsTheSameCountsAsThePerCandidateWalk()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var body = Section(u, "bool CanBuildMoreOfAircraft(ActorInfo actorInfo, int pendingDelta, bool live = false)", "// Names of aircraft sitting in production queues");
			// Air superiority, air-to-air candidate: friendly A2A plus all queued A2A (allied queues included).
			Assert.That(body, Does.Contain("currentCount = numFriendlyAirToAirUnits + fleet.QueuedAllAirToAir;"));
			Assert.That(body, Does.Contain("var numFriendlyAirToAirUnits = fleet.FriendlyAirToAir;"));
			// Air superiority, other candidate: own aircraft less own A2A, plus own queued non-A2A.
			Assert.That(body, Does.Contain("currentCount = ownAircraft - numAirToAirUnits;"));
			Assert.That(body, Does.Contain("currentCount += fleet.QueuedOwnTotal - fleet.QueuedOwnAirToAir;"));
			// No air superiority: own aircraft plus own queued.
			Assert.That(body, Does.Contain("currentCount = ownAircraft;"));
			Assert.That(body, Does.Contain("currentCount += fleet.QueuedOwnTotal;"));

			var fleet = Section(u, "AircraftFleetTally FleetTally(bool live)", "List<Actor> WalkAlliedAircraft()");
			// The allied queues are read for the air-to-air pool only under MaintainAirSuperiority, and the A2A own count too (N1).
			Assert.That(fleet, Does.Contain("if (Info.MaintainAirSuperiority)\n"));
			Assert.That(fleet, Does.Contain("foreach (var n in QueuedAircraftNow(false, live))"));
			Assert.That(fleet, Does.Contain("if (Info.MaintainAirSuperiority && Info.AirToAirUnits.Contains(a.Info.Name))"));
			Assert.That(fleet, Does.Contain("if (CountQueued)"));
		}

		[Test]
		public void TheAircraftTypeFactsAreReadOncePerTypeAtLoad()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var created = Section(u, "protected override void Created(Actor self)", "protected override void TraitEnabled(Actor self)");
			Assert.That(created, Does.Contain("foreach (var info in self.World.Map.Rules.Actors.Values)"));
			Assert.That(created, Does.Contain("aircraftTypeFacts[info] = new AircraftTypeFacts("));
			var facts = Section(u, "AircraftTypeFacts FactsOf(ActorInfo info) =>", "int EnemyAirThreatCount()");
			Assert.That(facts, Does.Contain("aircraftTypeFacts.TryGetValue(info, out var facts)"));
		}

		[Test]
		public void TheCachedAircraftReadsKeepTheirDelegatesInFields()
		{
			// UB-PICK-FU-01 (a): the compute delegates are fields, created on first use, not a method group or closure per read.
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			foreach (var field in new[] { "Func<List<Actor>> walkAlliedAircraftFn;", "Func<List<string>> queuedOwnAircraftFn;", "Func<List<string>> queuedAllAircraftFn;", "Func<int> enemyAirThreatFn;" })
				Assert.That(u, Does.Contain(field), field);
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
