#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-BRAIN-01 S1: the gains of the candidate types, each stamped with the refresh it was computed in. Pure, no world.
	/// A call may compute only a few gains (the perf bound). They go to the candidates whose gain is oldest (none yet = oldest; ties in
	/// pool order), so in a pool larger than the bound every candidate is reached over the next calls or refreshes, even when a queue
	/// rolls only once per refresh. A gain stays usable for `maxAge` refreshes after its own; older than that it counts as unknown.
	/// </summary>
	public sealed class ArmyGainCache
	{
		readonly Dictionary<string, (double Gain, int Built)> byType = new(256, StringComparer.Ordinal);
		readonly List<string> expired = new(256);

		internal void Reserve(int types)
		{
			byType.EnsureCapacity(types);
			expired.EnsureCapacity(types);
		}

		internal void Reset()
		{
			byType.Clear();
			refresh = 0;
		}

		int refresh;

		public int Count => byType.Count;
		public int Age(string type) => byType.TryGetValue(type, out var item) ? refresh - item.Built : -1;

		/// <summary>
		/// The gains of one call: the default, raised for a large pool so that one call per refresh still reaches every candidate before its gain is
		/// dropped (a gain lives `maxAge` + 1 refreshes). Without this a pool above default x (maxAge + 1) types kept some candidates neutral for good.
		/// </summary>
		public static int Budget(int defaultBudget, int pool, int maxAge)
		{
			var cycles = Math.Max(1, maxAge) + 1;
			return Math.Max(Math.Max(1, defaultBudget), (pool + cycles - 1) / cycles);
		}

		/// <summary>A new refresh: the mixes changed. Nothing is cleared; gains older than `maxAge` refreshes are dropped.</summary>
		public void Advance(int maxAge)
		{
			refresh++;
			if (byType.Count == 0)
				return;

			expired.Clear();
			foreach (var pair in byType)
				if (refresh - pair.Value.Built > maxAge)
					expired.Add(pair.Key);
			foreach (var type in expired)
				byType.Remove(type);
		}

		/// <summary>Computes up to `budget` gains of this refresh, oldest first. Returns how many were computed.</summary>
		public int Fill(int count, Func<int, string> nameOf, int budget, Func<int, double> compute)
		{
			var done = 0;
			for (; done < budget; done++)
			{
				var oldest = -1;
				var oldestBuilt = refresh;
				for (var i = 0; i < count; i++)
				{
					var built = byType.TryGetValue(nameOf(i), out var known) ? known.Built : int.MinValue;
					if (built < oldestBuilt)
					{
						oldest = i;
						oldestBuilt = built;
					}
				}

				if (oldest < 0)
					break;

				byType[nameOf(oldest)] = (compute(oldest), refresh);
			}

			return done;
		}

		public bool TryGet(string type, int maxAge, out double gain)
		{
			if (byType.TryGetValue(type, out var known) && refresh - known.Built <= maxAge)
			{
				gain = known.Gain;
				return true;
			}

			gain = 0;
			return false;
		}
	}
}
