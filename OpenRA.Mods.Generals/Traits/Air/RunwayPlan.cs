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
using System.Collections.Generic;
using OpenRA.Mods.Common;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>One tick of a runway manoeuvre: where the jet is (offset from the airfield centre, ground plane), how high and where its nose points.</summary>
	public readonly struct RunwayStep
	{
		public readonly WVec Offset;
		public readonly int Altitude;
		public readonly WAngle Facing;
		public readonly int Speed;

		public RunwayStep(WVec offset, int altitude, WAngle facing, int speed)
		{
			Offset = offset;
			Altitude = altitude;
			Facing = facing;
			Speed = speed;
		}
	}

	/// <summary>
	/// The paths of a Generals jet on its airfield, built as one step a tick so the activities only play them back and the unit tests can check them:
	/// the approach point, the glide down to the runway start, the roll to the runway end, the taxi along points with turns on the spot, and the take-off roll.
	/// Retail (JetAIUpdate, BasicJetTaxiLocomotor, the Airfield's Runway/Prep/Parking bones) gives the order of the points and the speeds.
	/// </summary>
	public static class RunwayPlan
	{
		/// <summary>The point the jet flies to before it lines up: approachLength behind the runway start on the line from the end through the start.</summary>
		public static WVec ApproachPoint(WVec start, WVec end, int approachLength)
		{
			var dir = start - end;
			var len = dir.HorizontalLength;
			if (len == 0)
				return start;

			return start + new WVec(dir.X * approachLength / len, dir.Y * approachLength / len, 0);
		}

		/// <summary>
		/// The approach pattern: whatever direction the jet comes from, it
		/// first flies to an outer point far out on the runway's own line (outerLength behind the start, opposite the take-off heading), then along that
		/// line to the final point (finalLength behind the start), and only then glides in on the runway heading. Returns [outer, final].
		/// </summary>
		public static WVec[] ApproachPattern(WVec start, WVec end, int finalLength, int outerLength)
		{
			// EA source, Generals JetAIUpdate.cpp lines 619 to 622: a landing jet's path is runwayApproach -> runwayEnd -> runwayStart, and
			// ParkingPlaceBehavior.cpp lines 348 to 353: runwayApproach = runwayEnd + (runwayEnd - runwayStart) * APPROACH_DIST (0.75), at the end's
			// height plus ApproachHeight. So the jet comes in from beyond the runway's OPEN END, touches down at the end and rolls back toward the start
			// The hook point is the larger of 0.75 runway lengths and finalLength beyond the
			// end (our runways are short against our cruise height); the outer point lies further out on the same line so the jet is lined up before it.
			var runway = (end - start).HorizontalLength;
			var hook = Math.Max(finalLength, runway * 3 / 4);
			return new[] { ApproachPoint(end, start, Math.Max(outerLength, hook + 1)), ApproachPoint(end, start, hook) };
		}

		/// <summary>Move from `from` to `to` in a straight line. The speed changes evenly with the distance covered from fromSpeed to toSpeed; the altitude is
		/// `altitude(covered, length)`. The last step is exactly on `to`. Speeds below 1 are taken as 1.</summary>
		public static List<RunwayStep> Leg(WVec from, WVec to, int fromSpeed, int toSpeed, Func<long, long, int> altitude, WAngle? facing = null)
		{
			var steps = new List<RunwayStep>();
			var delta = to - from;
			var length = (long)delta.HorizontalLength;
			var face = facing ?? delta.Yaw;
			if (length == 0)
			{
				steps.Add(new RunwayStep(to, altitude(0, 0), face, toSpeed));
				return steps;
			}

			long covered = 0;
			while (covered < length)
			{
				var speed = (int)(fromSpeed + (toSpeed - fromSpeed) * covered / length);
				covered = Math.Min(length, covered + Math.Max(1, speed));
				var at = from + new WVec((int)(delta.X * covered / length), (int)(delta.Y * covered / length), 0);
				steps.Add(new RunwayStep(at, altitude(covered, length), face, Math.Max(1, speed)));
			}

			return steps;
		}

		/// <summary>
		/// The engine's Fly to the final point loops and ends wherever it ends, so the
		/// glide used to start up to a cell off the runway line with the nose up to 50 degrees off it, and the picture snapped round. This plans the last stretch by
		/// pure pursuit instead: one step a tick at `speed` at `altitude`, steering at a point lookahead ahead on the line through `final` heading `landing`, turning
		/// at most turnSpeed a tick, until the jet has reached the final point (its distance along the line is 0). From any start it arrives nearly on the line,
		/// nose along it, and the glide begins from there.</summary>
		public static List<RunwayStep> Intercept(WVec from, WAngle facing, int altitude, int speed, WAngle turnSpeed, WVec final, WAngle landing, int lookahead)
		{
			var steps = new List<RunwayStep>();
			var dir = new WVec(0, -1024, 0).Rotate(WRot.FromYaw(landing));
			var at = from;
			var guard = 4000;
			while (guard-- > 0)
			{
				var rel = at - final;
				var along = ((long)rel.X * dir.X + (long)rel.Y * dir.Y) / 1024;
				if (along >= -Math.Max(1, speed))
					break;

				var aheadAlong = Math.Min(0, along + lookahead);
				var target = final + new WVec((int)(dir.X * aheadAlong / 1024), (int)(dir.Y * aheadAlong / 1024), 0);
				var delta = target - at;
				var desired = delta.HorizontalLengthSquared == 0 ? landing : delta.Yaw;
				facing = Util.TickFacing(facing, desired, turnSpeed);
				var fwd = new WVec(0, -1024, 0).Rotate(WRot.FromYaw(facing));
				at += new WVec(fwd.X * speed / 1024, fwd.Y * speed / 1024, 0);
				steps.Add(new RunwayStep(at, altitude, facing, speed));
			}

			return steps;
		}

		/// <summary>Glide from the approach point at fromAltitude to touch down on the runway start, altitude falling evenly to 0.</summary>
		public static List<RunwayStep> Glide(WVec from, WVec start, int fromAltitude, int fromSpeed, int touchdownSpeed)
		{
			return Leg(from, start, fromSpeed, touchdownSpeed, (c, l) => l == 0 ? 0 : (int)(fromAltitude * (l - c) / l));
		}

		/// <summary>The landing roll on the ground from the runway start to its end, slowing evenly from touchdownSpeed to taxiSpeed.</summary>
		public static List<RunwayStep> LandingRoll(WVec start, WVec end, int touchdownSpeed, int taxiSpeed)
		{
			return Leg(start, end, touchdownSpeed, taxiSpeed, (c, l) => 0);
		}

		/// <summary>The take-off roll from the runway start to its end, speeding up evenly from taxiSpeed to flySpeed; the wheels leave the ground at
		/// liftPermille of the runway and the jet reaches liftAltitude at the end.</summary>
		public static List<RunwayStep> TakeOffRoll(WVec start, WVec end, int taxiSpeed, int flySpeed, int liftPermille, int liftAltitude)
		{
			return Leg(start, end, taxiSpeed, flySpeed, (c, l) =>
			{
				if (l == 0)
					return liftAltitude;

				var lift = l * liftPermille / 1000;
				return c <= lift ? 0 : (int)((long)liftAltitude * (c - lift) / Math.Max(1, l - lift));
			});
		}

		/// <summary>Turn on the spot from `facing` to `desired`, turnSpeed a tick (retail BasicJetTaxiLocomotor turns on the spot, Appearance TREADS).</summary>
		public static List<RunwayStep> TurnTo(WVec at, WAngle facing, WAngle desired, WAngle turnSpeed)
		{
			var steps = new List<RunwayStep>();
			var guard = 4096;
			while (facing != desired && guard-- > 0)
			{
				facing = Util.TickFacing(facing, desired, turnSpeed);
				steps.Add(new RunwayStep(at, 0, facing, 0));
			}

			return steps;
		}

		/// <summary>Taxi on the ground through `points` in order at taxiSpeed, turning on the spot before a leg whose heading is more than turnInPlaceAbove
		/// off the nose, otherwise steering toward it while rolling.</summary>
		public static List<RunwayStep> Taxi(WVec from, WAngle facing, IReadOnlyList<WVec> points, int taxiSpeed, WAngle turnSpeed, WAngle turnInPlaceAbove)
		{
			var steps = new List<RunwayStep>();
			var at = from;
			foreach (var p in points)
			{
				var delta = p - at;
				if (delta.HorizontalLengthSquared == 0)
					continue;

				var heading = delta.Yaw;
				var off = Math.Min((heading - facing).Angle, (facing - heading).Angle);
				if (off > turnInPlaceAbove.Angle)
				{
					var turn = TurnTo(at, facing, heading, turnSpeed);
					steps.AddRange(turn);
					facing = heading;
				}

				foreach (var s in Leg(at, p, taxiSpeed, taxiSpeed, (c, l) => 0, heading))
				{
					facing = Util.TickFacing(facing, heading, turnSpeed);
					steps.Add(new RunwayStep(s.Offset, 0, facing, s.Speed));
				}

				at = p;
			}

			return steps;
		}

		/// <summary>Stand still for `ticks` (retail TakeoffPause).</summary>
		public static List<RunwayStep> Wait(WVec at, WAngle facing, int ticks)
		{
			var steps = new List<RunwayStep>();
			for (var i = 0; i < ticks; i++)
				steps.Add(new RunwayStep(at, 0, facing, 0));

			return steps;
		}
	}
}
