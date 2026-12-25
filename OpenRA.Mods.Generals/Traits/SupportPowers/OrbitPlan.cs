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
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>
	/// The waypoints an aircraft flies to circle a target for a given time. A pure function of
	/// speed, radius and duration so a test can check it without a game: the legs are chords of
	/// an eight-sided circle, each costing about chord / speed ticks, and the plan has enough
	/// legs to last at least <c>ticks</c> and never fewer than one full lap.
	/// </summary>
	public static class OrbitPlan
	{
		public const int PointsPerLap = 8;

		// 2 * sin(pi / 8), the chord of one eighth of a circle, in thousandths of the radius.
		const int ChordPerMille = 765;

		/// <summary>Offsets from the orbit centre, starting on the circle and ending on it. Empty if <paramref name="ticks"/> or <paramref name="radius"/> is not positive.</summary>
		public static WVec[] Offsets(int speed, int radius, int ticks)
		{
			if (ticks <= 0 || radius <= 0)
				return [];

			var chord = Math.Max(1, radius * ChordPerMille / 1000);
			var legTicks = Math.Max(1, chord / Math.Max(1, speed));
			var legs = Math.Max(PointsPerLap, (ticks + legTicks - 1) / legTicks);

			var offsets = new WVec[legs + 1];
			for (var i = 0; i <= legs; i++)
				offsets[i] = new WVec(radius, 0, 0).Rotate(WRot.FromYaw(new WAngle(i % PointsPerLap * 1024 / PointsPerLap)));

			return offsets;
		}
	}
}
