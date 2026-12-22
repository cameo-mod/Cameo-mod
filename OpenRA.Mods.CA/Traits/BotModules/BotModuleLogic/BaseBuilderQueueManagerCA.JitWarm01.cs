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

#if CAMEO_DEV_LOGGING
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.CA.Traits
{
	// JIT-WARM-01 (DEV, record only): the first crawl-rank step of a world is written even when it is fast, so a warmed first step shows as a row
	// and not as a missing slow row. Nothing here is read by a decision.
	partial class BaseBuilderQueueManagerCA
	{
		static readonly object JitFirstStepMark = new();
		static readonly ConditionalWeakTable<World, object> JitFirstStepWritten = new();

		JitFirstStep BeginJitFirstStep() => JitFirstStepWritten.TryGetValue(world, out _) ? default : new JitFirstStep(this);

		readonly ref struct JitFirstStep
		{
			readonly BaseBuilderQueueManagerCA manager;
			readonly int stepTickBefore;
			readonly long start;
			readonly long jitMethods;
			readonly TimeSpan jitTime;
			readonly TimeSpan pause;

			internal JitFirstStep(BaseBuilderQueueManagerCA manager)
			{
				this.manager = manager;
				stepTickBefore = manager.paStepTick;
				jitMethods = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
				jitTime = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
				pause = GC.GetTotalPauseDuration();
				start = Stopwatch.GetTimestamp();
			}

			public void Dispose()
			{
				// A real step sets paStepTick during the call; an early return or a deferred step does not.
				var world = manager?.world;
				if (world == null || stepTickBefore == world.WorldTick || manager.paStepTick != world.WorldTick)
					return;

				var elapsed = Stopwatch.GetTimestamp() - start;
				var compiled = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - jitMethods;
				var compiling = System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - jitTime;
				var paused = GC.GetTotalPauseDuration() - pause;
				JitFirstStepWritten.AddOrUpdate(world, JitFirstStepMark);
				if (CameoTelemetry.Enabled(world))
					Log.Write("debug", string.Format(CultureInfo.InvariantCulture,
						"JIT-FIRST-STEP phase=crawl_rank tick={0} seed={1} seat={2} us={3} jit_methods={4} jit_us={5} gc_pause_us={6}",
						world.WorldTick, world.LobbyInfo.GlobalSettings.RandomSeed, Array.IndexOf(world.Players, manager.player),
						elapsed * 1000000 / Stopwatch.Frequency, compiled, compiling.Ticks / 10, paused.Ticks / 10));
			}
		}
	}
}
#endif
