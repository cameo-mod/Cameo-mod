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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// Slice 2c (DEV-only instrumentation, Orchestrator 12-12): the log queue's loss is now provable (M0-c already merges batches per file; 2c adds per-channel counts,
	// the tick/depth drop line, a final-flush evidence flag, ContextLogWriter's appender cache and counted evictions), and the bot timers gain uncapped >=5 ms counts, allocation, the ModularBot overhead and the census parity cost.
	// Nothing here reaches a release build: the timers sit in #if CAMEO_DEV_LOGGING blocks and the queue is a Dev-assembly class.
	[TestFixture]
	public sealed class DevInstrumentation2cTest02
	{
		static string Root([System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
			Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testPath), ".."));

		static string Source(string relative) => File.ReadAllText(Path.Combine(Root(), relative)).Replace("\r\n", "\n");

		static AiLogWriteRequest Req(string file, string text, int tick, string writer = "W", bool final = false) =>
			new AiLogWriteRequest(file, "mutex-" + file, text, tick, writer, final);

		// A sink that records every call (the file and the exact text it was given), and can hold the first call until released.
		sealed class Probe
		{
			public readonly ConcurrentQueue<(string File, string Text, bool Final)> Calls = new();
			public readonly ManualResetEventSlim Entered = new(false);
			public readonly ManualResetEventSlim Gate = new(false);
			public AiLogAppendResult Result = AiLogAppendResult.Appended;
			int first = 1;

			public AiLogAppendResult Sink(AiLogWriteRequest r, out AiLogWriteTiming t)
			{
				t = default;
				if (Interlocked.Exchange(ref first, 0) == 1)
				{
					Entered.Set();
					Gate.Wait();
				}

				Calls.Enqueue((r.FilePath, r.Text, r.FinalRecord));
				return Result;
			}
		}

		// Holds call 1 inside the sink, queues the rest behind it, releases, and waits for the drain: the worker then meets the queued requests together.
		static List<(string File, string Text, bool Final)> RunBehindOneHeldCall(Action<AiLogWriteQueue> enqueueRest, out AiLogWriteQueue queue, Probe probe = null, Action<string> log = null)
		{
			probe ??= new Probe();
			queue = new AiLogWriteQueue(AiLogWriteQueue.DefaultCapacity, AiLogWriteQueue.DefaultMaxPendingChars, probe.Sink, log, 16);
			Assert.That(queue.TryEnqueue(Req("a.log", "first\n", 1)), Is.True);
			Assert.That(probe.Entered.Wait(TimeSpan.FromSeconds(10)), Is.True, "the worker took the first request");
			enqueueRest(queue);
			probe.Gate.Set();
			Assert.That(queue.FlushAndReport(TimeSpan.FromSeconds(20)), Is.True);
			return probe.Calls.ToList();
		}

		[Test]
		public void ChannelCountsAddUpPerWriter()
		{
			var probe = new Probe();
			probe.Gate.Set();
			var logged = new List<string>();
			var q2 = new AiLogWriteQueue(AiLogWriteQueue.DefaultCapacity, 100, probe.Sink, logged.Add, 16);
			q2.TryEnqueue(Req("a.log", "ok\n", 1, "Alpha"));
			q2.TryEnqueue(Req("a.log", new string('z', 200) + "\n", 2, "Alpha"));
			q2.TryEnqueue(Req("b.log", "fine\n", 3, "Beta"));
			Assert.That(q2.FlushAndReport(TimeSpan.FromSeconds(10)), Is.True);
			logged.Clear();
			q2.ReportEvidence(true, q2.Pending);

			Assert.That(logged, Is.EqualTo(new[]
			{
				"[LOG-IO-CHANNEL] writer=Alpha produced=2 accepted=1 written=1 failed=0 dropped=1",
				"[LOG-IO-CHANNEL] writer=Beta produced=1 accepted=1 written=1 failed=0 dropped=0",
				"[LOG-IO-EVIDENCE] complete=false dropped=1 failed=0 unwritten=0 flush_timeouts=0 evicted_rows=0 scope=process final=0",
			}));
		}

		[Test]
		public void TheEvidenceFlagIsTrueOnlyWhenNothingWasLostAndItIsLoggedOncePerState()
		{
			var probe = new Probe();
			probe.Gate.Set();
			var logged = new List<string>();
			var queue = new AiLogWriteQueue(AiLogWriteQueue.DefaultCapacity, AiLogWriteQueue.DefaultMaxPendingChars, probe.Sink, logged.Add, 16);
			queue.TryEnqueue(Req("a.log", "ok\n", 1, "Alpha"));
			Assert.That(queue.FlushAndReport(TimeSpan.FromSeconds(10)), Is.True);

			queue.ReportEvidence(true, 0);
			queue.ReportEvidence(true, 0); // the nine writers' game-over calls reach it with the same counts
			Assert.That(logged.Count(l => l.StartsWith("[LOG-IO-EVIDENCE]", StringComparison.Ordinal)), Is.EqualTo(1), "one verdict for one state");
			Assert.That(logged.Single(l => l.StartsWith("[LOG-IO-EVIDENCE]", StringComparison.Ordinal)),
				Is.EqualTo("[LOG-IO-EVIDENCE] complete=true dropped=0 failed=0 unwritten=0 flush_timeouts=0 evicted_rows=0 scope=process final=0"), "a game-end report is provisional");

			// The process-exit report after the last drain is the only final one, and it is written even when the counts did not change.
			logged.Clear();
			queue.ReportEvidence(true, 0, true);
			Assert.That(logged.Single(l => l.StartsWith("[LOG-IO-EVIDENCE]", StringComparison.Ordinal)),
				Is.EqualTo("[LOG-IO-EVIDENCE] complete=true dropped=0 failed=0 unwritten=0 flush_timeouts=0 evicted_rows=0 scope=process final=1"));

			logged.Clear();
			queue.ReportEvidence(false, 0);
			Assert.That(logged.Single(l => l.StartsWith("[LOG-IO-EVIDENCE]", StringComparison.Ordinal)), Does.StartWith("[LOG-IO-EVIDENCE] complete=false"), "a flush that timed out is not complete");

			logged.Clear();
			queue.ReportEvidence(true, 3);
			Assert.That(logged.Single(l => l.StartsWith("[LOG-IO-EVIDENCE]", StringComparison.Ordinal)), Does.Contain("complete=false").And.Contain("unwritten=3"));

			logged.Clear();
			AiLogWriteQueue.CountEvictedRow();
			queue.ReportEvidence(true, 0);
			Assert.That(logged.Single(l => l.StartsWith("[LOG-IO-EVIDENCE]", StringComparison.Ordinal)), Does.Contain("complete=false").And.Contain("evicted_rows=1"),
				"a row a writer evicted before the queue also makes the evidence incomplete");
		}

		[Test]
		public void AFailedWriteIsCountedPerChannelAndPerMergedRequest()
		{
			var probe = new Probe { Result = AiLogAppendResult.Failed };
			var logged = new List<string>();
			var calls = RunBehindOneHeldCall(q =>
			{
				q.TryEnqueue(Req("a.log", "r1\n", 1, "Alpha"));
				q.TryEnqueue(Req("a.log", "r2\n", 2, "Alpha"));
				q.TryEnqueue(Req("a.log", "r3\n", 3, "Alpha"));
			}, out var queue, probe, logged.Add);

			Assert.That(calls.Count, Is.EqualTo(2), "first + one merged write");
			Assert.That(queue.Failed, Is.EqualTo(4), "one per request, merged or not");
			logged.Clear();
			queue.ReportEvidence(true, queue.Pending);
			Assert.That(logged.Single(l => l.Contains("writer=W ")), Does.Contain("failed=1"), "the first request");
			Assert.That(logged.Single(l => l.Contains("writer=Alpha")), Does.Contain("accepted=3 written=0 failed=3"));
			Assert.That(logged.Last(), Does.StartWith("[LOG-IO-EVIDENCE] complete=false"));
		}

		[Test]
		public void TheDropLineNamesTheTickAndTheQueueDepth()
		{
			var probe = new Probe();
			var logged = new List<string>();
			var queue = new AiLogWriteQueue(1, AiLogWriteQueue.DefaultMaxPendingChars, probe.Sink, logged.Add, 16);
			Assert.That(queue.TryEnqueue(Req("a.log", "one\n", 1, "Alpha")), Is.True);
			Assert.That(probe.Entered.Wait(TimeSpan.FromSeconds(10)), Is.True);
			Assert.That(queue.TryEnqueue(Req("a.log", "two\n", 2, "Alpha")), Is.True, "the one queue slot");
			Assert.That(queue.TryEnqueue(Req("a.log", "three\n", 77, "Alpha")), Is.False, "full");
			probe.Gate.Set();
			Assert.That(queue.FlushAndReport(TimeSpan.FromSeconds(10)), Is.True);

			Assert.That(logged, Does.Contain("[LOG-IO-DROP] writer=Alpha chars=6 reason=full tick=77 pending=2 pending_chars=8 records=1"));
		}

		[Test]
		public void ADropOfAJoinedFlushNamesHowManyRowsItLostAndOnlyTheProcessExitReportIsFinal()
		{
			var logged = new List<string>();
			var queue = new AiLogWriteQueue(8, 20, new Probe().Sink, logged.Add, 16);
			Assert.That(queue.TryEnqueue(Req("a.log", "row1\nrow2\nrow3\nrow4\nrow5\n", 9, "Context")), Is.False, "30 chars over the 20 char budget");
			Assert.That(logged.Single(), Is.EqualTo("[LOG-IO-DROP] writer=Context chars=25 reason=budget tick=9 pending=0 pending_chars=0 records=5"), "one dropped request = 5 rows, not 1");

			var src = Source("OpenRA.Mods.Cameo.Dev/AiLogWriteQueue.cs");
			Assert.That(src, Does.Contain("existing.ReportEvidence(ok, existing.Pending);"), "a game-end report is provisional");
			Assert.That(src, Does.Contain("existing.ReportEvidence(ok, existing.Pending, true);"), "only the process-exit report after the last drain is final");
			Assert.That(src.Split("existing.ReportEvidence(ok, existing.Pending, true);").Length - 1, Is.EqualTo(1));
		}

		[Test]
		public void TheQueueNeverBlocksTheSimAndNoDecisionCodeReadsIt()
		{
			var queue = Source("OpenRA.Mods.Cameo.Dev/AiLogWriteQueue.cs");
			Assert.That(queue, Does.Contain("queue.TryAdd(request)"), "a non-blocking add, never Add()");
			Assert.That(queue, Does.Not.Contain("queue.Add(request)"));

			// The queue is a Dev-assembly class: no sim, bot, module or trait source outside the Dev project refers to it.
			foreach (var dir in new[] { "OpenRA.Mods.Cameo", "OpenRA.Mods.CA", "OpenRA.Mods.Cameo.Unified", "OpenRA.Mods.Fransbot" })
			{
				var path = Path.Combine(Root(), dir);
				if (!Directory.Exists(path))
					continue;

				foreach (var file in Directory.EnumerateFiles(path, "*.cs", SearchOption.AllDirectories))
				{
					if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
						continue;

					var code = string.Join("\n", File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
					Assert.That(code, Does.Not.Contain("AiLogWriteQueue"), file + " must not read the log queue (depth never feeds a decision)");
				}
			}
		}

		[Test]
		public void TheContextLogWriterGroupsPerFileCachesItsAppendersAndCountsEvictions()
		{
			var w = Source("OpenRA.Mods.Cameo.Dev/ContextLogWriter.cs");
			Assert.That(w, Does.Contain("public const int MaxPendingRows = 64;"), "the per-player bound is unchanged");
			Assert.That(w, Does.Contain("appenders.TryGetValue(fileName, out var appender)"), "one appender per file name, not per row");
			Assert.That(w, Does.Contain("rows.RemoveAt(0);\n\t\t\t\tAiLogWriteQueue.CountEvictedRow();"), "an evicted row is counted, never silent");
			Assert.That(w.Split("file.TryAppend(").Length - 1, Is.EqualTo(1), "one queue request per file per flush");
			Assert.That(w, Does.Contain("text.Append(row.Text);"), "the rows of one flush are joined in order");
			Assert.That(w, Does.Contain("Text = text + \"\\n\""), "each row keeps its own record boundary");
		}

		[Test]
		public void TheBotTimersAddFivemsAllocationOverheadAndParityCostInDevCodeOnly()
		{
			var bot = Source("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			Assert.That(bot, Does.Contain("public long Over5Ms;").And.Contain("public long Over5MsAfter10;"));
			Assert.That(bot, Does.Contain("var after10 = !over && world.WorldTick > 10;"), "the first 10 ticks and the game-over ticks are not after-10 play");
			Assert.That(bot, Does.Contain("if (over5 && after10)\n\t\t\t\ts.Over5MsAfter10++;"));
			Assert.That(bot, Does.Contain("GC.GetAllocatedBytesForCurrentThread()"), "per-thread allocation");
			Assert.That(bot, Does.Contain("GC.GetTotalAllocatedBytes(false)"), "the process-wide counter stays beside it");
			Assert.That(bot, Does.Contain("var over = world.IsGameOver;"), "game-over calls are their own bucket");
			Assert.That(bot, Does.Contain("s.GoAllocBytes += allocThread;\n\t\t\t\treturn;"), "a game-over call ends in the go_* bucket");
			var bump = bot.Substring(bot.IndexOf("static void Bump(", StringComparison.Ordinal));
			Assert.That(bump.IndexOf("if (gameOver)", StringComparison.Ordinal), Is.LessThan(bump.IndexOf("s.Ticks += ticks;", StringComparison.Ordinal)), "the game-over split comes before every play-time counter");
			Assert.That(bot, Does.Contain("RecordModuleCall(t, took, gcStart, allocThread, allocProc);"), "the timed span does not include the allocation reads");
			Assert.That(bot, Does.Contain("overheadGoWindowTicks"), "the window row carries the window's own game-over share");
			Assert.That(bot, Does.Contain("var overhead = Math.Max(0, totalTicks - tickModuleTicks - drainTicks);"), "whole tick - modules - drain");

			// The existing fields keep their places: the new ones are appended at the end.
			Assert.That(bot, Does.Contain("ge10ms={5}\"\n\t\t\t\t\t\t\t+ \" ge5ms={6} ge5ms_after10={7} alloc_kb={8:F0}"));
			Assert.That(bot, Does.Contain("{0}={1:F1}ms/{2}c/max{3:F2}/ge10:{4}/ge5:{5}/ge5a10:{6}/akb:{7:F0}/akmax:{8:F0}/go:{9}c,{10:F0}kb"));
			Assert.That(bot, Does.Contain("scope=window_overhead overhead_ms={1:F1} ticks={2} max_ms={3:F2} go_ms={4:F1}"));
			Assert.That(bot, Does.Contain("scope=game module=ModularBot.overhead"));

			// Every new field and call sits inside a CAMEO_DEV_LOGGING block.
			foreach (var marker in new[] { "public long Over5MsAfter10;", "long overheadWindowTicks;", "var allocThreadStart = GC.GetAllocatedBytesForCurrentThread();", "var overhead = Math.Max(0, totalTicks" })
			{
				var at = bot.IndexOf(marker, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(0), marker);
				var open = bot.LastIndexOf("#if CAMEO_DEV_LOGGING", at, StringComparison.Ordinal);
				var close = bot.LastIndexOf("#endif", at, StringComparison.Ordinal);
				var otherwise = bot.LastIndexOf("#else", at, StringComparison.Ordinal);
				Assert.That(open, Is.GreaterThan(close).And.GreaterThan(otherwise), marker + " must sit in the DEV branch");
			}

			var ub = Source("OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(ub, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CensusParityLog()"), "the parity walk is DEV only");
			Assert.That(ub, Does.Contain("stowed_dead={unitCensus.StowedDeadSkipped};parity_us={parityUs}\""), "parity_us is appended at the end of the row");

			var team = Source("OpenRA.Mods.Cameo/Traits/BotModules/BotTeamObservation.cs");
			Assert.That(team, Does.Contain("fog_first={(fogFirst ? 1 : 0)} alloc_kb={allocBytes / 1024}"));
			Assert.That(team, Does.Contain("TEAM-VISIBLE alloc tick={tick} window_ticks="));
			var allocAt = team.IndexOf("var allocStart = System.GC.GetAllocatedBytesForCurrentThread();", StringComparison.Ordinal);
			Assert.That(team.LastIndexOf("#if CAMEO_DEV_LOGGING", allocAt, StringComparison.Ordinal), Is.GreaterThan(team.LastIndexOf("#endif", allocAt, StringComparison.Ordinal)), "DEV only");
		}
	}
}
