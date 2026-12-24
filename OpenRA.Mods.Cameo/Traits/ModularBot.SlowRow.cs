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

#if CAMEO_DEV_LOGGING
using System;
using System.Diagnostics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// PERF-SLOW-ROW-01 (PERF_SLOW_ROW_03_SPEC_01): one "slow" row per module call >= SlowRowMinUs, DEV builds only, log-only.
	// No state is read by any logic, no order, no RNG, no yaml, no ablation row. utc_ms is read only on the slow path.
	public sealed partial class ModularBot
	{
		public const long SlowRowMinUs = 2000;
		public const long SlowSpanMinUs = 5000;
		public const int SlowRowEarlyCap = 200;
		public const int SlowRowEarlyTick = 10;

		readonly Stopwatch slowClock = Stopwatch.StartNew();

		// LAG-PROBE-01 R3: rows after the first SlowRowEarlyTick ticks have a rolling budget per 300-tick window (SlowRowWindow), so a late spike is
		// never lost to an early burst. The early rows (startup) keep their own lifetime cap.
		readonly SlowRowWindow slowWindow = new();

		// PERF-WARMUP-01: the sim-thread JIT delta of the module call just timed (set by RecordModuleCall, read by RecordSlowCall for the same call).
		(int Methods, long Ticks) lastCallJit;
		long lastPauseUs;
		(long Count, long Bytes) lastTech;
		int slowRowsEarly;
		int slowEarlyOverflow;

		// Called at the DEV module timing site (ModularBot.cs, under moduleLogOn). took = the module call's Stopwatch ticks.
		void RecordSlowCall(IBotTick t, long took, GcStamp gcStart, int tick)
		{
			var us = took * 1000000L / Stopwatch.Frequency;
			if (us < SlowRowMinUs)
				return;

			var early = tick <= SlowRowEarlyTick;
			if (early)
			{
				if (slowRowsEarly >= SlowRowEarlyCap)
				{
					slowEarlyOverflow++;
					return;
				}

				slowRowsEarly++;
			}
			else if (!slowWindow.Admit(tick, us))
				return;

			if (decisionHub?.Decisions.Enabled != true)
				return;

			var gc = gcStart.DeltaCounts();
			var jit = lastCallJit;
			var row = BotDecisionLine.Begin("slow", tick, ModuleLabel(t))
				.Int("seat", moduleLogSeat)
				.Long("us", us)
				.Long("utc_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
				.Int("gc0", gc.Gen0)
				.Int("gc1", gc.Gen1)
				.Int("gc2", gc.Gen2)
				.Long("gc_pause_us", lastPauseUs)
				.Long("tech_scans", lastTech.Count)
				.Long("tech_scan_b", lastTech.Bytes)
				.Int("jit_methods", jit.Methods)
				.Long("jit_us", jit.Ticks / (TimeSpan.TicksPerMillisecond / 1000))
				.Bool("early", early);

			// M6_TIME_SPANS_01: a module that keeps named spans adds them (span_<part>_us) when this call took SlowSpanMinUs or more.
			if (us >= SlowSpanMinUs && t is IBotDevSpans split)
				for (var i = 0; i < split.DevSpans.Count; i++)
					row.Long(split.DevSpans.Key(i), split.DevSpans.Us(i));

			decisionHub.Decisions.Commit(row);
		}

		// Game end (ModularBot.FlushModuleTiming, called from BotRoundRobinScheduler.GameOver for registered family bots only).
		// Written once per bot, always, so a missing slow_cap row means the flush never ran (game killed or a classic bot).
		void WriteSlowCap(int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("slow_cap", tick, "modular_bot")
				.Int("seat", moduleLogSeat)
				.Int("cap", SlowRowWindow.SmallCap + SlowRowWindow.BigCap)
				.Int("window_ticks", SlowRowWindow.WindowTicks)
				.Int("small_cap", SlowRowWindow.SmallCap)
				.Int("big_cap", SlowRowWindow.BigCap)
				.Long("big_us", SlowRowWindow.BigUs)
				.Int("early_cap", SlowRowEarlyCap)
				.Int("rows", slowWindow.Admitted)
				.Int("early_rows", slowRowsEarly)
				.Int("overflow", slowWindow.Dropped)
				.Int("early_overflow", slowEarlyOverflow));
		}

		// Wall clock since this bot was created (world load). Read by the series row only.
		long SlowWallMs => slowClock.ElapsedMilliseconds;
	}
}
#endif
