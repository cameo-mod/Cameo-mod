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
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Dev
{
	/// <summary>
	/// BOT-DECISION-LOG-01 WP1 development sink. One JSONL file per game under the Logs folder, created
	/// exclusively (never truncated), written through the existing async AiLogFileAppender queue.
	/// Starts only on the host, in a live regular game, when the Advanced checkbox is enabled.
	/// Records: header (once), seat (per player), switch (per configuration switch), state (every 300 ticks),
	/// decision, error (a source that threw; it is skipped from then on), gap (batches refused by the shared queue), end.
	/// Lines are gathered per world tick and written as one batch. A source exception never reaches the simulation.
	/// </summary>
	public sealed class BotDecisionLogSinkDev : IBotDecisionSink
	{
		const string ModArg = "Cameo.ModSha";
		const string EngineArg = "Cameo.EngineSha";
		const string ReplayArg = "Cameo.ReplayName";

		readonly AiLogFileAppender appender;
		readonly List<IBotDecisionSource> sources = new();
		readonly HashSet<IBotDecisionSource> faulted = new();
		readonly StringBuilder pending = new();
#if CAMEO_DEV_LOGGING
		sealed class SortieBatch
		{
			public long Pending;
			public long Accepted;
			public long Refused;
		}

		readonly Dictionary<string, SortieBatch> sortieBatches = new();
#endif
		long lineSeq; // BDL-ALL-02: "seq" of every written line
		// BDL-HARDEN-02: dump_id counter, one reusable dump buffer (dumps never nest), wall-clock ticks for the tick record.
		long dumpSeq;
		readonly DumpBuffer dumpBuffer = new();
		long serializeTicks;
		long lastFlushTicks;
		bool inTick; // true from the start of Tick to the tick record: commits there are inside sink_tick_us
		int pendingLines;
		int refusedBatches;
		int refusedLines;
		int refusedGapRecords;
		// M0-c: refusedBatches/refusedLines restart at 0 after every accepted batch (they describe the gap row in flight), so the end row
		// read 0 after a refusal streak had ended. These two run for the whole game and never reset.
		long refusedBatchesTotal;
		long refusedLinesTotal;
		long nextGapSeq;
		bool headerWritten;
		bool finished;
		int lastTick;
		string scorecardStart;

		internal bool ScorecardHeaderWritten { get; private set; }

		internal void SetScorecardStart(string startedUtc) => scorecardStart = startedUtc;

		BotDecisionLogSinkDev(AiLogFileAppender appender)
		{
			this.appender = appender;
		}

		public bool Enabled => true;

		public static void Capture(World world) =>
			CameoTelemetry.Capture(world, static () => !(Game.ModData?.GetSettings<CameoDebugSettings>()?.BotDecisionLog != true));

		/// <summary>Return a sink only when the DEV switch is on and this is a live host game; otherwise null (the release path).</summary>
		public static BotDecisionLogSinkDev TryStart(World world)
		{
			if (!CameoTelemetry.Enabled(world)
				|| world.Type != WorldType.Regular || world.IsReplay || world.IsLoadingGameSave || !Game.IsHost)
				return null;

			var session = Guid.NewGuid().ToString("N");
			var name = "cameo-bot-decision-" + session + ".jsonl";
			var appender = new AiLogFileAppender(name, "bot-decision");
			Directory.CreateDirectory(Path.GetDirectoryName(appender.FilePath));
			using (new FileStream(appender.FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
			return new BotDecisionLogSinkDev(appender);
		}

		/// <summary>
		/// Keeps the source. After the header has been written, a late source gets its switches at once, so no module is
		/// lost to registration order.
		/// </summary>
		public void Register(IBotDecisionSource source)
		{
			ArgumentNullException.ThrowIfNull(source);
			sources.Add(source);
			if (headerWritten && !finished)
				CallSource(source, lastTick, (s, k) => s.DescribeSwitches(k, lastTick));
		}

		public void Commit(BotDecisionLine line)
		{
			if (finished)
				return;

			var started = System.Diagnostics.Stopwatch.GetTimestamp();
#if CAMEO_DEV_LOGGING
			if (line.SortieKind != null)
			{
				if (!sortieBatches.TryGetValue(line.SortieKind, out var batch))
					sortieBatches.Add(line.SortieKind, batch = new SortieBatch());
				batch.Pending++;
			}
#endif
			pending.Append(line.Build(++lineSeq)).Append('\n');
			if (!inTick)
				serializeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
			pendingLines++;
		}

		/// <summary>Called once per world tick by the installer. Writes the header on the first tick, then state every 300 ticks.</summary>
		public void Tick(World world)
		{
			if (finished)
				return;

			var tick = world.WorldTick;
			var tickStart = System.Diagnostics.Stopwatch.GetTimestamp();
			inTick = true;
			lastTick = tick;
			if (!headerWritten)
			{
				headerWritten = true;
				try
				{
					WriteHeader(world, tick);
				}
				catch (Exception e)
				{
					RecordError("decision_log", tick, e);
				}
			}

			if (tick > 0 && tick % BotDecisionLogSchema.StatePeriodTicks == 0)
				foreach (var source in sources.ToArray())
					CallSource(source, tick, (s, k) => s.DescribeState(k, tick));

			// BDL-HARDEN-02: sink_tick_us = this tick's header and dumps; serialization_us = building this tick's lines so far;
			// flush_us = the write of the previous batch (this batch is written after this record).
			Commit(BotDecisionLine.Begin("tick", tick, "decision_log")
				.Long("sink_tick_us", Micros(System.Diagnostics.Stopwatch.GetTimestamp() - tickStart))
				.Long("serialization_us", Micros(serializeTicks))
				.Long("flush_us", Micros(lastFlushTicks)));
			serializeTicks = 0; // the next tick's serialization_us counts only what is committed between tick records (outside Tick)
			inTick = false;
			Flush(tick, finalRecord: false);
		}

		/// <summary>Called at game over, before the shared queue is flushed: writes the end record and the last batch.</summary>
		public void Finish(int tick)
		{
			if (finished)
				return;

#if CAMEO_DEV_LOGGING
			foreach (var source in sources)
				if (source is UnitBuilderBotModuleCA { HasArmyCapture: true } builder)
					CallSource(builder, tick, (_, sink) => builder.FinishArmyCapture(sink, tick));
#endif

			// M0-c: the end row carries the whole-game totals of this sink and the shared queue's counters (all writers), so a read of the end
			// row alone shows whether the log lost anything. The old two fields are kept as they were.
#if CAMEO_DEV_LOGGING
			// A readable end record proves acceptance of its own batch. After drain,
			// count physical rows by topic. Accepted minus written is worker loss.
			foreach (var pair in sortieBatches)
			{
				var batch = pair.Value;
				Commit(BotDecisionLine.Begin("end_count", tick, "air_sortie")
					.Str("record_kind", pair.Key).Long("submitted", batch.Accepted + batch.Pending + batch.Refused)
					.Long("accepted", batch.Accepted + batch.Pending).Long("refused_by_sink", batch.Refused));
			}
#endif
			var hasQueueStats = AiLogWriteQueue.TryGetSharedStats(out var queueStats);
			Commit(BotDecisionLine.Begin("end", tick, "decision_log")
				.Int("refused_batches", refusedBatches)
				.Int("refused_lines", refusedLines)
				.Long("refused_batches_total", refusedBatchesTotal)
				.Long("refused_lines_total", refusedLinesTotal)
				.Bool("queue_stats", hasQueueStats)
				.Long("queue_dropped", queueStats.Dropped)
				.Long("queue_failed", queueStats.Failed)
				.Long("queue_peak_pending", queueStats.PeakPending)
				.Long("queue_peak_pending_chars", queueStats.PeakPendingChars)
				.Long("queue_sink_calls", queueStats.SinkCalls)
				.Long("queue_merged", queueStats.Merged));
			finished = true;
			Flush(tick, finalRecord: true);
		}

		void WriteHeader(World world, int tick)
		{
			var uid = world.LobbyInfo?.GlobalSettings.GameUid ?? string.Empty;
			var mod = CameoDevArgs.Value(ModArg);
			var engine = CameoDevArgs.Value(EngineArg);
			var replay = CameoDevArgs.Value(ReplayArg);

			var header = BotDecisionLine.Begin("header", tick)
				.Str("game_uid", uid)
				.Str("map_title", world.Map.Title)
				.Str("map_uid", world.Map.Uid)
				.Long("seed", world.LobbyInfo.GlobalSettings.RandomSeed)
				.Str("mod_sha", mod)
				.Str("engine_sha", engine)
				.Str("sha_source", mod == null || engine == null ? "missing_arg" : "arg")
				.Str("replay_name", replay)
				.Int("seat_count", world.Players.Length);
			if (scorecardStart != null)
				header.Str("started_utc", scorecardStart);
			Commit(header);
			ScorecardHeaderWritten = scorecardStart != null;

			for (var i = 0; i < world.Players.Length; i++)
			{
				var p = world.Players[i];
				Commit(BotDecisionLine.Begin("seat", tick)
					.Int("index", i)
					.Str("name", p.PlayerName)
					.Str("faction", p.Faction?.InternalName)
					.Bool("non_combatant", p.NonCombatant));
			}

			Commit(BotDecisionLine.Begin("switch", tick, "decision_log")
				.Str("name", AblationIds.BotDecisionLog)
				.Str("value", "on"));

			foreach (var source in sources.ToArray())
				CallSource(source, tick, (s, k) => s.DescribeSwitches(k, tick));
		}

		/// <summary>
		/// Calls one module's record method. A throw is logged once as an error record and the module is skipped from then on,
		/// so a provider bug cannot reach the simulation thread.
		/// </summary>
		void CallSource(IBotDecisionSource source, int tick, Action<IBotDecisionSource, IBotDecisionSink> call)
		{
			if (faulted.Contains(source))
				return;

			// The dump writes into a buffer: every row carries its dump_id, and one "dump" row carries the dump's time (dump_us).
			var id = ++dumpSeq;
			var rows = dumpBuffer;
			rows.Lines.Clear();
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			Exception failure = null;
			try
			{
				call(source, rows);
			}
			catch (Exception e)
			{
				failure = e;
			}

			var us = Micros(System.Diagnostics.Stopwatch.GetTimestamp() - started);
			foreach (var row in rows.Lines)
			{
				row.Long("dump_id", id);
				Commit(row);
			}

			Commit(BotDecisionLine.Begin("dump", tick, ModuleIdOf(source))
				.Long("dump_id", id)
				.Int("rows", rows.Lines.Count)
				.Long("dump_us", us));

			if (failure != null)
			{
				faulted.Add(source);
				RecordError(ModuleIdOf(source), tick, failure);
			}
		}

		static long Micros(long ticks) => ticks * 1_000_000 / System.Diagnostics.Stopwatch.Frequency;

		/// <summary>Holds one dump's rows until the dump has been timed. A source sees this as its sink during its own dump.</summary>
		sealed class DumpBuffer : IBotDecisionSink
		{
			readonly List<BotDecisionLine> lines = new();

			public List<BotDecisionLine> Lines => lines;
			public bool Enabled => true;
			public void Register(IBotDecisionSource source) { }

			public void Commit(BotDecisionLine line)
			{
				if (line != null)
					lines.Add(line);
			}
		}

		void RecordError(string module, int tick, Exception e)
		{
			Log.Write("debug", $"BOT-DECISION-LOG: {module} failed at tick {tick}: {e.GetType().Name}");
			Commit(BotDecisionLine.Begin("error", tick, module)
				.Str("error", e.GetType().Name + ": " + e.Message));
		}

		static string ModuleIdOf(IBotDecisionSource source)
		{
			try
			{
				return source.ModuleId ?? "unknown";
			}
			catch (Exception)
			{
				return "unknown";
			}
		}

		/// <summary>
		/// One batch per call. A batch the shared queue refuses is counted; the next accepted batch starts with a gap record
		/// that reports the refused batches and lines, so the file never has a silent hole.
		/// </summary>
		void Flush(int tick, bool finalRecord)
		{
			if (pendingLines == 0 && refusedBatches == 0)
				return;

			var text = new StringBuilder();
			if (refusedBatches > 0)
				text.Append(BotDecisionLine.Begin("gap", tick, "decision_log")
					.Int("refused_batches", refusedBatches)
					.Int("refused_lines", refusedLines)
					.Int("refused_gap_records", refusedGapRecords)
					.Build(nextGapSeq)).Append('\n');
			text.Append(pending);

			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			var result = appender.TryAppend(text.ToString(), tick, out _, finalRecord);
			lastFlushTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
#if CAMEO_DEV_LOGGING
			foreach (var batch in sortieBatches.Values)
			{
				if (result == AiLogAppendResult.Appended)
					batch.Accepted += batch.Pending;
				else
					batch.Refused += batch.Pending;
				batch.Pending = 0;
			}
#endif
			if (result == AiLogAppendResult.Appended)
			{
				refusedBatches = 0;
				refusedLines = 0;
				refusedGapRecords = 0;
				nextGapSeq = 0;
			}
			else
			{
				if (refusedBatches > 0)
					refusedGapRecords++;

				refusedBatches++;
				refusedLines += pendingLines;
				refusedBatchesTotal++;
				refusedLinesTotal += pendingLines;
				// Reserve the prefix number before the next batch can commit any lines.
				nextGapSeq = ++lineSeq;
			}

			pending.Clear();
			pendingLines = 0;
		}
	}
}
