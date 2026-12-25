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
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("A Generals Airfield's runways and parking places. Retail AmericaAirfield and ChinaAirfield: two runways (RunwayStart/End bones), four places",
		"(Runway{1,2}Parking{1,2}) each with a taxi point in front of it (Runway{1,2}Prep{1,2}). Offsets are from the actor centre on the ground, 1024 a cell.",
		"A jet with RunwayJet lands on its place's runway, taxis to the place, rearms and takes off again. One jet on a runway at a time.")]
	public class GeneralsRunwayInfo : TraitInfo
	{
		[FieldLoader.Require]
		[Desc("Runway start of each runway (the touchdown and take-off point).")]
		public readonly WVec[] RunwayStarts = Array.Empty<WVec>();

		[FieldLoader.Require]
		[Desc("Runway end of each runway, in the same order.")]
		public readonly WVec[] RunwayEnds = Array.Empty<WVec>();

		[FieldLoader.Require]
		[Desc("Parking places. A parked jet points its nose at the place's Prep point.")]
		public readonly WVec[] Places = Array.Empty<WVec>();

		[FieldLoader.Require]
		[Desc("The taxi point in front of each place, in the same order as Places.")]
		public readonly WVec[] Preps = Array.Empty<WVec>();

		[Desc("The heading of a jet parked on each place (empty: nose toward the place's Prep point). Used by a jet that lands and parks, and by RunwayTakeOff.")]
		public readonly WAngle[] PlaceFacings = Array.Empty<WAngle>();

		[FieldLoader.Require]
		[Desc("Index (0 based) of the runway each place uses, in the same order as Places.")]
		public readonly int[] PlaceRunways = Array.Empty<int>();

		[Desc("Retail ParkInHangars (ChinaAirfield): a jet parks inside the hangar, at the place's Hangars point, and drives in and out through its door. False (AmericaAirfield):",
			"it parks on the place, in front of the bay.")]
		public readonly bool ParkInHangars = false;

		[Desc("Retail exitObjectViaDoor ( ParkingPlaceBehavior.cpp 730 to 745): a jet MADE at the airfield appears at the place's Hangars point and drives out through the door, whether or not",
			"ParkInHangars is set (AmericaAirfield makes its jets inside the hangar and parks a landed jet on the place). Needs Hangars.")]
		public readonly bool MadeInHangar = false;

		[Desc("With ParkInHangars: the parking point inside the hangar of each place, in the same order as Places (retail Runway{n}Park{m}Han bones).")]
		public readonly WVec[] Hangars = Array.Empty<WVec>();

		[Desc("Per place, one waypoint at the centre of the hangar's door mouth that a jet leaving its hangar (made there or parked there) drives through on its way from the Hangars point to",
			"the place. A zero vector (or a place past the end of the list) means none: the jet drives straight to the place as before.")]
		public readonly WVec[] DoorWaypoints = Array.Empty<WVec>();

		[Desc("With ParkInHangars: the heading of a jet parked in each hangar (retail hangar bone orientation); empty: nose toward the place's Prep point.")]
		public readonly WAngle[] HangarFacings = Array.Empty<WAngle>();

		[Desc("Per place, the point on the hangar's axis where a jet leaving its hangar has its tail clear of the door mouth (RunwayJet.InHangarCondition).",
			"A place past the end of the list or a zero vector: the place's DoorWaypoints point, else its Places point.")]
		public readonly WVec[] HangarExits = Array.Empty<WVec>();

		[Desc("Half the width of a hangar bay, across the line from the Hangars point to the exit point (RunwayJet.InHangarCondition).")]
		public readonly int HangarHalfWidth = 384;

		[Desc("How far behind the Hangars point a hangar bay reaches (RunwayJet.InHangarCondition).")]
		public readonly int HangarBackLength = 512;

		[Desc("Distance behind the runway start where the jet lines up before the glide.")]
		public readonly int ApproachLength = 4096;

		[Desc("Distance behind the runway start of the outer point of the approach pattern: the jet flies there first, from any direction, then along the",
			"runway's line to the final point (ApproachLength), so it never cuts in from the side.")]
		public readonly int OuterApproachLength = 14336;

		[Desc("Ground speed while taxiing (retail BasicJetTaxiLocomotor Speed 50 dist/s times the project's 2.5 vehicle speed scale).")]
		public readonly int TaxiSpeed = 125;

		[Desc("Turn per tick while taxiing (retail TurnRate 180 degrees a second at 30 ticks a second).")]
		public readonly WAngle TaxiTurnSpeed = new(17);

		[Desc("The jet turns on the spot before a taxi leg more than this far off its nose.")]
		public readonly WAngle TurnInPlaceAbove = new(85);

		[Desc("Distance beyond the runway end, on the runway's line, where the wheels touch down (the glide ends there).")]
		public readonly int TouchdownOvershoot = 512;

		[Desc("Speed at touchdown (retail jet MinSpeed 60 times 2.5).")]
		public readonly int TouchdownSpeed = 150;

		[Desc("Ticks standing at the runway start before the take-off roll (retail TakeoffPause 500 ms at 30 ticks a second).")]
		public readonly int TakeoffPause = 15;

		[Desc("Part of the runway, in thousandths, rolled on the ground before the wheels leave it.")]
		public readonly int LiftPermille = 600;

		[Desc("Ticks a hangar door takes to open (retail ProductionUpdate DoorOpeningTime 2000 ms at 30 ticks a second).")]
		public readonly int DoorOpenTicks = 60;

		[Desc("Ticks a door stays open after its place falls out of use (retail DoorWaitOpenTime 3000 ms).")]
		public readonly int DoorWaitOpenTicks = 90;

		[Desc("Ticks a door takes to close (retail DoorCloseTime 2000 ms).")]
		public readonly int DoorCloseTicks = 60;

		public override object Create(ActorInitializer init) { return new GeneralsRunway(this); }
	}

	public class GeneralsRunway : ITick
	{
		public readonly GeneralsRunwayInfo Info;
		readonly Actor[] places;
		readonly Actor[] runways;
		readonly AirfieldDoor[] doors;
		readonly bool[] doorHeld;

		public GeneralsRunway(GeneralsRunwayInfo info)
		{
			Info = info;
			places = new Actor[info.Places.Length];
			runways = new Actor[info.RunwayStarts.Length];
			doors = new AirfieldDoor[info.Places.Length];
			doorHeld = new bool[info.Places.Length];
			for (var i = 0; i < doors.Length; i++)
				doors[i] = new AirfieldDoor();
		}

		/// <summary>True while a living jet holds the place, on the ground or out flying; its hangar door is held open. Retail (EA ParkingPlaceBehavior.cpp 372 and 431: reserveSpace sets setHoldDoorOpen true,
		/// releaseSpace false; JetAIUpdate.cpp 922 and 1146 release the space at take-off only when KeepsParkingSpaceWhenAirborne is No, and its default is true, line 1654): the door stays open as long as the
		/// jet lives and is based here, and shuts when the jet is destroyed (purgeDead) or goes to another airfield (RunwayLand releases the places elsewhere).</summary>
		public bool PlaceInUse(int place) => place >= 0 && place < places.Length && !Gone(places[place]);

		/// <summary>How far open the hangar door of a place is, 0 shut to 1024 open.</summary>
		public int DoorOpenness(int place) => place >= 0 && place < doors.Length ? doors[place].Openness : 0;

		void ITick.Tick(Actor self)
		{
			// the made-jet hold ends once the jet holds its place (PlaceInUse keeps the door open from then on) or when no jet came (production cancelled)
			if (madePlace >= 0 && (PlaceInUse(madePlace) || --madeHoldTicks <= 0))
				madePlace = -1;

			for (var i = 0; i < doors.Length; i++)
				doors[i].Tick(doorHeld[i] || PlaceInUse(i) || i == madePlace, Info.DoorOpenTicks, Info.DoorWaitOpenTicks, Info.DoorCloseTicks);
		}

		int madePlace = -1;
		int madeHoldTicks;

		/// <summary>The place the next jet made here comes out of. Retail ProductionUpdate opens the door first (DoorOpeningTime) and only then sends the
		/// unit out through it (exitObjectViaDoor), and ParkingPlaceBehavior::reserveSpace takes the first empty space (findEmptyPPI) and holds its door open
		/// (setHoldDoorOpen, ParkingPlaceBehavior.cpp 369). The door therefore opens before the jet is made. -1 when every place is held.</summary>
		public int MadePlace()
		{
			if (madePlace >= 0 && !PlaceInUse(madePlace))
				return madePlace;

			for (var i = 0; i < places.Length; i++)
				if (!PlaceInUse(i))
					return i;

			return -1;
		}

		/// <summary>Opens (and holds open) the door of a place a jet is about to be made at; called every tick while the build is near its end.</summary>
		public void OpenForMade(int place)
		{
			if (place < 0 || place >= doors.Length)
				return;

			madePlace = place;
			madeHoldTicks = Info.DoorOpenTicks + 30;
		}

		/// <summary>With ParkInHangars a door is held open only while a jet drives through it (RunwayLand into the hangar, RunwayTakeOff out of it); it shuts behind the jet.
		/// A place whose jet is gone lets the hold go.</summary>
		public void HoldDoor(int place, bool held)
		{
			if (place >= 0 && place < doorHeld.Length)
				doorHeld[place] = held;
		}

		public bool DoorFullyOpen(int place) => DoorOpenness(place) >= 1024;

		/// <summary>The place whose hangar bay contains a ground point (relative to the airfield centre), -1 for none. A bay runs from
		/// HangarBackLength behind the place's Hangars point to its exit point (HangarExits, else DoorWaypoints, else Places), HangarHalfWidth either side of that
		/// line. Integer maths (sim).</summary>
		public int HangarBay(WVec rel)
		{
			for (var i = 0; i < Info.Hangars.Length && i < Info.Places.Length; i++)
			{
				var h = Info.Hangars[i];
				var e = i < Info.HangarExits.Length && Info.HangarExits[i] != WVec.Zero ? Info.HangarExits[i]
					: i < Info.DoorWaypoints.Length && Info.DoorWaypoints[i] != WVec.Zero ? Info.DoorWaypoints[i] : Info.Places[i];
				long ax = e.X - h.X, ay = e.Y - h.Y;
				var len2 = ax * ax + ay * ay;
				if (len2 == 0)
					continue;

				var len = Exts.ISqrt(len2);
				long dx = rel.X - h.X, dy = rel.Y - h.Y;
				var along = dx * ax + dy * ay;
				var across = dx * ay - dy * ax;
				if (along >= -(long)Info.HangarBackLength * len && along < len2 && Math.Abs(across) <= (long)Info.HangarHalfWidth * len)
					return i;
			}

			return -1;
		}

		/// <summary>True when a ground point is within range of the Hangars point of the given place.</summary>
		public bool AtHangarPoint(int place, WVec rel, int range) =>
			place >= 0 && place < Info.Hangars.Length && (Info.Hangars[place] - rel).HorizontalLengthSquared <= (long)range * range;

		/// <summary>Where a jet of this place stands parked: the hangar point with ParkInHangars, else the place.</summary>
		public WVec ParkSpot(int place) => Info.ParkInHangars && place < Info.Hangars.Length ? Info.Hangars[place] : Info.Places[place];

		/// <summary>Where a jet MADE at this place appears: the hangar point with MadeInHangar, else where it parks.</summary>
		public WVec MadeSpot(int place) => Info.MadeInHangar && place < Info.Hangars.Length ? Info.Hangars[place] : ParkSpot(place);

		/// <summary>True when a jet standing at fromCentre was made in the hangar of this place (MadeInHangar, within range of its hangar point).</summary>
		public bool MadeInHangarAt(int place, WVec fromCentre, int range) =>
			Info.MadeInHangar && place >= 0 && place < Info.Hangars.Length && (Info.Hangars[place] - fromCentre).HorizontalLengthSquared <= (long)range * range;

		/// <summary>A jet produced at a place belongs to that place from the start (retail exitObjectViaDoor reserves it); false when another living jet holds it.</summary>
		public bool ReserveAt(Actor jet, int place)
		{
			if (place < 0 || place >= places.Length)
				return false;

			// a jet only on its way home to the place gives it up: the one made there stands on it now (RunwayLand asks for a free place again before it taxis)
			if (!Gone(places[place]) && places[place] != jet && places[place].World.Map.DistanceAboveTerrain(places[place].CenterPosition).Length == 0)
				return false;

			places[place] = jet;
			return true;
		}

		/// <summary>True while this jet holds the place.</summary>
		public bool Holds(Actor jet, int place) => place >= 0 && place < places.Length && places[place] == jet;

		/// <summary>The index of the place whose spot lies within range of the position, on the ground of this airfield; -1 when none.</summary>
		public int PlaceAt(WVec fromCentre, int range)
		{
			var best = -1;
			var bestD = long.MaxValue;
			for (var i = 0; i < Info.Places.Length; i++)
			{
				var d = (ParkSpot(i) - fromCentre).HorizontalLengthSquared;
				if (Info.MadeInHangar && i < Info.Hangars.Length)
					d = Math.Min(d, (Info.Hangars[i] - fromCentre).HorizontalLengthSquared);

				if (d <= (long)range * range && d < bestD)
				{
					best = i;
					bestD = d;
				}
			}

			return best;
		}

		static bool Gone(Actor a) => a == null || a.IsDead || a.Disposed;

		/// <summary>The jet's own place, or else the first free one (reserved for it); -1 when every place is held.</summary>
		public int ReservePlace(Actor jet)
		{
			var own = PlaceOf(places, jet);
			if (own >= 0)
				return own;

			for (var i = 0; i < places.Length; i++)
			{
				if (Gone(places[i]))
				{
					places[i] = jet;
					return i;
				}
			}

			return -1;
		}

		public bool HasPlaceFor(Actor jet) => HasPlace(places, jet, Gone);

		// An empty place is null and Actor.Equals throws when handed null (newer C# binds an array's Contains to a span method that
		// calls it with each element), so the jet is compared by reference.
		public static int PlaceOf<T>(T[] places, T jet) where T : class => Array.FindIndex(places, p => p == jet);

		public static bool HasPlace<T>(T[] places, T jet, Func<T, bool> empty) where T : class => PlaceOf(places, jet) >= 0 || places.Any(empty);

		public void ReleasePlace(Actor jet)
		{
			for (var i = 0; i < places.Length; i++)
				if (places[i] == jet)
					places[i] = null;
		}

		/// <summary>Take the runway for this jet; false while another living jet holds it.</summary>
		public bool TryTakeRunway(Actor jet, int runway)
		{
			if (runway < 0 || runway >= runways.Length)
				return false;

			if (!Gone(runways[runway]) && runways[runway] != jet)
				return false;

			runways[runway] = jet;
			return true;
		}

		public void ReleaseRunway(Actor jet)
		{
			for (var i = 0; i < runways.Length; i++)
				if (runways[i] == jet)
					runways[i] = null;
		}

		public int RunwayOf(int place) => place >= 0 && place < Info.PlaceRunways.Length ? Info.PlaceRunways[place] : 0;

		/// <summary>The parked heading of a place: nose toward its Prep point (retail).</summary>
		public WAngle PlaceFacing(int place) => (Info.Preps[place] - Info.Places[place]).Yaw;

		/// <summary>The heading of a jet parked at its park spot: the hangar's own orientation inside a hangar, else nose toward the Prep point.</summary>
		/// <summary>The heading of a jet standing at the place's hangar point: the hangar bone's heading, else the heading of a jet parked at the place.</summary>
		public WAngle HangarFacingOf(int place) => place < Info.HangarFacings.Length ? Info.HangarFacings[place] : ParkFacing(place);

		public WAngle ParkFacing(int place) => Info.ParkInHangars && place < Info.HangarFacings.Length ? Info.HangarFacings[place]
			: place < Info.PlaceFacings.Length ? Info.PlaceFacings[place] : PlaceFacing(place);
	}

	/// <summary>One hangar door (retail ProductionUpdate door animation): opens while its place is in use, stays open DoorWaitOpenTicks after the place falls out of
	/// use, then closes. Pure state, one step a tick.</summary>
	public sealed class AirfieldDoor
	{
		int wait;

		/// <summary>0 shut to 1024 fully open.</summary>
		public int Openness { get; private set; }

		static int Step(int ticks) => ticks <= 0 ? 1024 : (1024 + ticks - 1) / ticks;

		public void Tick(bool inUse, int openTicks, int waitTicks, int closeTicks)
		{
			if (inUse)
			{
				wait = waitTicks;
				Openness = System.Math.Min(1024, Openness + Step(openTicks));
			}
			else if (Openness == 1024 && wait > 0)
				wait--;
			else
				Openness = System.Math.Max(0, Openness - Step(closeTicks));
		}
	}
}
