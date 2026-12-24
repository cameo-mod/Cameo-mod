#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace OpenRA.Mods.Cameo.Traits
{
	// E3-3 (DEV-only). One FIFO queue and one background writer thread. Writers enqueue a finished string on
	// the sim thread (O(1), never blocks). The named mutex, CreateDirectory, open/write/close and retry/backoff
	// run on the worker only. Single consumer, so record order per file equals enqueue order. A refused enqueue
	// (batch count or text budget full) is dropped and counted; the sim thread is never blocked.
	internal sealed class AiLogWriteRequest
	{
		public readonly string FilePath;
		public readonly string MutexName;
		public readonly string Text;
		public readonly int Tick;
		public readonly string Writer;

		// FinalRecord: the writer's GameOver/Disposing (or end-of-game) record. It is not counted in the text budget of the other
		// batches; final records have their own limit (MaxFinalPendingChars).
		public readonly bool FinalRecord;
		public readonly AiLogStreamReceipt Receipt;

		public AiLogWriteRequest(string filePath, string mutexName, string text, int tick, string writer = "unknown", bool finalRecord = false, AiLogStreamReceipt receipt = null)
		{
			FilePath = filePath;
			MutexName = mutexName;
			Text = text;
			Tick = tick;
			Writer = writer;
			FinalRecord = finalRecord;
			Receipt = receipt;
		}
	}

	// Wall-clock milliseconds per step of one sink call (probe fields).
	internal struct AiLogWriteTiming
	{
		public double MutexMs;
		public double CreateDirMs;
		public double OpenMs;
		public double WriteMs;
		public double CloseMs;
		public double TotalMs;
	}

	// M0-c: the shared queue's cumulative counters, for the writers' end rows (see AiLogWriteQueue.TryGetSharedStats).
	internal readonly record struct AiLogQueueStats(long Dropped, long Failed, long PeakPending, long PeakPendingChars, long SinkCalls, long Merged);

	internal delegate AiLogAppendResult AiLogWriteSink(AiLogWriteRequest request, out AiLogWriteTiming timing);

	internal sealed class AiLogWriteQueue
	{
		// Bounds: 262144 batches, and 16 Mi UTF-16 chars of pending text (about 32 MB).
		// M0-c (12-bot read, 14,024 + 37 refused batches at the old 256): the text budget is the real memory bound; the batch count is
		// only a backstop for a pathological flood of tiny batches. Both are log budgets, not behaviour numbers.
		public const int DefaultCapacity = 1 << 18;
		public const int DefaultMaxPendingChars = 16 * 1024 * 1024;

		// LOG_QUEUE_LARGE_TEXT_01: final records are counted apart, so a large game-end text never uses up the text budget of the other
		// writers' rows. Their memory limit is 256 Mi UTF-16 chars (about 512 MB); the largest game read so far queued about 92 million
		// chars in three texts (12 bots). The queue keeps the writer's own string, it makes no copy at enqueue.
		public const long DefaultMaxFinalPendingChars = 256L * 1024 * 1024;

		// M0-c: after the worker takes a batch it also takes the batches already queued behind it, up to this many, and writes the batches of
		// one file in ONE sink call (one mutex, one open, one write, one close). 12 bots write many tiny batches to about twenty files; a sink
		// call per batch was slower than the producers. The caps are per worker cycle; the char cap is soft (checked after each take).
		public const int DefaultMaxMerge = 512;
		public const int MaxMergeChars = 1 << 20;
		const int RetainGroupCapacity = DefaultMaxMerge;
		const int MaxPooledTextChars = 16 * 1024;
		static readonly UTF8Encoding SinkEncoding = new(false);
		public const int MaxAttempts = 8;
		public static readonly TimeSpan StallThreshold = TimeSpan.FromMilliseconds(50);
		public static readonly TimeSpan GameEndFlushTimeout = TimeSpan.FromSeconds(5);

		static readonly object SharedLock = new object();
		static AiLogWriteQueue shared;

		readonly BlockingCollection<AiLogWriteRequest> queue;
		readonly AiLogWriteSink sink;
		readonly Action<string> log;
		readonly long maxPendingChars;
		readonly int maxMerge;
		long pending;
		long pendingChars; // batches that are not final records
		long pendingFinalChars; // final records
		long dropped;
		long failed;
		long flushTimeouts;
		long peakPending;
		long peakPendingChars;
		long sinkCalls;
		long merged;
		readonly System.Collections.Concurrent.ConcurrentDictionary<string, ChannelCounts> channels = new();
		readonly long evictedAtStart = Interlocked.Read(ref evictedRows); // the evidence counts evictions since this queue began, not the process total
		string lastEvidenceKey;

		// 2c: per writer (channel) counts for the evidence report. produced = every TryEnqueue call, accepted = entered the queue, written = the worker
		// wrote it, failed = the worker gave up on it, dropped = refused at enqueue. produced = accepted + dropped; accepted = written + failed + pending.
		sealed class ChannelCounts
		{
			public long Produced;
			public long Accepted;
			public long Written;
			public long Failed;
			public long Dropped;
		}

		// maxMerge 1 (the default for direct construction) writes one sink call per batch, exactly as before M0-c.
		public AiLogWriteQueue(int capacity, long maxPendingChars, AiLogWriteSink sink, Action<string> log, int maxMerge = 1)
		{
			this.sink = sink;
			this.log = log;
			this.maxPendingChars = maxPendingChars;
			this.maxMerge = Math.Max(1, maxMerge);
			queue = new BlockingCollection<AiLogWriteRequest>(new ConcurrentQueue<AiLogWriteRequest>(), capacity);
			var worker = new Thread(Run) { IsBackground = true, Name = "CameoAiLogWriter" };
			worker.Start();
		}

		// The limit for queued final-record text. Only tests set it.
		internal long MaxFinalPendingChars { get; init; } = DefaultMaxFinalPendingChars;

		// Process-wide queue shared by the six DEV writers (one FIFO, one worker). Created on first append only.
		// The ProcessExit drain is registered here, once, together with the queue.
		public static AiLogWriteQueue Shared
		{
			get
			{
				lock (SharedLock)
				{
					if (shared == null)
					{
						shared = new AiLogWriteQueue(DefaultCapacity, DefaultMaxPendingChars, FileSink,
							msg => Log.Write("debug", msg), DefaultMaxMerge);
						AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
					}

					return shared;
				}
			}
		}

		// Cumulative for the process: refused enqueues (never written).
		public long Dropped => Interlocked.Read(ref dropped);

		// Cumulative for the process: worker-side terminal failures (after retries).
		public long Failed => Interlocked.Read(ref failed);

		// Cumulative for the process: game-end flushes that hit the timeout (only the first is logged).
		public long FlushTimeouts => Interlocked.Read(ref flushTimeouts);

		public long Pending => Interlocked.Read(ref pending);

		// M0-c counters, cumulative for the process, read by the writers' end rows: the largest number of batches and of chars that were waiting
		// at once, the sink calls the worker made (retries included) and the batches that shared a sink call with an earlier batch of the same file.
		public long PeakPending => Interlocked.Read(ref peakPending);
		public long PeakPendingChars => Interlocked.Read(ref peakPendingChars);
		public long SinkCalls => Interlocked.Read(ref sinkCalls);
		public long Merged => Interlocked.Read(ref merged);

		public AiLogQueueStats Stats => new AiLogQueueStats(Dropped, Failed, PeakPending, PeakPendingChars, SinkCalls, Merged);

		// Reads the shared queue if it exists; never creates it (a run with logging off starts no writer thread).
		public static bool TryGetSharedStats(out AiLogQueueStats stats)
		{
			AiLogWriteQueue existing;
			lock (SharedLock)
				existing = shared;

			stats = existing == null ? default : existing.Stats;
			return existing != null;
		}

		static void NotePeak(ref long peak, long value)
		{
			while (true)
			{
				var seen = Interlocked.Read(ref peak);
				if (value <= seen || Interlocked.CompareExchange(ref peak, value, seen) == seen)
					return;
			}
		}

		// Never blocks. False means the batch was refused and counted as dropped, and a [LOG-IO-DROP] line names the
		// writer, the size and the reason. Final records are checked against their own text limit, not the text budget;
		// the queue count bound applies to both.
		public bool TryEnqueue(AiLogWriteRequest request)
		{
			var counts = Channel(request.Writer);
			Interlocked.Increment(ref counts.Produced);
			var chars = request.Text.Length;
			// A tracker is single-producer, and may be sealed only after the
			// last submission returns. Reserve before publication to the worker.
			if (request.Receipt != null && !request.Receipt.TryBegin(chars))
				return Refuse(request, "receipt-sealed");
			var finalRecord = request.FinalRecord;
			var charsNow = AddText(finalRecord, chars);
			if (charsNow > (finalRecord ? MaxFinalPendingChars : maxPendingChars))
			{
				AddText(finalRecord, -chars);
				request.Receipt?.Refused(chars);
				return Refuse(request, finalRecord ? "final-budget" : "budget");
			}

			var textNow = PendingTextChars;
			var pendingNow = Interlocked.Increment(ref pending);
			if (queue.TryAdd(request))
			{
				NotePeak(ref peakPending, pendingNow);
				NotePeak(ref peakPendingChars, textNow);
				Interlocked.Increment(ref counts.Accepted);
				request.Receipt?.Accepted(chars);
				return true;
			}

			Interlocked.Decrement(ref pending);
			AddText(finalRecord, -chars);
			request.Receipt?.Refused(chars);
			return Refuse(request, queue.IsAddingCompleted ? "closed" : "full");
		}

		// Adds to the counter of this kind of batch and returns its new value.
		long AddText(bool finalRecord, int chars) =>
			finalRecord ? Interlocked.Add(ref pendingFinalChars, chars) : Interlocked.Add(ref pendingChars, chars);

		// All queued text, final records included: the pending_chars field and the peak.
		long PendingTextChars => Interlocked.Read(ref pendingChars) + Interlocked.Read(ref pendingFinalChars);

		bool Refuse(AiLogWriteRequest request, string reason)
		{
			Interlocked.Increment(ref dropped);
			Interlocked.Increment(ref Channel(request.Writer).Dropped);
			// 2c: the tick and the queue depth at the refusal are appended at the END of the line.
			log?.Invoke("[LOG-IO-DROP] writer=" + request.Writer + " chars=" + request.Text.Length + " reason=" + reason
				+ " tick=" + request.Tick + " pending=" + Interlocked.Read(ref pending) + " pending_chars=" + PendingTextChars
				+ " records=" + Records(request.Text));
			return false;
		}

		// Waits at most timeout for every accepted batch to be written. Returns true when nothing is left.
		public bool FlushForGameEnd(TimeSpan timeout, out long remaining)
		{
			var clock = Stopwatch.StartNew();
			while (Pending > 0 && clock.Elapsed < timeout)
				Thread.Sleep(5);

			remaining = Pending;
			return remaining == 0;
		}

		// Game-end path (called from the writers' IGameOver). Bounded wait, then logs the outcome.
		// Timeout, drops and failures are never silent. The timeout line is logged once per process;
		// later timeouts are counted (FlushTimeouts) but not logged again.
		public bool FlushAndReport(TimeSpan timeout)
		{
			var ok = FlushForGameEnd(timeout, out var remaining);
			if (!ok)
			{
				if (Interlocked.Increment(ref flushTimeouts) == 1)
					log?.Invoke("[LOG-IO-FLUSH-TIMEOUT] unwritten=" + remaining + " dropped=" + Dropped + " failed=" + Failed);
			}
			else if (Dropped > 0 || Failed > 0)
				log?.Invoke("[LOG-IO-END] dropped=" + Dropped + " failed=" + Failed);

			return ok;
		}

		static long evictedRows;

		// Rows a writer evicted from its own bounded pending list before they reached this queue (ContextLogWriter, 64 per player): process-wide, never silent.
		public static long EvictedRows => Interlocked.Read(ref evictedRows);

		public static void CountEvictedRow() => Interlocked.Increment(ref evictedRows);

		// A request can carry several joined records (ContextLogWriter joins up to 64 rows of one flush): the line count says how many rows one drop lost.
		static int Records(string text)
		{
			var n = 0;
			foreach (var c in text)
				if (c == '\n')
					n++;

			return n;
		}

		ChannelCounts Channel(string writer) => channels.GetOrAdd(writer ?? "unknown", _ => new ChannelCounts());

		// 2c final-flush evidence check (DEV only): one line per channel and one verdict line, written once per distinct state (the writers' game-over
		// calls reach it with the same counts). complete=true only when the flush finished, nothing was dropped or failed, no writer evicted a row and
		// nothing is left unwritten, i.e. every record a writer produced is in its file. An analysis of a run reads this flag first. Never feeds a decision.
		//
		// Provisional vs final: every writer's game-over callback flushes and reports, but a LATER writer's callback can still enqueue its final record, so a
		// game-end line is provisional (final=0) and may say complete=true too early. Only the report after the last drain at process exit is final=1; an
		// analysis trusts the LAST line and only when it says final=1. The counts are cumulative for the process (scope=process), not per game.
		public void ReportEvidence(bool flushOk, long remaining, bool final = false)
		{
			var lines = new List<string>();
			foreach (var kv in channels.OrderBy(k => k.Key, StringComparer.Ordinal))
			{
				var c = kv.Value;
				lines.Add("[LOG-IO-CHANNEL] writer=" + kv.Key + " produced=" + Interlocked.Read(ref c.Produced) + " accepted=" + Interlocked.Read(ref c.Accepted)
					+ " written=" + Interlocked.Read(ref c.Written) + " failed=" + Interlocked.Read(ref c.Failed) + " dropped=" + Interlocked.Read(ref c.Dropped));
			}

			var evicted = EvictedRows - evictedAtStart;
			var complete = flushOk && remaining == 0 && Dropped == 0 && Failed == 0 && evicted == 0;
			lines.Add("[LOG-IO-EVIDENCE] complete=" + (complete ? "true" : "false") + " dropped=" + Dropped + " failed=" + Failed
				+ " unwritten=" + remaining + " flush_timeouts=" + FlushTimeouts + " evicted_rows=" + evicted
				+ " scope=process final=" + (final ? "1" : "0"));

			var key = string.Join("|", lines);
			lock (channels)
			{
				if (key == lastEvidenceKey)
					return;

				lastEvidenceKey = key;
			}

			foreach (var line in lines)
				log?.Invoke(line);
		}

		// Process exit (ProcessExit of the shared queue only). Same bound and report as the game-end flush, so
		// lines from producers without their own game-end flush (Engagement, Context) are written before exit.
		public bool DrainForProcessExit() => FlushAndReport(GameEndFlushTimeout);

		// Writers' game-end flush. Reads the existing shared queue only: it never creates the queue or its thread,
		// so a run with logging off starts no writer thread.
		public static void FlushSharedForGameEnd()
		{
			AiLogWriteQueue existing;
			lock (SharedLock)
				existing = shared;

			if (existing == null)
				return;

			var ok = existing.FlushAndReport(GameEndFlushTimeout);
			existing.ReportEvidence(ok, existing.Pending);
		}

		static void OnProcessExit(object sender, EventArgs e)
		{
			AiLogWriteQueue existing;
			lock (SharedLock)
				existing = shared;

			if (existing == null)
				return;

			var ok = existing.DrainForProcessExit();
			existing.ReportEvidence(ok, existing.Pending, true);
		}

		void Run()
		{
			// M0-c: one worker cycle = the batch that was waited for, plus the batches already queued behind it (up to maxMerge, or about
			// MaxMergeChars chars). With maxMerge 1 a cycle is exactly one batch and one sink call, as before.
			var cycle = new List<AiLogWriteRequest>(maxMerge);
			var groups = new List<List<AiLogWriteRequest>>();
			var byFile = new Dictionary<(string File, string Mutex), List<AiLogWriteRequest>>();
			foreach (var first in queue.GetConsumingEnumerable())
			{
				cycle.Add(first);
				var chars = first.Text.Length;
				while (cycle.Count < maxMerge && chars < MaxMergeChars && queue.TryTake(out var next))
				{
					cycle.Add(next);
					chars += next.Text.Length;
				}

				try
				{
					WriteCycle(cycle, groups, byFile);
				}
				finally
				{
					cycle.Clear();
				}
			}
		}

		// Groups the cycle's batches by file (and mutex name), in first-seen order. Inside a group the batches stay in enqueue order, so the
		// record order per file equals the enqueue order; there is no order between files and there never was.
		void WriteCycle(List<AiLogWriteRequest> cycle, List<List<AiLogWriteRequest>> groups,
			Dictionary<(string File, string Mutex), List<AiLogWriteRequest>> byFile)
		{
			if (cycle.Count == 1)
			{
				WriteGroup(cycle);
				return;
			}

			var groupCount = 0;
			try
			{
				foreach (var request in cycle)
				{
					var key = (request.FilePath ?? string.Empty, request.MutexName ?? string.Empty);
					if (!byFile.TryGetValue(key, out var group))
					{
						if (groupCount == groups.Count)
							groups.Add(new List<AiLogWriteRequest>());

						group = groups[groupCount++];
						byFile.Add(key, group);
					}

					group.Add(request);
				}

				for (var i = 0; i < groupCount; i++)
					WriteGroup(groups[i]);
			}
			finally
			{
				byFile.Clear();
				for (var i = 0; i < groupCount; i++)
				{
					var group = groups[i];
					group.Clear();
					if (group.Capacity > RetainGroupCapacity)
						group.Capacity = 0;
				}

				if (groups.Count > RetainGroupCapacity)
					groups.RemoveRange(RetainGroupCapacity, groups.Count - RetainGroupCapacity);
			}
		}

		// One sink call for the whole group. Every batch of the group is settled exactly as a single batch was: its receipt, the pending
		// counters and the failed counter (one per batch) are updated in the finally block, whatever the sink did.
		void WriteGroup(List<AiLogWriteRequest> group)
		{
			var request = group[0];
			if (group.Count > 1)
			{
				var total = 0;
				var finalRecord = false;
				foreach (var member in group)
				{
					total += member.Text.Length;
					finalRecord |= member.FinalRecord;
				}

				var text = string.Create(total, group, static (destination, members) =>
				{
					foreach (var member in members)
					{
						member.Text.AsSpan().CopyTo(destination);
						destination = destination[member.Text.Length..];
					}
				});

				request = new AiLogWriteRequest(request.FilePath, request.MutexName, text, request.Tick, request.Writer, finalRecord);
				Interlocked.Add(ref merged, group.Count - 1);
			}

			var written = false;
			try
			{
				written = Write(request, group.Count);
			}
			catch (Exception e)
			{
				Interlocked.Add(ref failed, group.Count);
				log?.Invoke("[LOG-IO-FAIL] file=" + Path.GetFileName(request.FilePath) + " tick=" + request.Tick
					+ " exception=" + e.GetType().Name);
			}
			finally
			{
				foreach (var member in group)
				{
					var counts = Channel(member.Writer);
					if (written)
						Interlocked.Increment(ref counts.Written);
					else
						Interlocked.Increment(ref counts.Failed);

					member.Receipt?.Finished(member.Text.Length, written);
					AddText(member.FinalRecord, -member.Text.Length);
					Interlocked.Decrement(ref pending);
				}
			}
		}

		bool Write(AiLogWriteRequest request, int batches)
		{
			var result = AiLogAppendResult.Failed;
			for (var attempt = 1; attempt <= MaxAttempts; attempt++)
			{
				Interlocked.Increment(ref sinkCalls);
				result = sink(request, out var timing);
				if (timing.TotalMs > StallThreshold.TotalMilliseconds)
					log?.Invoke(StallLine(request, timing, batches));

				if (result != AiLogAppendResult.RetryableFailure || attempt == MaxAttempts)
					break;

				// Backoff on the worker only, between attempts: 10, 20, 40, 80, 160, 300, 300 ms (910 ms in all).
				Thread.Sleep(Math.Min(1 << Math.Min(attempt - 1, 5), 30) * 10);
			}

			if (result != AiLogAppendResult.Appended)
			{
				Interlocked.Add(ref failed, batches);
				log?.Invoke("[LOG-IO-FAIL] file=" + Path.GetFileName(request.FilePath) + " tick=" + request.Tick
					+ " result=" + result + (batches > 1 ? " batches=" + batches : string.Empty));
			}

			return result == AiLogAppendResult.Appended;
		}

		static string StallLine(AiLogWriteRequest r, AiLogWriteTiming t, int batches)
		{
			return "[LOG-IO-STALL] file=" + Path.GetFileName(r.FilePath)
				+ " bytes=" + Encoding.UTF8.GetByteCount(r.Text)
				+ " tick=" + r.Tick
				+ " ms=" + Ms(t.TotalMs)
				+ " mutex_ms=" + Ms(t.MutexMs)
				+ " create_dir_ms=" + Ms(t.CreateDirMs)
				+ " open_ms=" + Ms(t.OpenMs)
				+ " write_ms=" + Ms(t.WriteMs)
				+ " close_ms=" + Ms(t.CloseMs)
				+ (batches > 1 ? " batches=" + batches : string.Empty);
		}

		static string Ms(double ms) => ms.ToString("F1", CultureInfo.InvariantCulture);

		static double Lap(Stopwatch lap)
		{
			var ms = lap.Elapsed.TotalMilliseconds;
			lap.Restart();
			return ms;
		}

		// Real sink. Same protocol as the former AiLogFileAppender.Append (named mutex with 100 ms wait,
		// CreateDirectory, append UTF-8 without BOM), with each step timed. Internal for the I/O tests.
		internal static AiLogAppendResult FileSink(AiLogWriteRequest r, out AiLogWriteTiming t)
		{
			var timing = default(AiLogWriteTiming);
			var total = Stopwatch.StartNew();
			var lap = Stopwatch.StartNew();
			Mutex mutex = null;
			var owned = false;
			try
			{
				mutex = new Mutex(false, r.MutexName);
				try { owned = mutex.WaitOne(TimeSpan.FromMilliseconds(100)); }
				catch (AbandonedMutexException) { owned = true; }

				timing.MutexMs = Lap(lap);
				if (!owned)
					return AiLogAppendResult.RetryableFailure;

				Directory.CreateDirectory(Path.GetDirectoryName(r.FilePath));
				timing.CreateDirMs = Lap(lap);

				using (var stream = new FileStream(r.FilePath, FileMode.Append, FileAccess.Write, FileShare.Read))
				{
					timing.OpenMs = Lap(lap);
					WriteUtf8(stream, r.Text);
					timing.WriteMs = Lap(lap);
				}

				timing.CloseMs = Lap(lap);
				return AiLogAppendResult.Appended;
			}
			catch
			{
				return AiLogAppendResult.Failed;
			}
			finally
			{
				if (owned)
				{
					try { mutex.ReleaseMutex(); }
					catch { }
				}

				mutex?.Dispose();
				timing.TotalMs = total.Elapsed.TotalMilliseconds;
				t = timing;
			}
		}

		static void WriteUtf8(Stream stream, string text)
		{
			// The encoding buffer belongs solely to this synchronous sink invocation.
			if (text.Length > MaxPooledTextChars)
			{
				var owned = SinkEncoding.GetBytes(text);
				stream.Write(owned, 0, owned.Length);
				return;
			}

			var buffer = ArrayPool<byte>.Shared.Rent(SinkEncoding.GetMaxByteCount(text.Length));
			try
			{
				var count = SinkEncoding.GetBytes(text.AsSpan(), buffer.AsSpan());
				stream.Write(buffer, 0, count);
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
			}
		}
	}

	// [GAMEOVER-MS] (E3 H-4, Opus _05): DEV only, no behaviour change. Each end-of-game writer reports how long its handler
	// took: enqueue = time inside AiLogFileAppender.TryAppend, build = the rest of the handler (text build and the game-end
	// flush included), so build + enqueue = the whole handler.
	internal static class AiGameOverProbe
	{
		internal static Action<string> Sink = msg => Log.Write("debug", msg);

		internal static string Line(string writer, TimeSpan build, TimeSpan enqueue, int chars)
		{
			return "[GAMEOVER-MS] writer=" + writer
				+ " build=" + build.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture)
				+ " enqueue=" + enqueue.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture)
				+ " chars=" + chars.ToString(CultureInfo.InvariantCulture);
		}

		internal static void Report(string writer, TimeSpan whole, TimeSpan enqueue, int chars)
		{
			Sink(Line(writer, whole - enqueue, enqueue, chars));
		}
	}
}
