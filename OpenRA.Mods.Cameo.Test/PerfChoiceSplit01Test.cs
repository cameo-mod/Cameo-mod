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

		[Test]
		public void DefenceCountBelongsToOnePlanAndSkipRowsKeepTheirOwnClock()
		{
			var visit = Planned();
			var reset = visit.IndexOf("visitArmedDefences = null;", StringComparison.Ordinal);
			Assert.That(reset, Is.GreaterThan(visit.IndexOf("pipelineFeasibility.Begin(", StringComparison.Ordinal)));
			Assert.That(reset, Is.LessThan(visit.IndexOf("BaseBuildPlanCA.Plan(", StringComparison.Ordinal)));
			var defence = Source("BaseBuilderQueueManagerCA.Pipeline01Defence.cs");
			Assert.That(defence, Does.Contain("visitArmedDefences = n;"));
			Assert.That(defence, Does.Contain("if (visitArmedDefences is int count)"));
			var pipeline = Source("BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("world.WorldTick - decideLogged >= 25)"));
			Assert.That(pipeline, Does.Contain("if (PickObservers.Length > 0)\n\t\t\t\ts.Offered ="));
		}

		[TestCase("observer.BuildingVisit(", "Observers")]
		[TestCase("cashClock.Reset(", "Rest")]
		[TestCase("queue.BuildableItems()", "List")]
		// OPENING-POWER-MARGIN-01: the hard floor plant is read after the snapshot is prepared for it, so it is timed there.
		[TestCase("OpeningPowerMargin01Prepare(snapshot)", "Snapshot")]
		[TestCase("baseBuilder.HardFloorPlant(queue)", "Snapshot")]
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
		[TestCase("AdmitPlanned(bot, queue, item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName)", "Rest")]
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
			Assert.That(probe, Does.Contain("choice_rest_us={row.ChoiceUs - row.ListUs - row.SnapshotUs - row.PlanUs - row.RescueUs - row.ObserversUs} \" +\n\t\t\t\t$\"obs_collect_us={row.CollectUs} obs_sort_us={row.SortUs} obs_format_us={row.FormatUs} obs_write_us={row.WriteUs} \" +\n\t\t\t\t$\"obs_rest_us={row.ObserversUs - row.CollectUs - row.SortUs - row.FormatUs - row.WriteUs} obs_refusals={row.Refusals}\");"));
		}

		// DEFENCE-CHOICE-SPLIT-01: the plan part is reported per planner stage, and the stage with the most time by what it did.
		[Test]
		public void ThePlanPartIsSplitByStageAndEveryMarkIsDevOnly()
		{
			var plan = Source("BaseBuildPlanCA.cs");
			Assert.That(plan, Does.Contain("NoteStage(feasibility, stage);\n\t\t\t\tif (refusals != null)"), "the mark is the first thing of a stage");
			Assert.That(plan, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tstatic void NoteStage("));

			var manager = Source("BaseBuilderQueueManagerCA.Pipeline01.cs");
			var defence = Source("BaseBuilderQueueManagerCA.Pipeline01Defence.cs");
			foreach (var (source, method, kind) in new[]
			{
				(manager, "bool PipelineFeasible(", "c.Stage, BbPlanScope.Test"),
				(manager, "bool PipelineTryClaim(", "stage ?? BaseBuildStage.None, BbPlanScope.Commit"),
				(defence, "bool PipelineStageAdmits(", "candidate.Stage, BbPlanScope.Admit")
			})
			{
				var body = source[source.IndexOf(method, StringComparison.Ordinal)..];
				var open = body.IndexOf("\t\t{\n", StringComparison.Ordinal) + 4;
				Assert.That(body[open..], Does.StartWith(
					"#if CAMEO_DEV_LOGGING\n\t\t\tusing var planStep = BbPlanScope.Step(baseBuilder.BbSpikeActive, " + kind + ");\n#endif\n"), method);
			}

			Assert.That(Planned(), Does.Contain("nameof(BaseBuilderQueueManagerCA)));\n\t\t\tChoicePart(BbChoicePart.Plan);"), "the last stage ends with the walk");

			var probe = Source("BaseBuilderBotModuleCA.BbSweepSplit.cs");
			Assert.That(probe, Does.Contain("if (currentStep == BbStep.ChoicePlan)\n\t\t\t\tplanCellTicks[openQueue * PlanCells + planCell] += elapsed;"),
				"only plan time is counted, so the stages add up to choice_plan_us");
			Assert.That(probe, Does.Contain("choice_plan_us={row.PlanUs} {row.Stages} choice_rescue_us="));
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void EveryPlannerStageHasItsOwnCells()
		{
			Assert.That(Enum.GetValues<BaseBuildStage>().Max(s => (int)s) + 1, Is.EqualTo(BbSpikeVisitProbe.PlanStages));
		}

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
