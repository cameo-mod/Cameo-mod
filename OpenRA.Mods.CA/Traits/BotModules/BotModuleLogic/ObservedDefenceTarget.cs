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

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// FOG-DEFENCE-TARGET-01 (Leader order, R03-10 side; row fog_defence_target): the pure decisions behind the defence placement's
	/// "closest enemy structure" anchor. Every input is a fact the bot may know: an enemy building in sight now, or a remembered
	/// one (a frozen-layer ghost, judged by <see cref="ObservedMine.RememberedCandidate"/>). Nothing here can read a hidden actor.
	/// </summary>
	public static class ObservedDefenceTarget
	{
		/// <summary>An enemy building the bot knows of: its id (tie-break only) and the centre it was seen at.</summary>
		public readonly record struct Sighting(uint Id, WPos Center);

		/// <summary>
		/// The sighting nearest <paramref name="from"/> by squared distance (the same measure as the engine's ClosestToIgnoringPath),
		/// the lowest id first on a tie so two clients that list the same sightings in a different order agree. Null when there are none.
		/// </summary>
		public static Sighting? Closest(IEnumerable<Sighting> sightings, WPos from)
		{
			Sighting? best = null;
			var bestDistance = long.MaxValue;
			foreach (var s in sightings)
			{
				var d = (s.Center - from).LengthSquared;
				if (best == null || d < bestDistance || (d == bestDistance && s.Id < best.Value.Id))
				{
					best = s;
					bestDistance = d;
				}
			}

			return best;
		}
	}
}
