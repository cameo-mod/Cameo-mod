#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
#if CAMEO_DEV_LOGGING
using OpenRA.Mods.Cameo.Traits;
#endif

namespace OpenRA.Mods.Cameo.Test
{
	// ALLOC-GC-01 batch 0 (ALLOC_GC_01_DESIGN_FABLE_01 section 3; ALLOC_GC_04 addendum 01 section 4): the gen2 and GC-config rows of the DEV frame
	// probe, and the DEV time/bytes window around AiMatchLogWriter.UpdateSeenMemory. The window class is tested directly (DEV flavour); the trait
	// code is pinned by source in both flavours, including that every new identifier in the release writer sits inside a CAMEO_DEV_LOGGING branch.
	[TestFixture]
	public sealed class AllocGcBatch0Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The lines of a source that lie inside an #if CAMEO_DEV_LOGGING branch (before its #else), one stack frame per #if.
		static List<(string Line, bool Dev)> Classify(string source)
		{
			var result = new List<(string Line, bool Dev)>();
			var frames = new Stack<(bool Dev, bool Else)>();
			foreach (var raw in source.Split('\n'))
			{
				var line = raw.Trim();
				if (line.StartsWith("#if", StringComparison.Ordinal))
					frames.Push((line.StartsWith("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), false));
				else if (line.StartsWith("#else", StringComparison.Ordinal) && frames.Count > 0)
				{
					var top = frames.Pop();
					frames.Push((top.Dev, true));
				}
				else if (line.StartsWith("#endif", StringComparison.Ordinal) && frames.Count > 0)
					frames.Pop();

				var dev = false;
				foreach (var f in frames)
					if (f.Dev && !f.Else)
						dev = true;

				result.Add((raw, dev));
			}

			return result;
		}

		[Test]
		public void TheSeenMemoryBracketIsDevOnlyInTheReleaseWriter()
		{
			var lines = Classify(Source("mods/Cameo/Traits/AiMatchLogWriter.cs"));
			var seen = 0;
			foreach (var (line, dev) in lines)
			{
				foreach (var id in new[] { "seenMemoryWindow", "seenStart", "seenBytes", "DevSpanWindow", "GetAllocatedBytesForCurrentThread" })
				{
					if (!line.Contains(id, StringComparison.Ordinal))
						continue;

					seen++;
					Assert.That(dev, Is.True, $"'{id}' outside a CAMEO_DEV_LOGGING branch: {line.Trim()}");
				}
			}

			Assert.That(seen, Is.GreaterThanOrEqualTo(8), "the bracket, the window field and both flushes are present");
		}

		[Test]
		public void TheBracketWrapsTheWholeUpdateAndFlushesPerWindowAndAtGameOver()
		{
			var src = Source("mods/Cameo/Traits/AiMatchLogWriter.cs");
			var body = src.Split("void UpdateSeenMemory(World world)")[1].Split("internal static bool SignatureChanged")[0];
			Assert.That(body.IndexOf("var seenStart = System.Diagnostics.Stopwatch.GetTimestamp();", StringComparison.Ordinal),
				Is.LessThan(body.IndexOf("var players = world.Players", StringComparison.Ordinal)), "the clock starts before the first statement");
			Assert.That(body.IndexOf("seenMemoryWindow.Add(", StringComparison.Ordinal),
				Is.GreaterThan(body.IndexOf("memory.Observe(", StringComparison.Ordinal)), "the window is fed after the last Observe");
			Assert.That(body, Does.Contain("if (seenMemoryWindow.Due(world.WorldTick))"));
			var gameOver = src.Split("void IGameOver.GameOver(World world)")[1].Split("// Log ownership")[0];
			Assert.That(gameOver, Does.Contain("seenMemoryWindow.TakeLine(world.WorldTick, true,"), "the partial last window is written at game end");
		}

		[Test]
		public void TheWindowClassIsCompiledOnlyInTheDevFlavour()
		{
			var src = Source("mods/Cameo/Traits/DevSpanWindow.cs");
			var code = src.Split("#endregion")[1].TrimStart('\n');
			Assert.That(code, Does.StartWith("#if CAMEO_DEV_LOGGING\n"));
			Assert.That(code.TrimEnd('\n'), Does.EndWith("#endif"));
			Assert.That(code, Does.Not.Contain("Stopwatch"), "the window reads no clock; the caller measures");
		}

		[Test]
		public void TheFrameProbeWritesOneGcConfigRowAndGen2RowsFromBothGcKinds()
		{
			var src = Source("mods/Cameo.Dev/FrameProbeDev.cs");
			Assert.That(src, Does.Contain("BotDecisionLine.Begin(\"gc_config\", tick, \"frame_probe\")"));
			Assert.That(src.Split("BotDecisionLine.Begin(\"gc_config\"").Length - 1, Is.EqualTo(1), "one config row site");
			Assert.That(src, Does.Contain("GC.GetConfigurationVariables()"));
			Assert.That(src, Does.Contain("keys.Sort(StringComparer.Ordinal);"), "the variables are written in a fixed order");
			Assert.That(src, Does.Contain("GCSettings.IsServerGC"));
			Assert.That(src, Does.Contain("GCSettings.LatencyMode"));
			Assert.That(src, Does.Contain("GC.GetGCMemoryInfo(GCKind.FullBlocking)"));
			Assert.That(src, Does.Contain("GC.GetGCMemoryInfo(GCKind.Background)"));
			foreach (var field in new[] { "gc_idx", "gc_compacted", "gc_conc", "gc_pause1_us", "gc_pause2_us", "promoted_kb", "mem_load_mb", "high_load_mb" })
				Assert.That(src.Split("void EmitGen2(")[1], Does.Contain($".Long(\"{field}\"").Or.Contain($".Bool(\"{field}\""), field);
			Assert.That(src, Does.Contain(".Str(\"gc_kind\", \"unmatched\")"), "a gen2 the record no longer shows is counted, not dropped");
			Assert.That(src, Does.Contain("if ((tick - gen2PendingSince) % GcLookTicks == 0)"), "the record is read only while a gen2 is pending, every GcLookTicks");
			Assert.That(src.Split("void IGameOver.GameOver(")[1].Split("EmitWindow(")[0], Does.Contain("LookForGen2(world.WorldTick, gen2Final, true);"),
				"a gen2 still pending at game over is rowed or counted as unmatched before the last window");
			Assert.That(src.Split("DateTimeOffset.UtcNow").Length - 1, Is.EqualTo(2), "the new rows read no UTC clock (FrameProbeTest pins the two existing reads)");
			Assert.That(src, Does.Not.Contain("GCSettings.LatencyMode ="), "observation only: the probe never sets a GC mode");
			Assert.That(src, Does.Not.Contain("GC.Collect("), "observation only: the probe never forces a collection");
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void TheWindowSumsKeepsTheMaximaAndResetsAfterTheLine()
		{
			var w = new DevSpanWindow("SPAN");
			Assert.That(w.Due(5000), Is.False, "an empty window is never due");
			w.Add(100, 2000, 3072);
			w.Add(125, 5000, 1024);
			w.Add(150, 1000, 8192);
			Assert.That(w.Calls, Is.EqualTo(3));
			Assert.That(w.Due(699), Is.False);
			Assert.That(w.Due(700), Is.True, "600 ticks after the first call");

			var line = w.TakeLine(700, false, 1_000_000);
			Assert.That(line, Is.EqualTo("SPAN window tick=700 from=100 calls=3 ms_sum=8.00 ms_max=5.00 kb_sum=12 kb_max=8 final=false"));
			Assert.That(w.Calls, Is.Zero);
			Assert.That(w.Due(100000), Is.False, "the next window starts at its first call");

			w.Add(725, 10, 10);
			Assert.That(w.TakeLine(730, true, 0), Does.EndWith("calls=1 ms_sum=10000.00 ms_max=10000.00 kb_sum=0 kb_max=0 final=true"),
				"a zero frequency is clamped to 1 rather than dividing by zero");
		}
#endif
	}
}
