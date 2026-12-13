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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>The totals of a horizon: a suffix of the ring's windows (HARV_VALUE_02 addendum 02 F1, addendum 04 B4).</summary>
	public readonly record struct HorizonTotals(
		long Delivered,
		long WeightedMilli,
		long HarvesterTicks,
		long QueueTicks,
		long MeasuredTicks,
		int Windows,
		bool RingFull);

	/// <summary>
	/// HARV-VALUE-02 H1: the qualified income ledger of ONE field group (the refineries that share resource fields). Pure: it is fed delivery events and
	/// periodic samples with the world tick, and holds no world, no actor. A ring of <see cref="MaxWindows"/> windows of <c>windowTicks</c> world ticks.
	/// Each window holds the credits really delivered, the delivery weight (count / capacity, per mille, a half load counts half), the harvester-ticks
	/// (live harvesters summed over the ticks they lived) and the queue-ticks (harvesters waiting at the docks). The horizon is the shortest suffix of
	/// windows holding at least <see cref="NMinMilli"/> weighted deliveries, else the whole ring. A gap above four windows between samples is not
	/// measured. Money from insurance, refunds or grants never enters: the only input is a delivery event.
	/// </summary>
	public sealed class HarvestIncomeLedger
	{
		public const int MaxWindows = 12;

		/// <summary>The weighted deliveries (per mille) a horizon should hold: 4 full loads. Fixed anti-flap constant.</summary>
		public const long NMinMilli = 4000;

		struct Window
		{
			public long Index;
			public long Delivered;
			public long WeightedMilli;
			public long HarvesterTicks;
			public long QueueTicks;
			public long MeasuredTicks;
		}

		readonly int windowTicks;
		readonly Window[] ring = new Window[MaxWindows];
		long newest = -1;
		long lastSampleTick = -1;
		int lastLive;
		int lastQueued;

		public HarvestIncomeLedger(int windowTicks)
		{
			if (windowTicks <= 0)
				throw new ArgumentOutOfRangeException(nameof(windowTicks));

			this.windowTicks = windowTicks;
			for (var i = 0; i < ring.Length; i++)
				ring[i].Index = -1;
		}

		public int WindowTicks => windowTicks;

		/// <summary>Ticks since the previous sample, or 0 when there is none.</summary>
		public long GapTicks(long tick) => lastSampleTick < 0 ? 0 : Math.Max(0, tick - lastSampleTick);

		/// <summary>True once a sample was taken.</summary>
		public bool HasSource => lastSampleTick >= 0;

		ref Window Slot(long index)
		{
			ref var w = ref ring[(int)(index % MaxWindows)];
			if (w.Index != index)
			{
				w = default;
				w.Index = index;
			}

			if (index > newest)
				newest = index;

			return ref w;
		}

		/// <summary>The weight of a delivery in per mille: <c>count x 1000 / capacity</c>, at most 1000 (addendum 04 N1). A full load of a cheap resource is a full delivery.</summary>
		public static long WeightMilli(int count, int capacity) =>
			capacity <= 0 || count <= 0 ? 0 : Math.Min(1000, (long)count * 1000 / capacity);

		/// <summary>One credited delivery: <paramref name="value"/> credits really given (after the storage cut), <paramref name="count"/> units against <paramref name="capacity"/>.</summary>
		public void AddDelivery(long tick, long value, int count, int capacity)
		{
			if (tick < 0 || value < 0)
				return;

			var index = tick / windowTicks;
			// A late receipt outside the retained horizon must not evict a newer slot.
			if (index <= newest - MaxWindows)
				return;

			ref var w = ref Slot(index);
			w.Delivered += value;
			w.WeightedMilli += WeightMilli(count, capacity);
		}

		/// <summary>
		/// A sample of the own state at <paramref name="tick"/>: live harvesters of the group and harvesters queued at its docks. The values hold (a step function)
		/// until the next sample; the span since the last sample is split across the windows it covers. A span above four windows is a gap and is not measured.
		/// </summary>
		public void Sample(long tick, int liveHarvesters, int queuedAtDocks)
		{
			if (tick < 0 || tick < lastSampleTick)
				return;

			if (lastSampleTick >= 0 && tick > lastSampleTick && tick - lastSampleTick <= 4L * windowTicks)
			{
				var from = lastSampleTick;
				while (from < tick)
				{
					var index = from / windowTicks;
					var end = Math.Min(tick, (index + 1) * windowTicks);
					var span = end - from;
					// A delayed sample cannot overwrite a newer ring generation.
					if (index > newest - MaxWindows)
					{
						ref var w = ref Slot(index);
						w.MeasuredTicks += span;
						w.HarvesterTicks += span * Math.Max(0, lastLive);
						w.QueueTicks += span * Math.Max(0, lastQueued);
					}
					from = end;
				}
			}

			lastSampleTick = Math.Max(lastSampleTick, tick);
			lastLive = liveHarvesters;
			lastQueued = queuedAtDocks;
		}

		/// <summary>The horizon at <paramref name="tick"/>: the newest windows back until <see cref="NMinMilli"/> weighted deliveries, else the whole ring.</summary>
		public HorizonTotals Horizon(long tick)
		{
			var cur = Math.Max(newest, tick / windowTicks);
			long delivered = 0, weighted = 0, harvesterTicks = 0, queueTicks = 0, measured = 0;
			var windows = 0;
			var measuredWindows = 0;
			for (var i = 0; i < MaxWindows; i++)
			{
				var index = cur - i;
				if (index < 0)
					break;

				var w = ring[(int)(index % MaxWindows)];
				if (w.Index != index)
					continue;

				if (w.MeasuredTicks > 0)
					measuredWindows++;

				if (w.MeasuredTicks == 0 && w.WeightedMilli == 0)
					continue;

				delivered += w.Delivered;
				weighted += w.WeightedMilli;
				harvesterTicks += w.HarvesterTicks;
				queueTicks += w.QueueTicks;
				measured += w.MeasuredTicks;
				windows++;
				if (weighted >= NMinMilli)
					break;
			}

			return new HorizonTotals(delivered, weighted, harvesterTicks, queueTicks, measured, windows, measuredWindows >= MaxWindows);
		}

		/// <summary>
		/// The credited value delivered over the retained windows at <paramref name="tick"/>. No weight skip: a window with deliveries of weight 0
		/// (the engine notification has no capacity) still counts. <see cref="Horizon"/> is unchanged for its readers.
		/// </summary>
		public long DeliveredTotal(long tick)
		{
			var cur = Math.Max(newest, tick / windowTicks);
			long delivered = 0;
			for (var i = 0; i < MaxWindows; i++)
			{
				var index = cur - i;
				if (index < 0)
					break;

				var w = ring[(int)(index % MaxWindows)];
				if (w.Index == index)
					delivered += w.Delivered;
			}

			return delivered;
		}

		/// <summary>The ticks one harvester needs for a whole cycle (load, travel, queue, unload, return): harvester-ticks per weighted delivery. 0 = unknown.</summary>
		public static long CycleTicks(in HorizonTotals h) => h.WeightedMilli > 0 ? h.HarvesterTicks * 1000 / h.WeightedMilli : 0;

		/// <summary>The harvester-ticks spent queued at the docks per weighted delivery (addendum 04 N3). 0 = unknown.</summary>
		public static long WaitTicks(in HorizonTotals h) => h.WeightedMilli > 0 ? h.QueueTicks * 1000 / h.WeightedMilli : 0;
	}
}
