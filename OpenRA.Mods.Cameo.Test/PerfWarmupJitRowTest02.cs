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
	// PERF-WARMUP-01 step 1 (fleet pending/FIRST_PLAN_SPIKE_RCA_01_AMENDMENT_01_FABLE_01.md): the DEV measurement row only. Per module call, the sim thread's
	// JIT compile count and time, on the slow row, the spike line and the uncapped per-module game totals. Record only, DEV only. Source pins only.
	[TestFixture]
	public class PerfWarmupJitRowTest02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Bot() => Source("mods/Cameo/Traits/ModularBot.cs");

		static string Row() => Source("mods/Cameo/Traits/ModularBot.SlowRow.cs");

		static void AssertInsideDevBlock(string body, string marker)
		{
			var at = body.IndexOf(marker, StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), marker);
			var open = body.LastIndexOf("#if CAMEO_DEV_LOGGING", at, StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThanOrEqualTo(0), marker + " is not under #if CAMEO_DEV_LOGGING");
			var close = body.IndexOf("#endif", open, StringComparison.Ordinal);
			var otherwise = body.IndexOf("#else", open, StringComparison.Ordinal);
			var end = otherwise >= 0 && otherwise < close ? otherwise : close;
			Assert.That(end, Is.GreaterThan(at), marker + " sits outside its DEV block");
		}

		[Test]
		public void TheStampReadsTheSimThreadJitCountersOnly()
		{
			var bot = Bot();
			Assert.That(bot, Does.Contain("System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true)"));
			Assert.That(bot, Does.Contain("System.Runtime.JitInfo.GetCompilationTime(currentThread: true).Ticks"));
			Assert.That(bot, Does.Not.Contain("currentThread: false"), "process-wide counters would count the tier-1 background and log threads");
			AssertInsideDevBlock(bot, "public (int Methods, long Ticks) DeltaJit()");
		}

		[Test]
		public void TheDeltaIsReadOnceRightAfterTheCallAndReusedByTheSlowRow()
		{
			var bot = Bot();
			var record = bot.IndexOf("void RecordModuleCall(IBotTick t, long ticks, GcStamp gcStart, long allocThread, long allocProc)", StringComparison.Ordinal);
			Assert.That(record, Is.GreaterThanOrEqualTo(0));
			var firstLine = bot.IndexOf("lastCallJit = gcStart.DeltaJit();", record, StringComparison.Ordinal);
			var nextStatement = bot.IndexOf("var over10 =", record, StringComparison.Ordinal);
			Assert.That(firstLine, Is.GreaterThan(record).And.LessThan(nextStatement), "the first statement of RecordModuleCall");
			Assert.That(bot.Split("gcStart.DeltaJit()").Length - 1, Is.EqualTo(1), "one read per call");

			var row = Row();
			Assert.That(row, Does.Contain("var jit = lastCallJit;"), "the slow row reuses the same call's delta");
			Assert.That(row, Does.Not.Contain("DeltaJit()"));
			Assert.That(row, Does.Contain(".Int(\"jit_methods\", jit.Methods)"));
			Assert.That(row, Does.Contain(".Long(\"jit_us\", jit.Ticks / (TimeSpan.TicksPerMillisecond / 1000))"));
		}

		[Test]
		public void TheGameTotalsAreUncappedAndKeepTheExistingFieldsFirst()
		{
			var bot = Bot();
			Assert.That(bot, Does.Contain("go_alloc_kb={13:F0}\"\n\t\t\t\t\t\t\t+ \" jit_ms={14:F1} jit_methods={15} jit_ms_ge5_after10={16:F1}\""),
				"appended after the existing fields, so readout_01.py TIMING_RE still matches");
			Assert.That(bot, Does.Contain("jitStat.JitTicksOver5After10 += lastCallJit.Ticks;"));
			Assert.That(bot, Does.Contain("[BOT-MODULE-SPIKE][WT {0}] seat={1}#{2} module={3} = {4:F1} ms {5} jit[methods={6} ms={7:F1}]"),
				"the spike line keeps its prefix (SpikeFrans01Test, readout_01.py SPIKE_RE)");
			AssertInsideDevBlock(bot, "public long JitTicksOver5After10;");
			AssertInsideDevBlock(bot, "jitStat.JitTicks += lastCallJit.Ticks;");
		}

		[Test]
		public void NoWarmupIsBuiltInThisStep()
		{
			// Amendment 01 point 2: the PrepareMethod warm-up waits for the measurement and a design.
			Assert.That(Bot(), Does.Not.Contain("PrepareMethod"));
			Assert.That(Bot(), Does.Not.Contain("BotCodeWarmup"));
		}
	}
}
