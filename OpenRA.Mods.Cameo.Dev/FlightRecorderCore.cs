// REPLAY-FORENSICS-01: isolated DEV producer core, no engine dependencies.
// Intended for OpenRA.Mods.Cameo.Dev only, after owner acceptance.
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;

namespace OpenRA.Mods.Cameo.Traits
{
	internal enum FlightKind : byte { Snapshot = 1, Delta, Decision, Service, Outcome, Anomaly }
	internal enum FlightResult : byte { Accepted, Unchanged, QueueFull, Quota, StateLimit, Invalid, Closed }
	internal readonly record struct FlightRecord(long Sequence, int Tick, ushort Seat, ushort Module,
		FlightKind Kind, ushort Code, long Value, ushort Reason, ulong Correlation);
	internal readonly record struct FlightProducerReceipt(long Attempted, long Accepted, long QueueFull,
		long Quota, long StateLimit, long Invalid, long Unchanged, int StateFields)
	{
		// This is producer admission only, not a persisted or game-completion receipt.
		public bool LosslessAdmission => Attempted == Accepted;
	}

	// Single simulation-thread producer and one drain consumer. No reflection, engine state,
	// wall-clock decisions, RNG, disk access, blocking enqueue or gameplay callbacks.
	// IDs/reason semantics must be versioned by a separate producer registry.
	internal sealed class FlightRecorderCore
	{
		readonly int ownerThread = Environment.CurrentManagedThreadId;
		readonly int maxStateFields;
		readonly long maxRecords;
		readonly Channel<FlightRecord> channel;
		readonly Action<FlightRecord, FlightResult> observe;
		readonly Dictionary<(ushort Seat, ushort Module, ushort Field), long> state = new();
		long attempted, accepted, queueFull, quota, stateLimit, invalid, unchanged;
		int lastTick = -1;
		bool closed;

		public FlightRecorderCore(int capacity, long maxRecords, int maxStateFields, Action<FlightRecord, FlightResult> observe = null)
		{
			if (capacity < 1 || capacity > 65536 || maxRecords < 1 || maxRecords > 10000000 ||
				maxStateFields < 1 || maxStateFields > 65536)
				throw new ArgumentOutOfRangeException(nameof(capacity));

			this.maxRecords = maxRecords;
			this.observe = observe;
			this.maxStateFields = maxStateFields;
			// Wait mode is deliberate: TryWrite returns false instead of silently evicting records.
			channel = Channel.CreateBounded<FlightRecord>(new BoundedChannelOptions(capacity)
			{
				FullMode = BoundedChannelFullMode.Wait,
				SingleReader = true,
				SingleWriter = true,
				AllowSynchronousContinuations = false
			});
		}

		void RequireOwner()
		{
			if (Environment.CurrentManagedThreadId != ownerThread)
				throw new InvalidOperationException("Forensic capture must use its owning simulation thread.");
		}

		bool Valid(int tick, ushort seat, ushort module, ushort code) =>
			tick >= 0 && tick >= lastTick && seat != ushort.MaxValue && module != 0 && code != 0;

		FlightResult Refuse(FlightResult result)
		{
			// Every rejected capture attempt is visible as a sequence gap and in the receipt.
			attempted++;
			switch (result)
			{
				case FlightResult.QueueFull: queueFull++; break;
				case FlightResult.Quota: quota++; break;
				case FlightResult.StateLimit: stateLimit++; break;
				case FlightResult.Invalid: invalid++; break;
			}
			return result;
		}

		FlightResult Admit(int tick, ushort seat, ushort module, FlightKind kind, ushort code,
			long value, ushort reason, ulong correlation)
		{
			var record = new FlightRecord(attempted + 1, tick, seat, module, kind, code, value, reason, correlation);
			FlightResult result;
			if (accepted >= maxRecords)
				result = Refuse(FlightResult.Quota);
			else if (!channel.Writer.TryWrite(record))
				result = Refuse(FlightResult.QueueFull);
			else
			{
				attempted++;
				accepted++;
				result = FlightResult.Accepted;
			}

			// Optional diagnostic observer receives valid attempted records even if
			// the primary queue refused them. No effect on admission result.
			observe?.Invoke(record, result);
			return result;
		}

		// Capture scalar state at an existing decision/state-transition boundary.
		// forceSnapshot emits a new absolute baseline even when unchanged.
		// The cache advances ONLY after successful enqueue; a lost change can be retried,
		// but the original missing transition remains explicitly lost.
		public FlightResult CaptureState(int tick, ushort seat, ushort module, ushort field, long value, bool forceSnapshot = false)
		{
			RequireOwner();
			if (closed)
				return FlightResult.Closed;
			if (!Valid(tick, seat, module, field))
				return Refuse(FlightResult.Invalid);

			lastTick = tick;
			var key = (seat, module, field);
			var known = state.TryGetValue(key, out var previous);
			if (!forceSnapshot && known && previous == value)
			{
				unchanged++;
				return FlightResult.Unchanged;
			}

			if (!known && state.Count >= maxStateFields)
				return Refuse(FlightResult.StateLimit);

			// Delta means an absolute replacement, not an arithmetic difference.
			var result = Admit(tick, seat, module, forceSnapshot || !known ? FlightKind.Snapshot : FlightKind.Delta,
				field, value, 0, 0);
			if (result == FlightResult.Accepted)
				state[key] = value;
			return result;
		}

		// Correlation = exact existing request/mission/event identity when available, otherwise zero.
		// Record already computed values/reasons; never run new decision code to generate a log.
		public FlightResult CaptureEvent(int tick, ushort seat, ushort module, FlightKind kind,
			ushort code, long value, ushort reason = 0, ulong correlation = 0)
		{
			RequireOwner();
			if (closed)
				return FlightResult.Closed;
			if (!Valid(tick, seat, module, code) || kind is not (FlightKind.Decision or FlightKind.Service or FlightKind.Outcome or FlightKind.Anomaly))
				return Refuse(FlightResult.Invalid);

			lastTick = tick;
			return Admit(tick, seat, module, kind, code, value, reason, correlation);
		}

		// Called only by the single consumer. Accepted is not synonymous with written.
		public bool TryRead(out FlightRecord record) => channel.Reader.TryRead(out record);
		public bool DrainComplete => channel.Reader.Completion.IsCompletedSuccessfully;

		// Finish is idempotent and owner-thread-only. Consumer must finish writing and
		// provide a separate durable receipt; no join or I/O on simulation thread.
		public FlightProducerReceipt Complete()
		{
			RequireOwner();
			if (!closed)
			{
				closed = true;
				channel.Writer.TryComplete();
			}
			return new FlightProducerReceipt(attempted, accepted, queueFull, quota, stateLimit, invalid, unchanged, state.Count);
		}
	}
}
#endif
