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
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Text;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// LAG-PROBE-01 (R2, DEV only): what the lag RCA of the 2026-12-10 playtest could not see. Per world tick it measures the wall time since the previous
	// tick (the same period the AdaptiveGameSpeed controller feeds on), next to the sim-only time of the previous World.Tick (Game.LastWorldTickTimeMs),
	// the last render, flip and tick_time samples of the engine's PerfHistory, the GC pause time and collection counts, and the controller's scale and EMA.
	// It writes two row kinds into the bot decision log (Logs/cameo-bot-decision-*.jsonl):
	//   frame  one row per 300 ticks: period mean/max, time over what the pacing expects, hitch counts, sim/render/flip maxima, GC deltas, scale and EMA range.
	//   hitch  one row per tick whose period is 20 ms or more above the expected one, at most 16 per window (a rolling cap, never used up for good).
	// ALLOC-GC-01 batch 0 (b, c) adds two more row kinds:
	//   gc_config  one row when the log comes on: server GC, latency mode and the runtime's GC configuration variables (keys in ordinal order).
	//   gc2        one row per gen2 collection, from the runtime's record of the last full-blocking and the last background GC: index, generation,
	//              compacted, concurrent, both pause durations, promoted bytes, memory load and its high-load threshold. A gen2 the record no longer
	//              shows (two of one kind between two looks) is counted in a gc2 row of kind "unmatched", never dropped silently.
	// GC-PAUSE-PHASES-01 adds one row kind and five fields:
	//   gc_ev      the runtime's GC events around a long stop (see GcPhaseTapDev): suspend begin/end, restart begin/end, GC start/end, and heap
	//              statistics (GC handles, sync blocks) every 10 seconds. The collector's phase times are not in it.
	//   gc2        also carries gen0_kb, gen1_kb, gen2_kb, loh_kb and poh_kb: the generation sizes after the collection.
	// Observation only: it reads clocks and counters, writes rows, and changes nothing in the game (no order, no RNG, no trait state). The official build has
	// no Dev assembly, so no trait, no row and no cost. Cost when on: one Stopwatch read, 3 GC counter reads and 3 dictionary lookups per tick; while a gen2
	// is unmatched, two GC.GetGCMemoryInfo reads every GcLookTicks ticks.
	[TraitLocation(SystemActors.World)]
	[Desc("Development-only frame probe (LAG-PROBE-01, ALLOC-GC-01 batch 0): frame, hitch, gc_config and gc2 rows in the bot decision log. Observation only.")]
	public sealed class FrameProbeDevInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new FrameProbeDev();
	}

	public sealed class FrameProbeDev : ITick, IWorldLoaded, IGameOver
	{
		readonly FrameProbeWindow window = new();

		CameoLogHub hub;
		AdaptiveGameSpeed adaptive;
		bool logOn;
		bool adaptiveSeen;
		long lastStamp;
		int windowId = -1;

		// GC readings at the previous tick (hitch rows) and at the start of the window (frame rows).
		long pausePrev;
		int gen0Prev;
		int gen1Prev;
		int gen2Prev;
		long pauseWin;
		int gen0Win;
		int gen1Win;
		int gen2Win;
		long allocWin;

		// ALLOC-GC-01 batch 0 (b): the gen2 rows. A background gen2 is counted by GC.CollectionCount(2) when it starts and shows in
		// GC.GetGCMemoryInfo(GCKind.Background) only when it ends, so a count change opens a pending look that repeats every GcLookTicks ticks
		// until rows match the count, or GcGiveUpTicks pass (then one "unmatched" row carries the difference).
		internal const int GcLookTicks = 5;
		internal const int GcGiveUpTicks = 600;

		// GC-PAUSE-PHASES-01: gc_ev rows written per tick at most.
		internal const int GcEventRowsPerTick = 32;
		bool gcConfigWritten;
		int gen2Matched;
		int gen2PendingSince = -1;
		long blockingIndexWritten;
		long backgroundIndexWritten;

		static long Us(double ms) => (long)Math.Round(ms * 1000.0);

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			adaptive = world.WorldActor.TraitOrDefault<AdaptiveGameSpeed>();
		}

		void ITick.Tick(Actor self)
		{
			var world = self.World;
			if (!logOn)
			{
				// The decision sink is installed when the log is switched on for the game; look again every 30 ticks until it is.
				if (world.WorldTick % 30 != 0 || hub?.Decisions.Enabled != true)
					return;

				logOn = true;

				// GC-PAUSE-PHASES-01: listen to the runtime's GC events from here on (one listener per process; a second call only empties its queue).
				GcPhaseTapDev.Start();
			}

			// The probe is about live pacing: not a replay, not a save being loaded, not a shellmap.
			if (world.Type != WorldType.Regular || world.IsReplay || world.IsLoadingGameSave)
			{
				lastStamp = 0;
				return;
			}

			DrainGcEvents(world.WorldTick);

			var now = Stopwatch.GetTimestamp();
			var pause = GC.GetTotalPauseDuration().Ticks;
			var gen0 = GC.CollectionCount(0);
			var gen1 = GC.CollectionCount(1);
			var gen2 = GC.CollectionCount(2);
			var tick = world.WorldTick;
			var id = tick / FrameProbeWindow.WindowTicks;

			if (!gcConfigWritten)
				EmitGcConfig(tick, gen2);
			else if (gen2 > gen2Matched)
			{
				if (gen2PendingSince < 0)
					gen2PendingSince = tick;

				if ((tick - gen2PendingSince) % GcLookTicks == 0)
					LookForGen2(tick, gen2, false);
			}

			if (lastStamp == 0)
			{
				// First sample, or the first one after a stretch the probe skipped: no period to measure yet.
				lastStamp = now;
				windowId = id;
				StartWindow(pause, gen0, gen1, gen2);
				SavePrev(pause, gen0, gen1, gen2);
				return;
			}

			var periodMs = (now - lastStamp) * 1000.0 / Stopwatch.Frequency;
			lastStamp = now;

			if (id != windowId)
			{
				EmitWindow(tick, pause, gen0, gen1, gen2);
				windowId = id;
				window.Reset();
				StartWindow(pause, gen0, gen1, gen2);
			}

			adaptiveSeen = adaptive != null && adaptive.DevPacingActive;
			var scale = adaptiveSeen ? adaptive.DevScale : 1f;
			var ema = adaptiveSeen ? adaptive.DevEmaPeriodMs : 0f;
			var sample = new FrameSample(
				periodMs,
				world.Timestep * (double)scale,
				Game.LastWorldTickTimeMs,
				PerfHistory.Items["render"].LastValue,
				PerfHistory.Items["render_flip"].LastValue,
				PerfHistory.Items["tick_time"].LastValue,
				scale,
				ema);

			if (window.Add(sample) && window.AdmitHitchRow())
				EmitHitch(tick, sample, pause - pausePrev, gen0 - gen0Prev, gen1 - gen1Prev, gen2 - gen2Prev);

			SavePrev(pause, gen0, gen1, gen2);
		}

		void IGameOver.GameOver(World world)
		{
			if (!logOn)
				return;

			// A gen2 still pending at game over gets its rows now (Fable N2): one last look, and whatever it cannot match is one "unmatched" row.
			var gen2Final = GC.CollectionCount(2);
			if (gcConfigWritten && gen2Final > gen2Matched)
			{
				if (gen2PendingSince < 0)
					gen2PendingSince = world.WorldTick;

				LookForGen2(world.WorldTick, gen2Final, true);
			}

			// The last, partial window.
			EmitWindow(world.WorldTick, GC.GetTotalPauseDuration().Ticks, GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
			window.Reset();
			logOn = false;
		}

		void StartWindow(long pause, int gen0, int gen1, int gen2)
		{
			pauseWin = pause;
			gen0Win = gen0;
			gen1Win = gen1;
			gen2Win = gen2;
			allocWin = GC.GetTotalAllocatedBytes(false);
		}

		void SavePrev(long pause, int gen0, int gen1, int gen2)
		{
			pausePrev = pause;
			gen0Prev = gen0;
			gen1Prev = gen1;
			gen2Prev = gen2;
		}

		void EmitHitch(int tick, in FrameSample s, long pauseDelta, int g0, int g1, int g2)
		{
			// 100 ns GC ticks to microseconds: / 10.
			var line = BotDecisionLine.Begin("hitch", tick, "frame_probe")
				.Long("period_us", Us(s.PeriodMs))
				.Long("expected_us", Us(s.ExpectedMs))
				.Long("sim_ms", (long)s.SimMs)
				.Long("render_us", Us(s.RenderMs))
				.Long("flip_us", Us(s.FlipMs))
				.Long("tick_time_us", Us(s.TickTimeMs))
				.Long("gc_pause_us", pauseDelta / 10)
				.Int("gc0", g0)
				.Int("gc1", g1)
				.Int("gc2", g2)
				.Int("scale_x100", (int)Math.Round(s.Scale * 100.0))
				.Long("ema_us", Us(s.EmaMs))
				.Bool("adapt", adaptiveSeen)
				.Long("run_ms", Game.RunTime)
				.Long("utc_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

			// A pause with no collection counted (the 2026-12-10 spikes: 294 to 531 ms, g0/g1/g2 all +0) is either the blocking end of a background gen2
			// that was counted earlier or slow thread suspension. The runtime's own record of the latest GC tells which: its index, generation, whether it
			// was concurrent, its two pause durations, the heap size and the pinned and finalization-pending counts. Read only when a pause was seen.
			if (pauseDelta > 0)
			{
				var info = GC.GetGCMemoryInfo(GCKind.Any);
				var pauses = info.PauseDurations;
				line.Long("gc_idx", info.Index)
					.Int("gc_gen", info.Generation)
					.Bool("gc_conc", info.Concurrent)
					.Bool("gc_compacted", info.Compacted)
					.Long("gc_pause1_us", pauses.Length > 0 ? pauses[0].Ticks / 10 : 0)
					.Long("gc_pause2_us", pauses.Length > 1 ? pauses[1].Ticks / 10 : 0)
					.Long("gc_heap_mb", info.HeapSizeBytes >> 20)
					.Long("gc_pinned", info.PinnedObjectsCount)
					.Long("gc_fin_pending", info.FinalizationPendingCount);
			}

			hub.Decisions.Commit(line);
		}

		void EmitWindow(int tick, long pause, int gen0, int gen1, int gen2)
		{
			if (window.Ticks == 0 && window.Gaps == 0)
				return;

			var n = Math.Max(1, window.Ticks);
			hub.Decisions.Commit(BotDecisionLine.Begin("frame", tick, "frame_probe")
				.Int("win_ticks", window.Ticks)
				.Int("gaps", window.Gaps)
				.Long("gap_max_ms", (long)window.GapMaxMs)
				.Long("period_mean_us", Us(window.PeriodSumMs / n))
				.Long("period_max_us", Us(window.PeriodMaxMs))
				.Long("over_expected_ms", (long)Math.Round(window.OverExpectedSumMs))
				.Int("hitches", window.Hitches)
				.Int("hitch_rows", window.HitchRows)
				.Int("hitch_dropped", window.HitchRowsDropped)
				.Int("n_gt100", window.Over100)
				.Int("n_gt250", window.Over250)
				.Long("sim_sum_ms", (long)window.SimSumMs)
				.Long("sim_max_ms", (long)window.SimMaxMs)
				.Long("render_mean_us", Us(window.RenderSumMs / n))
				.Long("render_max_us", Us(window.RenderMaxMs))
				.Long("flip_max_us", Us(window.FlipMaxMs))
				.Long("tick_time_max_us", Us(window.TickTimeMaxMs))
				.Long("gc_pause_us", (pause - pauseWin) / 10)
				.Int("gc0", gen0 - gen0Win)
				.Int("gc1", gen1 - gen1Win)
				.Int("gc2", gen2 - gen2Win)
				.Long("gc_pause_cum_us", pause / 10)
				.Long("alloc_kb", (GC.GetTotalAllocatedBytes(false) - allocWin) >> 10)
				.Long("heap_mb", GC.GetTotalMemory(false) >> 20)
				.Int("scale_x100_min", window.Ticks == 0 ? 0 : (int)Math.Round(window.ScaleMin * 100.0))
				.Int("scale_x100_max", (int)Math.Round(window.ScaleMax * 100.0))
				.Long("ema_max_us", Us(window.EmaMaxMs))
				.Bool("adapt", adaptiveSeen)
				.Long("run_ms", Game.RunTime)
				.Long("utc_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
		}

		// ALLOC-GC-01 batch 0 (c): the GC settings the game runs with, once, when the log comes on. The gen2 count and the last full-blocking and
		// background indices at that moment are the baseline of the gc2 rows (the load-time collections are before it and are not rowed).
		void EmitGcConfig(int tick, int gen2)
		{
			gcConfigWritten = true;
			gen2Matched = gen2;
			blockingIndexWritten = GC.GetGCMemoryInfo(GCKind.FullBlocking).Index;
			backgroundIndexWritten = GC.GetGCMemoryInfo(GCKind.Background).Index;

			var variables = GC.GetConfigurationVariables();
			var keys = new List<string>(variables.Keys);
			keys.Sort(StringComparer.Ordinal);
			var text = new StringBuilder();
			foreach (var key in keys)
			{
				if (text.Length > 0)
					text.Append(';');

				text.Append(key).Append('=').Append(Convert.ToString(variables[key], CultureInfo.InvariantCulture));
			}

			hub.Decisions.Commit(BotDecisionLine.Begin("gc_config", tick, "frame_probe")
				.Bool("server_gc", GCSettings.IsServerGC)
				.Str("latency", GCSettings.LatencyMode.ToString())
				.Str("vars", text.ToString())
				.Int("gen2_at_start", gen2)
				.Long("blocking_idx_at_start", blockingIndexWritten)
				.Long("background_idx_at_start", backgroundIndexWritten)
				.Long("run_ms", Game.RunTime));
		}

		// ALLOC-GC-01 batch 0 (b): one look at the runtime's record of the last full-blocking and the last background GC. Each index not yet rowed
		// becomes one gc2 row. When rows match the gen2 count the look ends; after GcGiveUpTicks (or at game over) the rest is one "unmatched" row.
		// lag_ticks counts from when the look opened, so a second gen2 that starts while one is pending shows an overstated lag (Fable N1);
		// gc_idx and run_ms place each collection exactly.
		void LookForGen2(int tick, int gen2, bool final)
		{
			var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
			if (blocking.Index > blockingIndexWritten)
			{
				blockingIndexWritten = blocking.Index;
				EmitGen2(tick, "blocking", blocking);
			}

			var background = GC.GetGCMemoryInfo(GCKind.Background);
			if (background.Index > backgroundIndexWritten)
			{
				backgroundIndexWritten = background.Index;
				EmitGen2(tick, "background", background);
			}

			if (gen2Matched >= gen2)
			{
				gen2Matched = gen2;
				gen2PendingSince = -1;
				return;
			}

			if (!final && tick - gen2PendingSince < GcGiveUpTicks)
				return;

			hub.Decisions.Commit(BotDecisionLine.Begin("gc2", tick, "frame_probe")
				.Str("gc_kind", "unmatched")
				.Int("missing", gen2 - gen2Matched)
				.Int("lag_ticks", tick - gen2PendingSince)
				.Long("run_ms", Game.RunTime));
			gen2Matched = gen2;
			gen2PendingSince = -1;
		}

		// GC-PAUSE-PHASES-01: size of one generation after the collection, in KB (0 = gen0, 1 = gen1, 2 = gen2, 3 = large objects, 4 = pinned). -1: not reported.
		static long GenKb(GCMemoryInfo info, int generation)
		{
			var generations = info.GenerationInfo;
			return generation < generations.Length ? generations[generation].SizeAfterBytes >> 10 : -1;
		}

		// GC-PAUSE-PHASES-01: the runtime's own GC events, taken by GcPhaseTapDev on its listener thread and written here on the game thread, at most
		// GcEventRowsPerTick per tick. The tap passes only the events of a stop of 20 ms or more and one heap statistics
		// event per 10 seconds, so a normal tick writes nothing.
		void DrainGcEvents(int tick)
		{
			for (var i = 0; i < GcEventRowsPerTick && GcPhaseTapDev.TryTake(out var row); i++)
				hub.Decisions.Commit(BotDecisionLine.Begin("gc_ev", tick, "frame_probe")
					.Int("ev", row.Id)
					.Str("name", row.Name)
					.Long("ev_utc_us", row.UtcUs)
					.Long("os_thread", row.Thread)
					.Long("stop_us", row.StopUs)
					.Str("data", row.Data)
					.Long("run_ms", Game.RunTime));
		}

		void EmitGen2(int tick, string kind, GCMemoryInfo info)
		{
			gen2Matched++;
			var pauses = info.PauseDurations;

			// Read when the row is written, lag_ticks after the collection was first pending: a working set far below the private
			// bytes means the process was partly paged out (PERF-N4, the t=7709 gen2 pause).
			using var process = Process.GetCurrentProcess();
			hub.Decisions.Commit(BotDecisionLine.Begin("gc2", tick, "frame_probe")
				.Str("gc_kind", kind)
				.Long("gc_idx", info.Index)
				.Int("gc_gen", info.Generation)
				.Bool("gc_compacted", info.Compacted)
				.Bool("gc_conc", info.Concurrent)
				.Long("gc_pause1_us", pauses.Length > 0 ? pauses[0].Ticks / 10 : 0)
				.Long("gc_pause2_us", pauses.Length > 1 ? pauses[1].Ticks / 10 : 0)
				.Long("promoted_kb", info.PromotedBytes >> 10)
				.Long("mem_load_mb", info.MemoryLoadBytes >> 20)
				.Long("high_load_mb", info.HighMemoryLoadThresholdBytes >> 20)
				.Long("total_avail_mb", info.TotalAvailableMemoryBytes >> 20)
				.Long("gc_heap_mb", info.HeapSizeBytes >> 20)
				.Long("gen0_kb", GenKb(info, 0))
				.Long("gen1_kb", GenKb(info, 1))
				.Long("gen2_kb", GenKb(info, 2))
				.Long("loh_kb", GenKb(info, 3))
				.Long("poh_kb", GenKb(info, 4))
				.Long("working_set_mb", process.WorkingSet64 >> 20)
				.Long("private_mb", process.PrivateMemorySize64 >> 20)
				.Int("lag_ticks", tick - gen2PendingSince)
				.Long("run_ms", Game.RunTime));
		}
	}
}
