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

using System.Collections.Generic;
using OpenRA.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Activities
{
	/// <summary>Shared playback of RunwayPlan steps: one step a tick, position relative to the airfield centre on the ground plus the step's altitude.</summary>
	public abstract class RunwayActivity : Activity
	{
		protected readonly Actor Airfield;
		protected readonly GeneralsRunway Runway;
		protected readonly Aircraft Aircraft;
		protected List<RunwayStep> Steps;
		protected int Next;

		protected RunwayActivity(Actor self, Actor airfield)
		{
			Airfield = airfield;
			Runway = airfield.Trait<GeneralsRunway>();
			Aircraft = self.Trait<Aircraft>();
		}

		protected bool AirfieldGone(Actor self) => Airfield.IsDead || !Airfield.IsInWorld || Airfield.Owner != self.Owner;

		protected WVec OffsetNow(Actor self)
		{
			var d = self.CenterPosition - Airfield.CenterPosition;
			return new WVec(d.X, d.Y, 0);
		}

		protected int AltitudeNow(Actor self) => self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length;

		/// <summary>Plays the next step; true when every step has been played.</summary>
		protected bool PlayStep(Actor self)
		{
			if (Steps == null || Next >= Steps.Count)
				return true;

			var s = Steps[Next++];
			var c = Airfield.CenterPosition;
			Aircraft.SetPosition(self, new WPos(c.X + s.Offset.X, c.Y + s.Offset.Y, c.Z + s.Altitude));
			Aircraft.Facing = s.Facing;
			return Next >= Steps.Count;
		}

		protected override void OnLastRun(Actor self)
		{
			Runway.ReleaseRunway(self);
		}
	}

	/// <summary>
	/// A Generals jet comes home along its runway, the EA way (JetAIUpdate.cpp 619 to 622: runwayApproach, runwayEnd, runwayStart). It flies to the outer
	/// point and the hook point beyond the runway's open end on its centre line, waits there while another jet holds the runway, rides the fixed descending rail to
	/// touch down on the runway's end, rolls toward the start, taxis by the place's Prep point to its parking place, turns to the place's facing, rearms with the
	/// engine's Resupply, then RunwayTakeOff taxis it back out and takes off. Queued by RunwayJet in place of the engine's ReturnToBase.</summary>
	public class RunwayLand : RunwayActivity
	{
		enum Phase { Reserve, WaitRunway, Play, Rearm, Out, Parked, Done }

		/// <summary>The approach pattern, so the jet never lands across the runway: fly to the outer point on the
		/// runway's own line from wherever the jet is, then along the line to the final point; the glide then follows the runway heading.</summary>
		void QueuePattern(Actor self)
		{
			var info = Runway.Info;
			var pattern = RunwayPlan.ApproachPattern(info.RunwayStarts[runwayIndex], info.RunwayEnds[runwayIndex], info.ApproachLength, info.OuterApproachLength);
			var c = Airfield.CenterPosition;
			var alt = Aircraft.Info.CruiseAltitude.Length;
			QueueChild(new Fly(self, Target.FromPos(new WPos(c.X + pattern[0].X, c.Y + pattern[0].Y, c.Z + alt)), WDist.FromCells(1)));
		}

		readonly bool takeOffAfter;
		Phase phase = Phase.Reserve;
		int place = -1;
		int runwayIndex;
		int rollEnd;
		int gateAt = -1;

		/// <summary>True while the jet stands parked on its place with nothing to do (an idle return).</summary>
		public bool IsParked => phase == Phase.Parked;
		int doorDone = -1;

		/// <param name="takeOffAfter">Taxi out and take off again once rearmed (a jet sent home out of ammunition). False: stay parked on the place until
		/// ordered (a jet that came home idle; retail parks it).</param>
		public RunwayLand(Actor self, Actor airfield, bool takeOffAfter = true)
			: base(self, airfield)
		{
			this.takeOffAfter = takeOffAfter;
			ActivityType = ActivityType.Move;
		}

		protected override void OnLastRun(Actor self)
		{
			base.OnLastRun(self);
			if (gateAt >= 0 && place >= 0)
				Runway.HoldDoor(place, false);
		}

		public override bool Tick(Actor self)
		{
			if (IsCanceling || AirfieldGone(self))
				return true;

			var info = Runway.Info;
			switch (phase)
			{
				case Phase.Reserve:
				{
					place = Runway.ReservePlace(self);
					if (place < 0)
						return true;

					// the jet belongs to this airfield's place now: free the one it held at another airfield (its hangar door closes)
					foreach (var other in self.World.ActorsHavingTrait<GeneralsRunway>())
						if (other != Airfield)
							other.Trait<GeneralsRunway>().ReleasePlace(self);

					runwayIndex = Runway.RunwayOf(place);
					Log.Write("debug", "RunwayLand: " + self.Info.Name + " " + self.ActorID + " to " + Airfield.Info.Name + " place " + place + " runway " + runwayIndex);
					QueuePattern(self);
					phase = Phase.WaitRunway;
					return false;
				}

				case Phase.WaitRunway:
				{
					if (!Runway.TryTakeRunway(self, runwayIndex))
					{
						// circle, then fly the whole pattern again: the glide never starts from wherever the circling left the jet
						QueueChild(new FlyIdle(self, 25));
						QueuePattern(self);
						return false;
					}

					// the place may have been given to a jet made there while this one was on its way home
					if (!Runway.Holds(self, place))
					{
						place = Runway.ReservePlace(self);
						if (place < 0)
							return true;

						runwayIndex = Runway.RunwayOf(place);
					}

					var start = info.RunwayStarts[runwayIndex];
					var end = info.RunwayEnds[runwayIndex];
					// the wheels meet the ground a little way out beyond the runway's end bone on its line
					var along = end - start;
					var touch = along.HorizontalLength == 0 ? end : end + along * info.TouchdownOvershoot / along.HorizontalLength;
					// The engine's Fly to the final point ended up to a cell off the runway line with the nose 50 degrees off it, so the last stretch is planned
					// here: steer onto the line at the final point, then glide
					var pattern = RunwayPlan.ApproachPattern(start, end, info.ApproachLength, info.OuterApproachLength);
					var alt = AltitudeNow(self);
					Steps = RunwayPlan.Intercept(OffsetNow(self), Aircraft.Facing, alt, Aircraft.Info.Speed, Aircraft.Info.TurnSpeed, pattern[1], (start - end).Yaw, 2048);
					var glideFrom = Steps.Count > 0 ? Steps[^1].Offset : OffsetNow(self);
					Steps.AddRange(RunwayPlan.Glide(glideFrom, touch, alt, Aircraft.Info.Speed, info.TouchdownSpeed));
					Steps.AddRange(RunwayPlan.LandingRoll(touch, start, info.TouchdownSpeed, info.TaxiSpeed));
					rollEnd = Steps.Count;
					var facing = (start - end).Yaw;
					var taxi = RunwayPlan.Taxi(start, facing, new[] { info.Preps[place], info.Places[place] }, info.TaxiSpeed, info.TaxiTurnSpeed, info.TurnInPlaceAbove);
					Steps.AddRange(taxi);
					var last = taxi.Count > 0 ? taxi[^1].Facing : facing;
					if (info.ParkInHangars && place < info.Hangars.Length)
					{
						// retail ParkInHangars: wait at the place for the door to open, drive in, the door shuts behind the jet
						gateAt = Steps.Count;
						var inside = RunwayPlan.Taxi(info.Places[place], last, new[] { info.Hangars[place] }, info.TaxiSpeed, info.TaxiTurnSpeed, info.TurnInPlaceAbove);
						Steps.AddRange(inside);
						last = inside.Count > 0 ? inside[^1].Facing : last;
						Steps.AddRange(RunwayPlan.TurnTo(info.Hangars[place], last, Runway.ParkFacing(place), info.TaxiTurnSpeed));
						doorDone = Steps.Count;
					}
					else
						Steps.AddRange(RunwayPlan.TurnTo(info.Places[place], last, Runway.ParkFacing(place), info.TaxiTurnSpeed));
					Next = 0;
					phase = Phase.Play;
					return false;
				}

				case Phase.Play:
					if (Next == rollEnd)
					{
						Runway.ReleaseRunway(self);
						if (gateAt >= 0)
							Runway.HoldDoor(place, true);
					}

					// the hangar door must stand open before the jet drives in
					if (Next == gateAt && !Runway.DoorFullyOpen(place))
						return false;

					if (Next == doorDone)
						Runway.HoldDoor(place, false);

					if (PlayStep(self))
					{
						Runway.ReleaseRunway(self);
						if (gateAt >= 0)
							Runway.HoldDoor(place, false);
						Log.Write("debug", "RunwayLand: " + self.Info.Name + " " + self.ActorID + " parked at place " + place);
						phase = Phase.Rearm;
					}

					return false;

				case Phase.Rearm:
					QueueChild(new Resupply(self, Airfield, WDist.Zero, true));
					phase = Phase.Out;
					return false;

				case Phase.Out:
					// A jet that came home idle stays parked: an activity that never ends keeps the engine from sending a jet that stands on a blocked cell up again by its own
					// vertical take-off (Aircraft.OnBecomingIdle); an order cancels it (RunwayJet puts the jet on the runway first).
					if (!takeOffAfter)
					{
						phase = Phase.Parked;
						return false;
					}

					QueueChild(new RunwayTakeOff(self, Airfield, place));
					phase = Phase.Done;
					return false;

				case Phase.Parked:
					return false;

				default:
					return true;
			}
		}
	}

	/// <summary>From its parking place a jet taxis by the Prep point to the runway start, lines up, waits TakeoffPause, rolls down the runway
	/// speeding up, lifts off at LiftPermille of the runway and climbs out along the runway line to cruise altitude.</summary>
	public class RunwayTakeOff : RunwayActivity
	{
		readonly int place;
		readonly bool fromHangar;
		bool started;
		int doorRelease = -1;
		int rollStart = -1;
		int afterburnerToken = Actor.InvalidConditionToken;

		/// <param name="fromHangar">The jet stands at the place's hangar point (made there, or parked there): it waits for the door, drives out through it and the door shuts behind it.</param>
		public RunwayTakeOff(Actor self, Actor airfield, int place, bool fromHangar = false)
			: base(self, airfield)
		{
			this.place = place;
			this.fromHangar = fromHangar;
			ActivityType = ActivityType.Move;
			IsInterruptible = false;
		}

		public override bool Tick(Actor self)
		{
			if (IsCanceling || AirfieldGone(self))
				return true;

			var info = Runway.Info;
			var r = Runway.RunwayOf(place);
			var inHangar = (info.ParkInHangars || fromHangar) && place < info.Hangars.Length;
			if (!started)
			{
				// out of a hangar: the door opens first, then the jet leaves, then the door shuts behind it
				if (inHangar)
				{
					Runway.HoldDoor(place, true);
					if (!Runway.DoorFullyOpen(place))
						return false;
				}

				if (!Runway.TryTakeRunway(self, r))
					return false;

				var start = info.RunwayStarts[r];
				var end = info.RunwayEnds[r];
				var runwayFacing = (end - start).Yaw;
				if (inHangar)
				{
					// Through the door-mouth waypoint of the place when the airfield gives one, then to the place
					// With a door waypoint the jet drives straight out along the bay
					// to the waypoint past the arch and then taxis on to the Prep point in one turn; the parking place is skipped (it lies off the bay line)
					var hasDoor = place < info.DoorWaypoints.Length && info.DoorWaypoints[place] != WVec.Zero;
					var viaDoor = hasDoor ? new[] { info.DoorWaypoints[place] } : new[] { info.Places[place] };
					Steps = RunwayPlan.Taxi(OffsetNow(self), Aircraft.Facing, viaDoor, info.TaxiSpeed, info.TaxiTurnSpeed, info.TurnInPlaceAbove);
					doorRelease = Steps.Count;
					var outside = Steps.Count > 0 ? Steps[^1].Facing : Aircraft.Facing;
					Steps.AddRange(RunwayPlan.Taxi(viaDoor[^1], outside, new[] { info.Preps[place], start }, info.TaxiSpeed, info.TaxiTurnSpeed, info.TurnInPlaceAbove));
				}
				else
					Steps = RunwayPlan.Taxi(OffsetNow(self), Aircraft.Facing, new[] { info.Preps[place], start }, info.TaxiSpeed, info.TaxiTurnSpeed, info.TurnInPlaceAbove);

				var last = Steps.Count > 0 ? Steps[^1].Facing : Aircraft.Facing;
				Steps.AddRange(RunwayPlan.TurnTo(start, last, runwayFacing, info.TaxiTurnSpeed));
				rollStart = Steps.Count;  // retail JetAIUpdate.cpp 1380: the afterburner comes on in JetPauseBeforeTakeoffState, before the roll
				Steps.AddRange(RunwayPlan.Wait(start, runwayFacing, info.TakeoffPause));
				var lift = Aircraft.Info.MinAirborneAltitude + 1;
				Steps.AddRange(RunwayPlan.TakeOffRoll(start, end, info.TaxiSpeed, Aircraft.Info.Speed, info.LiftPermille, lift));
				var climbTo = end + (end - start) * 2;
				var cruise = Aircraft.Info.CruiseAltitude.Length;
				Steps.AddRange(RunwayPlan.Leg(end, climbTo, Aircraft.Info.Speed, Aircraft.Info.Speed, (c, l) => l == 0 ? cruise : (int)(lift + (cruise - lift) * c / l)));
				Next = 0;
				started = true;
				Log.Write("debug", "RunwayTakeOff: " + self.Info.Name + " " + self.ActorID + " from place " + place + " runway " + r);
			}

			if (started && inHangar && Next == doorRelease)
				Runway.HoldDoor(place, false);

			// Retail JetAIUpdate.cpp 1380 and 902: the afterburner (model condition JETAFTERBURNER, the lens flare at the engines) is on from the pause before the take-off roll
			// until the take-off state ends, which is the roll and the climb-out
			if (started && rollStart >= 0 && Next >= rollStart && afterburnerToken == Actor.InvalidConditionToken)
			{
				var jet = self.Info.TraitInfoOrDefault<RunwayJetInfo>();
				if (jet != null && !string.IsNullOrEmpty(jet.AfterburnerCondition))
					afterburnerToken = self.GrantCondition(jet.AfterburnerCondition);
			}

			return PlayStep(self);
		}

		protected override void OnLastRun(Actor self)
		{
			base.OnLastRun(self);
				if (afterburnerToken != Actor.InvalidConditionToken)
					afterburnerToken = self.RevokeCondition(afterburnerToken);
			if (Runway.Info.ParkInHangars || fromHangar)
				Runway.HoldDoor(place, false);
		}
	}
}
