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

#if CAMEO_DEV_LOGGING
using System;
using System.Globalization;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// ALLOC-GC-01 batch 0 (e), DEV only: calls, time and bytes of one timed span per window of <see cref="WindowTicks"/> world ticks
	/// (count, sum and max). Pure: the caller measures (clock ticks, thread bytes) and passes the clock frequency to the line,
	/// so the class reads no clock. Nothing reads it but the perf line it writes.
	/// </summary>
	internal sealed class DevSpanWindow
	{
		public const int WindowTicks = 600;

		readonly string name;
		int windowStart = -1;
		long ticksSum;
		long ticksMax;
		long bytesSum;
		long bytesMax;

		public DevSpanWindow(string name)
		{
			this.name = name;
		}

		/// <summary>Calls added since the last line.</summary>
		public int Calls { get; private set; }

		public void Add(int tick, long ticks, long bytes)
		{
			if (windowStart < 0)
				windowStart = tick;

			Calls++;
			ticksSum += ticks;
			bytesSum += bytes;
			if (ticks > ticksMax)
				ticksMax = ticks;
			if (bytes > bytesMax)
				bytesMax = bytes;
		}

		/// <summary>True when the window that started at the first call since the last line has run <see cref="WindowTicks"/> ticks.</summary>
		public bool Due(int tick) => windowStart >= 0 && tick - windowStart >= WindowTicks;

		/// <summary>The window as one line, then a fresh window. <paramref name="final"/> marks the partial last window at game end.</summary>
		public string TakeLine(int tick, bool final, long frequency)
		{
			var f = Math.Max(1, frequency);
			var line = string.Format(CultureInfo.InvariantCulture,
				"{0} window tick={1} from={2} calls={3} ms_sum={4:F2} ms_max={5:F2} kb_sum={6} kb_max={7} final={8}",
				name, tick, windowStart, Calls, ticksSum * 1000.0 / f, ticksMax * 1000.0 / f, bytesSum >> 10, bytesMax >> 10, final ? "true" : "false");

			windowStart = -1;
			Calls = 0;
			ticksSum = ticksMax = bytesSum = bytesMax = 0;
			return line;
		}
	}
}
#endif
