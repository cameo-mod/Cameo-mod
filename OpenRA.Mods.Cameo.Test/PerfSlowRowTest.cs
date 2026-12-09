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
	// PERF-SLOW-ROW-01 (PERF_SLOW_ROW_03_SPEC_01): the slow row is DEV-only and log-only. Source pins only.
	[TestFixture]
	public sealed class PerfSlowRowTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Bot() => Source("mods/Cameo/Traits/ModularBot.cs");

		static string Row() => Source("mods/Cameo/Traits/ModularBot.SlowRow.cs");

		static string Series() => Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");

		[Test]
		public void TheNamedConstantsAreTheSpecValues()
		{
			var row = Row();
			Assert.That(row, Does.Contain("public const long SlowRowMinUs = 2000;"), "2000 us threshold");
			Assert.That(row, Does.Contain("public const int SlowRowCap = 200;"), "CAP = 200 per bot, early:false");
			Assert.That(row, Does.Contain("public const int SlowRowEarlyCap = 200;"), "EARLY_CAP = 200 per bot, early:true");
			Assert.That(row, Does.Contain("public const int SlowRowEarlyTick = 10;"), "early means t <= 10");
		}

		[Test]
		public void TheRowIsWrittenOnlyWhereTheModuleLogSwitchIsOn()
		{
			var bot = Bot();
			var log = bot.IndexOf("RecordModuleLog(m, took);", StringComparison.Ordinal);
			var slow = bot.IndexOf("RecordSlowCall(t, took, gcStart, world.WorldTick);", StringComparison.Ordinal);
			var gate = bot.LastIndexOf("if (moduleLogOn)", slow, StringComparison.Ordinal);
			Assert.That(slow, Is.GreaterThanOrEqualTo(0), "the row call exists");
			Assert.That(gate, Is.GreaterThanOrEqualTo(0), "the row call sits under the moduleLogOn check");
			Assert.That(gate, Is.GreaterThan(log - 80), "the check is the one at the DEV timing site");
			Assert.That(bot.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.LessThan(slow), "the call is inside the DEV branch");
		}

		[Test]
		public void TheReleaseBranchHasNoRowCode()
		{
			var bot = Bot();
			Assert.That(bot.Split("RecordSlowCall(").Length - 1, Is.EqualTo(1), "one call site, in the DEV branch");
			Assert.That(bot, Does.Contain("RecordModuleLog(m, System.Diagnostics.Stopwatch.GetTimestamp() - started);"), "the release branch is unchanged");
		}

		[Test]
		public void TheGameEndFlushWritesTheCapRowOnce()
		{
			var bot = Bot();
			var flush = bot.IndexOf("public void FlushModuleTiming()", StringComparison.Ordinal);
			Assert.That(flush, Is.GreaterThanOrEqualTo(0), "the flush exists");
			Assert.That(bot.IndexOf("WriteSlowCap(world.WorldTick);", flush, StringComparison.Ordinal), Is.GreaterThan(flush), "the cap row is written in the flush");
			Assert.That(Row(), Does.Contain("BotDecisionLine.Begin(\"slow_cap\""), "the cap row kind");
			Assert.That(bot.Split("WriteSlowCap(").Length - 1, Is.EqualTo(1), "one call, in the flush (the definition is in the SlowRow file)");
			Assert.That(Row(), Does.Contain("void WriteSlowCap(int tick)"), "the definition");
		}

		[Test]
		public void UtcIsReadOnlyOnTheSlowPath()
		{
			var row = Row();
			var utc = row.IndexOf("DateTimeOffset.UtcNow", StringComparison.Ordinal);
			var threshold = row.IndexOf("if (us < SlowRowMinUs)", StringComparison.Ordinal);
			Assert.That(utc, Is.GreaterThanOrEqualTo(0), "utc_ms exists");
			Assert.That(utc, Is.GreaterThan(threshold), "utc_ms is read after the threshold, so only on the slow path");
			Assert.That(Bot().Split("DateTimeOffset.UtcNow").Length - 1, Is.EqualTo(0), "no UTC read in the module loop");
		}

		[Test]
		public void TheSeriesRowMarksTheOmittedWorldTick()
		{
			var series = Series();
			Assert.That(series, Does.Contain(".Long(\"wall_ms\", SlowWallMs)"), "wall_ms on the series row");
			Assert.That(series, Does.Contain(".Bool(\"world_tick_us_omitted\", true);"), "world_tick_us is marked omitted");
		}

		[Test]
		public void TheRowAddsNoRandomnessNoOrderAndNoQueueChange()
		{
			var row = Row();
			Assert.That(row, Does.Not.Contain("Random"), "no RNG");
			Assert.That(row, Does.Not.Contain("QueueOrder"), "no order");
			Assert.That(row, Does.Not.Contain("ProductionQueue"), "no production change");
		}
	}
}
