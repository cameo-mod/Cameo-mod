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

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>One world tick as the frame probe sees it. All times are in milliseconds.</summary>
	public readonly struct FrameSample
	{
		/// <summary>Wall time since the previous probe tick (the same period the AdaptiveGameSpeed controller measures).</summary>
		public readonly double PeriodMs;

		/// <summary>The period a healthy tick would have at the current pacing: the base timestep times the controller scale.</summary>
		public readonly double ExpectedMs;

		/// <summary>Game.LastWorldTickTimeMs: the sim-only time of the previous World.Tick (no render, no wait).</summary>
		public readonly double SimMs;

		public readonly double RenderMs;
		public readonly double FlipMs;
		public readonly double TickTimeMs;
		public readonly float Scale;
		public readonly float EmaMs;

		public FrameSample(double periodMs, double expectedMs, double simMs, double renderMs, double flipMs, double tickTimeMs, float scale, float emaMs)
		{
			PeriodMs = periodMs;
			ExpectedMs = expectedMs;
			SimMs = simMs;
			RenderMs = renderMs;
			FlipMs = flipMs;
			TickTimeMs = tickTimeMs;
			Scale = scale;
			EmaMs = emaMs;
		}
	}

	/// <summary>
	/// LAG-PROBE-01 (R2, DEV only): the counters of one window of WindowTicks world ticks, and the rolling cap on its "hitch" rows.
	/// Pure arithmetic over the samples handed in: no clock, no game state, no randomness, no I/O. The trait (FrameProbeDev) owns the clock reads.
	/// A hitch is a tick whose period is HitchExtraMs or more above what the current pacing expects. With no slowdown (scale 1, a 40 ms
	/// timestep) that is a period of 60 ms or more, which is also the smallest single sample that moves the controller's EMA (alpha 0.3) past its
	/// overload threshold (40 + 0.3 x (60 - 40) = 46 ms = 40 x 1.15).
	/// </summary>
	public sealed class FrameProbeWindow
	{
		public const int WindowTicks = 300;
		public const double HitchExtraMs = 20.0;
		public const int HitchRowCap = 16;

		/// <summary>A period at or above this is a pause, an alt-tab or a menu, not a frame: it is counted as a gap and left out of every other figure.</summary>
		public const double GapMs = 5000.0;

		public int Ticks { get; private set; }
		public int Gaps { get; private set; }
		public double GapMaxMs { get; private set; }
		public double PeriodSumMs { get; private set; }
		public double PeriodMaxMs { get; private set; }
		public double OverExpectedSumMs { get; private set; }
		public int Hitches { get; private set; }
		public int Over100 { get; private set; }
		public int Over250 { get; private set; }
		public int HitchRows { get; private set; }
		public int HitchRowsDropped { get; private set; }
		public double SimMaxMs { get; private set; }
		public double SimSumMs { get; private set; }
		public double RenderMaxMs { get; private set; }
		public double RenderSumMs { get; private set; }
		public double FlipMaxMs { get; private set; }
		public double TickTimeMaxMs { get; private set; }
		public float ScaleMin { get; private set; } = float.MaxValue;
		public float ScaleMax { get; private set; }
		public float EmaMaxMs { get; private set; }

		public static bool IsHitch(double periodMs, double expectedMs) => periodMs >= expectedMs + HitchExtraMs;

		public static bool IsGap(double periodMs) => periodMs >= GapMs;

		/// <summary>Fold one tick in. Returns true when the tick is a hitch (the caller may then ask AdmitHitchRow).</summary>
		public bool Add(in FrameSample s)
		{
			if (IsGap(s.PeriodMs))
			{
				Gaps++;
				GapMaxMs = Math.Max(GapMaxMs, s.PeriodMs);
				return false;
			}

			Ticks++;
			PeriodSumMs += s.PeriodMs;
			PeriodMaxMs = Math.Max(PeriodMaxMs, s.PeriodMs);
			OverExpectedSumMs += Math.Max(0.0, s.PeriodMs - s.ExpectedMs);
			if (s.PeriodMs >= 100.0)
				Over100++;
			if (s.PeriodMs >= 250.0)
				Over250++;

			SimSumMs += s.SimMs;
			SimMaxMs = Math.Max(SimMaxMs, s.SimMs);
			RenderSumMs += s.RenderMs;
			RenderMaxMs = Math.Max(RenderMaxMs, s.RenderMs);
			FlipMaxMs = Math.Max(FlipMaxMs, s.FlipMs);
			TickTimeMaxMs = Math.Max(TickTimeMaxMs, s.TickTimeMs);
			ScaleMin = Math.Min(ScaleMin, s.Scale);
			ScaleMax = Math.Max(ScaleMax, s.Scale);
			EmaMaxMs = Math.Max(EmaMaxMs, s.EmaMs);

			if (!IsHitch(s.PeriodMs, s.ExpectedMs))
				return false;

			Hitches++;
			return true;
		}

		/// <summary>The rolling cap: at most HitchRowCap hitch rows per window; the rest are counted and reported in the window row.</summary>
		public bool AdmitHitchRow()
		{
			if (HitchRows >= HitchRowCap)
			{
				HitchRowsDropped++;
				return false;
			}

			HitchRows++;
			return true;
		}

		public void Reset()
		{
			Ticks = 0;
			Gaps = 0;
			GapMaxMs = 0;
			PeriodSumMs = 0;
			PeriodMaxMs = 0;
			OverExpectedSumMs = 0;
			Hitches = 0;
			Over100 = 0;
			Over250 = 0;
			HitchRows = 0;
			HitchRowsDropped = 0;
			SimMaxMs = 0;
			SimSumMs = 0;
			RenderMaxMs = 0;
			RenderSumMs = 0;
			FlipMaxMs = 0;
			TickTimeMaxMs = 0;
			ScaleMin = float.MaxValue;
			ScaleMax = 0;
			EmaMaxMs = 0;
		}
	}
}
