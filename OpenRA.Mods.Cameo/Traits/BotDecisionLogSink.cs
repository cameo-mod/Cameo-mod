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
using System.Text;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// BDL-COMPLETE-01: the release-safe bot decision log sink (USER 12-04: compiled into master and playtest builds, OFF by default,
	/// started only by the host's local Settings > Advanced checkbox). Same records as the DEV sink: header (once), seat (per player),
	/// switch (per configuration switch), state (every 300 ticks), dump (one per module dump: dump_id, rows, dump_us), tick (every tick:
	/// sink_tick_us, serialization_us, flush_us), decision, error (a source that threw; it is skipped from then on), gap (batches the
	/// writer refused), final_snapshot (game over: the cached state of every module, plus the skipped list) and end.
	/// Lines are gathered per world tick and handed to the writer thread as one batch.
	/// Observation only: it reads module state and never changes it; a source exception never reaches the simulation.
	/// Wall-clock fields (dump_us, sink_tick_us, serialization_us, flush_us, final_dump_us) differ between runs. Log comparers must ignore them. serialization_us counts only the lines committed between tick records (the dump lines are already inside sink_tick_us), so the tick cost = sink_tick_us + the next tick's flush_us + serialization_us has no overlap.
	/// </summary>
	public sealed class BotDecisionLogSink : IBotDecisionSink
	{
		public const string LogSource = "setting";

		/// <summary>
		/// The 300-tick state dumps of the sources are spread over this many consecutive ticks (source i dumps at tick % 300 == i % 300).
		/// BDL-ALL-02: the whole period (was 30, Fable C3), so at most one source dumps per tick until there are more than 300 sources.
		/// </summary>
		public const int StateSpreadTicks = BotDecisionLogSchema.StatePeriodTicks;

		// BDL-ALL-02: the running number of every line this sink writes ("seq", last field), gap records included.
		long lineSeq;

		// BDL-HARDEN-02: dump_id counter; one reusable dump buffer (the dumps never nest); the last state rows of each module (the
		// cached snapshot that game over writes, so it does no new dumps); wall-clock ticks for the tick record.
		long dumpSeq;
		readonly DumpBuffer dumpBuffer = new();
		sealed record StateSnapshot(int Tick, long DumpId, List<BotDecisionLine> Rows);
		readonly Dictionary<IBotDecisionSource, StateSnapshot> stateCache = new();
		long serializeTicks;
		long lastFlushTicks;
		bool inTick; // true from the start of Tick to the tick record: commits there are inside sink_tick_us

		readonly Func<string, bool> write;
		readonly Action complete;
		readonly List<IBotDecisionSource> sources = new();
		readonly HashSet<IBotDecisionSource> faulted = new();
		readonly StringBuilder pending = new();
		int pendingLines;
		int refusedBatches;
		int refusedLines;
		int refusedGapRecords;
		long nextGapSeq;
		bool headerWritten;
		bool finished;
		int lastTick;

		/// <summary><paramref name="write"/> enqueues one batch and returns false when it is refused; <paramref name="complete"/> ends the file.</summary>
		public BotDecisionLogSink(Func<string, bool> write, Action complete)
		{
			this.write = write ?? throw new ArgumentNullException(nameof(write));
			this.complete = complete ?? throw new ArgumentNullException(nameof(complete));
		}

		public bool Enabled => !finished;

		public bool Finished => finished;

		/// <summary>Keeps the source. After the header, a late source gets its switches at once, so no module is lost to registration order.</summary>
		public void Register(IBotDecisionSource source)
		{
			ArgumentNullException.ThrowIfNull(source);
			if (finished)
				return;

			sources.Add(source);
			if (headerWritten)
				CallSource(source, lastTick, (s, k) => s.DescribeSwitches(k, lastTick));
		}

		public void Commit(BotDecisionLine line)
		{
			if (finished || line == null)
				return;

			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			pending.Append(line.Build(++lineSeq)).Append('\n');
			if (!inTick)
				serializeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
			pendingLines++;
		}

		/// <summary>Called once per world tick. Writes the header on the first call, the module states every 300 ticks, then one batch.</summary>
		public void Tick(World world) => Tick(world.WorldTick, t => WriteHeader(world, t));

		/// <summary>The tick body with the header writer passed in (tests drive it without a World).</summary>
		public void Tick(int tick, Action<int> writeHeader)
		{
			if (finished)
				return;

			var tickStart = System.Diagnostics.Stopwatch.GetTimestamp();
			inTick = true;
			lastTick = tick;
			if (!headerWritten)
			{
				headerWritten = true;
				try
				{
					writeHeader(tick);
				}
				catch (Exception e)
				{
					RecordError("decision_log", tick, e);
				}

				foreach (var source in sources.ToArray())
					CallSource(source, tick, (s, k) => s.DescribeSwitches(k, tick));
			}

			if (tick >= BotDecisionLogSchema.StatePeriodTicks)
			{
				var phase = tick % BotDecisionLogSchema.StatePeriodTicks;
				if (phase < StateSpreadTicks)
					for (var i = phase; i < sources.Count; i += StateSpreadTicks)
					{
						var source = sources[i];
						CallSource(source, tick, (s, k) => s.DescribeState(k, tick), snapshot: true);
					}
			}

			// BDL-HARDEN-02: one tick record per tick. sink_tick_us is this tick's header and dumps; serialization_us is the building
			// of this tick's lines before this record; flush_us is the write of the previous batch (this batch is written after this record).
			Commit(BotDecisionLine.Begin("tick", tick, "decision_log")
				.Long("sink_tick_us", Micros(System.Diagnostics.Stopwatch.GetTimestamp() - tickStart))
				.Long("serialization_us", Micros(serializeTicks))
				.Long("flush_us", Micros(lastFlushTicks)));
			serializeTicks = 0; // the next tick's serialization_us counts only what is committed between tick records (outside Tick)
			inTick = false;
			Flush(tick);
		}

		/// <summary>
		/// Game over or world disposed: the final snapshot (the cached state of every module; no new dumps), the end record and the last
		/// batch, then the file is closed. Idempotent.
		/// </summary>
		public void Finish(int tick, string reason, Action<int> finalRecords = null)
		{
			if (finished)
				return;

			var cached = 0;
			var skippedModules = new List<string>();
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			if (headerWritten)
			{
				// Every module gets its cached snapshot: the rows of its last state dump. A module without one (it has not reached its
				// first dump yet, or it faulted) is listed in skipped_modules, so nothing is silently missing.
				foreach (var source in sources.ToArray())
				{
					if (stateCache.TryGetValue(source, out var snapshot))
					{
						cached++;
						// BDL-HARDEN-02: the marker says these rows are a copy of an earlier dump, not a new one.
						Commit(BotDecisionLine.Begin("final_state", tick, ModuleIdOf(source))
							.Int("state_tick", snapshot.Tick)
							.Long("dump_id", snapshot.DumpId)
							.Int("rows", snapshot.Rows.Count));
						foreach (var row in snapshot.Rows)
							Commit(row);
					}
					else
						skippedModules.Add(ModuleIdOf(source));
				}

				try
				{
					finalRecords?.Invoke(tick);
				}
				catch (Exception e)
				{
					RecordError("decision_log", tick, e);
				}
			}

			Commit(BotDecisionLine.Begin("final_snapshot", tick, "decision_log")
				.Int("sources", sources.Count)
				.Int("cached", cached)
				.Int("skipped", skippedModules.Count)
				.Str("skipped_modules", string.Join(",", skippedModules))
				.Long("final_dump_us", Micros(System.Diagnostics.Stopwatch.GetTimestamp() - started)));
			Commit(BotDecisionLine.Begin("end", tick, "decision_log")
				.Str("reason", reason)
				.Int("refused_batches", refusedBatches)
				.Int("refused_lines", refusedLines)
				.Int("finish_states_cached", cached)
				.Int("finish_states_skipped", skippedModules.Count));
			Flush(tick);
			finished = true;
			sources.Clear();
			stateCache.Clear();
			complete();
		}

		void WriteHeader(World world, int tick)
		{
			var settings = world.LobbyInfo?.GlobalSettings;
			Commit(BotDecisionLine.Begin("header", tick)
				.Str("log_source", LogSource)
				.Str("game_uid", settings?.GameUid ?? string.Empty)
				.Str("map_title", world.Map.Title)
				.Str("map_uid", world.Map.Uid)
				.Long("seed", settings?.RandomSeed ?? 0)
				.Str("mod_version", Game.ModData?.Manifest.Metadata.Version)
				.Str("started_utc", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"))
				.Int("seat_count", world.Players.Length));

			WriteSeats(world, tick, "seat");

			Commit(BotDecisionLine.Begin("switch", tick, "decision_log")
				.Str("name", AblationIds.BotDecisionLog)
				.Str("value", "on"));
		}

		/// <summary>One record per player: faction, bot type and difficulty rank, personality, team, spawn and the learned snapshot it plays with.
		/// Written in the header ("seat") and again at the end ("seat_final"), since the personality can change during the game.</summary>
		public void WriteSeats(World world, int tick, string kind)
		{
			for (var i = 0; i < world.Players.Length; i++)
			{
				var p = world.Players[i];
				var client = p.Playable ? world.LobbyInfo?.ClientWithIndex(p.ClientIndex) : null;
				var learned = p.IsBot ? p.PlayerActor?.TraitOrDefault<LearnAllBotModule>() : null;
				var hash = learned?.PolicyHash ?? string.Empty;
				Commit(BotDecisionLine.Begin(kind, tick)
					.Int("index", i)
					.Str("name", p.PlayerName)
					.Str("faction", p.Faction?.InternalName)
					.Bool("is_bot", p.IsBot)
					.Str("bot_type", p.BotType)
					.Int("difficulty_rank", BotDifficultyLadder.RankOf(p))
					.Str("personality", p.PlayerActor?.TraitOrDefault<IBotCurrentPersonality>()?.CurrentPersonality)
					.Int("team", client?.Team ?? 0)
					.Int("spawn", p.SpawnPoint)
					.Bool("non_combatant", p.NonCombatant)
					.Str("learned_status", learned?.LoadStatus)
					.Str("learned_hash", hash.Length > 16 ? hash[..16] : hash));
			}
		}

		/// <summary>
		/// Calls one module's record method. A throw is logged once as an error record and the module is skipped from then on.
		/// The dump writes into a buffer. Every row carries its dump_id, and one "dump" row per dump carries the dump's time (dump_us,
		/// once per dump, not per row). A state dump (snapshot) also keeps its rows as the module's cached snapshot.
		/// </summary>
		void CallSource(IBotDecisionSource source, int tick, Action<IBotDecisionSource, IBotDecisionSink> call, bool snapshot = false)
		{
			if (faulted.Contains(source))
				return;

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
				stateCache.Remove(source);
				RecordError(ModuleIdOf(source), tick, failure);
			}
			else if (snapshot)
				stateCache[source] = new StateSnapshot(tick, id, new List<BotDecisionLine>(rows.Lines));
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
		/// One batch per call. A refused batch is counted; the next accepted batch starts with a gap record that reports the refused
		/// batches and lines, so the file never has a silent hole.
		/// </summary>
		void Flush(int tick)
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
			var accepted = write(text.ToString());
			lastFlushTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
			if (accepted)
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
