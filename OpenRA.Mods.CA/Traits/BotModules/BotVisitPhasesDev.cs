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
using System.Diagnostics;
using System.Text;

namespace OpenRA.Mods.CA.Traits
{
	// Sequential boundaries only. The optional cumulative pick clock is removed from
	// each interval so the printed partitions are additive even on repeated rolls.
	public sealed class BotVisitPhasesDev
	{
		readonly (string Name, long Start, long Pick)[] phases = new (string, long, long)[32];
		int count;
		long[] pickClock;

		public void Begin(long start, string name, long[] clock = null)
		{
			pickClock = clock;
			phases[0] = (name, start, 0);
			count = 1;
		}

		public void Next(string name)
		{
			if (count > 0 && count < phases.Length)
				phases[count++] = (name, Stopwatch.GetTimestamp(), pickClock?[0] ?? 0);
		}

		public static long Us(long ticks) => (long)(ticks * 1000000.0 / Stopwatch.Frequency);

		public void Append(StringBuilder parts, long end)
		{
			var picked = pickClock?[0] ?? 0;
			for (var i = 0; i < count; i++)
			{
				var (name, start, before) = phases[i];
				var until = i + 1 < count ? phases[i + 1].Start : end;
				var after = i + 1 < count ? phases[i + 1].Pick : picked;
				parts.Append(" sub_").Append(name).Append("_us=").Append(Us(until - start - (after - before)));
			}

			if (pickClock != null)
				parts.Append(" sub_pick_us=").Append(Us(picked));
		}
	}

	public partial class UnitBuilderBotModuleCA
	{
		readonly BotVisitPhasesDev ubPhases = new();
		int ubPhaseLines;

		readonly struct UnitVisitTiming : IDisposable
		{
			readonly UnitBuilderBotModuleCA owner;
			readonly long start;

			public UnitVisitTiming(UnitBuilderBotModuleCA owner)
			{
				this.owner = owner;
				start = Stopwatch.GetTimestamp();
				owner.ubPhases.Begin(start, "setup", owner.ubSubAcc);
			}

			public void Dispose()
			{
				var end = Stopwatch.GetTimestamp();
				var total = BotVisitPhasesDev.Us(end - start);
				if (total < 5000 || owner.world.WorldTick <= 10 || owner.ubPhaseLines >= 400 || !CameoTelemetry.Enabled(owner.world))
					return;

				owner.ubPhaseLines++;
				var parts = new StringBuilder();
				owner.ubPhases.Append(parts, end);
				Log.Write("debug", $"UB-PERF-02 seat={owner.player.InternalName} tick={owner.world.WorldTick} total_us={total}{parts}");
			}
		}
	}
}
#endif
