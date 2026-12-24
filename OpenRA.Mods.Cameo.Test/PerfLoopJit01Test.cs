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
using System.Linq;
using System.Reflection;
using System.Runtime;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-LOOP-JIT-01: the bot methods whose loops .NET compiled again during play (build 2 smoke, BOT-JIT-04 tier 5) are compiled fully by the load warm-up.
	[TestFixture]
	public sealed class PerfLoopJit01Test
	{
		const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

		static readonly string[] Marked =
		{
			"BaseBuilderQueueEvalCA.NearBaseCells",
			"BaseBuilderQueueEvalCA.PartitionNearFirst",
			"BaseBuilderQueueManagerCA.BuildAdvisorLegalCells",
			"ClaimDistanceMemo.Measure",
			"ExpansionPlannerBotModule.ClaimOrderCore",
			"ExpansionPlannerBotModule.FrontierTouchesRefineryZone",
			"ExpansionPlannerBotModule.OpenRA.Mods.CA.Traits.IBotExpansionTargetProvider.RefineryResourceGap",
			"ExpansionPlannerBotModule.ResourceFields",
			"ExpansionTelemetry.Capture",
			"NearDistance..ctor",
			"SpacingAdvisorBotModule.OpenRA.Mods.CA.Traits.IBotPlacementAdvisor.ChooseCell",
			"TacticalFlood.AccessBeyond",
			"TeamResourceBoard.Summarize",
			"UnitBuilderBotModuleCA.ApplyLearnedRollKnobs",
		};

		static bool IsMarked(MethodBase method) => (method.MethodImplementationFlags & MethodImplAttributes.AggressiveOptimization) != 0;

		static MethodBase[] AllMarked() => new[] { typeof(BaseBuilderQueueEvalCA).Assembly, typeof(ExpansionPlannerBotModule).Assembly }
			.SelectMany(a => a.GetTypes())
			.SelectMany(t => t.GetMethods(Declared).Concat<MethodBase>(t.GetConstructors(Declared)))
			.Where(IsMarked).ToArray();

		[Test]
		public void OnlyTheMeasuredMethodsAreMarked()
		{
			// A new mark needs its own tier-5 row: a marked method gets no profile-based tuning later.
			var names = AllMarked().Select(m => m.DeclaringType.Name + "." + m.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
			Assert.That(names, Is.EqualTo(Marked.OrderBy(n => n, StringComparer.Ordinal).ToArray()));
		}

		[Test]
		public void TheWarmupNamesTheTypeOfEveryMarkedMethod()
		{
			var file = Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.Prewarm.cs");
			var prewarm = File.ReadAllText(file).Replace("\r\n", "\n");
			var start = prewarm.IndexOf("Name(\"loops\", () => new[]", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var end = prewarm.IndexOf("MethodImplAttributes.AggressiveOptimization) != 0));", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start));
			Assert.That(prewarm.IndexOf("Drain();", start, StringComparison.Ordinal), Is.GreaterThan(end), "queued with the named paths, before the time limit applies");

			var family = prewarm[start..end];
			foreach (var method in AllMarked())
			{
				var type = method.DeclaringType;
				while (type.DeclaringType != null)
					type = type.DeclaringType;

				Assert.That(family, Does.Match(@"typeof\((OpenRA\.Mods\.CA\.Traits\.)?" + type.Name + @"\)"), method.Name + " must be compiled at load, or its whole compile falls into play");
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		static int ManyLoops(int size)
		{
			var sum = 0;
			for (var i = 0; i < size; i++)
				for (var j = 0; j < size; j++)
					sum += i ^ j;

			return sum;
		}

		// The same loops without the mark: .NET must compile them a second time, or this build cannot show the difference.
		static int ManyLoopsUnmarked(int size)
		{
			var sum = 0;
			for (var i = 0; i < size; i++)
				for (var j = 0; j < size; j++)
					sum += i ^ j;

			return sum;
		}

		[Test]
		public void APreparedMarkedMethodIsNotCompiledAgainWhenItsLoopRuns()
		{
			RuntimeHelpers.PrepareMethod(typeof(PerfLoopJit01Test).GetMethod(nameof(ManyLoopsUnmarked), Declared).MethodHandle);
			RuntimeHelpers.PrepareMethod(typeof(PerfLoopJit01Test).GetMethod(nameof(ManyLoops), Declared).MethodHandle);
			JitInfo.GetCompiledMethodCount(currentThread: true);

			// One million rounds: far more than the loop count after which .NET replaces an unmarked method.
			var twinBefore = JitInfo.GetCompiledMethodCount(currentThread: true);
			var twinSum = ManyLoopsUnmarked(1000);
			var twinAfter = JitInfo.GetCompiledMethodCount(currentThread: true);

			var before = JitInfo.GetCompiledMethodCount(currentThread: true);
			var sum = ManyLoops(1000);
			var after = JitInfo.GetCompiledMethodCount(currentThread: true);
			Assert.That(after - before, Is.Zero);
			Assert.That(sum, Is.Not.Zero.And.EqualTo(twinSum));
			if (twinAfter == twinBefore)
				Assert.Inconclusive("the unmarked twin was not compiled again (a Debug build, or loop replacement is off), so this run proves nothing about the mark");
		}
	}
}
