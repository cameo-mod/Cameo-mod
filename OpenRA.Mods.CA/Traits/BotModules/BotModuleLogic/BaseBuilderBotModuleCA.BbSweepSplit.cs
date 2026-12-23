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

	// GC and JIT counters where a placement step starts, for a slow step in the existing perf_bb_lane_c row (same counters as the slow row).
	internal readonly record struct BbPlaceStepStamp(long PauseTicks, int Gen0, long JitTicks)
	{
		internal static BbPlaceStepStamp Now() => new(GC.GetTotalPauseDuration().Ticks, GC.CollectionCount(0),
			System.Runtime.JitInfo.GetCompilationTime(currentThread: true).Ticks);
	}

	internal sealed partial class BbSpikeVisitProbe
	{
		const int SplitQueueSlots = 16;
		const int StepCount = 12;

		readonly QueueTime[] queueTimes = new QueueTime[SplitQueueSlots];
		readonly long[] stepTicks = new long[SplitQueueSlots * StepCount];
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
			ref var queue = ref queueTimes[openQueue];
			queue = default;
			queue.Producer = producer;
			queue.Category = category;
			queue.PauseTicks = GC.GetTotalPauseDuration().Ticks;
			queue.AllocBytes = GC.GetAllocatedBytesForCurrentThread();
			queue.Start = stepStart = DevCheckClock.Now();
			currentStep = BbStep.Other;
			sitePart = BbSitePart.None;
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
			stepTicks[openQueue * StepCount + (int)currentStep] += now - stepStart;
			stepStart = now;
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
					Microseconds(site.ScanTicks), Microseconds(site.RankTicks), site.Scans, site.Cells, site.Legal));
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
		}

		internal readonly record struct SplitVisit(Guid Game, int Seat, uint Owner, int Tick, long GcPauseUs, long AllocBytes,
			long EconExpandUs, long EconScaleUs, long EconRefPumpUs, long EconRef2Us, long EconTailUs,
			long SweepUs, long SweepQueuesUs, long SweepRestUs, long ResumeQueuesUs, int Queues, int QueuesDropped,
			long ClaimsUs, long FallbackUs, long SamplesUs);
		internal readonly record struct SplitQueue(Guid Game, int Seat, uint Owner, int Tick, uint Producer, string Category, int Sweep, long TotalUs,
			long ChoiceUs, long SearchUs, long RankUs, long CheckUs, long OtherUs, int Checks, long GcPauseUs, long AllocBytes,
			long NativeUs, long AnywhereUs, long ProbeUs, long ListUs, long SnapshotUs, long PlanUs, long RescueUs, long ObserversUs,
			long SiteScanUs, long SiteRankUs, int SiteScans, int SiteCells, int SiteLegal);
	}

	public static partial class BbSpikePublishPump
	{
		static readonly Ring<BbSpikeVisitProbe.SplitVisit> SplitVisits = new(256);
		static readonly Ring<BbSpikeVisitProbe.SplitQueue> SplitQueues = new(1024);
		static int splitDrops;

		static bool SplitsPending => !SplitVisits.Empty || !SplitQueues.Empty;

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

			return count;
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
				$"choice_plan_us={row.PlanUs} choice_rescue_us={row.RescueUs} choice_observers_us={row.ObserversUs} " +
				$"choice_rest_us={row.ChoiceUs - row.ListUs - row.SnapshotUs - row.PlanUs - row.RescueUs - row.ObserversUs}");
	}
}
#endif
