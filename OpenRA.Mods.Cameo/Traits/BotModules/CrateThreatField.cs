#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// PERF-PLAYTEST-01 slice 2 (row crate_path_field): the enemy cost of the crate path search, built once per tick instead of once per expanded node.
	/// The old cost ran FindActorsInCircle(radius) and a LINQ filter for every node the A* expanded (CratePickupBotModule.PathToCell), the likely cause of the 130 ms
	/// CratePickup calls in the 12-07 6v6. Here the enemy positions are put in square bins as wide as the radius once, and a node looks at the 3x3 bins around it.
	/// The term is the old one: every enemy whose horizontal distance is within the radius adds max(0, radius - distance), distance being the full WVec length.
	/// Integer addition does not depend on the order, so the sum is the old sum. Engine-free apart from WPos/WVec, so the unit test compares it with the old formula.
	/// </summary>
	public sealed class CrateThreatField
	{
		readonly Dictionary<(int X, int Y), List<WPos>> bins = [];
		readonly List<List<WPos>> spare = [];
		int radius;
		int binSize = 1;

		public int Count { get; private set; }

		/// <summary>Empties the field for a new tick, with the radius of the old circle query.</summary>
		public void Reset(WDist radius)
		{
			foreach (var list in bins.Values)
			{
				list.Clear();
				spare.Add(list);
			}

			bins.Clear();
			Count = 0;
			this.radius = radius.Length;
			binSize = Math.Max(1, this.radius);
		}

		public void Add(WPos enemy)
		{
			var key = (FloorDiv(enemy.X, binSize), FloorDiv(enemy.Y, binSize));
			if (!bins.TryGetValue(key, out var list))
			{
				if (spare.Count > 0)
				{
					list = spare[^1];
					spare.RemoveAt(spare.Count - 1);
				}
				else
					list = [];

				bins[key] = list;
			}

			list.Add(enemy);
			Count++;
		}

		/// <summary>The old per-node term at `center`. An enemy within the radius is at most one bin away on each axis, so the 3x3 bins hold all of them.</summary>
		public int Cost(WPos center)
		{
			if (radius <= 0 || Count == 0)
				return 0;

			var r = new WDist(radius);
			var bx = FloorDiv(center.X, binSize);
			var by = FloorDiv(center.Y, binSize);
			var answer = 0;
			for (var y = by - 1; y <= by + 1; y++)
				for (var x = bx - 1; x <= bx + 1; x++)
				{
					if (!bins.TryGetValue((x, y), out var list))
						continue;

					foreach (var enemy in list)
					{
						var v = center - enemy;
						if (v.HorizontalLengthSquared > r.LengthSquared)
							continue;

						answer += Math.Max(WDist.Zero.Length, radius - v.Length);
					}
				}

			return answer;
		}

		// b > 0. Rounds toward minus infinity, so negative coordinates get bins of the same width.
		static int FloorDiv(int a, int b)
		{
			var q = a / b;
			return a % b != 0 && a < 0 ? q - 1 : q;
		}
	}
}
