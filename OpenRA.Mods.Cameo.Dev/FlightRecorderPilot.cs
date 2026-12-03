// DEV-only first recorder provider. Existing shared log writer is the sole disk sink.
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	internal sealed class FlightRecorderPilot
	{
		internal const int MaxRecords = 32768;
		internal const int Capacity = 1024;
		internal const int StateFields = 256;
		internal const int DrainPerTick = 128;
		internal const string Schema = "cameo-flight-expansion-v2";
		internal const int WindowTicks = 250;
		internal const int MaxWindowSeats = 64;
		readonly SortedDictionary<ushort, long> serviceWindow = new();
		int windowStart, lastTick;
		long serviceCalls, serviceRejected, serviceAdmitted, invalidTick;
		readonly FlightRecorderCore core;
		readonly FlightIncidents incidents;
		readonly Func<string, int, bool> append;
		readonly string gameUid, runId, sessionId;
		bool closed;
		long drained, writerAccepted, writerRefused, invalidSeat;

		// Header must be accepted before any observations. Admission is not durability.
		internal FlightRecorderPilot(string gameUid, string runId, string sessionId, Func<string, int, bool> append, int tick, Func<string, int, bool> incidentAppend = null)
		{
			this.gameUid = gameUid;
			this.runId = runId;
			this.sessionId = sessionId;
			this.append = append;
			lastTick = tick;
			windowStart = tick / WindowTicks * WindowTicks;
			closed = !append(JsonSerializer.Serialize(new
			{
				schema = Schema, kind = "header", game_uid = gameUid, run_id = runId, session_id = sessionId,
				seat_encoding = "world-player-index-zero-based", module = 1, profile = "pilot", service_window_ticks = WindowTicks,
				diagnostic_only = true, learning_eligible = false, start_tick = tick
			}) + "\n", tick);
			if (!closed && incidentAppend != null)
				incidents = new FlightIncidents(gameUid, runId, sessionId, incidentAppend, tick);

			core = new FlightRecorderCore(Capacity, MaxRecords, StateFields, incidents == null ? null : incidents.Observe);
			// Do not silently downgrade an explicitly requested incident capture.
			if (incidents != null && !incidents.Enabled)
				Complete(tick, "disposed");
		}

		internal bool Enabled => !closed;

		bool Seat(int index, out ushort seat)
		{
			seat = 0;
			if (index < 0 || index >= ushort.MaxValue)
			{
				invalidSeat++;
				return false;
			}
			seat = (ushort)index;
			return true;
		}

		// Window timestamp is the emission tick, not an invented historic event tick.
		// Stable seat ordering, aligned simulation windows, no wall-clock inputs.
		bool Advance(int tick)
		{
			if (tick < lastTick)
			{
				invalidTick++;
				return false;
			}

			lastTick = tick;
			var next = tick / WindowTicks * WindowTicks;
			if (next != windowStart)
			{
				FlushService(tick, false);
				windowStart = next;
			}

			return true;
		}

		void FlushService(int tick, bool terminal)
		{
			foreach (var pair in serviceWindow)
			{
				var result = core.CaptureEvent(tick, pair.Key, 1, FlightKind.Service, 2,
					pair.Value, (ushort)(terminal ? 1 : 0), (ulong)windowStart);
				if (result == FlightResult.Accepted)
					serviceAdmitted += pair.Value;
			}

			serviceWindow.Clear();
		}

		internal void Expansion(int index, int tick, FlightExpansionObservation o)
		{
			if (closed || !Advance(tick) || !Seat(index, out var seat))
				return;
			// Absolute state fields. Minus one is explicitly absent.
			core.CaptureState(tick, seat, 1, 1, o.Selected);
			core.CaptureState(tick, seat, 1, 2, o.ScoredCount);
			core.CaptureState(tick, seat, 1, 3, o.Hops);
			core.CaptureState(tick, seat, 1, 4, o.First);
			core.CaptureState(tick, seat, 1, 5, o.Second);
			core.CaptureState(tick, seat, 1, 6, o.Third);
			core.CaptureState(tick, seat, 1, 7, o.Commit);
			core.CaptureState(tick, seat, 1, 8, o.Previous);
			// An observed selection, not an assertion of the private causal reason.
			core.CaptureEvent(tick, seat, 1, FlightKind.Decision, 1, o.Selected,
				(ushort)(o.Selected >= 0 ? 1 : 2));
		}

		internal void Service(int index, int tick)
		{
			if (closed)
				return;

			serviceCalls++;
			if (!Advance(tick) || !Seat(index, out var seat))
			{
				serviceRejected++;
				return;
			}

			if (!serviceWindow.TryGetValue(seat, out var count) && serviceWindow.Count >= MaxWindowSeats)
			{
				serviceRejected++;
				return;
			}

			serviceWindow[seat] = count + 1;
		}

		internal void Park(int index, int tick, int field)
		{
			if (!closed && Advance(tick) && Seat(index, out var seat))
				core.CaptureEvent(tick, seat, 1, FlightKind.Anomaly, 1, field, 3);
		}

		// A bounded serialization batch on the sim thread. Existing AiLogWriteQueue
		// performs asynchronous file I/O. Benchmark this cost before enabling live.
		internal void Drain(int tick, int limit = DrainPerTick)
		{
			if (!closed && !Advance(tick))
				return;

			incidents?.Flush(tick);
			var text = new StringBuilder();
			var count = 0;
			while (count < limit && core.TryRead(out var r))
			{
				text.Append(JsonSerializer.Serialize(new
				{
					sequence = r.Sequence, tick = r.Tick, seat = r.Seat, module = r.Module,
					kind = (byte)r.Kind, code = r.Code, value = r.Value,
					reason = r.Reason, correlation = r.Correlation
				})).Append('\n');
				count++;
			}
			if (count == 0)
				return;
			drained += count;
			if (append(text.ToString(), tick))
				writerAccepted += count;
			else
				writerRefused += count;
		}

		internal void Complete(int tick, string end)
		{
			if (closed)
				return;
			// A regressing terminal tick is diagnostic failure, not a reason to
			// emit a backwards record or leave the session open.
			if (!Advance(tick))
				tick = lastTick;

			FlushService(tick, true);
			closed = true;
			var r = core.Complete();
			Drain(tick, Capacity);
			incidents?.Complete(tick, end, r, invalidSeat, invalidTick, serviceRejected);
			// Footer is not a durable receipt. Offline validation must compare persisted
			// rows, sequence gaps, writer counters, identity and original replay binding.
			append(JsonSerializer.Serialize(new
			{
				schema = Schema, kind = "footer", game_uid = gameUid, run_id = runId, session_id = sessionId,
				end, end_tick = tick, attempted = r.Attempted, accepted = r.Accepted, queue_full = r.QueueFull,
				quota = r.Quota, state_limit = r.StateLimit, invalid = r.Invalid, unchanged = r.Unchanged,
				invalid_seat = invalidSeat, invalid_tick = invalidTick,
				service_calls = serviceCalls, service_rejected = serviceRejected, service_admitted = serviceAdmitted,
				drained, writer_accepted = writerAccepted, writer_refused = writerRefused,
				durable = false, diagnostic_only = true, learning_eligible = false
			}) + "\n", tick);
		}
	}
}
#endif
