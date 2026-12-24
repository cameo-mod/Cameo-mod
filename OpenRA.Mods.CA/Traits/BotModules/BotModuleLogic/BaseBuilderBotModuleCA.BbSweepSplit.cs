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

#if CAMEO_DEV_LOGGING
using System;
using System.Diagnostics;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// BB-SWEEP-SPLIT-01 (DEV only, record only): where a slow bot visit's time went inside sweep_us and econ_us.
	// The BB-SPIKE probe's rule applies: nothing is written for a visit under 5 ms, and no value here is read by a decision.
	// A queue visit (sweep, or a placement resume) splits into exclusive times: queue choice, site search, crawl ranking,
	// placement check and the rest; a nested step is taken out of the step around it.
	// Placement check = the engine legality calls of the crawl-rank, preferred, unrestricted and classic scans.
	// The legality calls of the law-site and crawl-advance searches stay inside site search.
	internal enum BbStep
	{
		Other,
		Choice,
		SearchNative,
		SearchAnywhere,
		SearchProbe,
		Rank,
		Check,
		// PERF-CHOICE-SPLIT-01: parts of the planner's queue choice (TickQueuePlanned); choice_us stays their sum with Choice.
		ChoiceList,
		ChoiceSnapshot,
		ChoicePlan,
		ChoiceRescue,
		ChoiceObservers
	}

	internal readonly ref struct BbStepScope
	{
		readonly BbSpikeVisitProbe probe;
		readonly BbStep previous;
		readonly bool visit;

		BbStepScope(BbSpikeVisitProbe probe, BbStep previous, bool visit)
		{
			this.probe = probe;
			this.previous = previous;
			this.visit = visit;
		}

		internal static BbStepScope Step(BbSpikeVisitProbe probe, BbStep step) =>
			probe != null && probe.EnterStep(step, out var previous) ? new BbStepScope(probe, previous, false) : default;

		internal static BbStepScope Visit(BbSpikeVisitProbe probe, ProductionQueue queue) =>
			probe != null && probe.OpenVisit(queue.Actor.ActorID, queue.Info.Type) ? new BbStepScope(probe, BbStep.Other, true) : default;

		public void Dispose()
		{
			if (probe == null)
				return;

			if (visit)
				probe.CloseVisit();
			else
				probe.LeaveStep(previous);
		}
	}

	// DEFENCE-CHOICE-SPLIT-01: what the planner did inside one stage of choice_plan_us. Offer = everything between the three calls: the draw of the next candidate and the walk itself.
	internal readonly ref struct BbPlanScope
	{
		internal const int Offer = 0;
		internal const int Admit = 1;
		internal const int Test = 2;
		internal const int Commit = 3;
		internal const int Kinds = 4;

		readonly BbSpikeVisitProbe probe;
		readonly int previous;

		BbPlanScope(BbSpikeVisitProbe probe, int previous)
		{
			this.probe = probe;
			this.previous = previous;
		}

		internal static int Cell(BaseBuildStage stage, int kind) => (int)stage * Kinds + kind;

		internal static BbPlanScope Step(BbSpikeVisitProbe probe, BaseBuildStage stage, int kind) =>
			probe != null ? new BbPlanScope(probe, probe.PlanMark(Cell(stage, kind))) : default;

		public void Dispose() => probe?.PlanMark(previous);
	}

	// GC and JIT counters where a placement step starts, for a slow step in the existing perf_bb_lane_c row (same counters as the slow row).
	internal readonly record struct BbPlaceStepStamp(long PauseTicks, int Gen0, long JitTicks)
	{
		internal static BbPlaceStepStamp Now() => new(GC.GetTotalPauseDuration().Ticks, GC.CollectionCount(0),
			System.Runtime.JitInfo.GetCompilationTime(currentThread: true).Ticks);
	}

	internal enum BbObserverPart { Rest, Collect, Sort, Format, Write }

	internal sealed partial class BbSpikeVisitProbe
	{
		const int SplitQueueSlots = 16;
		const int StepCount = 12;
		internal const int PlanStages = 11;
		const int PlanCells = PlanStages * BbPlanScope.Kinds;

		readonly QueueTime[] queueTimes = new QueueTime[SplitQueueSlots];
		readonly long[] stepTicks = new long[SplitQueueSlots * StepCount];
		readonly long[] planCellTicks = new long[SplitQueueSlots * PlanCells];
		int planCell;
		readonly long[] econMarks = new long[4];
		readonly long[] pumpTicks = new long[3];

		internal void AddPumpTicks(int phase, long elapsed) => pumpTicks[phase] += elapsed;

		int queueCount;
		int queuesDropped;
		int openQueue = -1;
		BbStep currentStep;
		long stepStart;
		long visitPauseStart;
		long visitAllocStart;

		void SplitBegin()
		{
			queueCount = queuesDropped = 0;
			openQueue = -1;
			Array.Clear(econMarks);
			Array.Clear(pumpTicks);
			if (!Active)
				return;

			visitPauseStart = GC.GetTotalPauseDuration().Ticks;
			visitAllocStart = GC.GetAllocatedBytesForCurrentThread();
		}

		internal void EconMark(int mark) => econMarks[mark] = DevCheckClock.Now();

		internal bool OpenVisit(uint producer, string category)
		{
			// The outermost scope of a queue keeps the record: a resume reached from the sweep visit opens no second one.
			if (!Active || openQueue >= 0)
				return false;

			if (queueCount == SplitQueueSlots)
			{
				queuesDropped++;
				return false;
			}

			openQueue = queueCount++;
			Array.Clear(stepTicks, openQueue * StepCount, StepCount);
			Array.Clear(planCellTicks, openQueue * PlanCells, PlanCells);
			planCell = 0;
			observerPart = BbObserverPart.Rest;
			ref var queue = ref queueTimes[openQueue];
			queue = default;
			queue.Refusals = -1;
			queue.Producer = producer;
			queue.Category = category;
			queue.PauseTicks = GC.GetTotalPauseDuration().Ticks;
			queue.AllocBytes = GC.GetAllocatedBytesForCurrentThread();
			queue.Start = stepStart = DevCheckClock.Now();
			currentStep = BbStep.Other;
			sitePart = BbSitePart.None;
			PlaceOpen(stepStart);
			return true;
		}

		internal void CloseVisit()
		{
			if (openQueue < 0)
				return;

			var now = DevCheckClock.Now();
			Accumulate(now);
			ref var queue = ref queueTimes[openQueue];
			queue.Elapsed = now - queue.Start;
			queue.PauseTicks = GC.GetTotalPauseDuration().Ticks - queue.PauseTicks;
			queue.AllocBytes = GC.GetAllocatedBytesForCurrentThread() - queue.AllocBytes;
			PlaceClose(now);
			openQueue = -1;
		}

		internal bool EnterStep(BbStep step, out BbStep previous)
		{
			previous = currentStep;
			if (openQueue < 0)
				return false;

			Accumulate(DevCheckClock.Now());
			currentStep = step;
			if (step == BbStep.Check)
				queueTimes[openQueue].Checks++;

			return true;
		}

		internal void LeaveStep(BbStep previous)
		{
			if (openQueue < 0)
				return;

			Accumulate(DevCheckClock.Now());
			currentStep = previous;
		}

		void Accumulate(long now)
		{
			var elapsed = now - stepStart;
			stepTicks[openQueue * StepCount + (int)currentStep] += elapsed;
			if (currentStep == BbStep.ChoicePlan)
				planCellTicks[openQueue * PlanCells + planCell] += elapsed;
			else if (currentStep == BbStep.ChoiceObservers)
			{
				ref var queue = ref queueTimes[openQueue];
				switch (observerPart)
				{
					case BbObserverPart.Collect: queue.CollectTicks += elapsed; break;
					case BbObserverPart.Sort: queue.SortTicks += elapsed; break;
					case BbObserverPart.Format: queue.FormatTicks += elapsed; break;
					case BbObserverPart.Write: queue.WriteTicks += elapsed; break;
				}
			}

			stepStart = now;
		}

		// The clock moves to another cell (stage x kind) of the plan part; returns the cell it leaves. Only time of the plan part is counted, so the cells add up to choice_plan_us:
		// a site search nested in a stage keeps its own time, and the rescue, which runs the same tests, stays in its own part.
		internal int PlanMark(int cell)
		{
			var previous = planCell;
			if (openQueue >= 0)
				Accumulate(DevCheckClock.Now());

			planCell = cell;
			return previous;
		}

		BbObserverPart observerPart;

		internal void ObserverMark(BbObserverPart next, int refusals = -1)
		{
			if (openQueue < 0 || currentStep != BbStep.ChoiceObservers)
				return;

			Accumulate(DevCheckClock.Now());
			observerPart = next;
			if (refusals >= 0)
				queueTimes[openQueue].Refusals = refusals;
		}

		long StageTicks(int slot, int stage)
		{
			var cell = slot * PlanCells + stage * BbPlanScope.Kinds;
			return planCellTicks[cell] + planCellTicks[cell + BbPlanScope.Admit] + planCellTicks[cell + BbPlanScope.Test] + planCellTicks[cell + BbPlanScope.Commit];
		}

		PlanSplit PlanOf(int slot)
		{
			var top = 0;
			for (var stage = 1; stage < PlanStages; stage++)
				if (StageTicks(slot, stage) > StageTicks(slot, top))
					top = stage;

			long Us(int stage) => Microseconds(StageTicks(slot, stage));
			var cell = slot * PlanCells + top * BbPlanScope.Kinds;
			return new PlanSplit(Us(0), Us(1), Us(2), Us(3), Us(4), Us(5), Us(6), Us(7), Us(8), Us(9), Us(10), top,
				Microseconds(planCellTicks[cell + BbPlanScope.Offer]),
				Microseconds(planCellTicks[cell + BbPlanScope.Admit]),
				Microseconds(planCellTicks[cell + BbPlanScope.Test]),
				Microseconds(planCellTicks[cell + BbPlanScope.Commit]));
		}

		// Called for a slow visit only. econ_us is split from the power mark; a mark that was not reached reads 0.
		// Sums: a queue's five times add up to its total_us, and sweep_queues_us + sweep_rest_us is the sweep_us of the BB-SPIKE row.
		// The rest is the sweep outside the recorded queue visits (queue list, bookkeeping, dropped visits). A queue visit outside
		// the sweep (a placement resume while the sweep is on cooldown) is marked sweep=0 and counted in resume_queues_us.
		void SplitPublish(int tick, long[] marks)
		{
			var pause = GC.GetTotalPauseDuration().Ticks - visitPauseStart;
			var alloc = GC.GetAllocatedBytesForCurrentThread() - visitAllocStart;
			var econMark = marks[BaseBuilderBotModuleCA.BbPerfEcon];
			var sweepStart = marks[BaseBuilderBotModuleCA.BbPerfMgrHead];
			var sweepEnd = marks[BaseBuilderBotModuleCA.BbPerfMgrQueues];
			var swept = sweepStart != 0 && sweepEnd != 0;
			var previous = marks[BaseBuilderBotModuleCA.BbPerfPower];
			long Econ(long end)
			{
				if (end == 0 || previous == 0)
					return 0;

				var elapsed = Microseconds(end - previous);
				previous = end;
				return elapsed;
			}

			var expand = Econ(econMarks[0]);
			var scale = Econ(econMarks[1]);
			var refPump = Econ(econMarks[2]);
			var ref2 = Econ(econMarks[3]);
			var rest = Econ(econMark);
			long sweepQueues = 0;
			long resumeQueues = 0;
			for (var i = 0; i < queueCount; i++)
			{
				var queue = queueTimes[i];
				var site = SiteOf(i);
				var steps = i * StepCount;
				var total = Microseconds(queue.Elapsed);
				var listTicks = stepTicks[steps + (int)BbStep.ChoiceList];
				var snapshotTicks = stepTicks[steps + (int)BbStep.ChoiceSnapshot];
				var planTicks = stepTicks[steps + (int)BbStep.ChoicePlan];
				var rescueTicks = stepTicks[steps + (int)BbStep.ChoiceRescue];
				var observerTicks = stepTicks[steps + (int)BbStep.ChoiceObservers];
				var choice = Microseconds(stepTicks[steps + (int)BbStep.Choice] + listTicks + snapshotTicks + planTicks + rescueTicks + observerTicks);
				var nativeTicks = stepTicks[steps + (int)BbStep.SearchNative];
				var anywhereTicks = stepTicks[steps + (int)BbStep.SearchAnywhere];
				var probeTicks = stepTicks[steps + (int)BbStep.SearchProbe];
				var search = Microseconds(nativeTicks + anywhereTicks + probeTicks);
				var rank = Microseconds(stepTicks[steps + (int)BbStep.Rank]);
				var check = Microseconds(stepTicks[steps + (int)BbStep.Check]);
				var inSweep = swept && queue.Start >= sweepStart && queue.Start <= sweepEnd;
				if (inSweep)
					sweepQueues += total;
				else
					resumeQueues += total;

				// other_us is the remainder, so the five parts add up to total_us without truncation loss.
				BbSpikePublishPump.Offer(new SplitQueue(game, seat, owner, tick, queue.Producer, queue.Category, inSweep ? 1 : 0, total,
					choice, search, rank, check, total - choice - search - rank - check, queue.Checks, queue.PauseTicks / 10, queue.AllocBytes,
					Microseconds(nativeTicks), Microseconds(anywhereTicks), Microseconds(probeTicks), Microseconds(listTicks),
					Microseconds(snapshotTicks), Microseconds(planTicks), Microseconds(rescueTicks), Microseconds(observerTicks),
				Microseconds(site.ScanTicks), Microseconds(site.RankTicks), site.Scans, site.Cells, site.Legal, PlanOf(i),
				Microseconds(queue.CollectTicks), Microseconds(queue.SortTicks), Microseconds(queue.FormatTicks), Microseconds(queue.WriteTicks), queue.Refusals));
				BbSpikePublishPump.Offer(PlaceOf(i, tick, inSweep ? 1 : 0, total));
			}

			var sweep = swept ? Microseconds(sweepEnd - sweepStart) : 0;
			BbSpikePublishPump.Offer(new SplitVisit(game, seat, owner, tick, pause / 10, alloc, expand, scale, refPump, ref2, rest,
				sweep, sweepQueues, sweep - sweepQueues, resumeQueues, queueCount, queuesDropped,
				Microseconds(pumpTicks[0]), Microseconds(pumpTicks[1]), Microseconds(pumpTicks[2])));
		}

		struct QueueTime
		{
			public uint Producer;
			public string Category;
			public long Start;
			public long Elapsed;
			public long PauseTicks;
			public long AllocBytes;
			public int Checks;
			public long SiteScanTicks;
			public long SiteRankTicks;
			public int SiteScans;
			public int SiteCells;
			public int SiteLegal;
			public long CollectTicks;
			public long SortTicks;
			public long FormatTicks;
			public long WriteTicks;
			public int Refusals;
		}

		internal readonly record struct SplitVisit(Guid Game, int Seat, uint Owner, int Tick, long GcPauseUs, long AllocBytes,
			long EconExpandUs, long EconScaleUs, long EconRefPumpUs, long EconRef2Us, long EconTailUs,
			long SweepUs, long SweepQueuesUs, long SweepRestUs, long ResumeQueuesUs, int Queues, int QueuesDropped,
			long ClaimsUs, long FallbackUs, long SamplesUs);
		internal readonly record struct SplitQueue(Guid Game, int Seat, uint Owner, int Tick, uint Producer, string Category, int Sweep, long TotalUs,
			long ChoiceUs, long SearchUs, long RankUs, long CheckUs, long OtherUs, int Checks, long GcPauseUs, long AllocBytes,
			long NativeUs, long AnywhereUs, long ProbeUs, long ListUs, long SnapshotUs, long PlanUs, long RescueUs, long ObserversUs,
			long SiteScanUs, long SiteRankUs, int SiteScans, int SiteCells, int SiteLegal, PlanSplit Stages,
			long CollectUs, long SortUs, long FormatUs, long WriteUs, int Refusals);

		// S0 = the plan part outside every stage (the feasibility set-up and the tech turn's own work). Top = the stage with the most time, and what it did.
		internal readonly record struct PlanSplit(long S0, long S1, long S2, long S3, long S4, long S5, long S6, long S7, long S8, long S9, long S10,
			int Top, long TopOffer, long TopAdmit, long TopTest, long TopCommit)
		{
			// Built by the publish pump, not in the bot visit.
			public override string ToString() =>
				$"plan_s0_us={S0} plan_s1_us={S1} plan_s2_us={S2} plan_s3_us={S3} plan_s4_us={S4} plan_s5_us={S5} plan_s6_us={S6} plan_s7_us={S7} " +
				$"plan_s8_us={S8} plan_s9_us={S9} plan_s10_us={S10} plan_top_stage={Top} plan_top_offer_us={TopOffer} plan_top_admit_us={TopAdmit} " +
				$"plan_top_test_us={TopTest} plan_top_claim_us={TopCommit}";
		}
	}

	public static partial class BbSpikePublishPump
	{
		static readonly Ring<BbSpikeVisitProbe.SplitVisit> SplitVisits = new(256);
		static readonly Ring<BbSpikeVisitProbe.SplitQueue> SplitQueues = new(1024);
		static int splitDrops;

		static bool SplitsPending => !SplitVisits.Empty || !SplitQueues.Empty || !PlaceRows.Empty;

		internal static void Offer(BbSpikeVisitProbe.SplitVisit row)
		{
			if (!SplitVisits.TryWrite(row))
				splitDrops++;
		}

		internal static void Offer(BbSpikeVisitProbe.SplitQueue row)
		{
			if (!SplitQueues.TryWrite(row))
				splitDrops++;
		}

		static int PublishSplits(int count)
		{
			while (count < PublishBudget && SplitVisits.TryRead(out var visit))
			{
				Write(visit);
				count++;
			}

			while (count < PublishBudget && SplitQueues.TryRead(out var queue))
			{
				Write(queue);
				count++;
			}

			return PublishPlaces(count);
		}

		static void Write(BbSpikeVisitProbe.SplitVisit row) =>
			Log.Write("debug", $"BB-SPIKE-SPLIT game={row.Game:N} seat={row.Seat} owner={row.Owner} tick={row.Tick} part=visit " +
				$"gc_pause_us={row.GcPauseUs} alloc_bytes={row.AllocBytes} econ_expand_us={row.EconExpandUs} econ_scale_us={row.EconScaleUs} " +
				$"econ_refpump_us={row.EconRefPumpUs} econ_ref2_us={row.EconRef2Us} econ_tail_us={row.EconTailUs} " +
				$"pump_claims_us={row.ClaimsUs} pump_fallback_us={row.FallbackUs} pump_sampling_us={row.SamplesUs} " +
				$"sweep_us={row.SweepUs} sweep_queues_us={row.SweepQueuesUs} sweep_rest_us={row.SweepRestUs} " +
				$"resume_queues_us={row.ResumeQueuesUs} queue_visits={row.Queues} queue_visits_dropped={row.QueuesDropped}");

		static void Write(BbSpikeVisitProbe.SplitQueue row) =>
			Log.Write("debug", $"BB-SPIKE-SPLIT game={row.Game:N} seat={row.Seat} owner={row.Owner} tick={row.Tick} part=queue " +
				$"producer={row.Producer} category={row.Category} sweep={row.Sweep} total_us={row.TotalUs} choice_us={row.ChoiceUs} search_us={row.SearchUs} " +
				$"search_native_us={row.NativeUs} search_anywhere_us={row.AnywhereUs} search_probe_us={row.ProbeUs} " +
				$"site_scan_us={row.SiteScanUs} site_rank_us={row.SiteRankUs} site_scans={row.SiteScans} site_cells={row.SiteCells} site_legal={row.SiteLegal} " +
				$"rank_us={row.RankUs} check_us={row.CheckUs} other_us={row.OtherUs} checks={row.Checks} " +
				$"gc_pause_us={row.GcPauseUs} alloc_bytes={row.AllocBytes} choice_list_us={row.ListUs} choice_snapshot_us={row.SnapshotUs} " +
				$"choice_plan_us={row.PlanUs} {row.Stages} choice_rescue_us={row.RescueUs} choice_observers_us={row.ObserversUs} " +
				$"choice_rest_us={row.ChoiceUs - row.ListUs - row.SnapshotUs - row.PlanUs - row.RescueUs - row.ObserversUs} " +
				$"obs_collect_us={row.CollectUs} obs_sort_us={row.SortUs} obs_format_us={row.FormatUs} obs_write_us={row.WriteUs} " +
				$"obs_rest_us={row.ObserversUs - row.CollectUs - row.SortUs - row.FormatUs - row.WriteUs} obs_refusals={row.Refusals}");
	}
}
#endif
