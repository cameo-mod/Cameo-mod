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

using System.Linq;
using OpenRA.Primitives;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Production queue of a Generals Airfield: fixed-wing aircraft need a parking place. Retail ParkingPlaceBehavior gives an Airfield NumRows 2 by NumCols 2 = 4 places and refuses to build an aircraft",
		"when all places of all the player's airfields are taken ('Airfield full'). A fixed-wing aircraft is an actor with Rearmable and an Aircraft that cannot hover. The places taken are the player's living",
		"fixed-wing aircraft plus the fixed-wing aircraft waiting in the Aircraft queues of the player's airfields; the places available are PlacesPerAirfield for every enabled queue of this type.")]
	public class ParkingProductionQueueInfo : ProductionQueueInfo
	{
		[Desc("Parking places this airfield provides (retail: 2 rows by 2 columns).")]
		public readonly int PlacesPerAirfield = 4;

		[Desc("Text shown to the player when an order to build a fixed-wing aircraft is refused because every parking place is taken.")]
		public readonly string FullTextNotification = "Airfield full";

		[Desc("Speech notification played with the text.")]
		public readonly string FullAudio = null;

		public override object Create(ActorInitializer init) { return new ParkingProductionQueue(init, this); }
	}

	public class ParkingProductionQueue : ProductionQueue
	{
		public new ParkingProductionQueueInfo Info { get; }

		public ParkingProductionQueue(ActorInitializer init, ParkingProductionQueueInfo info)
			: base(init, info)
		{
			Info = info;
		}

		static bool IsFixedWing(ActorInfo ai)
		{
			if (ai == null || !ai.HasTraitInfo<RearmableInfo>())
				return false;

			var air = ai.TraitInfoOrDefault<AircraftInfo>();
			return air != null && !air.CanHover;
		}

		/// <summary>Places taken and places available for this queue's owner.</summary>
		public (int Used, int Capacity) Parking()
		{
			var world = Actor.World;
			var owner = Actor.Owner;

			var used = world.Actors.Count(a => a.Owner == owner && !a.IsDead && a.IsInWorld && IsFixedWing(a.Info));
			var capacity = 0;
			foreach (var a in world.ActorsHavingTrait<ParkingProductionQueue>())
			{
				if (a.Owner != owner || a.IsDead)
					continue;

				foreach (var q in a.TraitsImplementing<ParkingProductionQueue>())
				{
					if (!q.Enabled)
						continue;

					capacity += q.Info.PlacesPerAirfield;
					used += q.AllQueued().Count(i => IsFixedWing(world.Map.Rules.Actors[i.Item]));
				}
			}

			return (used, capacity);
		}

		GeneralsRunway runway;
		bool runwayChecked;

		GeneralsRunway Runway
		{
			get
			{
				if (!runwayChecked)
				{
					runwayChecked = true;
					runway = Actor.TraitOrDefault<GeneralsRunway>();
				}

				return runway;
			}
		}

		// Stock ProductionUpdate: the door opens over DoorOpeningTime BEFORE the unit leaves through it, exitObjectViaDoor; ParkingPlaceBehavior
		// takes the first empty space and holds its door open, ParkingPlaceBehavior.cpp 369): while a fixed-wing jet is in its last DoorOpenTicks of build time,
		// the door of the place it will come out of opens, so the jet is made into an open bay.
		protected override void TickInner(Actor self, bool allProductionPaused)
		{
			base.TickInner(self, allProductionPaused);
			var rw = Runway;
			if (rw == null || !rw.Info.MadeInHangar || allProductionPaused || Queue.Count == 0)
				return;

			var item = Queue[0];
			if (!item.Started || item.Paused || !IsFixedWing(self.World.Map.Rules.Actors[item.Item]))
				return;

			if (item.Done || item.RemainingTime <= rw.Info.DoorOpenTicks)
				rw.OpenForMade(rw.MadePlace());
		}

		// The jet comes out of the place whose door was opened for it, through the exit whose spawn point is that place's hangar point, and only once that door is
		// fully open (the item waits done until then; with the door opened during the build's last ticks it is open on time).
		protected override bool BuildUnit(ActorInfo unit)
		{
			var rw = Runway;
			if (rw == null || !rw.Info.MadeInHangar || !IsFixedWing(unit) || !Actor.IsInWorld || Actor.IsDead)
				return base.BuildUnit(unit);

			var place = rw.MadePlace();
			if (place < 0)
				return base.BuildUnit(unit);

			rw.OpenForMade(place);
			if (!rw.DoorFullyOpen(place))
				return false;

			var spot = rw.MadeSpot(place);
			var exit = Actor.TraitsImplementing<Exit>().Where(e => !e.IsTraitDisabled)
				.OrderBy(e => (e.Info.SpawnOffset - spot).HorizontalLengthSquared).FirstOrDefault();
			if (exit == null)
				return base.BuildUnit(unit);

			var bi = BuildableInfo.GetTraitForQueue(unit, Info.Type);
			var type = developerMode.AllTech ? Info.Type : (bi.BuildAtProductionType ?? Info.Type);
			var item = Queue.FirstOrDefault(i => i.Done && i.Item == unit.Name);
			if (item == null)
				return base.BuildUnit(unit);

			foreach (var candidate in OrderedProducers(type))
			{
				if (candidate.Actor != Actor || candidate.Trait == null || candidate.Trait.IsTraitDisabled || candidate.Trait.IsTraitPaused)
					continue;

				var inits = new TypeDictionary
				{
					new OwnerInit(Actor.Owner),
					new FactionInit(BuildableInfo.GetInitialFaction(unit, Faction))
				};

				Log.Write("debug", "ParkingProductionQueue: " + unit.Name + " made at place " + place + " with its door open (" + exit.Info.SpawnOffset + ")");
				candidate.Trait.ProduceActors(Actor, unit, type, inits, exit.Info);
				EndProduction(item);
				return true;
			}

			return base.BuildUnit(unit);
		}

		public override void ResolveOrder(Actor self, Order order)
		{
			if (Enabled && order.OrderString == "StartProduction" && IsFixedWing(self.World.Map.Rules.Actors[order.TargetString]))
			{
				var (used, capacity) = Parking();
				var places = PlacesFor((int)order.ExtraData, used, capacity);
				if (places < order.ExtraData)
				{
					// Retail asks for a place with every aircraft ordered (ProductionUpdate.cpp 248-249), so the ones that find none are refused;
					// a shift-click asks for several in one order.
					Log.Write("debug", "ParkingProductionQueue: refused " + order.TargetString + ", parking places " + used + " of " + capacity
						+ " (" + (order.ExtraData - places) + " of " + order.ExtraData + " asked)");
					if (!string.IsNullOrEmpty(Info.FullTextNotification))
						TextNotificationsManager.AddTransientLine(self.Owner, Info.FullTextNotification);

					if (!string.IsNullOrEmpty(Info.FullAudio))
						Game.Sound.PlayNotification(self.World.Map.Rules, self.Owner, "Speech", Info.FullAudio, self.Owner.Faction.InternalName);

					if (places > 0)
						base.ResolveOrder(self, Order.StartProduction(self, order.TargetString, places, order.Queued));

					return;
				}
			}

			base.ResolveOrder(self, order);
		}

		/// <summary>How many of the aircraft asked for find a parking place.</summary>
		public static int PlacesFor(int asked, int used, int capacity)
		{
			return System.Math.Max(0, System.Math.Min(asked, capacity - used));
		}
	}
}
