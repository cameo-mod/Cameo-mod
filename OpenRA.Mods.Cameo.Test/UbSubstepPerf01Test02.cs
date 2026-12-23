#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// UB-SUBSTEP-PERF-01 (Opus 11-25, DEV only): the UnitBuilder visit clock. Every clock read sits in a [Conditional("CAMEO_DEV_LOGGING")] helper, the ub_perf row is once per visit at 5 ms or more, and no clock value steers a decision.
	[TestFixture]
	public sealed class UbSubstepPerf01Test02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int CountOf(string text, string needle)
		{
			var n = 0;
			for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
				n++;

			return n;
		}

		[Test]
		public void TheClockReadsAreOnlyInsideConditionalHelpers()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\treadonly long[] ubSubStart = new long[5];\n\t\treadonly long[] ubSubAcc = new long[5];\n#endif"), "the arrays exist only in DEV: a release instance allocates nothing");
			Assert.That(u, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid UbSubStart(int slot)\n\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\tubSubStart[slot] = DevCheckClock.Now();\n#endif\n\t\t}"));
			Assert.That(u, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid UbSubStop(int slot)\n\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\tubSubAcc[slot] += DevCheckClock.Now() - ubSubStart[slot];\n#endif\n\t\t}"));
			Assert.That(u, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid UbVisitBegin()\n\t\t{\n#if CAMEO_DEV_LOGGING"));
			Assert.That(u, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid UbVisitEnd()\n\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\tif (!InfantryRejectLogOn)\n\t\t\t\treturn;\n#endif\n\n#if CAMEO_DEV_LOGGING\n\t\t\tUbSubStop(4);"));
			// 2c adds the DEV-only parity_us timer inside the [Conditional] CensusParityLog helper: one sub-step read (Frequency) + 3 parity reads (two GetTimestamp, one Frequency).
			// PERF-UB-SHARED-LISTS-02: the two sub-step clock reads go through DevCheckClock, which stands still while a DEV parity check runs (6 -> 4).
			Assert.That(CountOf(u, "System.Diagnostics.Stopwatch"), Is.EqualTo(4), "the sub-step helpers and the 2c parity helper hold every clock read");
			var parityAt = u.IndexOf("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CensusParityLog()\n", StringComparison.Ordinal);
			Assert.That(parityAt, Is.GreaterThan(0), "the 2c parity timer lives in a [Conditional] helper");
			var parityEnd = u.IndexOf("void IBotTick.BotTick(IBot bot)", parityAt, StringComparison.Ordinal);
			Assert.That(parityEnd, Is.GreaterThan(parityAt), "the parity helper ends before BotTick");
			Assert.That(CountOf(u[parityAt..parityEnd], "System.Diagnostics.Stopwatch"), Is.EqualTo(3), "the three extra clock reads are all inside the parity helper");
		}

		[Test]
		public void TheVisitRowIsOncePerBotTickAndOnlyAtFiveMilliseconds()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			// PERF-HOT-01 (13bbe0037, B1) added ResetAircraftTickCaches() ahead of the visit clock, so the reset is not timed and a value read earlier in the world tick never stands in for this tick.
			Assert.That(u, Does.Contain("void IBotTick.BotTick(IBot bot)"), "BotTick is still the entry point");
			Assert.That(u, Does.Contain("ResetAircraftTickCaches();\n\t\t\tUbVisitBegin();\n\t\t\tcostCache.BeginVisit(CostCacheOn);\n\t\t\tBotTickVisit(bot);\n\t\t\tcostCache.EndVisit();\n\t\t\tUbVisitEnd();\n\t\t}"), "one visit = one BotTick call, the body moved unchanged to BotTickVisit; the B1 reset sits just before the visit");
			Assert.That(u, Does.Contain("if (total < 5000.0)\n\t\t\t\treturn;"), "a visit under 5 ms writes no row");
			Assert.That(u, Does.Contain("ub_perf,,,total_us={total:0};pick_us={Us(0):0};reject_us={Us(1):0};coverage_us={Us(2):0};refresh_us={Us(3):0}"), "the row carries the four sub-steps");
		}

		[Test]
		public void TheSubStepSitesWrapTheExistingStatementsWithoutChangingThem()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("\t\t\t\t\tUbSubStart(0);\n\t\t\t\t\tvar unit = roll ? ChooseRollUnit(queue, skip) : fromFloor ?? (buildRandom\n\t\t\t\t\t\t? ChooseRandomUnitToBuild(queue, excludeLimited, shares, skip)\n\t\t\t\t\t\t: ChooseUnitToBuild(queue, excludeLimited, saturated, shares, skip));\n\t\t\t\t\tUbSubStop(0);"));
			Assert.That(u, Does.Contain("\t\t\tUbSubStart(2);\n\t\t\tUpgradeScanOnce();\n\t\t\tUpgradeSettle(queuedIn);\n\t\t\tUbSubStop(2);"));
			Assert.That(u, Does.Contain("var queuedIn = new Dictionary<string, string>(StringComparer.Ordinal); // item name -> key of the exact queue instance holding it\n\t\t\tUbSubStart(3);"));
			Assert.That(u, Does.Contain("\t\t\t\t\t}\n\t\t\tUbSubStop(3);\n\n\t\t\tUbSubStart(2);"));
			Assert.That(u, Does.Contain("\t\t\tUbSubStart(3);\n\t\t\tvar queues = AIUtils.FindQueues(player, category)"));
			Assert.That(u, Does.Contain("\t\t\t\t.ToList();\n\t\t\tUbSubStop(3);\n\t\t\tif (queues.Count == 0)"));
		}

		[Test]
		public void TheRejectClockWrapsTheDecisionAndKeepsItsSignatureAndTheRollGate()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("string ShouldBuildReject(string name, bool ignoreUnitsToBuild, string queueCategory)\n\t\t{\n\t\t\tUbSubStart(1);\n\t\t\tvar rejectedBy = ShouldBuildRejectCore(name, ignoreUnitsToBuild, queueCategory);\n\t\t\tUbSubStop(1);\n\t\t\treturn rejectedBy;\n\t\t}"));
			Assert.That(u, Does.Contain("string ShouldBuildRejectCore(string name, bool ignoreUnitsToBuild, string queueCategory)\n\t\t{"));
			Assert.That(u, Does.Contain("var rejectedBy = ShouldBuildReject(a.Name, true, queue.Info.Type);\n\t\t\t\tif (rejectedBy != null)"), "the roll reject gate is unchanged");
		}

		[Test]
		public void TheClockNeverSteersADecision()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Not.Match(@"if \([^\n]*Ub(Sub|Visit)"), "no clock helper may appear in an if condition");
			Assert.That(u, Does.Not.Match(@"\?[^\n;]*UbSub"), "no clock helper may appear in a conditional expression");
		}
	}
}
