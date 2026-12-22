#if CAMEO_DEV_LOGGING
using System;
using System.Diagnostics.Tracing;

namespace OpenRA.Mods.Cameo.Traits
{
	// EventPipe delivers asynchronously. No world reference, logging or formatting on its thread.
	sealed class BotJitEventsDev : EventListener
	{
		const string Provider = "Microsoft-Windows-DotNETRuntime";
		readonly object gate = new();
		readonly (long Thread, ulong Id, long Start)[] starts = new (long, ulong, long)[128];
		readonly (long Start, long Us, long Thread, string Type, string Name, uint Tier)[] rows =
			new (long, long, long, string, string, uint)[512];
		readonly (long Utc, int Tick)[] boundaries = new (long, int)[1024];
		int pending;
		int count;
		int drops;
		int misses;
		int samples;
		long first;
		bool closed;
		bool enabled;

		protected override void OnEventSourceCreated(EventSource source)
		{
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

			var utc = DateTime.UtcNow.Ticks;
			if (samples == 0)
				System.Threading.Volatile.Write(ref first, utc);

			boundaries[samples++ % boundaries.Length] = (utc, tick);
			Flush(2);
		}

		protected override void OnEventWritten(EventWrittenEventArgs e)
		{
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
						drops += pending;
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
					var us = (utc - start.Start) / 10;
					if (us >= 1000)
					{
						if (count == rows.Length)
							drops++;
						else
							rows[count++] = (start.Start, us, thread, data[6] as string, data[7] as string, (flags >> 7) & 7);
					}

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
				end = Math.Min(count, printed + budget);

			while (printed < end)
			{
				var r = rows[printed++];
				Log.Write("debug", $"BOT-JIT-04 tick_hint={TickAt(r.Start)} utc_ticks={r.Start} os_tid={r.Thread} tier={r.Tier} elapsed_us={r.Us} method={r.Type}.{r.Name}");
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
			Flush(rows.Length);
			Log.Write("debug", $"BOT-JIT-04-END enabled={enabled} rows={count} drops={drops} unmatched={misses} pending={pending}");
		}
	}
}
#endif
