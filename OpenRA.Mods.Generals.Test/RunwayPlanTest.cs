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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>The runway paths of a Generals jet. Numbers are the USA Airfield's runway 1 (projected from the retail model's bones)
	/// and the spec's conversions: taxi 125, touchdown 150, turn 17 a tick, TakeoffPause 15 ticks.</summary>
	[TestFixture]
	public sealed class RunwayPlanTest
	{
		static readonly WVec Start = new(-332, 1148, 0);
		static readonly WVec End = new(1230, 2152, 0);
		static readonly WVec Prep = new(-751, 879, 0);
		static readonly WVec Place = new(58, -416, 0);
		const int Taxi = 125, Touchdown = 150, Fly = 300, Cruise = 2560;
		static readonly WAngle Turn = new(17);
		static readonly WAngle TurnInPlaceAbove = new(85);

		[Test]
		public void ApproachPointLiesBehindTheStartOnTheRunwayLine()
		{
			var a = RunwayPlan.ApproachPoint(Start, End, 4096);
			Assert.That((a - Start).HorizontalLength, Is.EqualTo(4096).Within(2));

			// Behind the start: the start lies between the approach point and the end, on one line.
			var toStart = Start - a;
			var toEnd = End - Start;
			Assert.That((long)toStart.X * toEnd.X + (long)toStart.Y * toEnd.Y, Is.GreaterThan(0));
			Assert.That(Math.Abs((long)toStart.X * toEnd.Y - (long)toStart.Y * toEnd.X) / toEnd.HorizontalLength, Is.LessThan(4));
		}

		[Test]
		public void GlideFallsEveryTickAndTouchesDownOnTheStart()
		{
			var a = RunwayPlan.ApproachPoint(Start, End, 4096);
			var glide = RunwayPlan.Glide(a, Start, Cruise, Fly, Touchdown);
			for (var i = 1; i < glide.Count; i++)
				Assert.That(glide[i].Altitude, Is.LessThanOrEqualTo(glide[i - 1].Altitude));

			Assert.That(glide[^1].Altitude, Is.Zero);
			Assert.That(glide[^1].Offset, Is.EqualTo(Start));
			Assert.That(glide[0].Altitude, Is.LessThan(Cruise));
		}

		[Test]
		public void RollSlowsEveryTickToTaxiSpeedAtTheEnd()
		{
			var roll = RunwayPlan.LandingRoll(Start, End, Touchdown, Taxi);
			for (var i = 1; i < roll.Count; i++)
			{
				Assert.That(roll[i].Speed, Is.LessThanOrEqualTo(roll[i - 1].Speed));
				Assert.That(roll[i].Altitude, Is.Zero);
			}

			Assert.That(roll[0].Speed, Is.EqualTo(Touchdown));
			Assert.That(roll[^1].Speed, Is.EqualTo(Taxi).Within(2));
			Assert.That(roll[^1].Offset, Is.EqualTo(End));
		}

		[Test]
		public void TaxiVisitsEndPrepPlaceInOrderAtTaxiSpeedAndTurnRate()
		{
			var runwayFacing = (End - Start).Yaw;
			var taxi = RunwayPlan.Taxi(End, runwayFacing, new[] { Prep, Place }, Taxi, Turn, TurnInPlaceAbove);
			var prepAt = taxi.FindIndex(s => s.Offset == Prep);
			var placeAt = taxi.FindIndex(s => s.Offset == Place);
			Assert.That(prepAt, Is.GreaterThan(0));
			Assert.That(placeAt, Is.GreaterThan(prepAt));
			Assert.That(placeAt, Is.EqualTo(taxi.Count - 1));

			var at = End;
			var facing = runwayFacing;
			foreach (var s in taxi)
			{
				Assert.That((s.Offset - at).HorizontalLength, Is.LessThanOrEqualTo(Taxi + 1), "no step longer than the taxi speed");
				var turned = Math.Min((s.Facing - facing).Angle, (facing - s.Facing).Angle);
				Assert.That(turned, Is.LessThanOrEqualTo(Turn.Angle), "no turn step larger than the taxi turn rate");
				Assert.That(s.Altitude, Is.Zero);
				at = s.Offset;
				facing = s.Facing;
			}
		}

		[Test]
		public void TakeOffWaitsThenSpeedsUpAndLiftsOffLate()
		{
			var runwayFacing = (End - Start).Yaw;
			var wait = RunwayPlan.Wait(Start, runwayFacing, 15);
			Assert.That(wait.Count, Is.EqualTo(15));
			Assert.That(wait.All(s => s.Offset == Start && s.Speed == 0 && s.Altitude == 0), Is.True);

			var roll = RunwayPlan.TakeOffRoll(Start, End, Taxi, Fly, 600, 256);
			var length = (End - Start).HorizontalLength;
			for (var i = 1; i < roll.Count; i++)
				Assert.That(roll[i].Speed, Is.GreaterThanOrEqualTo(roll[i - 1].Speed));

			foreach (var s in roll)
				if ((s.Offset - Start).HorizontalLength <= length * 600 / 1000 - 2)
					Assert.That(s.Altitude, Is.Zero, "on the ground until 60 percent of the runway");

			Assert.That(roll[^1].Altitude, Is.EqualTo(256));
			Assert.That(roll[^1].Offset, Is.EqualTo(End));
		}

		// From each of eight directions the jet's path is arrival ->
		// outer point -> hook point -> runway end (touchdown); the last two legs must lie on the runway's own line and point along the runway heading.
		[TestCase(0)]
		[TestCase(128)]
		[TestCase(256)]
		[TestCase(384)]
		[TestCase(512)]
		[TestCase(640)]
		[TestCase(768)]
		[TestCase(896)]
		public void ApproachPatternLinesUpWithTheRunwayFromAnyDirection(int fromAngle)
		{
			// EA: landing runs runwayApproach -> runwayEnd -> runwayStart (JetAIUpdate.cpp 619-622): the jet lands heading from the end toward the start.
			var landingYaw = (Start - End).Yaw;
			var arrival = End + new WVec(0, -20 * 1024, 0).Rotate(WRot.FromYaw(new WAngle(fromAngle)));
			var pattern = RunwayPlan.ApproachPattern(Start, End, 4096, 10240);
			var outer = pattern[0];
			var hook = pattern[1];

			// both points beyond the runway's open end on its centre line, the outer one farther out
			Assert.That((outer - End).HorizontalLength, Is.GreaterThan((hook - End).HorizontalLength));
			foreach (var p in pattern)
			{
				var off = p - End;
				var along = End - Start;
				Assert.That(Math.Abs((long)off.X * along.Y - (long)off.Y * along.X) / along.HorizontalLength, Is.LessThan(4), "on the runway line");
				Assert.That((long)off.X * along.X + (long)off.Y * along.Y, Is.GreaterThan(0), "beyond the open end");
			}

			// after the outer point the legs and the glide follow the landing heading, whatever the arrival direction
			Assert.That(Math.Min(((hook - outer).Yaw - landingYaw).Angle, (landingYaw - (hook - outer).Yaw).Angle), Is.LessThanOrEqualTo(2));
			Assert.That(Math.Min(((End - hook).Yaw - landingYaw).Angle, (landingYaw - (End - hook).Yaw).Angle), Is.LessThanOrEqualTo(2));
			var glide = RunwayPlan.Glide(hook, End, Cruise, Fly, Touchdown);
			Assert.That(glide.All(s => Math.Min((s.Facing - landingYaw).Angle, (landingYaw - s.Facing).Angle) <= 2), Is.True, "the glide points along the runway");
			Assert.That((arrival - outer).HorizontalLength, Is.GreaterThan(0));
		}

		// Whatever the arrival, the last stretch ends on the runway line with the nose along it.
		[TestCase(0, 56)]
		[TestCase(128, 56)]
		[TestCase(256, 56)]
		[TestCase(384, 16)]
		[TestCase(512, 16)]
		[TestCase(640, 56)]
		[TestCase(768, 16)]
		[TestCase(896, 56)]
		public void InterceptArrivesOnTheLineNoseAlongIt(int noseAngle, int turnSpeed)
		{
			var landingYaw = (Start - End).Yaw;
			var pattern = RunwayPlan.ApproachPattern(Start, End, 4096, 14336);
			var outer = pattern[0];
			var hook = pattern[1];
			var steps = RunwayPlan.Intercept(outer, new WAngle(noseAngle), Cruise, 200, new WAngle(turnSpeed), hook, landingYaw, 2048);
			Assert.That(steps, Is.Not.Empty);
			var last = steps[^1];
			var along = End - Start;
			var off = last.Offset - End;
			Assert.That(Math.Abs((long)off.X * along.Y - (long)off.Y * along.X) / along.HorizontalLength, Is.LessThan(300), "on the runway line at the final point");
			Assert.That(Math.Min((last.Facing - landingYaw).Angle, (landingYaw - last.Facing).Angle), Is.LessThan(40), "nose along the line");
			for (var i = 1; i < steps.Count; i++)
				Assert.That(Math.Min((steps[i].Facing - steps[i - 1].Facing).Angle, (steps[i - 1].Facing - steps[i].Facing).Angle), Is.LessThanOrEqualTo(turnSpeed), "turns at most the turn speed");
		}

		// From the hook point the jet follows a fixed descending path, on rails, straight down the runway line to touchdown.
		[Test]
		public void TheRailFromTheHookStaysOnTheCentreLineAndOnlyDescends()
		{
			var hook = RunwayPlan.ApproachPattern(Start, End, 4096, 10240)[1];
			var rail = RunwayPlan.Glide(hook, End, Cruise, Fly, Touchdown);
			var along = End - Start;
			var lastAlt = int.MaxValue;
			foreach (var s in rail)
			{
				var off = s.Offset - End;
				Assert.That(Math.Abs((long)off.X * along.Y - (long)off.Y * along.X) / along.HorizontalLength, Is.LessThan(4), "no step leaves the centre line");
				Assert.That(s.Altitude, Is.LessThanOrEqualTo(lastAlt), "never climbs on the rail");
				lastAlt = s.Altitude;
			}

			Assert.That(rail[^1].Offset, Is.EqualTo(End));
			Assert.That(rail[^1].Altitude, Is.Zero);
		}

		[Test]
		public void TurnToReachesTheFacingAtTheTurnRate()
		{
			var turn = RunwayPlan.TurnTo(Place, new WAngle(0), new WAngle(512), Turn);
			Assert.That(turn[^1].Facing, Is.EqualTo(new WAngle(512)));
			Assert.That(turn.Count, Is.EqualTo((512 + Turn.Angle - 1) / Turn.Angle));
		}
	}
}
