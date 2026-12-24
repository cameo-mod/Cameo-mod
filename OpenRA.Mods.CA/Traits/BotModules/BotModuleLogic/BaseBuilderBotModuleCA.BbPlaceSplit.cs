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
using System.Runtime;

namespace OpenRA.Mods.CA.Traits
{
	// PLACEMENT-SCAN-TIMING-01 (DEV only, record only): the parts of a slow queue visit that the BB-SPIKE-SPLIT part=queue row leaves unnamed.
	// A third, separate clock: the times of the other two keep their meaning, and these lie inside them. A part nested in a part takes its time out of the outer one.
	internal enum BbPlacePart
	{
		None,
		Support,
		SupportFocus,
		FindPos,
		DefenceAdvisor,
		FragileRear,
		SnapshotValues,
		SnapshotRules,
		SnapshotPower,
		ObserverSkips,
		ObserverDecide,
		ObserverRoll
	}

	internal readonly ref struct BbPlaceScope
	{
		readonly BbSpikeVisitProbe probe;
		readonly BbPlacePart previous;

		BbPlaceScope(BbSpikeVisitProbe probe, BbPlacePart previous)
		{
			this.probe = probe;
			this.previous = previous;
		}

		internal static BbPlaceScope Open(BbSpikeVisitProbe probe, BbPlacePart part) =>
			probe != null ? new BbPlaceScope(probe, probe.PlaceMark(part)) : default;

		public void Dispose() => probe?.PlaceMark(previous);
	}

	internal sealed partial class BbSpikeVisitProbe
	{
		const int PlaceParts = 12;
		readonly long[] placeTicks = new long[SplitQueueSlots * PlaceParts];
		readonly PlaceCount[] placeCounts = new PlaceCount[SplitQueueSlots];
		BbPlacePart placePart;
		long placeStart;

		// Called where the queue visit's own clock starts and ends.
		void PlaceOpen(long now)
		{
			Array.Clear(placeTicks, openQueue * PlaceParts, PlaceParts);
			placeCounts[openQueue] = new PlaceCount
			{
				JitTicks = JitInfo.GetCompilationTime(currentThread: true).Ticks,
				JitMethods = JitInfo.GetCompiledMethodCount(currentThread: true)
			};

			placePart = BbPlacePart.None;
			placeStart = now;
		}

		void PlaceClose(long now)
		{
			placeTicks[openQueue * PlaceParts + (int)placePart] += now - placeStart;
			ref var count = ref placeCounts[openQueue];
			count.JitTicks = JitInfo.GetCompilationTime(currentThread: true).Ticks - count.JitTicks;
			count.JitMethods = JitInfo.GetCompiledMethodCount(currentThread: true) - count.JitMethods;
		}

		/// <summary>The clock moves to another part; returns the part it leaves.</summary>
		internal BbPlacePart PlaceMark(BbPlacePart part)
		{
			var previous = placePart;
			if (openQueue >= 0)
			{
				var now = DevCheckClock.Now();
				placeTicks[openQueue * PlaceParts + (int)placePart] += now - placeStart;
				placeStart = now;
			}

			placePart = part;
			return previous;
		}

		void PlaceScanStarted()
		{
			if (placePart == BbPlacePart.Support)
				placeCounts[openQueue].SupportScans++;
		}

		void PlaceScanTime(long elapsed, int scan)
		{
			if (scan == 1)
				placeCounts[openQueue].FirstScanTicks += elapsed;
		}

		/// <summary>One scan: cells walked, cells that reached the base contact test, cells that reached the gap test. site_cells counts the cells tested.</summary>
		internal void ScanCounts(int walked, int baseAsked, int gapAsked)
		{
			if (openQueue < 0)
				return;

			ref var count = ref placeCounts[openQueue];
			count.Walked += walked;
			count.BaseAsked += baseAsked;
			count.GapAsked += gapAsked;
		}

		internal PlaceRow PlaceOf(int slot, int tick, int sweep, long totalUs)
		{
			long Us(BbPlacePart part) => Microseconds(placeTicks[slot * PlaceParts + (int)part]);
			var count = placeCounts[slot];
			return new PlaceRow(game, seat, owner, tick, queueTimes[slot].Producer, queueTimes[slot].Category, sweep, totalUs,
				count.JitTicks / 10, count.JitMethods, Microseconds(count.FirstScanTicks), count.SupportScans, count.Walked, count.BaseAsked, count.GapAsked,
				Us(BbPlacePart.Support), Us(BbPlacePart.SupportFocus), Us(BbPlacePart.FindPos), Us(BbPlacePart.DefenceAdvisor), Us(BbPlacePart.FragileRear),
				Us(BbPlacePart.SnapshotValues), Us(BbPlacePart.SnapshotRules), Us(BbPlacePart.SnapshotPower),
				Us(BbPlacePart.ObserverSkips), Us(BbPlacePart.ObserverDecide), Us(BbPlacePart.ObserverRoll));
		}

		struct PlaceCount
		{
			public long JitTicks;
			public long JitMethods;
			public long FirstScanTicks;
			public int SupportScans;
			public int Walked;
			public int BaseAsked;
			public int GapAsked;
		}

		// Support includes its site scans; Focus (who attacks where) is taken out of it.
		internal readonly record struct PlaceRow(Guid Game, int Seat, uint Owner, int Tick, uint Producer, string Category, int Sweep, long TotalUs,
			long JitUs, long JitMethods, long FirstScanUs, int SupportScans, int Walked, int BaseAsked, int GapAsked,
			long SupportUs, long FocusUs, long FindPosUs, long DefenceUs, long FragileUs,
			long SnapValuesUs, long SnapRulesUs, long SnapPowerUs, long SkipsUs, long DecideUs, long RollUs);
	}

	public static partial class BbSpikePublishPump
	{
		static readonly Ring<BbSpikeVisitProbe.PlaceRow> PlaceRows = new(1024);

		internal static void Offer(BbSpikeVisitProbe.PlaceRow row)
		{
			if (!PlaceRows.TryWrite(row))
				splitDrops++;
		}

		static int PublishPlaces(int count)
		{
			while (count < PublishBudget && PlaceRows.TryRead(out var row))
			{
				Write(row);
				count++;
			}

			return count;
		}

		static void Write(BbSpikeVisitProbe.PlaceRow row) =>
			Log.Write("debug", $"BB-SPIKE-SPLIT game={row.Game:N} seat={row.Seat} owner={row.Owner} tick={row.Tick} part=place " +
				$"producer={row.Producer} category={row.Category} sweep={row.Sweep} total_us={row.TotalUs} jit_us={row.JitUs} jit_methods={row.JitMethods} " +
				$"scan_first_us={row.FirstScanUs} scan_support={row.SupportScans} scan_walked={row.Walked} scan_base_asked={row.BaseAsked} scan_gap_asked={row.GapAsked} " +
				$"support_us={row.SupportUs} support_focus_us={row.FocusUs} native_findpos_us={row.FindPosUs} native_defence_us={row.DefenceUs} native_fragile_us={row.FragileUs} " +
				$"snap_values_us={row.SnapValuesUs} snap_rules_us={row.SnapRulesUs} snap_power_us={row.SnapPowerUs} " +
				$"obs_skips_us={row.SkipsUs} obs_decide_us={row.DecideUs} obs_roll_us={row.RollUs}");
	}
}
#endif
