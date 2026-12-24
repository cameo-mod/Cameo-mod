#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>One age-weighted fog sample. A confirmed visible death can remove its sampled value without resampling the army.</summary>
	public sealed class CounterMixObservation(int tick, int memoryTicks)
	{
		readonly record struct Contribution(string ActorType, int Value, int Weighted);
		readonly Dictionary<uint, Contribution> contributions = new();
		readonly Dictionary<string, long> typeTotals = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> values = new(StringComparer.Ordinal);
		long totalValue;
		long weightedValue;

		public int Tick { get; } = tick;
		public int MemoryTicks { get; } = memoryTicks;
		public int Revision { get; private set; }
		public int OldestSeenTick { get; private set; } = -1;
		public int NewestSeenTick { get; private set; } = -1;
		public IReadOnlyDictionary<string, int> Values => values;

		public int Confidence => totalValue <= 0 ? 0 : (int)((Int128)1000 * weightedValue / totalValue);

		public static int AgeWeight(int value, int age, int horizon)
		{
			if (value <= 0 || age < 0 || horizon <= 0 || age >= horizon)
				return 0;

			return (int)((long)value * (horizon - age) / horizon);
		}

		public void Observe(uint id, string actorType, int value, int seenTick)
		{
			if (value <= 0 || seenTick < 0 || seenTick > Tick)
				return;

			var weighted = AgeWeight(value, Tick - seenTick, MemoryTicks);
			if (!contributions.TryAdd(id, new Contribution(actorType, value, weighted)))
				return;

			// A stale sighting carries no tactical weight, but it still reduces our confidence in the surviving mix.
			totalValue += value;
			if (weighted <= 0)
				return;

			OldestSeenTick = OldestSeenTick < 0 ? seenTick : Math.Min(OldestSeenTick, seenTick);
			NewestSeenTick = Math.Max(NewestSeenTick, seenTick);
			weightedValue += weighted;
			var next = typeTotals.GetValueOrDefault(actorType) + weighted;
			typeTotals[actorType] = next;
			values[actorType] = (int)Math.Min(int.MaxValue, next);
		}

		public void ForgetVisibleDeath(uint id)
		{
			if (!contributions.Remove(id, out var item))
				return;

			totalValue -= item.Value;
			Revision++;
			if (item.Weighted <= 0)
				return;

			weightedValue -= item.Weighted;
			var next = typeTotals[item.ActorType] - item.Weighted;
			if (next > 0)
			{
				typeTotals[item.ActorType] = next;
				values[item.ActorType] = (int)Math.Min(int.MaxValue, next);
			}
			else
			{
				typeTotals.Remove(item.ActorType);
				values.Remove(item.ActorType);
			}
		}
	}
}
