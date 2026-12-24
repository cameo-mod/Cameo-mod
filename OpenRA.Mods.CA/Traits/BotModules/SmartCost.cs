#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime;
using System.Text;

namespace OpenRA.Mods.CA.Traits
{
	// One simulation thread per visit. Spans are inclusive and can nest.
	public static class SmartCost
	{
		[ThreadStatic] static Dictionary<string, (int Calls, long Us)> totals;
		[ThreadStatic] static bool active;
		[ThreadStatic] static long end;
		[ThreadStatic] static long endGc;
		[ThreadStatic] static long endJit;

		public static void Stop()
		{
			if (!active)
				return;
			end = Stopwatch.GetTimestamp();
			endGc = GC.GetTotalPauseDuration().Ticks;
			endJit = JitInfo.GetCompilationTime(currentThread: true).Ticks;
		}

		public static Scope Visit(Player player, string module)
		{
			if (active || player == null || player.World.WorldTick <= 10 || !CameoTelemetry.Enabled(player.World))
				return default;

			(totals ??= new(StringComparer.Ordinal)).Clear();
			end = 0;
			active = true;
			return new Scope(player, module ?? "unknown");
		}

		public static Scope Span(string name) => active ? new Scope(null, name) : default;

		public readonly struct Scope : IDisposable
		{
			readonly Player player;
			readonly string name;
			readonly long start, gc, jit;

			internal Scope(Player player, string name)
			{
				this.player = player;
				this.name = name;
				gc = GC.GetTotalPauseDuration().Ticks;
				jit = JitInfo.GetCompilationTime(currentThread: true).Ticks;
				start = Stopwatch.GetTimestamp();
			}

			public void Dispose()
			{
				if (name == null)
					return;
				if (player != null)
					active = false;
				var stopped = player != null && end != 0;
				var elapsed = Stopwatch.GetElapsedTime(start, stopped ? end : Stopwatch.GetTimestamp()).Ticks;
				var pause = (stopped ? endGc : GC.GetTotalPauseDuration().Ticks) - gc;
				var compile = (stopped ? endJit : JitInfo.GetCompilationTime(currentThread: true).Ticks) - jit;
				var own = Math.Max(0L, elapsed - pause - compile) / 10;
				if (player == null)
				{
					totals.TryGetValue(name, out var previous);
					totals[name] = (previous.Calls + 1, previous.Us + own);
					return;
				}

				if (own < 5000 || totals.Count == 0)
					return;
				var line = new StringBuilder($"SMART-COST t={player.World.WorldTick} seat={Array.IndexOf(player.World.Players, player)} module={name} elapsed_us={elapsed / 10} gc_pause_us={pause / 10} jit_us={compile / 10} own_us={own}");
				foreach (var pair in totals)
					line.Append($" {pair.Key}_calls={pair.Value.Calls} {pair.Key}_us={pair.Value.Us}");
				Log.Write("debug", line.ToString());
			}
		}
	}
}
#endif
