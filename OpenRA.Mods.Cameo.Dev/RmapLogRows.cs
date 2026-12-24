#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Globalization;
using System.Text;

namespace OpenRA.Mods.Cameo.Traits
{
	// E-RMAP-C readers (DEV only, PLAYTEST_20261209D_ERMAP_BC_DESIGN_04 reader table). The pure half of RmapLogWriterDev: row builders and the
	// small bookkeeping classes, with no engine type, no World and no I/O, so the release test assembly links this file and pins the exact lines.
	// The rows are OBSERVATION: they are written from numbers the engine's ResourceMapBotModule publishes, plus (census only) one omniscient
	// count the writer computes from the world. Nothing here is ever read back by a bot.
	internal static class RmapLogRows
	{
		public const string SeatType = "rmap_seat";
		public const string CensusType = "rmap_census";
		public const string ObsType = "rmap_obs";
		public const string SlowType = "rmap_slow";
		public const string PicksType = "picks_on_unknown";
		public const string EndType = "rmap_end";

		// PERF rule (user, 2026-11-30): ticks 0..10 are excluded from every spike gate; after tick 10 no call may reach 5 ms.
		public const int EarlyTick = 10;
		public const long BudgetUs = 5000;

		// The floor of a slow row, the same as the module call rows of ModularBot (SlowRowMinUs): a quieter call is not a row.
		public const long SlowMinUs = 2000;

		static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

		public static string KnowledgeName(int knowledge) => knowledge switch
		{
			0 => "not_ready",
			1 => "partial",
			2 => "ready",
			_ => "unknown",
		};

		/// <summary>Stopwatch ticks to microseconds; 0 for a non-positive frequency.</summary>
		public static long ToUs(long ticks, long frequency) => frequency <= 0 || ticks <= 0 ? 0 : ticks * 1000000L / frequency;

		/// <summary>One per seat, once, when its region grid first exists. first_refresh_tick is the seat's first bot tick (B does the full refresh there).</summary>
		public static string Seat(string gameId, string seat, int tick, int regions, int columns, int rows, int sideLength, int scanRadius,
			int firstRefreshTick, int capturesPerTick, int readyPercent, int freshTicks, int staleCycles, bool timing, bool exploreMap, bool fogEnabled)
		{
			var b = Begin(SeatType, gameId, seat, tick);
			Int(b, "regions", regions);
			Int(b, "columns", columns);
			Int(b, "rows", rows);
			Int(b, "side", sideLength);
			Int(b, "scan_radius", scanRadius);
			Int(b, "first_refresh_tick", firstRefreshTick);
			Bool(b, "first_tick_late", firstRefreshTick > EarlyTick);
			Int(b, "captures_per_tick", capturesPerTick);
			Int(b, "ready_percent", readyPercent);
			Int(b, "fresh_ticks", freshTicks);
			Int(b, "stale_cycles", staleCycles);
			Bool(b, "timing", timing);
			Bool(b, "explore_map", exploreMap);
			Bool(b, "fog", fogEnabled);
			return End(b);
		}

		/// <summary>
		/// One region of one seat. enemy_* are what the bot's census published (live in view plus remembered), rem_* the remembered subset;
		/// omni_* the DEV-only truth from the world (never an input of any bot). unseen_enemy = 1 when enemies stand there and the bot counts none:
		/// the E5 question "did a pick land on a field with unseen enemies".
		/// </summary>
		public static string Census(string gameId, string seat, int tick, int region, string knowledge, int ageTicks, int generation,
			int scanCells, int observedCells, int visibleCells, int lastVisibleTick, int lastRefreshTick,
			int enemyUnits, int enemyBases, int remUnits, int remBases, int resourceCells, int resourceRemembered,
			int omniUnits, int omniBases, int hasAnchor = -1)
		{
			var b = Begin(CensusType, gameId, seat, tick);
			Int(b, "region", region);
			Str(b, "knowledge", knowledge);
			Int(b, "age_ticks", ageTicks);
			Int(b, "generation", generation);
			Int(b, "scan_cells", scanCells);
			Int(b, "observed_cells", observedCells);
			Int(b, "visible_cells", visibleCells);
			Int(b, "observed_pct", scanCells > 0 ? (int)((long)observedCells * 100 / scanCells) : 0);
			Int(b, "last_visible_tick", lastVisibleTick);
			Int(b, "last_refresh_tick", lastRefreshTick);
			Int(b, "enemy_units", enemyUnits);
			Int(b, "enemy_bases", enemyBases);
			Int(b, "rem_units", remUnits);
			Int(b, "rem_bases", remBases);
			Int(b, "res_cells", resourceCells);
			Int(b, "res_remembered", resourceRemembered);
			Int(b, "omni_units", omniUnits);
			Int(b, "omni_bases", omniBases);
			Int(b, "has_anchor", hasAnchor);
			Int(b, "unseen_enemy", UnseenEnemy(enemyUnits, enemyBases, omniUnits, omniBases) ? 1 : 0);
			return End(b);
		}

		public static bool UnseenEnemy(int enemyUnits, int enemyBases, int omniUnits, int omniBases) =>
			omniUnits + omniBases > 0 && enemyUnits + enemyBases == 0;

		/// <summary>The sums of one interval of the engine's per-bot-tick windows (see RmapObsWindow). Times are microseconds.</summary>
		public static string Obs(string gameId, string seat, int tick, int intervalTicks, int windows, long handlerCalls, long captured,
			long handlerUs, long captureUs, long maxHandlerUs, long maxCaptureUs, int peakQueue, int unknownPicks,
			long lostBeforeCapture, long oldestPendingAgeTicks, long coalesced, long cellsSampled, long budgetYields)
		{
			var b = Begin(ObsType, gameId, seat, tick);
			Int(b, "interval_ticks", intervalTicks);
			Int(b, "windows", windows);
			Int(b, "handler_calls", handlerCalls);
			Int(b, "captured", captured);
			Int(b, "handler_us", handlerUs);
			Int(b, "capture_us", captureUs);
			Int(b, "max_handler_us", maxHandlerUs);
			Int(b, "max_capture_us", maxCaptureUs);
			Int(b, "peak_queue", peakQueue);
			Int(b, "unknown_picks", unknownPicks);
			Int(b, "rmap_lost_before_capture", lostBeforeCapture);
			Int(b, "rmap_oldest_pending_age", oldestPendingAgeTicks);
			Int(b, "rmap_coalesced", coalesced);
			Int(b, "rmap_cells_sampled", cellsSampled);
			Int(b, "rmap_budget_yields", budgetYields);
			return End(b);
		}

		/// <summary>One window whose handler or capture time reached SlowMinUs. over_budget: at or above 5 ms after tick 10 (a PERF-rule failure).</summary>
		public static string Slow(string gameId, string seat, int tick, long handlerUs, long captureUs, int handlerCalls, int captured, int peakQueue)
		{
			var early = tick <= EarlyTick;
			var b = Begin(SlowType, gameId, seat, tick);
			Int(b, "handler_us", handlerUs);
			Int(b, "capture_us", captureUs);
			Int(b, "handler_calls", handlerCalls);
			Int(b, "captured", captured);
			Int(b, "peak_queue", peakQueue);
			Bool(b, "early", early);
			Bool(b, "over_budget", !early && (handlerUs >= BudgetUs || captureUs >= BudgetUs));
			return End(b);
		}

		public static bool IsSlow(long handlerUs, long captureUs) => handlerUs >= SlowMinUs || captureUs >= SlowMinUs;

		/// <summary>The post-game count of the unknown-ground exit of CheckResource (McvExpansionManagerBotModule.UnknownRegionPicks).</summary>
		public static string Picks(string gameId, string seat, int tick, int picks)
		{
			var b = Begin(PicksType, gameId, seat, tick);
			Int(b, "picks", picks);
			return End(b);
		}

		public static string Finish(string gameId, int tick, int seats, int censusRows, int censusDropped, int slowRows, int slowDropped)
		{
			var b = Begin(EndType, gameId, "all", tick);
			Int(b, "seats", seats);
			Int(b, "census_rows", censusRows);
			Int(b, "census_dropped", censusDropped);
			Int(b, "slow_rows", slowRows);
			Int(b, "slow_dropped", slowDropped);
			return End(b);
		}

		static StringBuilder Begin(string type, string gameId, string seat, int tick)
		{
			var b = new StringBuilder(320);
			b.Append("{\"type\":\"").Append(type).Append("\",\"game_id\":\"");
			Escape(b, gameId);
			b.Append("\",\"seat\":\"");
			Escape(b, seat);
			b.Append("\",\"tick\":").Append(tick.ToString(Inv));
			return b;
		}

		static string End(StringBuilder b) => b.Append('}').ToString();

		static void Int(StringBuilder b, string name, long value) => b.Append(",\"").Append(name).Append("\":").Append(value.ToString(Inv));

		static void Str(StringBuilder b, string name, string value)
		{
			b.Append(",\"").Append(name).Append("\":\"");
			Escape(b, value);
			b.Append('"');
		}

		static void Bool(StringBuilder b, string name, bool value) => b.Append(",\"").Append(name).Append("\":").Append(value ? "true" : "false");

		static void Escape(StringBuilder b, string value)
		{
			foreach (var c in value ?? "")
			{
				switch (c)
				{
					case '\\': b.Append("\\\\"); break;
					case '"': b.Append("\\\""); break;
					default:
						if (char.IsControl(c))
							b.Append("\\u").Append(((int)c).ToString("x4", Inv));
						else
							b.Append(c);
						break;
				}
			}
		}
	}

	/// <summary>
	/// Sums the engine's ObservationStats windows over one interval. The engine rolls a window once per bot tick and keeps only the last one, so a reader
	/// that looks every world tick can see the same window twice (a bot that does not tick every world tick): a window equal in every counter to the one before
	/// is counted once. With ObservationTiming on (the DEV overlay) two real windows never carry the same timestamp sums, so nothing real is lost.
	/// The windows count of a row is a LOWER BOUND (a window with no work, or equal to its predecessor, is not counted). The peak queue
	/// and the oldest pending age are maxima, so they are taken from every look; the other counters are sums of the counted windows.
	/// </summary>
	internal sealed class RmapObsWindow
	{
		int lastHandlerCalls;
		long lastHandlerTicks;
		int lastCaptured;
		long lastCaptureTicks;
		int lastLostBeforeCapture;
		int lastCoalesced;
		int lastCellsSampled;
		int lastBudgetYields;

		public int Windows { get; private set; }
		public long HandlerCalls { get; private set; }
		public long Captured { get; private set; }
		public long HandlerTicks { get; private set; }
		public long CaptureTicks { get; private set; }
		public long MaxHandlerTicks { get; private set; }
		public long MaxCaptureTicks { get; private set; }
		public int PeakQueue { get; private set; }
		public long LostBeforeCapture { get; private set; }
		public int OldestPendingAgeTicks { get; private set; }
		public long Coalesced { get; private set; }
		public long CellsSampled { get; private set; }
		public long BudgetYields { get; private set; }

		/// <summary>Looks at the engine's last window; true when it is a new window that carries any work (the caller may then test it for a slow row).</summary>
		public bool Look(int handlerCalls, long handlerTicks, int captured, long captureTicks, int peakQueue,
			int lostBeforeCapture, int oldestPendingAgeTicks, int coalesced, int cellsSampled, int budgetYields)
		{
			if (peakQueue > PeakQueue)
				PeakQueue = peakQueue;

			if (oldestPendingAgeTicks > OldestPendingAgeTicks)
				OldestPendingAgeTicks = oldestPendingAgeTicks;

			if (handlerCalls == 0 && handlerTicks == 0 && captured == 0 && captureTicks == 0 && lostBeforeCapture == 0 && coalesced == 0 && cellsSampled == 0 && budgetYields == 0)
				return false;

			if (handlerCalls == lastHandlerCalls && handlerTicks == lastHandlerTicks && captured == lastCaptured && captureTicks == lastCaptureTicks
				&& lostBeforeCapture == lastLostBeforeCapture && coalesced == lastCoalesced && cellsSampled == lastCellsSampled && budgetYields == lastBudgetYields)
				return false;

			lastHandlerCalls = handlerCalls;
			lastHandlerTicks = handlerTicks;
			lastCaptured = captured;
			lastCaptureTicks = captureTicks;
			lastLostBeforeCapture = lostBeforeCapture;
			lastCoalesced = coalesced;
			lastCellsSampled = cellsSampled;
			lastBudgetYields = budgetYields;

			Windows++;
			LostBeforeCapture += lostBeforeCapture;
			Coalesced += coalesced;
			CellsSampled += cellsSampled;
			BudgetYields += budgetYields;
			HandlerCalls += handlerCalls;
			Captured += captured;
			HandlerTicks += handlerTicks;
			CaptureTicks += captureTicks;
			if (handlerTicks > MaxHandlerTicks)
				MaxHandlerTicks = handlerTicks;

			if (captureTicks > MaxCaptureTicks)
				MaxCaptureTicks = captureTicks;

			return true;
		}

		/// <summary>Starts the next interval. The last-window memory stays, so a window straddling the boundary is not counted twice.</summary>
		public void Reset()
		{
			Windows = 0;
			HandlerCalls = 0;
			Captured = 0;
			HandlerTicks = 0;
			CaptureTicks = 0;
			MaxHandlerTicks = 0;
			MaxCaptureTicks = 0;
			PeakQueue = 0;
			LostBeforeCapture = 0;
			OldestPendingAgeTicks = 0;
			Coalesced = 0;
			CellsSampled = 0;
			BudgetYields = 0;
		}
	}

	/// <summary>
	/// One census visit per call, round-robin over (seat, region): the visit rate is the sweep rate, so no tick pays for more than one region and
	/// every region is looked at once per (seats x regions) ticks. Regions of different seats may differ in number.
	/// </summary>
	internal sealed class RmapVisitCursor
	{
		int visit;

		/// <summary>The seat and region of the next visit. regionCounts[s] is the number of regions of seat s (0 = skip that seat).</summary>
		public bool Next(int[] regionCounts, out int seat, out int region)
		{
			seat = 0;
			region = 0;
			var seats = regionCounts.Length;
			if (seats == 0)
				return false;

			for (var tries = 0; tries < seats; tries++)
			{
				var s = (visit % seats + seats) % seats;
				var round = visit / seats;
				visit++;
				if (regionCounts[s] <= 0)
					continue;

				seat = s;
				region = round % regionCounts[s];
				return true;
			}

			return false;
		}
	}

	/// <summary>A census row is written when the region's numbers changed since its last row, or when the heartbeat ran out (so a quiet region still shows up).</summary>
	internal sealed class RmapCensusGate
	{
		readonly long[] signature;
		readonly int[] lastTick;
		readonly int heartbeatTicks;

		public RmapCensusGate(int slots, int heartbeatTicks)
		{
			signature = new long[slots];
			lastTick = new int[slots];
			Array.Fill(lastTick, -1);
			this.heartbeatTicks = heartbeatTicks;
		}

		public const long SignatureSeed = 1469598103934665603L;

		/// <summary>FNV-1a style step. The signature is a change detector for a DEV row; a collision only delays one row until the heartbeat.</summary>
		public static long Mix(long hash, int value)
		{
			unchecked
			{
				hash ^= value;
				hash *= 1099511628211L;
			}

			return hash;
		}

		public bool ShouldEmit(int slot, long sig, int tick)
		{
			if (slot < 0 || slot >= signature.Length)
				return false;

			if (lastTick[slot] >= 0 && sig == signature[slot] && tick - lastTick[slot] < heartbeatTicks)
				return false;

			signature[slot] = sig;
			lastTick[slot] = tick;
			return true;
		}
	}
}
