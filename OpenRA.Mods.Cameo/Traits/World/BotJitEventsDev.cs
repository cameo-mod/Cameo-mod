#if CAMEO_DEV_LOGGING
using System;
using System.Diagnostics.Tracing;

namespace OpenRA.Mods.Cameo.Traits
{
	// PERF-JITROWS-GAMETHREAD-01: the bounded list behind the BOT-JIT-04 rows. Only compiles on the game thread take a place, the others are counted and summed.
	// While the game thread is not known (0) every compile takes a place, as before. Times are in 100 ns units.
	sealed class BotJitRowBookDev(int capacity)
	{
		readonly (long Start, long Us, long Thread, string Type, string Name, uint Tier)[] rows =
			new (long, long, long, string, string, uint)[capacity];

		public int Count { get; private set; }
		public int FullDrops { get; private set; }
		public int OtherCount { get; private set; }
		public long OtherTime { get; private set; }

		public (long Start, long Us, long Thread, string Type, string Name, uint Tier) this[int index] => rows[index];

		public void Add(long gameThread, long start, long time, long thread, string type, string name, uint tier)
		{
			if (gameThread != 0 && thread != gameThread)
			{
				OtherCount++;
				OtherTime += time;
				return;
			}

			var us = time / 10;
			if (us < 1000)
				return;

			if (Count == rows.Length)
				FullDrops++;
			else
				rows[Count++] = (start, us, thread, type, name, tier);
		}
	}

	// Its one event is delivered on the thread that writes it, so the listener learns the system id of the game thread.
	sealed class BotJitThreadSourceDev : EventSource
	{
		internal const string SourceName = "OpenRA-Cameo-GameThread";
		internal static readonly BotJitThreadSourceDev Log = new();

		BotJitThreadSourceDev()
			: base(SourceName) { }

		[Event(1, Level = EventLevel.Informational)]
		public void Here() => WriteEvent(1);
	}

	// EventPipe delivers asynchronously. No world reference, logging or formatting on its thread.
	sealed class BotJitEventsDev : EventListener
	{
		const string Provider = "Microsoft-Windows-DotNETRuntime";
		readonly object gate = new();
		readonly (long Thread, ulong Id, long Start)[] starts = new (long, ulong, long)[128];
		readonly BotJitRowBookDev rows = new(512);
		readonly (long Utc, int Tick)[] boundaries = new (long, int)[1024];
		int pending;
		int pairDrops;
		int misses;
		int samples;
		long first;
		bool closed;
		bool enabled;
		bool asking;
		long gameThread;
		int lastRowTick = -1;

		internal long GameThread => System.Threading.Volatile.Read(ref gameThread);

		protected override void OnEventSourceCreated(EventSource source)
		{
			if (source.Name == BotJitThreadSourceDev.SourceName)
			{
				EnableEvents(source, EventLevel.Informational);
				return;
			}

			if (source.Name != Provider)
				return;

			try
			{
				EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x10);
				enabled = true;
			}
			catch (Exception)
			{
				enabled = false;
			}
		}

		internal void Mark(int tick)
		{
			if (tick <= 10 || closed)
				return;

			if (samples == 0)
			{
				asking = true;
				BotJitThreadSourceDev.Log.Here();
				asking = false;
			}

			var utc = DateTime.UtcNow.Ticks;
			if (samples == 0)
				System.Threading.Volatile.Write(ref first, utc);

			boundaries[samples++ % boundaries.Length] = (utc, tick);
			Flush(2);
		}

		protected override void OnEventWritten(EventWrittenEventArgs e)
		{
			if (e.EventSource.Name == BotJitThreadSourceDev.SourceName)
			{
				if (asking)
					System.Threading.Volatile.Write(ref gameThread, e.OSThreadId);

				return;
			}

			var from = System.Threading.Volatile.Read(ref first);
			if (from == 0 || e.EventId is not (145 or 143) || e.EventSource.Name != Provider)
				return;

			var utc = e.TimeStamp.ToUniversalTime().Ticks;
			var data = e.Payload;
			if (utc < from || data == null || data.Count < 8)
				return;

			var id = data[0] switch { ulong u => u, long l => unchecked((ulong)l), _ => 0UL };
			var thread = e.OSThreadId;
			if (id == 0 || thread == 0)
				return;

			lock (gate)
			{
				if (closed)
					return;

				if (e.EventId == 145)
				{
					if (pending == starts.Length)
					{
						pairDrops += pending;
						pending = 0; // Discard ambiguous pairs as a group.
					}

					starts[pending++] = (thread, id, utc);
					return;
				}

				var flags = data[5] switch { uint u => u, int i => unchecked((uint)i), _ => 0U };
				// Require the matching JIT start instead of inferring compilation from a load flag.
				for (var i = pending - 1; i >= 0; i--)
				{
					var start = starts[i];
					if (start.Id != id || start.Thread != thread)
						continue;

					starts[i] = starts[--pending];
					rows.Add(GameThread, start.Start, utc - start.Start, thread, data[6] as string, data[7] as string, (flags >> 7) & 7);
					return;
				}

				misses++;
			}
		}

		int TickAt(long utc)
		{
			for (var n = samples - 1; n >= Math.Max(0, samples - boundaries.Length); n--)
			{
				var b = boundaries[n % boundaries.Length];
				if (b.Utc <= utc)
					return b.Tick;
			}

			return -1;
		}

		int printed;

		void Flush(int budget)
		{
			int end;
			lock (gate)
				end = Math.Min(rows.Count, printed + budget);

			while (printed < end)
			{
				var r = rows[printed++];
				lastRowTick = TickAt(r.Start);
				Log.Write("debug", $"BOT-JIT-04 tick_hint={lastRowTick} utc_ticks={r.Start} os_tid={r.Thread} tier={r.Tier} elapsed_us={r.Us} method={r.Type}.{r.Name}");
			}
		}

		internal void Finish()
		{
			lock (gate)
			{
				if (closed)
					return;

				closed = true;
			}

			Dispose();
			Flush(rows.Count);

			// full_drops above 0: after last_row_tick a missing row means UNKNOWN. pair_drops above 0: some compiles of any thread were never matched.
			Log.Write("debug", $"BOT-JIT-04-END enabled={enabled} rows={rows.Count} drops={rows.FullDrops + pairDrops} unmatched={misses} pending={pending} " +
				$"full_drops={rows.FullDrops} pair_drops={pairDrops} last_row_tick={lastRowTick} other_count={rows.OtherCount} other_ms={rows.OtherTime / 10000} game_tid={GameThread}");
		}
	}
}
#endif
