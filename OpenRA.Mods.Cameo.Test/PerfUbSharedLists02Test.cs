#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is made available under the GNU General Public License
 * version 3 or any later version. See COPYING for details.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-UB-SHARED-LISTS-02: the composition pick and the queued aircraft read the shared queue list, and a DEV parity check never counts as time of the module it checks.
	[TestFixture]
	public sealed class PerfUbSharedLists02Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";
		const string Logic = Bots + "BotModuleLogic/";
		const string Cameo = "mods/Cameo/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void GroupingTheOwnerChainByTypeKeepsTheOrderOfTheFullWalk()
		{
			string[] owners = ["red", "blue", "red", "red", "blue", "red", "red"];
			string[] types = ["Vehicle", "Vehicle", "Infantry", "Vehicle", "Aircraft", "Aircraft", "Infantry"];
			var queues = Enumerable.Range(0, owners.Length).Select(i => (Id: i, Owner: owners[i], Type: types[i])).ToArray();
			var index = new SharedQueueIndex<string, (int Id, string Owner, string Type)>(q => q.Owner, q => q.Type);

			var chain = new List<(int Id, string Owner, string Type)>();
			foreach (var q in index.OfOwner(queues, 1, "red"))
				chain.Add(q);

			var kept = chain.ToLookup(q => q.Type).SelectMany(group => group).Select(q => q.Id);
			var full = queues.Where(q => q.Owner == "red").ToLookup(q => q.Type).SelectMany(group => group).Select(q => q.Id).ToArray();
			Assert.That(full, Is.EqualTo(new[] { 0, 3, 2, 6, 5 }), "by type in the order of first appearance, then by queue");
			Assert.That(kept, Is.EqualTo(full));
		}

		[Test]
		public void BothSitesReadTheSharedListAndOnlyTheChecksWalkTheWorld()
		{
			var builder = Source(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(builder, Does.Contain("var playerQueueTypes = AIUtils.FindEnabledQueues(player).Select(q => q.Info.Type).ToHashSet();"));
			Assert.That(builder, Does.Contain("QueuedAircraftIn(ownOnly, static p => AIUtils.FindEnabledQueues(p).ToLookup(q => q.Info.Type));"));

			// Three checks (queued capturers, composition types, queued aircraft), each inside a DEV block after its every-8th-use gate.
			var walks = builder.Split("OpenRA.Mods.Common.AIUtils.FindQueuesByCategory");
			Assert.That(walks.Length - 1, Is.EqualTo(3));
			for (var i = 0; i < 3; i++)
			{
				var before = string.Concat(walks.Take(i + 1));
				Assert.That(before.LastIndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.GreaterThan(before.LastIndexOf("#endif", StringComparison.Ordinal)));
				Assert.That(before[before.LastIndexOf("Uses++ % 8 != 0", StringComparison.Ordinal)..], Does.Contain("using var check = DevCheckClock.Check();"));
			}
		}

		[Test]
		public void EveryCheckOfBothPatchesStopsTheClockAndTheSharedListIsBuiltBeforeIt()
		{
			Assert.That(Source(Bots + "UnitBuilderBotModuleCA.cs").Split("using var check = DevCheckClock.Check();").Length - 1, Is.EqualTo(3));
			Assert.That(Source(Cameo + "SharedCaptureSites.cs"), Does.Contain("if (uses++ % 8 != 0)\n\t\t\t\treturn;\n\n\t\t\tusing var check = DevCheckClock.Check();"));

			var utils = Source("mods/CA/AIUtils.cs");
			const string Order = "var chain = QueueIndexOf(world).OfType(SharedQueues(world), WorldActorStamp.Of(world), player, category);\n\t\t\tusing var check = DevCheckClock.Check();";
			Assert.That(utils, Does.Contain(Order), "building the shared list is real work and stays in the module's time");
		}

		[Test]
		public void BothEndsOfEveryModuleTimeSpanComeFromTheSameClock()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");
			foreach (var read in new[]
			{
				"var tickStart = OpenRA.Mods.CA.DevCheckClock.Now();",
				"var drainStart = OpenRA.Mods.CA.DevCheckClock.Now();",
				"var tickEnd = OpenRA.Mods.CA.DevCheckClock.Now();",
				"var started = OpenRA.Mods.CA.DevCheckClock.Now();\n\t\t\t\t\t\tt.BotTick(this);\n\t\t\t\t\t\tvar took = OpenRA.Mods.CA.DevCheckClock.Now() - started;"
			})
				Assert.That(bot, Does.Contain(read));

			// The phase helper reads the paused clock, so every module that hands it a start or an end must read the same one.
			foreach (var file in new[]
			{
				Bots + "BotVisitPhasesDev.cs", Logic + "BaseBuilderBotModuleCA.BbPerf01.cs", Logic + "BaseBuilderBotModuleCA.BbSweepSplit.cs",
				Cameo + "EngineerBotModule.PhasesDev.cs", Cameo + "ExpansionPlannerBotModule.SlowCall.cs"
			})
				Assert.That(Source(file), Does.Contain("DevCheckClock.Now()").And.Not.Contain("Stopwatch.GetTimestamp"), file);

			Assert.That(Source(Logic + "BaseBuilderBotModuleCA.BbSpikeProbe.cs"), Does.Contain("managerEnd = DevCheckClock.Now();"));
			Assert.That(Source(Cameo + "EngineerBotModule.cs"), Does.Contain("engPhaseStart = OpenRA.Mods.CA.DevCheckClock.Now();"));
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void TheClockStandsStillDuringACheckAndRunsOnAfterIt()
		{
			var raw = 100L;
			var clock = new PausedClock(() => raw);
			var start = clock.Now();
			raw = 130;
			clock.Pause();
			raw = 1130;
			Assert.That(clock.Now() - start, Is.EqualTo(30), "a read inside a check");
			clock.Resume();
			Assert.That(clock.Now() - start, Is.EqualTo(30), "the check took 1000 and counts as nothing");
			raw = 1150;
			Assert.That(clock.Now() - start, Is.EqualTo(50));

			clock.Pause();
			raw = 1160;
			clock.Pause();
			raw = 1170;
			clock.Resume();
			raw = 1180;
			clock.Resume();
			raw = 1181;
			Assert.That(clock.Now() - start, Is.EqualTo(51), "a check inside a check is left out once");
		}
#endif
	}
}
