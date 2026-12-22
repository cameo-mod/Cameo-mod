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

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string BbSpikeProbe = "bb_spike_probe";
	}

	public partial class BaseBuilderBotModuleCA
	{
		readonly BbSpikeVisitProbe bbSpikeProbe;
		AblationLatch bbSpikeAblation;

		internal BbSpikeVisitProbe BbSpikeActive => bbSpikeProbe is { Active: true } ? bbSpikeProbe : null;
	}

	internal sealed partial class BbSpikeVisitProbe
	{
		const int WindowTicks = 300;
		readonly Guid game;
		readonly int seat;
		readonly uint owner;
		long managerEnd;
		int lawAttempts;
		int ownerServed;
		int provenNone;
		int fallbackCalls;
		Rejections fallbackTotals;
		long fallbackMax;
		Fallback slowestFallback;
		int window = -1;
		int slowCount;
		int dropped;
		int maxTick;
		long max;
		long enqueueMax;
		bool closed;

		internal bool Active { get; private set; }

		internal BbSpikeVisitProbe(string gameUid, int seat, uint owner)
		{
			Guid.TryParse(gameUid, out game);
			this.seat = seat;
			this.owner = owner;
		}

		internal void Begin(bool active)
		{
			Active = active && !closed;
			managerEnd = 0;
			lawAttempts = ownerServed = provenNone = fallbackCalls = 0;
			fallbackTotals = default;
			fallbackMax = 0;
			slowestFallback = default;
			SplitBegin();
		}

		internal void AfterManager() => managerEnd = Stopwatch.GetTimestamp();
		internal void LawAttempt() => lawAttempts++;
		internal void OwnerServed() => ownerServed++;
		internal void ProvenNone() => provenNone++;

		internal void FallbackComplete(long lawStart, long scanStart, long firstMove, uint producer, int field, string actorType,
			int scanned, int build, int far, int resource, int exit, int gap, int spacing)
		{
			var end = Stopwatch.GetTimestamp();
			fallbackCalls++;
			var rejections = new Rejections(scanned, build, far, resource, exit, gap, spacing);
			fallbackTotals = fallbackTotals.Add(rejections);
			var elapsed = end - lawStart;
			if (elapsed <= fallbackMax)
				return;

			fallbackMax = elapsed;
			// A numeric type token avoids retaining a rule or actor in the handoff.
			var actorToken = 2166136261U;
			foreach (var ch in actorType)
				actorToken = unchecked((actorToken ^ ch) * 16777619U);

			slowestFallback = new Fallback(producer, field, actorToken, elapsed, scanStart - lawStart,
				(firstMove == 0 ? end : firstMove) - scanStart, rejections);
		}

		internal static bool IsSlow(int tick, long elapsed, long frequency) => tick > 10 && elapsed >= (frequency + 199) / 200;
		internal static long Microseconds(long elapsed) => elapsed * 1000000 / Stopwatch.Frequency;

		internal void Finish(int tick, long start, long end, long[] marks, int visits, int gc0, int gc2)
		{
			var windowId = tick / WindowTicks;
			if (windowId != window)
			{
				PublishSummary(tick, false);
				window = windowId;
				slowCount = dropped = maxTick = 0;
				max = enqueueMax = 0;
			}

			var elapsed = end - start;
			if (!IsSlow(tick, elapsed, Stopwatch.Frequency))
				return;

			slowCount++;
			if (elapsed > max)
			{
				max = elapsed;
				maxTick = tick;
			}

			var phases = new Phases(marks[0], marks[1], marks[2], marks[3], marks[4], marks[5], marks[6], marks[7], managerEnd);
			var detail = new Detail(game, seat, owner, tick, start, end, phases,
				visits, gc0, gc2, lawAttempts, ownerServed, provenNone, fallbackCalls, fallbackTotals, slowestFallback);
			var enqueueStart = Stopwatch.GetTimestamp();
			if (!BbSpikePublishPump.Offer(detail))
				dropped++;

			enqueueMax = Math.Max(enqueueMax, Stopwatch.GetTimestamp() - enqueueStart);
			SplitPublish(tick, marks);
		}

		void PublishSummary(int tick, bool final)
		{
			if (window >= 0)
				BbSpikePublishPump.Offer(new Summary(game, seat, owner, tick, window, slowCount, dropped, maxTick, max, enqueueMax, final));
		}

		internal void Close(int tick)
		{
			if (closed)
				return;

			closed = true;
			Active = false;
			PublishSummary(tick, true);
		}

		internal readonly record struct Rejections(int Scanned, int Build, int Far, int DockResource, int DockExit, int Gap, int Spacing)
		{
			internal Rejections Add(Rejections b) => new(Scanned + b.Scanned, Build + b.Build, Far + b.Far,
				DockResource + b.DockResource, DockExit + b.DockExit, Gap + b.Gap, Spacing + b.Spacing);
		}

		internal readonly record struct Fallback(uint Producer, int Field, uint Item, long Elapsed, long BeforeScan, long Setup, Rejections Counts);
		internal readonly record struct Phases(long Pre, long Head, long Power, long Economy, long ManagerPrep,
			long ManagerHead, long Queues, long ManagerTail, long ManagerEnd);
		internal readonly record struct Detail(Guid Game, int Seat, uint Owner, int Tick, long Start, long End, Phases Marks,
			int Visits, int Gc0, int Gc2, int Attempts, int OwnerServed, int ProvenNone, int FallbackCalls, Rejections Totals, Fallback Worst);
		internal readonly record struct Summary(Guid Game, int Seat, uint Owner, int Tick, int Window, int Slow,
			int Dropped, int MaxTick, long Max, long EnqueueMax, bool Final);
	}

	// Game.LogicTick drains delayed actions before World.Tick, on the same thread.
	// Publication never captures a World or actor. Separate rings reserve dispose receipts.
	public static partial class BbSpikePublishPump
	{
		const int PublishBudget = 32;
		static readonly Ring<BbSpikeVisitProbe.Detail> Details = new(256);
		static readonly Ring<BbSpikeVisitProbe.Summary> Summaries = new(128);
		static readonly Ring<BbSpikeVisitProbe.Summary> FinalSummaries = new(128);
		static readonly Action Callback = Publish;
		static int producers;
		static int summaryDrops;
		static int finalDrops;
		static bool scheduled;

		public static void Register()
		{
			producers++;
			Schedule();
		}

		public static void Unregister() => producers--;
		internal static bool Offer(BbSpikeVisitProbe.Detail detail) => Details.TryWrite(detail);
		internal static void Offer(BbSpikeVisitProbe.Summary summary)
		{
			if (summary.Final)
			{
				if (!FinalSummaries.TryWrite(summary))
					finalDrops++;
			}
			else if (!Summaries.TryWrite(summary))
				summaryDrops++;
		}

		static void Schedule()
		{
			if (scheduled)
				return;

			scheduled = true;
			Game.RunAfterDelay(50, Callback);
		}

		static void Publish()
		{
			scheduled = false;
			var start = Stopwatch.GetTimestamp();
			var count = 0;
			while (count < PublishBudget && Details.TryRead(out var detail))
			{
				Write(detail);
				count++;
			}

			while (count < PublishBudget && Summaries.TryRead(out var summary))
			{
				Write(summary);
				count++;
			}

			while (count < PublishBudget && FinalSummaries.TryRead(out var final))
			{
				Write(final);
				count++;
			}

			count = PublishSplits(count);
			if (count > 0 || summaryDrops > 0 || finalDrops > 0 || splitDrops > 0)
				Log.Write("debug", $"BB-SPIKE-PUBLISH rows={count} window_dropped={summaryDrops} final_dropped={finalDrops} publish_us={BbSpikeVisitProbe.Microseconds(Stopwatch.GetTimestamp() - start)} split_dropped={splitDrops}");

			summaryDrops = finalDrops = splitDrops = 0;
			if (producers > 0 || !Details.Empty || !Summaries.Empty || !FinalSummaries.Empty || SplitsPending)
				Schedule();
		}

		static void Write(BbSpikeVisitProbe.Detail row)
		{
			var previous = row.Start;
			var mask = 0;
			long Phase(long end, int phase)
			{
				if (end == 0)
					return 0;

				mask |= 1 << phase;
				var elapsed = BbSpikeVisitProbe.Microseconds(end - previous);
				previous = end;
				return elapsed;
			}

			var p = row.Marks;
			var phases = $"tracked_queues_and_pay_samples_us={Phase(p.Pre, 0)} head_us={Phase(p.Head, 1)} power_us={Phase(p.Power, 2)} econ_us={Phase(p.Economy, 3)} " +
				$"manager_prep_us={Phase(p.ManagerPrep, 4)} manager_head_us={Phase(p.ManagerHead, 5)} sweep_us={Phase(p.Queues, 6)} flush_us={Phase(p.ManagerTail, 7)} " +
				$"lane_bc_resume_us={Phase(p.ManagerPrep != 0 && p.ManagerHead == 0 ? p.ManagerEnd : 0, 8)} " +
				$"manager_exit_us={Phase(p.ManagerHead != 0 || p.ManagerPrep == 0 ? p.ManagerEnd : 0, 9)} tail_us={BbSpikeVisitProbe.Microseconds(row.End - previous)}";
			var f = row.Worst;
			var totals = row.Totals;
			Log.Write("debug", $"BB-SPIKE-02 game={row.Game:N} seat={row.Seat} owner={row.Owner} tick={row.Tick} total_us={BbSpikeVisitProbe.Microseconds(row.End - row.Start)} " +
				$"phase_mask={mask} visits={row.Visits} gc0={row.Gc0} gc2={row.Gc2} law_attempts={row.Attempts} flush_owner_served={row.OwnerServed} " +
				$"flush_none_proven={row.ProvenNone} legacy_fallback_calls={row.FallbackCalls} fallback_candidates={totals.Scanned} {phases} " +
				$"fallback_rejected_build={totals.Build} fallback_rejected_far={totals.Far} fallback_rejected_resource={totals.DockResource} " +
				$"fallback_rejected_exit={totals.DockExit} fallback_rejected_gap={totals.Gap} fallback_rejected_spacing={totals.Spacing} " +
				$"worst_producer={f.Producer} worst_field={f.Field} worst_item={f.Item} fallback_us={BbSpikeVisitProbe.Microseconds(f.Elapsed)} " +
				$"before_scan_us={BbSpikeVisitProbe.Microseconds(f.BeforeScan)} first_move_including_setup_us={BbSpikeVisitProbe.Microseconds(f.Setup)} " +
				$"scanned={f.Counts.Scanned} build={f.Counts.Build} far={f.Counts.Far} " +
				$"dock_resource={f.Counts.DockResource} dock_exit={f.Counts.DockExit} gap={f.Counts.Gap} spacing={f.Counts.Spacing}");
		}

		static void Write(BbSpikeVisitProbe.Summary row) =>
			Log.Write("debug", $"BB-SPIKE-WINDOW game={row.Game:N} seat={row.Seat} owner={row.Owner} tick={row.Tick} window={row.Window} final={row.Final} " +
				$"slow_visit_count={row.Slow} accepted={row.Slow - row.Dropped} dropped={row.Dropped} max_tick={row.MaxTick} " +
				$"max_us={BbSpikeVisitProbe.Microseconds(row.Max)} probe_enqueue_max_us={BbSpikeVisitProbe.Microseconds(row.EnqueueMax)}");

		sealed class Ring<T>(int capacity) where T : struct
		{
			readonly T[] rows = new T[capacity];
			int read;
			int count;

			internal bool Empty => count == 0;

			internal bool TryWrite(T row)
			{
				if (count == rows.Length)
					return false;

				rows[(read + count++) % rows.Length] = row;
				return true;
			}

			internal bool TryRead(out T row)
			{
				if (count == 0)
				{
					row = default;
					return false;
				}

				row = rows[read];
				read = (read + 1) % rows.Length;
				count--;
				return true;
			}
		}
	}
}
#endif
