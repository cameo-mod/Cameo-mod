#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits;
#endif

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-CHOICE-SPLIT-01: the queue choice of the planner is reported in parts, in the DEV build only and without a change to the choice.
	[TestFixture]
	public sealed class PerfChoiceSplit01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", Dir + file)).Replace("\r\n", "\n");

		static string Planned()
		{
			var source = Source("BaseBuilderQueueManagerCA.Pipeline01.cs");
			var from = source.IndexOf("bool TickQueuePlanned(", StringComparison.Ordinal);
			var to = source.IndexOf("// CRAWL-FIX-C6 slice 0", from, StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			Assert.That(to, Is.GreaterThan(from));
			return source[from..to];
		}

		static string PartAt(string planned, string call)
		{
			var at = planned.IndexOf(call, StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0), call);
			return Regex.Matches(planned[..at], @"ChoicePart\(BbChoicePart\.(\w+)\);").Last().Groups[1].Value;
		}

		[TestCase("observer.BuildingVisit(", "Observers")]
		[TestCase("cashClock.Reset(", "Rest")]
		[TestCase("queue.BuildableItems()", "List")]
		[TestCase("baseBuilder.HardFloorPlant(queue)", "List")]
		[TestCase("PipelineSnapshot(queue, buildable, power, law)", "Snapshot")]
		[TestCase("pipelineFeasibility.Begin(", "Plan")]
		[TestCase("OfferedCollect(snapshot)", "Observers")]
		[TestCase("PrepareTechTurn(", "Plan")]
		[TestCase("BaseBuildPlanCA.Plan(", "Plan")]
		[TestCase("FinishTechTurn(", "Plan")]
		[TestCase("SkipsObserved(", "Observers")]
		[TestCase("S8HoldUpdate(", "Rest")]
		[TestCase("QueueBusyRescue(queue, ", "Rescue")]
		[TestCase("CrawlProbeNoAlternative(queue, ", "Rescue")]
		[TestCase("QueueBusyLogEmpty(", "Observers")]
		[TestCase("TechDecision(queue, snapshot, pickStage", "Observers")]
		[TestCase("baseBuilder.PowerAllowsPick(", "Rest")]
		[TestCase("baseBuilder.LogPowerPick(", "Observers")]
		[TestCase("PickObserved(item.Name", "Observers")]
		[TestCase("AdmitPlanned(bot, queue, item)", "Rest")]
		public void EveryStageOfThePlannerIsTimedInItsPart(string call, string part) =>
			Assert.That(PartAt(Planned(), call), Is.EqualTo(part));

		[Test]
		public void AReleaseBuildCompilesNoMark()
		{
			var split = Source("BaseBuilderQueueManagerCA.ChoiceSplit.cs");
			Assert.That(split, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid ChoicePart(BbChoicePart part)\n\t\t{\n#if CAMEO_DEV_LOGGING\n"));
			Assert.That(Source("BaseBuilderBotModuleCA.BbSweepSplit.cs"), Does.Contain("#endregion\n\n#if CAMEO_DEV_LOGGING\n"));
		}

		[Test]
		public void TheOldChoiceTimeStaysTheTotalAndTheNewFieldsStandAtTheEndOfTheRow()
		{
			var probe = Source("BaseBuilderBotModuleCA.BbSweepSplit.cs");
			Assert.That(probe, Does.Contain("(int)BbStep.Choice] + listTicks + snapshotTicks + planTicks + rescueTicks + observerTicks);"));
			Assert.That(probe, Does.Contain("total - choice - search - rank - check"), "the five old parts still add up to total_us");
			Assert.That(probe, Does.Contain("alloc_bytes={row.AllocBytes} choice_list_us="));
			Assert.That(probe, Does.Contain("choice_rest_us={row.ChoiceUs - row.ListUs - row.SnapshotUs - row.PlanUs - row.RescueUs - row.ObserversUs}\");"));
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void EveryStepHasItsOwnPlaceInTheQueueRecord()
		{
			var count = Regex.Match(Source("BaseBuilderBotModuleCA.BbSweepSplit.cs"), @"const int StepCount = (\d+);").Groups[1].Value;
			Assert.That(count, Is.EqualTo(Enum.GetValues<BbStep>().Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
			Assert.That(Enum.GetValues<BbStep>().Max(s => (int)s) + 1, Is.EqualTo(Enum.GetValues<BbStep>().Length));
		}
#endif
	}
}
