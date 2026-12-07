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
	/// Starts only on the host, in a live regular game, when the DEV host switch Cameo.BotDecisionLog=True is passed.
	/// Records: header (once), seat (per player), switch (per configuration switch), state (every 300 ticks),
	/// decision, error (a source that threw; it is skipped from then on), gap (batches refused by the shared queue), end.
	/// Lines are gathered per world tick and written as one batch. A source exception never reaches the simulation.
	/// </summary>
	public sealed class BotDecisionLogSinkDev : IBotDecisionSink
	{
		public const string SwitchArg = "Cameo.BotDecisionLog";
		const string ModArg = "Cameo.ModSha";
		const string EngineArg = "Cameo.EngineSha";
		const string ReplayArg = "Cameo.ReplayName";

		readonly AiLogFileAppender appender;
		readonly List<IBotDecisionSource> sources = new();
		readonly HashSet<IBotDecisionSource> faulted = new();
		readonly StringBuilder pending = new();
		long lineSeq; // BDL-ALL-02: "seq" of every written line
		int pendingLines;
		int refusedBatches;
		int refusedLines;
		int refusedGapRecords;
		long nextGapSeq;
		bool headerWritten;
		bool finished;
		int lastTick;

		BotDecisionLogSinkDev(AiLogFileAppender appender)
		{
			this.appender = appender;
		}

		public bool Enabled => true;

		/// <summary>Return a sink only when the DEV switch is on and this is a live host game; otherwise null (the release path).</summary>
		public static BotDecisionLogSinkDev TryStart(World world)
		{
			if (!CameoDevArgs.IsEnabled(SwitchArg)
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

			pending.Append(line.Build(++lineSeq)).Append('\n');
			pendingLines++;
		}

		/// <summary>Called once per world tick by the installer. Writes the header on the first tick, then state every 300 ticks.</summary>
		public void Tick(World world)
		{
			if (finished)
				return;

			var tick = world.WorldTick;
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

			Flush(tick, finalRecord: false);
		}

		/// <summary>Called at game over, before the shared queue is flushed: writes the end record and the last batch.</summary>
		public void Finish(int tick)
		{
			if (finished)
				return;

			Commit(BotDecisionLine.Begin("end", tick, "decision_log")
				.Int("refused_batches", refusedBatches)
				.Int("refused_lines", refusedLines));
			finished = true;
			Flush(tick, finalRecord: true);
		}

		void WriteHeader(World world, int tick)
		{
			var uid = world.LobbyInfo?.GlobalSettings.GameUid ?? string.Empty;
			var mod = CameoDevArgs.Value(ModArg);
			var engine = CameoDevArgs.Value(EngineArg);
			var replay = CameoDevArgs.Value(ReplayArg);

			Commit(BotDecisionLine.Begin("header", tick)
				.Str("game_uid", uid)
				.Str("map_title", world.Map.Title)
				.Str("map_uid", world.Map.Uid)
				.Long("seed", world.LobbyInfo.GlobalSettings.RandomSeed)
				.Str("mod_sha", mod)
				.Str("engine_sha", engine)
				.Str("sha_source", mod == null || engine == null ? "missing_arg" : "arg")
				.Str("replay_name", replay)
				.Int("seat_count", world.Players.Length));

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

			// The dump writes into a buffer, so every row of this dump can carry the time the dump took ("dump_us").
			var rows = new DumpBuffer();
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
				row.Long("dump_us", us);
				Commit(row);
			}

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

			var result = appender.TryAppend(text.ToString(), tick, out _, finalRecord);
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
				// Reserve the prefix number before the next batch can commit any lines.
				nextGapSeq = ++lineSeq;
			}

			pending.Clear();
			pendingLines = 0;
		}
	}
}
