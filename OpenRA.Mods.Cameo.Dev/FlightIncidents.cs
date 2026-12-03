// DEV-only incident extension for the existing FlightRecorderPilot.
// Single owning simulation thread. Same existing asynchronous writer, separate
// append-only incident stream. Admission is NOT persistence or complete state.
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace OpenRA.Mods.Cameo.Traits
{
	internal sealed class FlightIncidents
	{
		internal const int PreTicks = 750;
		internal const int PostTicks = 750;
		internal const int DefaultHistory = 4096;
		internal const int DefaultIncidentLimit = 256;
		internal const int DefaultDataBytes = 8 * 1024 * 1024;
		const int BatchRows = 128;
		internal const string Schema = "cameo-flight-incidents-v1";

		readonly record struct Observation(FlightRecord Record, FlightResult Baseline);
		readonly Queue<Observation> ring;
		readonly int capacity, incidentLimit, dataLimit, startTick;
		readonly Func<string, int, bool> append;
		readonly string gameUid, runId, sessionId;
		readonly StringBuilder batch = new();
		long tailExclusive, highWater, detected, registered, overflow, markerAccepted, markerRefused;
		long uniqueOffered, quotaDropped, dataBytes, writerAccepted, writerRefused;
		int capacityEvictedTick = -1, pendingRows, lastTick;
		bool closed, dataSealed;

		internal FlightIncidents(string gameUid, string runId, string sessionId,
			Func<string, int, bool> append, int tick, int history = DefaultHistory,
			int incidents = DefaultIncidentLimit, int dataBytes = DefaultDataBytes)
		{
			if (history < 1 || history > DefaultHistory || incidents < 1 || incidents > DefaultIncidentLimit ||
				dataBytes < 1 || dataBytes > DefaultDataBytes || tick < 0)
				throw new ArgumentOutOfRangeException(nameof(history));

			this.gameUid = gameUid;
			this.runId = runId;
			this.sessionId = sessionId;
			this.append = append;
			capacity = history;
			incidentLimit = incidents;
			dataLimit = dataBytes;
			ring = new Queue<Observation>(capacity);
			startTick = lastTick = tick;
			closed = !TryAppend(JsonSerializer.Serialize(new
			{
				schema = Schema, kind = "header", game_uid = gameUid, run_id = runId, session_id = sessionId,
				start_tick = tick, pre_ticks = PreTicks, post_ticks = PostTicks, history_records = capacity,
				incident_limit = incidentLimit, data_byte_limit = dataLimit, diagnostic_only = true, learning_eligible = false
			}) + "\n", tick);
		}

		internal bool Enabled => !closed;

		bool TryAppend(string text, int tick)
		{
			try { return append(text, tick); }
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
			{
				// A diagnostic writer failure must not change simulation behavior.
				return false;
			}
		}

		// Record all valid attempted admissions, even if the continuous trace
		// queue or quota refused this row. Other unobserved attempts remain gaps.
		internal void Observe(FlightRecord r, FlightResult baseline)
		{
			if (closed)
				return;

			lastTick = r.Tick;
			var first = Math.Max(startTick, r.Tick - PreTicks);
			while (ring.Count > 0 && ring.Peek().Record.Tick < first)
				ring.Dequeue();

			if (ring.Count == capacity)
				capacityEvictedTick = ring.Dequeue().Record.Tick;

			var o = new Observation(r, baseline);
			ring.Enqueue(o);

			if (r.Kind == FlightKind.Anomaly)
			{
				detected++;
				if (registered < incidentLimit)
				{
					registered++;
					var end = (long)r.Tick + PostTicks;
					var alreadyCovered = r.Tick < tailExclusive;
					tailExclusive = Math.Max(tailExclusive, end);
					// Marker uses its unique producer attempt sequence as incident ID.
					// Emit before the dump, even when the baseline admission failed.
					var marker = JsonSerializer.Serialize(new
					{
						kind = "incident", id = r.Sequence, trigger_tick = r.Tick,
						seat = r.Seat, module = r.Module, code = r.Code, reason = r.Reason,
						value = r.Value, baseline_result = (byte)baseline,
						first_tick = first, last_tick_exclusive = end,
						start_clipped = r.Tick - PreTicks < startTick,
						ring_prehistory_evicted = capacityEvictedTick >= first,
						first_available_sequence = ring.Peek().Record.Sequence
					}) + "\n";
					if (TryAppend(marker, r.Tick))
						markerAccepted++;
					else
						markerRefused++;

					// Ascending triggers have ascending starts. If an earlier
					// window already attempted a sequence, it never needs a
					// second copy. Failed writes are counted, not retried blindly.
					if (alreadyCovered)
						Preserve(o, r.Tick);
					else
						foreach (var history in ring)
							Preserve(history, r.Tick);
					Flush(r.Tick);
					return;
				}

				overflow++;
			}

			if (r.Tick < tailExclusive)
				Preserve(o, r.Tick);
		}

		void Preserve(Observation o, int emissionTick)
		{
			var r = o.Record;
			if (r.Sequence <= highWater)
				return;

			highWater = r.Sequence;
			uniqueOffered++;
			if (dataSealed)
			{
				quotaDropped++;
				return;
			}

			var line = JsonSerializer.Serialize(new
			{
				kind = "record", sequence = r.Sequence, tick = r.Tick, seat = r.Seat, module = r.Module,
				record_kind = (byte)r.Kind, code = r.Code, value = r.Value, reason = r.Reason,
				correlation = r.Correlation, baseline_result = (byte)o.Baseline
			}) + "\n";
			var size = Encoding.UTF8.GetByteCount(line);
			if (size > dataLimit - dataBytes)
			{
				dataSealed = true;
				quotaDropped++;
				return;
			}

			dataBytes += size;
			batch.Append(line);
			pendingRows++;
			if (pendingRows >= BatchRows)
				Flush(emissionTick);
		}

		internal void Flush(int tick)
		{
			if (pendingRows == 0)
				return;
			if (TryAppend(batch.ToString(), tick))
				writerAccepted += pendingRows;
			else
				writerRefused += pendingRows;

			batch.Clear();
			pendingRows = 0;
		}

		internal void Complete(int tick, string end, FlightProducerReceipt receipt, long invalidSeat, long invalidTick, long serviceRejected)
		{
			if (closed)
				return;

			Flush(tick);
			closed = true;
			TryAppend(JsonSerializer.Serialize(new
			{
				schema = Schema, kind = "footer", game_uid = gameUid, run_id = runId, session_id = sessionId,
				end, terminal_world_tick = tick, last_observed_tick = lastTick,
				detected, registered, overflow, marker_accepted = markerAccepted, marker_refused = markerRefused,
				unique_offered = uniqueOffered, quota_dropped = quotaDropped, data_bytes = dataBytes,
				writer_accepted = writerAccepted, writer_refused = writerRefused,
				baseline_attempted = receipt.Attempted, baseline_invalid = receipt.Invalid,
				baseline_state_limit = receipt.StateLimit, invalid_seat = invalidSeat, invalid_tick = invalidTick,
				service_rejected = serviceRejected, durable = false, diagnostic_only = true, learning_eligible = false
			}) + "\n", tick);
		}
	}
}
#endif
