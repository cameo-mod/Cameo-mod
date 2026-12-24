#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Concurrent;
using System.Threading;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class AiLogWriteQueueScratchTest
	{
		[Test]
		public void GroupedTerminalBytesAndReceiptAccountingAreUnchanged()
		{
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			var timeout = TimeSpan.FromSeconds(5);
			var writes = new ConcurrentQueue<(string Text, bool Final)>();
			var receipt = new AiLogStreamReceipt();
			var queue = new AiLogWriteQueue(16, 10, Sink, null, 8);

			try
			{
				Assert.That(queue.TryEnqueue(Request("hold\n", 0)), Is.True);
				Assert.That(entered.Wait(timeout), Is.True);
				Assert.That(queue.TryEnqueue(Request("body\n", 1)), Is.True);
				Assert.That(queue.TryEnqueue(Request("ignored\n", 2)), Is.False);
				Assert.That(queue.TryEnqueue(Request("end\n", 3, true)), Is.True);
				receipt.Seal();
			}
			finally
			{
				release.Set();
				queue.FlushForGameEnd(timeout, out _);
			}

			Assert.That(queue.Pending, Is.Zero);
			Assert.That(writes.ToArray(), Is.EqualTo(new[] { ("hold\n", false), ("body\nend\n", true) }));
			Assert.That(queue.Stats, Is.EqualTo(new AiLogQueueStats(1, 0, 3, 14, 2, 1)));
			Assert.That(receipt.TryGetSettled(out var snapshot), Is.True);
			Assert.That(snapshot, Is.EqualTo(new AiLogStreamSnapshot(4, 3, 1, 3, 0, 22, 14, 8, 14, 0)));

			AiLogWriteRequest Request(string text, int tick, bool final = false) =>
				new("scratch.log", "scratch", text, tick, "scratch", final, receipt);

			AiLogAppendResult Sink(AiLogWriteRequest request, out AiLogWriteTiming timing)
			{
				timing = default;
				if (request.Tick == 0)
				{
					entered.Set();
					release.Wait();
				}

				writes.Enqueue((request.Text, request.FinalRecord));
				return AiLogAppendResult.Appended;
			}
		}
	}
}
