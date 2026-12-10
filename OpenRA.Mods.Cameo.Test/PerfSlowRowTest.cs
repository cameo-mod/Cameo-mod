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
			Assert.That(row, Does.Not.Contain("SlowRowCap"), "LAG-PROBE-01 R3: the lifetime cap of 200 is gone (it was used up by tick 4440)");
			Assert.That(row, Does.Contain("slowWindow.Admit(tick, us)"), "LAG-PROBE-01 R3: later rows use the rolling per-window budget");
			Assert.That(row, Does.Contain("public const int SlowRowEarlyCap = 200;"), "EARLY_CAP = 200 per bot, early:true");
			Assert.That(row, Does.Contain("public const int SlowRowEarlyTick = 10;"), "early means t <= 10");
		}

		[Test]
		public void TheRowIsWrittenOnlyInTheDevBranchUnderTheModuleLogSwitch()
		{
			var bot = Bot();
			var slow = bot.IndexOf("RecordSlowCall(t, took, gcStart, world.WorldTick);", StringComparison.Ordinal);
			var devOpen = bot.LastIndexOf("#if CAMEO_DEV_LOGGING", slow, StringComparison.Ordinal);
			var releaseElse = bot.IndexOf("#else", slow, StringComparison.Ordinal);
			var gate = bot.LastIndexOf("if (moduleLogOn)", slow, StringComparison.Ordinal);
			Assert.That(slow, Is.GreaterThanOrEqualTo(0), "the row call exists");
			Assert.That(devOpen, Is.GreaterThanOrEqualTo(0), "the call sits after the DEV guard opens");
			Assert.That(gate, Is.GreaterThan(devOpen), "the moduleLogOn check is inside the DEV branch");
			Assert.That(slow, Is.LessThan(releaseElse), "the call is before the release #else, so it is never in the release build");
			Assert.That(bot.Substring(gate, slow - gate), Does.Contain("RecordModuleLog(m, took);"), "the row is written in the same guarded block as the module log");
		}

		[Test]
		public void TheReleaseBranchHasNoRowCode()
		{
			var bot = Bot();
			Assert.That(bot.Split("RecordSlowCall(").Length - 1, Is.EqualTo(1), "one call site, in the DEV branch");
			var slow = bot.IndexOf("RecordSlowCall(", StringComparison.Ordinal);
			var releaseStart = bot.IndexOf("#else", slow, StringComparison.Ordinal);
			var releaseEnd = bot.IndexOf("#endif", releaseStart, StringComparison.Ordinal);
			Assert.That(releaseStart, Is.GreaterThan(slow), "the release branch follows the DEV call");
			var release = bot.Substring(releaseStart, releaseEnd - releaseStart);
			Assert.That(release, Does.Not.Contain("RecordSlowCall"), "the release branch has no row call");
			Assert.That(release, Does.Contain("RecordModuleLog(m, System.Diagnostics.Stopwatch.GetTimestamp() - started);"), "the release branch is unchanged");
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
		public void TheSlowRowCarriesItsOwnTAndModuleOnce()
		{
			var row = Row();
			Assert.That(row, Does.Contain("BotDecisionLine.Begin(\"slow\", tick, ModuleLabel(t))"), "Begin writes t and module");
			Assert.That(row, Does.Not.Contain(".Int(\"t\""), "no duplicate t key");
			Assert.That(row, Does.Not.Contain(".Str(\"module\""), "no duplicate module key");
		}

		[Test]
		public void TheSeriesRowMarksTheOmittedWorldTick()
		{
			var series = Series();
			Assert.That(series, Does.Contain(".Long(\"wall_ms\", SlowWallMs)"), "wall_ms on the series row");
			Assert.That(series, Does.Contain(".Bool(\"world_tick_us_omitted\", true)"), "world_tick_us is marked omitted");
		}

		[Test]
		public void TheSeriesDevFieldsSitInsideTheDevGuard()
		{
			var series = Series();
			var guarded = "#if CAMEO_DEV_LOGGING\n\t\t\t\t\t.Long(\"wall_ms\", SlowWallMs)\n\t\t\t\t\t.Bool(\"world_tick_us_omitted\", true)\n#endif\n";
			Assert.That(series, Does.Contain(guarded), "both DEV-only fields sit between #if CAMEO_DEV_LOGGING and #endif");
			Assert.That(series.Split("SlowWallMs").Length - 1, Is.EqualTo(1), "no SlowWallMs use outside that guard");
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
