#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using OpenRA.Graphics;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// LOAD-BASELINE-01 plan 06 (DEV only). Drains the engine LoadStageSampler rings once per world, at that world's first tick,
	// into Logs/cameo-load-baseline-<random>.jsonl. Files are created at WorldLoaded, after both consent gates; a world that
	// never ticks leaves empty files. The first tick enqueues the data; later ticks only poll the worker receipt.
	// Rows: header, stage (begin and end edges, including the first_tick pair this trait emits), map and map_summary (LoadMaps only),
	// footer. Pool fields are not written: the header says pool_fields = deferred.
	//
	// Reader rule: a footer reports handoff only. Success also requires an independent worker-completion receipt.
	// A missing receipt, a missing footer or a refused handoff is UNKNOWN, not a complete baseline.
	[TraitLocation(SystemActors.World)]
	[Desc("LOAD-BASELINE-01 (DEV only): drains the load-stage sampler into a per-world cameo-load-baseline-*.jsonl at the first tick. " +
		"Record-only: no orders, no synced-state writes, no gameplay effects.")]
	public sealed class LoadBaselineDevInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new LoadBaselineDev(); }
	}

	public sealed class LoadBaselineDev : IWorldLoaded, ITick, INotifyActorDisposing
	{
		const string FirstTickStage = "first_tick";
		const string LoadMapsStage = "LoadMaps";
		const int TimestampReads = 1000;
		const int ReceiptPollTicks = 600;

		static DateTime processStartUtc;
		static double? processAgeAtFirstDrainMs;
		static double? timestampReadNs;

		bool armed;
		bool awaitingReceipt;
		int receiptPolls;
		string session, dataName;
		AiQueuedJsonlWriter dataWriter;
		AiLogStreamReceipt receipt;
		AiLogFileAppender marker;

		int worldToken;

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			// The process value was snapshotted during mod initialization. Both gates must be on.
			if (world.Type != WorldType.Regular || world.IsReplay || !LoadBaselineProcessConsent.Enabled ||
				!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				return;

			worldToken = LoadStageSampler.FirstRealWorldToken(world.Type);
			if (worldToken <= 0)
				return;

			try
			{
				// Exclusive creates occur during world loading, not on the simulation tick.
				session = Guid.NewGuid().ToString("N");
				dataName = $"cameo-load-baseline-{session}.jsonl";
				var markerName = $"cameo-load-baseline-receipt-{session}.jsonl";
				receipt = new AiLogStreamReceipt();
				dataWriter = new AiQueuedJsonlWriter(dataName, "load-baseline", receipt: receipt);
				using (new FileStream(Path.Combine(Platform.SupportDir, "Logs", markerName), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
				marker = new AiLogFileAppender(markerName, "load-baseline-receipt");
				ReadProcessStart();
				armed = true;
			}
			catch (Exception e)
			{
				Log.Write("debug", "Load baseline unavailable: " + e.GetType().Name);
			}
		}
		void ITick.Tick(Actor self)
		{
			if (awaitingReceipt)
			{
				try { PollReceipt(self.World); }
				catch (Exception e)
				{
					awaitingReceipt = false;
					Log.Write("debug", "Load baseline receipt failed: " + e.GetType().Name);
				}
				return;
			}

			if (!armed)
				return;

			armed = false;
			var world = self.World;
			if (!LoadBaselineProcessConsent.Enabled || !OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				return;

			var tick = world.WorldTick;

			var w = dataWriter;
			try
			{
				var selected = WriteDrain(world, w, tick);
				if (!w.Flush(tick, finalRecord: true))
					Log.Write("debug", "Load baseline footer refused.");
				receipt.Seal();
				awaitingReceipt = selected;
			}
			// Fail closed: a drain fault leaves this file without its footer (it reads as incomplete); the game continues.
			catch (Exception e)
			{
				Log.Write("debug", "Load baseline drain failed: " + e.GetType().Name);
			}
			finally
			{
				try
				{
					w.Close(tick);
				}
				catch (Exception e)
				{
					Log.Write("debug", "Load baseline close failed: " + e.GetType().Name);
				}
			}
		}

		void PollReceipt(World world)
		{
			if (!LoadBaselineProcessConsent.Enabled || !OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world) || ++receiptPolls > ReceiptPollTicks)
			{
				awaitingReceipt = false;
				return;
			}

			if (!receipt.TryGetSettled(out var snapshot))
				return;

			awaitingReceipt = false;
			var b = new StringBuilder(512);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "kind", "receipt", true);
			AiMatchLogWriter.AppendString(b, "session", session);
			AiMatchLogWriter.AppendString(b, "data_file", dataName);
			AiMatchLogWriter.AppendString(b, "status", snapshot.Clean && !dataWriter.Failed ? "COMPLETE" : "FAILED");
			AiMatchLogWriter.AppendNumber(b, "records", dataWriter.Records);
			AiMatchLogWriter.AppendNumber(b, "bytes", dataWriter.Bytes);
			AiMatchLogWriter.AppendNumber(b, "attempted", snapshot.Attempted);
			AiMatchLogWriter.AppendNumber(b, "accepted", snapshot.Accepted);
			AiMatchLogWriter.AppendNumber(b, "refused", snapshot.Refused);
			AiMatchLogWriter.AppendNumber(b, "written", snapshot.Written);
			AiMatchLogWriter.AppendNumber(b, "failed", snapshot.Failed);
			AiMatchLogWriter.AppendNumber(b, "attempted_chars", snapshot.AttemptedChars);
			AiMatchLogWriter.AppendNumber(b, "accepted_chars", snapshot.AcceptedChars);
			AiMatchLogWriter.AppendNumber(b, "refused_chars", snapshot.RefusedChars);
			AiMatchLogWriter.AppendNumber(b, "written_chars", snapshot.WrittenChars);
			AiMatchLogWriter.AppendNumber(b, "failed_chars", snapshot.FailedChars);
			AiMatchLogWriter.AppendBoolean(b, "durable", false);
			b.Append("}\n");
			// This enqueue itself is not a receipt: external readback is mandatory.
			marker.TryAppend(b.ToString(), world.WorldTick, out _, finalRecord: true);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			armed = false;
			awaitingReceipt = false;
			dataWriter?.Close(self.World.WorldTick);
		}

		static void WriteRow(AiQueuedJsonlWriter writer, string row)
		{
			if (!writer.TryWrite(row))
				throw new InvalidOperationException("Load baseline row refused.");
		}

		bool WriteDrain(World world, AiQueuedJsonlWriter w, int tick)
		{
			// The first_tick pair: a begin and an end, one call each, on this thread, in this order. The sampler's depth stays balanced.
			LoadStageSampler.OnStage(FirstTickStage, true);
			LoadStageSampler.OnStage(FirstTickStage, false);

			if (!LoadStageSampler.TryDrainBaseline(worldToken, out var stages, out var maps, out var selectedBeginTicks, out var selectedCompleted))
			{
				// No partial baseline: one explicit unknown row, with no identity fields.
				WriteRow(w, "{\"kind\":\"UNKNOWN\"}");
				return false;
			}

			const long stageDropped = 0;
			const long mapsDropped = 0;
			var previewImages = Game.ModData.MapCache.LoadPreviewImages;

			WriteRow(w, HeaderRow(world, previewImages, selectedBeginTicks, selectedCompleted, session));

			foreach (var row in stages)
				WriteRow(w, StageRow(row, worldToken));

			foreach (var map in maps)
				WriteRow(w, MapRow(map));

			if (maps.Count > 0)
				WriteRow(w, MapSummaryRow(maps, stages, mapsDropped, previewImages));

			// Hand data rows over before the footer; the footer reports admission, not durable completion.
			if (!w.Flush(tick))
				throw new InvalidOperationException("Load baseline data refused.");

			WriteRow(w, FooterRow(stages, stageDropped, maps, mapsDropped, w.Failed));
			return true;
		}

		static string HeaderRow(World world, bool previewImages, long selectedBeginTicks, int selectedCompleted, string session)
		{
			ReadProcessStart();

			var b = new StringBuilder(512);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "kind", "header", true);
			AiMatchLogWriter.AppendString(b, "schema", "cameo-load-baseline");
			AiMatchLogWriter.AppendString(b, "session", session);
			AiMatchLogWriter.AppendNumber(b, "version", 1);
			AiMatchLogWriter.AppendNumber(b, "map_width", world.Map.MapSize.Width);
			AiMatchLogWriter.AppendNumber(b, "map_height", world.Map.MapSize.Height);
			AiMatchLogWriter.AppendNumber(b, "map_cell_count", (long)world.Map.MapSize.Width * world.Map.MapSize.Height);
			var playerCount = 0;
			foreach (var player in world.Players)
				if (!player.NonCombatant)
					playerCount++;
			AiMatchLogWriter.AppendNumber(b, "player_count", playerCount);
			AiMatchLogWriter.AppendString(b, "pool_fields", "deferred");
			AiMatchLogWriter.AppendBoolean(b, "preview_images", previewImages);
			AiMatchLogWriter.AppendNumber(b, "selected_begin_hook_us", TicksToUs(selectedBeginTicks));
			AiMatchLogWriter.AppendNumber(b, "selected_begin_hook_count", selectedCompleted);
			AiMatchLogWriter.AppendString(b, "selected_probe_scope", "completed selected begin hooks only; end hooks excluded");
			AiMatchLogWriter.AppendNumber(b, "process_start_offset_ms", ProcessAgeAtFirstDrainMs());
			AiMatchLogWriter.AppendString(b, "process_start_offset_basis", "process_age_at_first_drain");
			AiMatchLogWriter.AppendNumber(b, "timestamp_read_ns", TimestampReadNs());
			AiMatchLogWriter.AppendString(b, "timestamp_read_basis", "first_drain_mean_of_1000");
			b.Append('}');
			return b.ToString();
		}

		static string StageRow(LoadStageRow row, int token)
		{
			var b = new StringBuilder(384);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "kind", "stage", true);
			AiMatchLogWriter.AppendString(b, "stage", row.Stage);
			AiMatchLogWriter.AppendString(b, "edge", row.Begin ? "begin" : "end");
			AiMatchLogWriter.AppendNumber(b, "process_origin_t_ms", LoadStageSampler.TicksToMs(row.TicksSinceOrigin));
			if (!row.Begin)
			{
				// -1 marks an unknown value (nesting beyond the sampler's stack, or an unmatched end): written as null, never as a number.
				AppendNullableUs(b, "begin_hook_self_us", row.BeginLoadIndex == 0 || row.BeginLoadIndex == token ? row.BeginSelfTicks : -1);
			}

			AiMatchLogWriter.AppendNumber(b, "working_set_bytes", row.WorkingSetBytes);
			AiMatchLogWriter.AppendNumber(b, "private_bytes", row.PrivateBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_total_memory_bytes", row.GcTotalMemoryBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_heap_bytes", row.GcHeapBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_committed_bytes", row.GcCommittedBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_fragmented_bytes", row.GcFragmentedBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_index", row.GcIndex);
			AiMatchLogWriter.AppendNumber(b, "gc0", row.Gc0);
			AiMatchLogWriter.AppendNumber(b, "gc1", row.Gc1);
			AiMatchLogWriter.AppendNumber(b, "gc2", row.Gc2);
			b.Append('}');
			return b.ToString();
		}

		static string MapRow(LoadMapRecord map)
		{
			var b = new StringBuilder(384);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "kind", "map", true);
			AiMatchLogWriter.AppendBoolean(b, "failed", map.Failed);
			AiMatchLogWriter.AppendBoolean(b, "png_decoded", map.PngDecoded);
			AiMatchLogWriter.AppendNumber(b, "total_ms", LoadStageSampler.TicksToMs(map.TotalTicks));
			AiMatchLogWriter.AppendNumber(b, "open_package_ms", LoadStageSampler.TicksToMs(map.OpenPackageTicks));
			AiMatchLogWriter.AppendNumber(b, "uid_hash_ms", LoadStageSampler.TicksToMs(map.UidTicks));
			AiMatchLogWriter.AppendNumber(b, "update_total_ms", LoadStageSampler.TicksToMs(map.UpdateTicks));
			AiMatchLogWriter.AppendNumber(b, "yaml_parse_ms", LoadStageSampler.TicksToMs(map.YamlParseTicks));
			AiMatchLogWriter.AppendNumber(b, "custom_rules_ms", LoadStageSampler.TicksToMs(map.RulesTicks));
			AiMatchLogWriter.AppendNumber(b, "png_decode_ms", LoadStageSampler.TicksToMs(map.PngTicks));
			AiMatchLogWriter.AppendBoolean(b, "term_inconsistent", map.TermInconsistent);
			b.Append('}');
			return b.ToString();
		}

		static string MapSummaryRow(List<LoadMapRecord> maps, List<LoadStageRow> stages, long mapsDropped, bool previewImages)
		{
			var failed = 0;
			foreach (var m in maps)
				if (m.Failed)
					failed++;

			var b = new StringBuilder(640);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "kind", "map_summary", true);
			AiMatchLogWriter.AppendNumber(b, "maps_scanned", maps.Count);
			AiMatchLogWriter.AppendNumber(b, "maps_failed", failed);
			AiMatchLogWriter.AppendNumber(b, "maps_dropped", mapsDropped);
			AiMatchLogWriter.AppendBoolean(b, "preview_images", previewImages);
			AppendTermSum(b, "total", maps, m => m.TotalTicks);
			AppendTermSum(b, "open_package", maps, m => m.OpenPackageTicks);
			AppendTermSum(b, "uid_hash", maps, m => m.UidTicks);
			AppendTermSum(b, "update_total", maps, m => m.UpdateTicks);
			AppendTermSum(b, "yaml_parse", maps, m => m.YamlParseTicks);
			AppendTermSum(b, "custom_rules", maps, m => m.RulesTicks);
			AppendTermSum(b, "png_decode", maps, m => m.PngTicks);

			var loadMaps = LoadMapsStageTicks(stages);
			if (loadMaps == null)
				b.Append(",\"loadmaps_stage_ms\":null");
			else
				AiMatchLogWriter.AppendNumber(b, "loadmaps_stage_ms", LoadStageSampler.TicksToMs(loadMaps.Value));

			// Filled by the operator (cold or warm cache, plan 06 section 6); the trait never guesses it.
			b.Append(",\"cache_state\":null");
			b.Append('}');
			return b.ToString();
		}

		static string FooterRow(List<LoadStageRow> stages, long stageDropped, List<LoadMapRecord> maps, long mapsDropped, bool writerFailed)
		{
			var b = new StringBuilder(384);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "kind", "footer", true);
			AiMatchLogWriter.AppendNumber(b, "seq_from", stages.Count > 0 ? stages[0].Seq : -1L);
			AiMatchLogWriter.AppendNumber(b, "seq_to", stages.Count > 0 ? stages[stages.Count - 1].Seq : -1L);
			AiMatchLogWriter.AppendNumber(b, "rows", stages.Count);
			AiMatchLogWriter.AppendNumber(b, "map_rows", maps.Count);
			AiMatchLogWriter.AppendNumber(b, "dropped_since_last_drain", stageDropped);
			AiMatchLogWriter.AppendNumber(b, "maps_dropped_since_last_drain", mapsDropped);
			AiMatchLogWriter.AppendBoolean(b, "process_probe_stack_overflow", LoadStageSampler.ProbeStackOverflow);
			AiMatchLogWriter.AppendBoolean(b, "process_sampler_disabled", LoadStageSampler.Disabled);
			AiMatchLogWriter.AppendBoolean(b, "handoff_ok", !writerFailed);
			AiMatchLogWriter.AppendBoolean(b, "completion_receipt_required", true);
			b.Append('}');
			return b.ToString();
		}

		static void AppendTermSum(StringBuilder b, string term, List<LoadMapRecord> maps, Func<LoadMapRecord, long> ticksOf)
		{
			long sum = 0;
			long max = 0;
			foreach (var m in maps)
			{
				var t = ticksOf(m);
				sum += t;
				if (t > max)
					max = t;
			}

			AiMatchLogWriter.AppendNumber(b, "sum_" + term + "_ms", LoadStageSampler.TicksToMs(sum));
			AiMatchLogWriter.AppendNumber(b, "max_" + term + "_ms", LoadStageSampler.TicksToMs(max));
		}

		static long? LoadMapsStageTicks(List<LoadStageRow> stages)
		{
			long? begin = null;
			var beginScope = -1;
			long? result = null;
			foreach (var row in stages)
			{
				if (row.Stage != LoadMapsStage)
					continue;

				if (row.Begin)
				{
					begin = row.TicksSinceOrigin;
					beginScope = row.LoadIndex;
				}
				else if (begin != null)
				{
					if (beginScope == row.LoadIndex)
						result = row.TicksSinceOrigin - begin.Value;
					begin = null;
				}
			}

			return result;
		}

		static void AppendNullableUs(StringBuilder b, string name, long ticks)
		{
			if (ticks < 0)
				b.Append(",\"").Append(name).Append("\":null");
			else
				AiMatchLogWriter.AppendNumber(b, name, TicksToUs(ticks));
		}

		static double TicksToUs(long ticks) => LoadStageSampler.TicksToMs(ticks) * 1000.0;

		// Used only to calculate a duration; no process identity is emitted.
		static void ReadProcessStart()
		{
			if (processStartUtc != default)
				return;

			using var process = Process.GetCurrentProcess();
			processStartUtc = process.StartTime.ToUniversalTime();
		}
		// Approximate: the age of the process when the first drain runs, not when the sampler started (the sampler does not expose its origin).
		static double ProcessAgeAtFirstDrainMs()
		{
			processAgeAtFirstDrainMs ??= (DateTime.UtcNow - processStartUtc).TotalMilliseconds;
			return processAgeAtFirstDrainMs.Value;
		}

		// Mean cost of one Stopwatch.GetTimestamp() read in ns, measured once per process at the first drain.
		static double TimestampReadNs()
		{
			if (timestampReadNs == null)
			{
				var sink = 0L;
				var start = Stopwatch.GetTimestamp();
				for (var i = 0; i < TimestampReads; i++)
					sink += Stopwatch.GetTimestamp();

				var end = Stopwatch.GetTimestamp();
				GC.KeepAlive(sink);
				timestampReadNs = (end - start) * 1e9 / Stopwatch.Frequency / TimestampReads;
			}

			return timestampReadNs.Value;
		}
	}
}
#endif
