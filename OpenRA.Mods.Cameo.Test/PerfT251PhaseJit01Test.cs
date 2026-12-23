#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-T251-PHASEJIT-01: the planner's DEV phase rows say what .NET compiled in each phase. Record only.
	[TestFixture]
	public sealed class PerfT251PhaseJit01Test
	{
		static string Guard() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
			"mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.SlowCall.cs")).Replace("\r\n", "\n");

		[Test]
		public void EveryMarkTakesTheCompileCountersRightAfterItsClock()
		{
			var guard = Guard();
			Assert.That(guard, Does.Contain("slowMarks[mark] = OpenRA.Mods.CA.DevCheckClock.Now();\n\t\t\tslowJitUs[mark] = JitUsNow();\n\t\t\tslowJitMethods[mark] = JitMethodsNow();\n"));
			Assert.That(guard, Does.Contain("slowJitUsStart = JitUsNow();\n\t\t\tslowJitMethodsStart = JitMethodsNow();\n\t\t\tslowStart = "));
			Assert.That(guard, Does.Contain("var end = OpenRA.Mods.CA.DevCheckClock.Now();\n\t\t\tslowJitUsEnd = JitUsNow();\n\t\t\tslowJitMethodsEnd = JitMethodsNow();\n"));
			Assert.That(guard.Split("JitInfo.").Length - 1, Is.EqualTo(2), "one place reads each counter");
			Assert.That(guard.Split("(currentThread: true)").Length - 1, Is.EqualTo(2), "background compiles are not charged to the planner");
		}

		[Test]
		public void BothPhaseRowsCarryTheCountersAndAReleaseBuildHasNone()
		{
			var guard = Guard();
			Assert.That(guard.Split("expPhases.Append(parts, end);\n\t\t\tAppendPhaseJit(parts);\n").Length - 1, Is.EqualTo(2), "EXP-PERF-01 and EXP-SLOW-01");

			var release = Regex.Replace(guard, @"#if CAMEO_DEV_LOGGING\n.*?#endif\n", "", RegexOptions.Singleline);
			Assert.That(release, Does.Not.Contain("Jit"));
			Assert.That(release, Does.Not.Contain("jit_"));
		}
	}
}
