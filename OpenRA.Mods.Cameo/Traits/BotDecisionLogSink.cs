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
	/// switch (per configuration switch), state (every 300 ticks), decision, error (a source that threw; it is skipped from then on),
	/// gap (batches the writer refused) and end. Lines are gathered per world tick and handed to the writer thread as one batch.
	/// Observation only: it reads module state and never changes it; a source exception never reaches the simulation.
	/// </summary>
	public sealed class BotDecisionLogSink : IBotDecisionSink
	{
		public const string LogSource = "setting";

		/// <summary>
		/// The 300-tick state dumps of the sources are spread over this many consecutive ticks (source i dumps at tick % 300 == i % 300).
		/// BDL-ALL-02: the whole period (was 30, Fable C3), so at most one source dumps per tick until there are more than 300 sources.
		/// </summary>
		public const int StateSpreadTicks = BotDecisionLogSchema.StatePeriodTicks;

		/// <summary>The most sources that dump their state at game over (Finish). Bounded so one tick never pays for every module.</summary>
		public const int FinishStateSourceCap = 4;

		// BDL-ALL-02: the running number of every line this sink writes ("seq", last field), gap records included.
		long lineSeq;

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

			pending.Append(line.Build(++lineSeq)).Append('\n');
			pendingLines++;
		}

		/// <summary>Called once per world tick. Writes the header on the first call, the module states every 300 ticks, then one batch.</summary>
		public void Tick(World world) => Tick(world.WorldTick, t => WriteHeader(world, t));

		/// <summary>The tick body with the header writer passed in (tests drive it without a World).</summary>
		public void Tick(int tick, Action<int> writeHeader)
		{
			if (finished)
				return;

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
						CallSource(source, tick, (s, k) => s.DescribeState(k, tick));
					}
			}

			Flush(tick);
		}

		/// <summary>Game over or world disposed: the module states, the end record and the last batch, then the file is closed. Idempotent.</summary>
		public void Finish(int tick, string reason, Action<int> finalRecords = null)
		{
			if (finished)
				return;

			var dumped = 0;
			var skipped = 0;
			if (headerWritten)
			{
				// Bounded: at most FinishStateSourceCap sources dump here. The rest are counted in the end record (finish_states_skipped);
				// the last periodic state dump still holds their state.
				foreach (var source in sources.ToArray())
				{
					if (dumped >= FinishStateSourceCap)
					{
						skipped++;
						continue;
					}

					dumped++;
					CallSource(source, tick, (s, k) => s.DescribeState(k, tick));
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

			Commit(BotDecisionLine.Begin("end", tick, "decision_log")
				.Str("reason", reason)
				.Int("refused_batches", refusedBatches)
				.Int("refused_lines", refusedLines)
				.Int("finish_states_dumped", dumped)
				.Int("finish_states_skipped", skipped));
			Flush(tick);
			finished = true;
			sources.Clear();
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

		/// <summary>Calls one module's record method. A throw is logged once as an error record and the module is skipped from then on.</summary>
		void CallSource(IBotDecisionSource source, int tick, Action<IBotDecisionSource, IBotDecisionSink> call)
		{
			if (faulted.Contains(source))
				return;

			// The dump writes into a buffer, so every row of this dump can carry the time the dump took ("dump_us").
			// The rows are committed after the timer stops, in the same order they were written.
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

			if (write(text.ToString()))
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
