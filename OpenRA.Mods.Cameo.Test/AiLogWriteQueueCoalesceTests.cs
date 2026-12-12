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
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// M0-c (DEV log queue, master plan addendum 02 R11). At 12 bots the shared queue refused 14,024 context batches and 37 decision batches
	// (reason=full, capacity 256) because the worker made one sink call (mutex, open, write, close) per batch. The worker now writes the
	// batches already queued behind the one it waited for, grouped by file, in one sink call per file. These tests hold the worker busy with
	// a gated sink so the backlog is deterministic: nothing here depends on timing.
	[TestFixture]
	public sealed class AiLogWriteQueueCoalesceTests
	{
		static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

		static AiLogWriteRequest Req(string file, int tick, AiLogStreamReceipt receipt = null) =>
			new AiLogWriteRequest(file, "mutex-" + file, "line " + tick + "\n", tick, "test", false, receipt);

		// The text of the requests for ticks from..to, in order (each request is "line N\n").
		static string Lines(int from, int to) => string.Concat(Enumerable.Range(from, to - from + 1).Select(i => "line " + i + "\n"));

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// A sink that holds every call at the gate and records the file and text of each call it makes.
		sealed class GatedSink
		{
			public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(false);
			public readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false);
			public readonly ConcurrentQueue<(string File, string Text)> Calls = new ConcurrentQueue<(string File, string Text)>();
			public Func<int, AiLogAppendResult> Result = _ => AiLogAppendResult.Appended;
			int count;

			public AiLogAppendResult Write(AiLogWriteRequest r, out AiLogWriteTiming t)
			{
				Entered.Set();
				Gate.Wait();
				Calls.Enqueue((r.FilePath, r.Text));
				t = default;
				return Result(Interlocked.Increment(ref count));
			}
		}

		// Enqueues request 0 and waits until the worker is inside the sink with it, so everything enqueued afterwards is a backlog.
		static void HoldTheWorker(AiLogWriteQueue queue, GatedSink sink)
		{
			Assert.That(queue.TryEnqueue(Req("a.log", 0)), Is.True);
			Assert.That(sink.Entered.Wait(Wait), Is.True, "the worker took request 0");
		}

		[Test]
		public void BatchesQueuedBehindABusyWriteAreWrittenAsOneCallInEnqueueOrder()
		{
			var sink = new GatedSink();
			var queue = new AiLogWriteQueue(64, long.MaxValue, sink.Write, null, 16);
			HoldTheWorker(queue, sink);
			for (var i = 1; i <= 9; i++)
				Assert.That(queue.TryEnqueue(Req("a.log", i)), Is.True);

			sink.Gate.Set();
			Assert.That(queue.FlushForGameEnd(Wait, out var remaining), Is.True);

			Assert.That(remaining, Is.EqualTo(0));
			Assert.That(sink.Calls.Select(c => c.Text).ToArray(), Is.EqualTo(new[] { Lines(0, 0), Lines(1, 9) }));
			Assert.That(queue.SinkCalls, Is.EqualTo(2));
			Assert.That(queue.Merged, Is.EqualTo(8));
			Assert.That(queue.Dropped, Is.EqualTo(0));
			Assert.That(queue.Pending, Is.EqualTo(0));
		}

		[Test]
		public void EachFileKeepsItsOrderAndFilesAreNeverMixed()
		{
			var sink = new GatedSink();
			var queue = new AiLogWriteQueue(64, long.MaxValue, sink.Write, null, 16);
			HoldTheWorker(queue, sink);
			foreach (var (file, tick) in new[] { ("a.log", 1), ("b.log", 2), ("a.log", 3), ("b.log", 4), ("c.log", 5) })
				Assert.That(queue.TryEnqueue(Req(file, tick)), Is.True);

			sink.Gate.Set();
			Assert.That(queue.FlushForGameEnd(Wait, out _), Is.True);

			var calls = sink.Calls.ToArray();
			Assert.That(calls.Length, Is.EqualTo(4), "request 0, then one call each for a.log, b.log and c.log");
			Assert.That(calls.Where(c => c.File == "a.log").Select(c => c.Text).ToArray(), Is.EqualTo(new[] { Lines(0, 0), Lines(1, 1) + Lines(3, 3) }));
			Assert.That(calls.Single(c => c.File == "b.log").Text, Is.EqualTo(Lines(2, 2) + Lines(4, 4)));
			Assert.That(calls.Single(c => c.File == "c.log").Text, Is.EqualTo(Lines(5, 5)));
		}

		[Test]
		public void WithoutAMergeLimitEveryBatchIsItsOwnSinkCall()
		{
			var sink = new GatedSink();
			var queue = new AiLogWriteQueue(64, long.MaxValue, sink.Write, null);
			HoldTheWorker(queue, sink);
			for (var i = 1; i <= 5; i++)
				Assert.That(queue.TryEnqueue(Req("a.log", i)), Is.True);

			sink.Gate.Set();
			Assert.That(queue.FlushForGameEnd(Wait, out _), Is.True);

			Assert.That(sink.Calls.Select(c => c.Text).ToArray(), Is.EqualTo(Enumerable.Range(0, 6).Select(i => Lines(i, i)).ToArray()));
			Assert.That(queue.SinkCalls, Is.EqualTo(6));
			Assert.That(queue.Merged, Is.EqualTo(0));
		}

		[Test]
		public void TheMergeLimitBoundsOneWorkerCycle()
		{
			var sink = new GatedSink();
			var queue = new AiLogWriteQueue(64, long.MaxValue, sink.Write, null, 4);
			HoldTheWorker(queue, sink);
			for (var i = 1; i <= 9; i++)
				Assert.That(queue.TryEnqueue(Req("a.log", i)), Is.True);

			sink.Gate.Set();
			Assert.That(queue.FlushForGameEnd(Wait, out _), Is.True);

			Assert.That(sink.Calls.Select(c => c.Text).ToArray(), Is.EqualTo(new[] { Lines(0, 0), Lines(1, 4), Lines(5, 8), Lines(9, 9) }));
		}

		[Test]
		public void ABacklogFarAboveTheOldCapacityIsKeptAndWrittenInFewCalls()
		{
			var sink = new GatedSink();
			var queue = new AiLogWriteQueue(4096, long.MaxValue, sink.Write, null, AiLogWriteQueue.DefaultMaxMerge);
			HoldTheWorker(queue, sink);
			for (var i = 1; i <= 1000; i++)
				Assert.That(queue.TryEnqueue(Req("a.log", i)), Is.True, "batch " + i);

			sink.Gate.Set();
			Assert.That(queue.FlushForGameEnd(Wait, out _), Is.True);

			Assert.That(queue.Dropped, Is.EqualTo(0), "the old capacity of 256 refused these");
			Assert.That(queue.SinkCalls, Is.EqualTo(3), "request 0, then 512 batches, then 488");
			Assert.That(queue.Merged, Is.EqualTo(998));
			Assert.That(string.Concat(sink.Calls.Select(c => c.Text)), Is.EqualTo(Lines(0, 1000)), "every line, in order");
		}

		[Test]
		public void AFailedMergedWriteFailsEveryBatchOfTheGroupOnce()
		{
			var logs = new ConcurrentQueue<string>();
			var sink = new GatedSink { Result = n => n == 1 ? AiLogAppendResult.Appended : AiLogAppendResult.Failed };
			var queue = new AiLogWriteQueue(64, long.MaxValue, sink.Write, logs.Enqueue, 16);
			var receipt = new AiLogStreamReceipt();
			Assert.That(queue.TryEnqueue(Req("a.log", 0, receipt)), Is.True);
			Assert.That(sink.Entered.Wait(Wait), Is.True);
			for (var i = 1; i <= 3; i++)
				Assert.That(queue.TryEnqueue(Req("a.log", i, receipt)), Is.True);

			sink.Gate.Set();
			Assert.That(queue.FlushForGameEnd(Wait, out _), Is.True);

			Assert.That(queue.Failed, Is.EqualTo(3), "one per batch of the failed group");
			Assert.That(logs.ToArray(), Is.EqualTo(new[] { "[LOG-IO-FAIL] file=a.log tick=1 result=Failed batches=3" }));
			receipt.Seal();
			Assert.That(receipt.TryGetSettled(out var snapshot), Is.True);
			Assert.That(snapshot.Written, Is.EqualTo(1));
			Assert.That(snapshot.Failed, Is.EqualTo(3));
			Assert.That(snapshot.Settled, Is.True);
		}

		[Test]
		public void TheTextBudgetIsFreedAfterAMergedWrite()
		{
			var sink = new GatedSink();

			// "line N\n" is 7 chars: a budget of 40 holds five batches.
			var queue = new AiLogWriteQueue(64, 40, sink.Write, null, 16);
			HoldTheWorker(queue, sink);
			for (var i = 1; i <= 4; i++)
				Assert.That(queue.TryEnqueue(Req("a.log", i)), Is.True);

			Assert.That(queue.TryEnqueue(Req("a.log", 5)), Is.False, "42 chars pending would exceed 40");
			Assert.That(queue.Dropped, Is.EqualTo(1));

			sink.Gate.Set();
			Assert.That(queue.FlushForGameEnd(Wait, out _), Is.True);
			Assert.That(queue.TryEnqueue(Req("a.log", 6)), Is.True, "the merged write returned its chars to the budget");
			Assert.That(queue.FlushForGameEnd(Wait, out _), Is.True);

			Assert.That(sink.Calls.Select(c => c.Text).ToArray(), Is.EqualTo(new[] { Lines(0, 0), Lines(1, 4), Lines(6, 6) }));
		}

		[Test]
		public void PeakCountersSeeTheBacklog()
		{
			var sink = new GatedSink();
			var queue = new AiLogWriteQueue(4096, long.MaxValue, sink.Write, null, 16);
			HoldTheWorker(queue, sink);
			for (var i = 1; i <= 99; i++)
				Assert.That(queue.TryEnqueue(Req("a.log", i)), Is.True);

			// 100 batches wait at once: ticks 0-9 are 7 chars each, ticks 10-99 are 8 chars each.
			Assert.That(queue.PeakPending, Is.EqualTo(100));
			Assert.That(queue.PeakPendingChars, Is.EqualTo(10 * 7 + 90 * 8));

			sink.Gate.Set();
			Assert.That(queue.FlushForGameEnd(Wait, out _), Is.True);
			Assert.That(queue.PeakPending, Is.EqualTo(100), "a peak never falls");
			Assert.That(queue.Stats.PeakPending, Is.EqualTo(100));
			Assert.That(queue.Stats.Merged, Is.EqualTo(queue.Merged));
		}

		[Test]
		public void TheSharedQueueIsBuiltWithTheMergeLimitAndABackstopCapacity()
		{
			Assert.That(AiLogWriteQueue.DefaultCapacity, Is.GreaterThanOrEqualTo(65536), "was 256: 14,024 context batches refused at 12 bots");
			Assert.That(AiLogWriteQueue.DefaultMaxMerge, Is.GreaterThan(1));
			Assert.That(AiLogWriteQueue.DefaultMaxPendingChars, Is.EqualTo(16 * 1024 * 1024), "the text budget is unchanged");

			var source = Source("mods/Cameo.Dev/AiLogWriteQueue.cs");
			Assert.That(source, Does.Contain("msg => Log.Write(\"debug\", msg), DefaultMaxMerge);"));
			Assert.That(source, Does.Contain("public AiLogWriteQueue(int capacity, long maxPendingChars, AiLogWriteSink sink, Action<string> log, int maxMerge = 1)"));
		}

		[Test]
		public void TheDecisionLogEndRowCarriesTheWholeGameTotals()
		{
			var source = Source("mods/Cameo.Dev/BotDecisionLogSinkDev.cs");
			Assert.That(source, Does.Contain(".Int(\"refused_batches\", refusedBatches)"), "the old fields stay");
			Assert.That(source, Does.Contain(".Int(\"refused_lines\", refusedLines)"));
			Assert.That(source, Does.Contain(".Long(\"refused_batches_total\", refusedBatchesTotal)"));
			Assert.That(source, Does.Contain(".Long(\"refused_lines_total\", refusedLinesTotal)"));
			Assert.That(source, Does.Contain("refusedBatchesTotal++;"));
			Assert.That(source, Does.Contain("refusedLinesTotal += pendingLines;"));
			Assert.That(source, Does.Not.Contain("refusedBatchesTotal = 0"), "the totals never reset");
			Assert.That(source, Does.Not.Contain("refusedLinesTotal = 0"));
			Assert.That(source, Does.Contain("AiLogWriteQueue.TryGetSharedStats(out var queueStats)"));
			Assert.That(source, Does.Contain(".Long(\"queue_dropped\", queueStats.Dropped)"));
			Assert.That(source, Does.Contain(".Long(\"queue_peak_pending\", queueStats.PeakPending)"));
			Assert.That(source, Does.Contain(".Long(\"queue_merged\", queueStats.Merged)"));
		}
	}
}
