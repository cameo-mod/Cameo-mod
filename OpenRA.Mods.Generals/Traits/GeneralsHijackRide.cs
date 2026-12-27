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
using System.Linq;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	public enum RideEnd { Riding, StepOut, Parachute }

	public static class HijackRideRules
	{
		// retail HijackerUpdate: the hijacker stays with the vehicle; when it is destroyed he is ejected, by parachute from the air
		public static RideEnd Next(bool vehicleGone, int heightAboveTerrain)
		{
			if (!vehicleGone)
				return RideEnd.Riding;

			return heightAboveTerrain > 0 ? RideEnd.Parachute : RideEnd.StepOut;
		}
	}

	[Desc("Retail HijackerUpdate: after hijacking a vehicle the Hijacker rides inside it and climbs out when it is destroyed. The capture must not use",
		"him up (Captures: ConsumedByCapture: false); this trait then takes him out of the world into GeneralsHijackRiders once the vehicle is his.")]
	public class GeneralsHijackRideInfo : TraitInfo, Requires<MobileInfo>
	{
		[Desc("Order whose target the unit rides once it has taken it.")]
		public readonly string CaptureOrder = "CaptureActor";

		[Desc("How far from the vehicle's centre the hijacker may stand when the capture is done.")]
		public readonly WDist Reach = new(2560);

		public override object Create(ActorInitializer init) { return new GeneralsHijackRide(this); }
	}

	public class GeneralsHijackRide : IResolveOrder, ITick
	{
		readonly GeneralsHijackRideInfo info;
		Actor aimed;

		public GeneralsHijackRide(GeneralsHijackRideInfo info)
		{
			this.info = info;
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString == info.CaptureOrder && order.Target.Type == TargetType.Actor)
				aimed = order.Target.Actor;
			else if (!order.Queued)
				aimed = null;
		}

		void ITick.Tick(Actor self)
		{
			if (aimed == null || !self.IsInWorld)
				return;

			if (aimed.Disposed || aimed.IsDead)
			{
				aimed = null;
				return;
			}

			// the vehicle is his and the capture is over
			if (aimed.Owner != self.Owner || self.CurrentActivity != null || !aimed.IsInWorld
				|| (self.CenterPosition - aimed.CenterPosition).HorizontalLength > info.Reach.Length)
				return;

			var vehicle = aimed;
			aimed = null;
			self.World.WorldActor.Trait<GeneralsHijackRiders>().Board(self, vehicle);
		}
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Holds the hijackers riding in their vehicles and puts them back when a vehicle is destroyed.")]
	public class GeneralsHijackRidersInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new GeneralsHijackRiders(); }
	}

	public class GeneralsHijackRiders : ITick
	{
		sealed class Ride
		{
			public Actor Rider;
			public Actor Vehicle;
			public WPos Last;
		}

		readonly List<Ride> rides = new();

		public int Riding => rides.Count;

		public void Board(Actor rider, Actor vehicle)
		{
			rides.Add(new Ride { Rider = rider, Vehicle = vehicle, Last = vehicle.CenterPosition });
			rider.World.AddFrameEndTask(w =>
			{
				if (rider.IsInWorld && !rider.IsDead)
				{
					rider.CancelActivity();
					w.Selection.Remove(rider);
					w.Remove(rider);
				}
			});
		}

		void ITick.Tick(Actor self)
		{
			// on most ticks nobody rides, and the list is not copied
			if (rides.Count == 0)
				return;

			foreach (var ride in rides.ToList())
			{
				// a vehicle that is only out of the world (carried) keeps its rider
				var gone = ride.Vehicle.Disposed || ride.Vehicle.IsDead;
				if (!gone && ride.Vehicle.IsInWorld)
					ride.Last = ride.Vehicle.CenterPosition;

				var end = HijackRideRules.Next(gone, self.World.Map.DistanceAboveTerrain(ride.Last).Length);
				if (end == RideEnd.Riding)
					continue;

				rides.Remove(ride);
				var last = ride.Last;
				var rider = ride.Rider;
				self.World.AddFrameEndTask(w =>
				{
					if (rider.Disposed || rider.IsDead || rider.IsInWorld)
						return;

					var cell = w.Map.CellContaining(last);
					var mobile = rider.Trait<Mobile>();
					if (end == RideEnd.StepOut)
					{
						var free = w.Map.FindTilesInCircle(cell, 3).Where(c => mobile.CanEnterCell(c)).OrderBy(c => (c - cell).LengthSquared).Cast<CPos?>().FirstOrDefault();
						mobile.SetPosition(rider, free ?? cell);
						w.Add(rider);
					}
					else
					{
						mobile.SetPosition(rider, cell);
						mobile.SetCenterPosition(rider, last);
						w.Add(rider);
						rider.QueueActivity(new Parachute(rider));
					}
				});
			}
		}
	}
}
