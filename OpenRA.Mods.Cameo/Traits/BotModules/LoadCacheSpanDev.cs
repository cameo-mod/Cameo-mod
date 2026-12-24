#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System.Diagnostics;
using System.Globalization;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// M5-a LOAD-BASELINE (mod side, DEV only): the wall time of one bot load cache build, as one
	/// <c>LOAD-CACHE</c> row on the perf channel. A timestamp is read before and after the work and nothing else
	/// changes, so the behaviour is the same. The whole file is compiled only with CAMEO_DEV_LOGGING.
	/// The engine-side stage rows (PerfTimer hooks, map scan terms, the loading-screen boundary) are not here.
	/// </summary>
	static class LoadCacheSpanDev
	{
		public static long Begin()
		{
			return Stopwatch.GetTimestamp();
		}

		public static void End(World world, string cache, long started)
		{
			var ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("perf", string.Format(CultureInfo.InvariantCulture,
					"LOAD-CACHE cache={0} ms={1:F3} tick={2} load=1", cache, ms, world.WorldTick));
		}
	}
}
#endif
