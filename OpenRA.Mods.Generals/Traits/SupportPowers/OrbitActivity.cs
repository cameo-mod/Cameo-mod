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

using OpenRA.Activities;
using OpenRA.Mods.Common.Activities;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>
	/// Circles a point for a number of ticks, counted from the tick this activity first runs (the aircraft's arrival over the target).
	/// It flies to the next of eight points on a ring round the centre whenever the last one is reached, and ends when the time is up.
	/// A fixed list of waypoints was tried first (<see cref="OrbitPlan"/>) and ran about three times too long in the first match test: a
	/// gunship cannot turn tightly enough to reach a 3 cell ring on schedule, so the legs take longer than the chord over the speed.
	/// </summary>
	public class OrbitActivity : Activity
	{
		readonly WPos centre;
		readonly int radius;
		readonly int ticks;
		int endTick = -1;
		int leg;

		public OrbitActivity(WPos centre, int radius, int ticks)
		{
			this.centre = centre;
			this.radius = radius;
			this.ticks = ticks;
		}

		public override bool Tick(Actor self)
		{
			if (endTick < 0)
				endTick = self.World.WorldTick + ticks;

			if (IsCanceling)
				return TickChild(self);

			if (self.World.WorldTick >= endTick)
				return true;

			if (ChildActivity == null)
			{
				var offset = new WVec(radius, 0, 0).Rotate(WRot.FromYaw(new WAngle(leg % OrbitPlan.PointsPerLap * 1024 / OrbitPlan.PointsPerLap)));
				leg++;
				QueueChild(new Fly(self, Target.FromPos(centre + offset)));
			}

			TickChild(self);
			return false;
		}
	}
}
