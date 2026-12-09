#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// F4 OPENING-01 (design v2, Leader accepted 5c5ba5c0): the first_combat_unit row of the opening topic. Source pins only: the row is log-only,
	// one row per game, sampled every SampleTicks, and written only while the decision log is on. Pins: the gate comes before any state write and
	// before the commit, the row is written once, there is no RNG, and the module calls it from BotTickVisit.
	[TestFixture]
	public sealed class BaseBuilderOpeningFirstCombatTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Log() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderOpeningFirstCombatLog.cs");

		static string Module() => Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");

		[Test]
		public void TheRowIsTheOpeningTopicWithTheFirstCombatReason()
		{
			var log = Log();
			Assert.That(log, Does.Contain("public const string Topic = \"opening\";"), "the opening topic");
			Assert.That(log, Does.Contain("public const string Reason = \"first_combat_unit\";"), "the reason");
			Assert.That(log, Does.Contain("public const int SampleTicks = 25;"), "the sample interval");
			Assert.That(log, Does.Contain(".Str(\"topic\", Topic)"));
			Assert.That(log, Does.Contain(".Str(\"reason\", Reason)"));
		}

		[Test]
		public void TheGateComesBeforeEveryStateWriteAndTheCommit()
		{
			var log = Log();
			var gate = log.IndexOf("if (logged || hub?.Decisions.Enabled != true)", StringComparison.Ordinal);
			var sample = log.IndexOf("lastSample = tick;", StringComparison.Ordinal);
			var commit = log.IndexOf("hub.Decisions.Commit(", StringComparison.Ordinal);
			var once = log.IndexOf("logged = true;", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThanOrEqualTo(0), "the decision switch gates the method");
			Assert.That(gate, Is.LessThan(sample), "no sample state is written with the log off");
			Assert.That(sample, Is.LessThan(commit), "the sample is recorded before the row");
			Assert.That(once, Is.LessThan(commit), "the one-time flag is set before the row");
		}

		[Test]
		public void TheRowIsWrittenOnceAndOnlyForAnArmedMobileUnitOfTheOwnPlayer()
		{
			var log = Log();
			Assert.That(log, Does.Contain("if (first == null)\n\t\t\t\treturn;"), "no unit yet: no row, no flag");
			Assert.That(log, Does.Contain("a.Owner == player && !a.IsDead && a.IsInWorld"), "own actors only");
			Assert.That(log, Does.Contain("a.Info.HasTraitInfo<MobileInfo>() && !a.Info.HasTraitInfo<BuildingInfo>() && !a.Info.HasTraitInfo<HarvesterInfo>()"),
				"a moving unit that is not a building or a harvester");
		}

		[Test]
		public void TheRowHasNoRandomnessAndNoOrder()
		{
			var log = Log();
			Assert.That(log, Does.Not.Contain("Random"), "no RNG");
			Assert.That(log, Does.Not.Contain("QueueOrder"), "no order");
			Assert.That(log, Does.Not.Contain("ProductionQueue"), "no production change");
		}

		[Test]
		public void TheDecisionHubIsLookedUpOnceAndKept()
		{
			var log = Log();
			Assert.That(log, Does.Contain("CameoLogHub hub;"), "the hub is kept in a field");
			Assert.That(log, Does.Contain("bool hubResolved;"), "a resolved flag");
			Assert.That(log, Does.Contain("if (!hubResolved)"), "the lookup runs only until it is resolved");
			Assert.That(log, Does.Contain("hubResolved = true;"), "the flag is set after the lookup");
			Assert.That(log.Split("TraitOrDefault<CameoLogHub>()").Length - 1, Is.EqualTo(1), "one lookup in the class");
			Assert.That(Module(), Does.Not.Contain("openingFirstCombatLog.Note(world, player, "), "the module call does not look the hub up each tick");
		}

		[Test]
		public void TheSampleIntervalAndTheOneTimeFlagOrderTheRow()
		{
			var log = Log();
			var sampleGate = log.IndexOf("if (tick - lastSample < SampleTicks)", StringComparison.Ordinal);
			var sampleSet = log.IndexOf("lastSample = tick;", StringComparison.Ordinal);
			var noUnit = log.IndexOf("if (first == null)", StringComparison.Ordinal);
			var once = log.IndexOf("logged = true;", StringComparison.Ordinal);
			var commit = log.IndexOf("hub.Decisions.Commit(", StringComparison.Ordinal);
			Assert.That(sampleGate, Is.GreaterThanOrEqualTo(0), "the sample interval gate");
			Assert.That(sampleGate, Is.LessThan(sampleSet), "the interval is checked before a sample is taken");
			Assert.That(sampleSet, Is.LessThan(noUnit), "a sample is taken on each interval, even with no unit yet");
			Assert.That(noUnit, Is.LessThan(once), "the one-time flag is set only once a unit is found");
			Assert.That(once, Is.LessThan(commit), "the flag is set before the row is committed");
		}

		[Test]
		public void TheModuleCallsItAfterTheTickIsStamped()
		{
			var module = Module();
			Assert.That(module, Does.Contain("readonly BaseBuilderOpeningFirstCombatLog openingFirstCombatLog = new();"), "the field");
			Assert.That(module, Does.Contain("lastBotTick = world.WorldTick;\n\t\t\topeningFirstCombatLog.Note(world, player);"),
				"called in BotTickVisit after the tick is stamped");
		}
	}
}
