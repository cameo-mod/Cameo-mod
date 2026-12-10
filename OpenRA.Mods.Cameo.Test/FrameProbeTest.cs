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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// LAG-PROBE-01 R2: the DEV frame probe. Window arithmetic is tested directly; the trait itself is pinned by source (it needs a world).
	[TestFixture]
	public sealed class FrameProbeTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static FrameSample Sample(double period, double expected = 40, double sim = 5, double render = 3, double flip = 1, double tickTime = 8, float scale = 1f, float ema = 0f)
			=> new(period, expected, sim, render, flip, tickTime, scale, ema);

		[Test]
		public void AHitchIsTwentyMillisecondsOverWhatThePacingExpects()
		{
			Assert.That(FrameProbeWindow.IsHitch(59.9, 40), Is.False);
			Assert.That(FrameProbeWindow.IsHitch(60.0, 40), Is.True);
			Assert.That(FrameProbeWindow.IsHitch(119.9, 100), Is.False, "scale 2.5 paces ticks at 100 ms: 119.9 is not yet 20 over");
			Assert.That(FrameProbeWindow.IsHitch(120.0, 100), Is.True);
		}

		[Test]
		public void TheHitchThresholdIsTheSmallestSampleThatMovesTheControllerEma()
		{
			// Steady 40 ms ticks, then one sample: 59 ms leaves the EMA at 45.7 (below the 46 ms overload line), 61 ms lifts it to 46.3 (above).
			var calm = new AdaptiveSpeedController(25, 0.15f, 0.30f, 0.01f, 0.04f, 25);
			calm.Update(40, 40);
			calm.Update(59, 40);
			Assert.That(calm.Scale, Is.EqualTo(1f), "59 ms does not slow the game");

			var hit = new AdaptiveSpeedController(25, 0.15f, 0.30f, 0.01f, 0.04f, 25);
			hit.Update(40, 40);
			hit.Update(61, 40);
			Assert.That(hit.Scale, Is.GreaterThan(1.3f), "61 ms slows the game");
			Assert.That(FrameProbeWindow.IsHitch(59, 40), Is.False);
			Assert.That(FrameProbeWindow.IsHitch(61, 40), Is.True);
		}

		[Test]
		public void TheWindowCountsAndKeepsTheMaxima()
		{
			var w = new FrameProbeWindow();
			Assert.That(w.Add(Sample(40)), Is.False);
			Assert.That(w.Add(Sample(300, sim: 280, render: 4)), Is.True, "a 300 ms tick is a hitch");
			Assert.That(w.Add(Sample(120, 100, scale: 2.5f, ema: 99f)), Is.True, "120 ms at a 100 ms pace is exactly 20 over: the boundary counts as a hitch");
			Assert.That(w.Ticks, Is.EqualTo(3));
			Assert.That(w.PeriodMaxMs, Is.EqualTo(300));
			Assert.That(w.PeriodSumMs, Is.EqualTo(460));
			Assert.That(w.OverExpectedSumMs, Is.EqualTo(0 + 260 + 20));
			Assert.That(w.Over100, Is.EqualTo(2));
			Assert.That(w.Over250, Is.EqualTo(1));
			Assert.That(w.SimMaxMs, Is.EqualTo(280));
			Assert.That(w.ScaleMin, Is.EqualTo(1f));
			Assert.That(w.ScaleMax, Is.EqualTo(2.5f));
			Assert.That(w.EmaMaxMs, Is.EqualTo(99f));
		}

		[Test]
		public void APauseIsAGapAndLeftOutOfTheFigures()
		{
			var w = new FrameProbeWindow();
			w.Add(Sample(40));
			Assert.That(w.Add(Sample(FrameProbeWindow.GapMs)), Is.False, "a pause is not a hitch row");
			Assert.That(w.Gaps, Is.EqualTo(1));
			Assert.That(w.GapMaxMs, Is.EqualTo(FrameProbeWindow.GapMs));
			Assert.That(w.Ticks, Is.EqualTo(1));
			Assert.That(w.PeriodMaxMs, Is.EqualTo(40));
		}

		[Test]
		public void HitchRowsRollPerWindow()
		{
			var w = new FrameProbeWindow();
			for (var i = 0; i < FrameProbeWindow.HitchRowCap; i++)
				Assert.That(w.AdmitHitchRow(), Is.True, "row " + i);

			Assert.That(w.AdmitHitchRow(), Is.False, "the 17th row of the window");
			Assert.That(w.HitchRows, Is.EqualTo(FrameProbeWindow.HitchRowCap));
			Assert.That(w.HitchRowsDropped, Is.EqualTo(1));

			w.Reset();
			Assert.That(w.AdmitHitchRow(), Is.True, "the next window starts with a full budget");
			Assert.That(w.HitchRowsDropped, Is.EqualTo(0));
			Assert.That(w.Ticks, Is.EqualTo(0));
			Assert.That(w.ScaleMax, Is.EqualTo(0f));
		}

		[Test]
		public void TheTraitIsRegisteredInTheDevRulesOnly()
		{
			var dev = Source("packaging/dev-logging.yaml");
			Assert.That(dev, Does.Contain("\n\tFrameProbeDev:\n"));
			Assert.That(dev.Split("FrameProbeDev").Length - 1, Is.EqualTo(1), "registered once");
			foreach (var yaml in new[] { "packaging/ai.yaml", "packaging/world.yaml", "packaging/player.yaml", "packaging/fransbot.yaml", "packaging/starcraft.yaml" })
				Assert.That(Source(yaml), Does.Not.Contain("FrameProbeDev"), yaml + " is an official rules file");
		}

		[Test]
		public void TheTraitOnlyReadsAndLogs()
		{
			var src = Source("mods/Cameo.Dev/FrameProbeDev.cs");
			Assert.That(src, Does.Not.Contain("Random"), "no RNG");
			Assert.That(src, Does.Not.Contain("IssueOrder"), "no order");
			Assert.That(src, Does.Not.Contain("QueueOrder"), "no order");
			Assert.That(src, Does.Not.Contain("ProductionQueue"), "no production change");
			Assert.That(src, Does.Not.Contain("SetTickScale"), "it never touches the pacing");
			Assert.That(src, Does.Contain("Game.LastWorldTickTimeMs"), "the sim-only tick time");
			Assert.That(src, Does.Contain("PerfHistory.Items[\"render\"].LastValue"), "the render sample");
			Assert.That(src, Does.Contain("GC.GetTotalPauseDuration()"), "the GC pause time");
			Assert.That(Regex.IsMatch(src, @"if\s*\(pauseDelta\s*>\s*0\)\s*\{\s*var\s+info\s*=\s*GC\.GetGCMemoryInfo\(GCKind\.Any\);"), Is.True, "the runtime's GC record is read only when a pause was seen");
			Assert.That(src, Does.Contain(".Long(\"alloc_kb\""), "allocated KB per window");
			Assert.That(src, Does.Contain(".Long(\"heap_mb\""), "heap MB per window");
			Assert.That(src, Does.Contain("BotDecisionLine.Begin(\"hitch\", tick, \"frame_probe\")"));
			Assert.That(src, Does.Contain("BotDecisionLine.Begin(\"frame\", tick, \"frame_probe\")"));
			Assert.That(src.Split("DateTimeOffset.UtcNow").Length - 1, Is.EqualTo(2), "UTC is read only when a row is written");
			Assert.That(src, Does.Contain("world.Type != WorldType.Regular || world.IsReplay || world.IsLoadingGameSave"), "live games only");
		}

		[Test]
		public void TheControllerAccessorsAreDevOnly()
		{
			var src = Source("mods/Cameo/Traits/AdaptiveGameSpeed.cs").Replace("\r\n", "\n");
			var open = src.IndexOf("#if CAMEO_DEV_LOGGING\n\t\t// LAG-PROBE-01", StringComparison.Ordinal);
			var close = src.IndexOf("#endif", open, StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThanOrEqualTo(0), "the guarded block exists");
			foreach (var name in new[] { "DevPacingActive", "DevScale", "DevEmaPeriodMs" })
			{
				var at = src.IndexOf(name, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(open), name + " sits after the guard opens");
				Assert.That(at, Is.LessThan(close), name + " sits before the guard closes");
				Assert.That(src.Split(name).Length - 1, Is.EqualTo(1), name + " is defined once and used nowhere in this file");
			}
		}
	}
}
