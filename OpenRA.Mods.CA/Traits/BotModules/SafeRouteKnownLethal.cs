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
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Fog-honest firing envelopes from the existing engineer area reader.</summary>
	public interface IBotKnownLethalRoute
	{
		// Null means the bounded snapshot is unavailable; a non-null empty predicate means no known lethal cells.
		Func<CPos, bool> KnownLethalRoute(CPos? objective, int approachCells);
	}

	public static class SafeRouteKnownLethal
	{
		public readonly record struct Zone(CPos Cell, int Range);

		static bool InRange(CPos cell, CPos centre, int range) => (cell - centre).LengthSquared <= range * range;

		public static Func<CPos, bool> Read(IEnumerable<Zone> zones, CPos? objective, int approachCells, int maxZones)
		{
			var nearby = zones.Where(z => !objective.HasValue || InRange(z.Cell, objective.Value, approachCells + Math.Max(1, z.Range) + 1))
				.Take(maxZones + 1).ToArray();
			if (nearby.Length > maxZones)
				return null;

			var memo = new Dictionary<CPos, bool>();
			return cell =>
			{
				if (!memo.TryGetValue(cell, out var danger))
				{
					danger = nearby.Any(z => InRange(cell, z.Cell, Math.Max(1, z.Range)));
					memo.Add(cell, danger);
				}

				return danger;
			};
		}
	}
}
