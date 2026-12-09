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
using System.Diagnostics;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// PERF-SLOW-ROW-01 (PERF_SLOW_ROW_03_SPEC_01): one "slow" row per module call >= SlowRowMinUs, DEV builds only, log-only.
	// No state is read by any logic, no order, no RNG, no yaml, no ablation row. utc_ms is read only on the slow path.
	public sealed partial class ModularBot
	{
		public const long SlowRowMinUs = 2000;
		public const int SlowRowCap = 200;
		public const int SlowRowEarlyCap = 200;
		public const int SlowRowEarlyTick = 10;

		readonly Stopwatch slowClock = Stopwatch.StartNew();
		int slowRows;
		int slowRowsEarly;
		int slowOverflow;
		int slowEarlyOverflow;

		// Called at the DEV module timing site (ModularBot.cs, under moduleLogOn). took = the module call's Stopwatch ticks.
		void RecordSlowCall(IBotTick t, long took, GcStamp gcStart, int tick)
		{
			var us = took * 1000000L / Stopwatch.Frequency;
			if (us < SlowRowMinUs)
				return;

			var early = tick <= SlowRowEarlyTick;
			if (early)
			{
				if (slowRowsEarly >= SlowRowEarlyCap)
				{
					slowEarlyOverflow++;
					return;
				}

				slowRowsEarly++;
			}
			else
			{
				if (slowRows >= SlowRowCap)
				{
					slowOverflow++;
					return;
				}

				slowRows++;
			}

			if (decisionHub?.Decisions.Enabled != true)
				return;

			var gc = gcStart.DeltaCounts();
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("slow", tick, "modular_bot")
				.Int("seat", moduleLogSeat)
				.Int("t", tick)
				.Str("module", ModuleLabel(t))
				.Long("us", us)
				.Long("utc_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
				.Int("gc0", gc.Gen0)
				.Int("gc1", gc.Gen1)
				.Int("gc2", gc.Gen2)
				.Bool("early", early));
		}

		// Game end (ModularBot.FlushModuleTiming, called from BotRoundRobinScheduler.GameOver for registered family bots only).
		// Written once per bot, always, so a missing slow_cap row means the flush never ran (game killed or a classic bot).
		void WriteSlowCap(int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("slow_cap", tick, "modular_bot")
				.Int("seat", moduleLogSeat)
				.Int("cap", SlowRowCap)
				.Int("early_cap", SlowRowEarlyCap)
				.Int("rows", slowRows)
				.Int("early_rows", slowRowsEarly)
				.Int("overflow", slowOverflow)
				.Int("early_overflow", slowEarlyOverflow));
		}

		// Wall clock since this bot was created (world load). Read by the series row only.
		long SlowWallMs => slowClock.ElapsedMilliseconds;
	}
}
#endif
