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
	/// <summary>
	/// HARV-VALUE-02 H1: Fprod of one field group (addendum 02 F3, addendum 04 B1). rho = delivered credits per live harvester value per tick (parts per
	/// billion). The reference is the 75th percentile of the last K healthy samples; a below-gate horizon is never added, so the reference does not follow a
	/// decline. Fprod falls after two consecutive below-gate evaluations and recovers at once. The history re-seeds when the field set changes or when no
	/// healthy sample was added for <see cref="RefMaxAgeWindows"/> windows.
	/// </summary>
	public sealed class HarvesterProductivityReference
	{
		public const int K = 4;
		public const int RefMaxAgeWindows = 40;
		public const int FallWindows = 2;

		readonly long windowTicks;
		readonly long[] samples = new long[K];
		int count;
		int head;
		long lastSampleTick = long.MinValue;
		long lastHealthyTick;
		long lastEvalTick = long.MinValue;
		long fieldKey = long.MinValue;
		int belowStreak;

		public HarvesterProductivityReference(int windowTicks)
		{
			this.windowTicks = Math.Max(1, windowTicks);
			Fprod = 1000;
		}

		public long Fprod { get; private set; }

		/// <summary>The 75th percentile of the held healthy samples, 0 when empty.</summary>
		public long Reference
		{
			get
			{
				if (count == 0)
					return 0;

				var s = new long[count];
				for (var i = 0; i < count; i++)
					s[i] = samples[i];
				Array.Sort(s);
				return s[(3 * count + 3) / 4 - 1];
			}
		}

		/// <summary>rho in parts per billion: credits x 1e9 / (live value x ticks). -1 when there is no live value or no horizon.</summary>
		public static long Rho(long delivered, long liveValue, long horizonTicks)
		{
			if (liveValue <= 0 || horizonTicks <= 0 || delivered < 0)
				return -1;

			var v = (Int128)delivered * 1_000_000_000L / ((Int128)liveValue * horizonTicks);
			return v > long.MaxValue ? long.MaxValue : (long)v;
		}

		void Reseed(long rho, long tick)
		{
			count = 1;
			head = 1 % K;
			samples[0] = rho;
			lastSampleTick = tick;
			lastHealthyTick = tick;
			belowStreak = 0;
			Fprod = 1000;
		}

		void Add(long rho, long tick)
		{
			samples[head] = rho;
			head = (head + 1) % K;
			if (count < K)
				count++;
			lastSampleTick = tick;
			lastHealthyTick = tick;
		}

		/// <summary>
		/// One call per closed window with the horizon's rho. <paramref name="gateMilli"/> is the learned marginal gain gate (prior 800).
		/// A negative rho (unknown) changes nothing. Calls within the same horizon length of the last evaluation are ignored.
		/// </summary>
		public long Observe(long tick, long rho, long horizonTicks, long fieldSetKey, int gateMilli)
		{
			if (rho < 0)
				return Fprod;

			var cadence = Math.Max(windowTicks, horizonTicks);
			if (fieldSetKey != fieldKey)
			{
				fieldKey = fieldSetKey;
				Reseed(rho, tick);
				lastEvalTick = tick;
				return Fprod;
			}

			if (count > 0 && tick - lastHealthyTick >= RefMaxAgeWindows * windowTicks)
			{
				Reseed(rho, tick);
				lastEvalTick = tick;
				return Fprod;
			}

			if (lastEvalTick != long.MinValue && tick - lastEvalTick < cadence)
				return Fprod;

			lastEvalTick = tick;
			var reference = Reference;
			var healthy = count < K || reference == 0 || (Int128)rho * 1000 >= (Int128)gateMilli * reference;
			if (healthy)
			{
				belowStreak = 0;
				Fprod = 1000;
				if (lastSampleTick == long.MinValue || tick - lastSampleTick >= cadence)
					Add(rho, tick);
				else
					lastHealthyTick = tick;
				return Fprod;
			}

			if (++belowStreak >= FallWindows)
			{
				var v = (Int128)rho * 1000 * 1000 / ((Int128)Math.Max(1, gateMilli) * reference);
				Fprod = v > 1000 ? 1000 : v < 1 ? 1 : (long)v;
			}

			return Fprod;
		}
	}
}
