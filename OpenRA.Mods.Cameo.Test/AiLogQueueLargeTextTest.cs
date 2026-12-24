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
using System.Threading;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// LOG_QUEUE_LARGE_TEXT_01: a large final text must not use up the text budget of the other writers' rows.
	[TestFixture]
	public sealed class AiLogQueueLargeTextTest
	{
		static AiLogWriteRequest Req(string text, int tick, bool finalRecord) =>
			new AiLogWriteRequest("unused.log", "unused-mutex", text, tick, "TestWriter", finalRecord);

		// Holds the worker on its first batch until the gate opens, so everything enqueued meanwhile stays pending.
		static AiLogWriteSink Gated(ConcurrentQueue<int> lengths, ManualResetEventSlim gate) =>
			(AiLogWriteRequest r, out AiLogWriteTiming t) =>
			{
				gate.Wait(TimeSpan.FromSeconds(30));
				lengths.Enqueue(r.Text.Length);
				t = default;
				return AiLogAppendResult.Appended;
			};

		[Test]
		public void AFinalTextOverSixteenMillionCharsLeavesTheOtherRowsTheirBudget()
		{
			var gate = new ManualResetEventSlim(false);
			var lengths = new ConcurrentQueue<int>();
			var logs = new ConcurrentQueue<string>();
			var queue = new AiLogWriteQueue(64, AiLogWriteQueue.DefaultMaxPendingChars, Gated(lengths, gate), logs.Enqueue);
			var large = new string('x', AiLogWriteQueue.DefaultMaxPendingChars + 1);

			Assert.That(queue.TryEnqueue(Req(large, 1, true)), Is.True);
			Assert.That(queue.TryEnqueue(Req("end row\n", 2, false)), Is.True);
			Assert.That(queue.TryEnqueue(Req("decision\n", 3, false)), Is.True);
			Assert.That(queue.PeakPendingChars, Is.EqualTo(large.Length + 8 + 9), "the peak counts final text too");

			gate.Set();
			Assert.That(queue.FlushAndReport(TimeSpan.FromSeconds(30)), Is.True);
			Assert.That(lengths.ToArray(), Is.EqualTo(new[] { large.Length, 8, 9 }));
			Assert.That(queue.Dropped, Is.EqualTo(0));
			Assert.That(logs.Count, Is.EqualTo(0));
		}

		[Test]
		public void FinalTextHasItsOwnLimitAndBothCountersAreFreedAfterTheWrite()
		{
			var gate = new ManualResetEventSlim(false);
			var lengths = new ConcurrentQueue<int>();
			var logs = new ConcurrentQueue<string>();
			var queue = new AiLogWriteQueue(64, 10, Gated(lengths, gate), logs.Enqueue) { MaxFinalPendingChars = 50 };
			var final = new string('f', 40) + "\n";

			Assert.That(queue.TryEnqueue(Req(final, 0, true)), Is.True, "41 of 50 final chars");
			Assert.That(queue.TryEnqueue(Req(final, 1, true)), Is.False, "82 of 50 final chars");
			Assert.That(queue.TryEnqueue(Req("line 0\n", 2, false)), Is.True, "7 of 10 chars");
			Assert.That(queue.TryEnqueue(Req("line 1\n", 3, false)), Is.False, "14 of 10 chars");
			Assert.That(logs.ToArray(), Is.EqualTo(new[]
			{
				"[LOG-IO-DROP] writer=TestWriter chars=41 reason=final-budget tick=1 pending=1 pending_chars=41 records=1",
				"[LOG-IO-DROP] writer=TestWriter chars=7 reason=budget tick=3 pending=2 pending_chars=48 records=1",
			}));

			gate.Set();
			Assert.That(queue.FlushForGameEnd(TimeSpan.FromSeconds(30), out _), Is.True);
			Assert.That(queue.TryEnqueue(Req(final, 4, true)), Is.True, "the final counter is back at zero");
			Assert.That(queue.TryEnqueue(Req("line 2\n", 5, false)), Is.True, "the other counter is back at zero");
			Assert.That(queue.FlushForGameEnd(TimeSpan.FromSeconds(30), out _), Is.True);
			Assert.That(lengths.ToArray(), Is.EqualTo(new[] { 41, 7, 41, 7 }));
		}
	}
}
