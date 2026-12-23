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
using OpenRA.Activities;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("A Generals fixed-wing jet uses its airfield's runway. Whenever the engine sends it home (ReturnToBase: out of ammunition or idle), and an",
		"airfield of its owner with GeneralsRunway is in its Rearmable.RearmActors and has a parking place for it, the jet lands along the runway, taxis to the",
		"place, rearms and takes off again (RunwayLand, RunwayTakeOff) instead of landing vertically on the building. Otherwise the engine's ReturnToBase runs.")]
	public class RunwayJetInfo : TraitInfo, Requires<AircraftInfo>
	{
		[Desc("An airborne jet with nothing to do for this many ticks goes home to its airfield (retail JetAIUpdate ReturnToBaseIdleTime 10000 ms at 30 ticks",
			"a second). 0 or less: never.")]
		public readonly int IdleReturnTicks = 300;

		[Desc("Log the jet's tick, position relative to its nearest airfield, altitude, parking place and activity chain every this many ticks (debug.log, RunwayTrace). 0: off.")]
		public readonly int TraceEvery = 0;

		[Desc("A jet made at the airfield taxis to the runway and takes off by itself (retail), instead of waiting on its parking place.")]
		public readonly bool TakeOffWhenMade = false;

		[Desc("Retail JETAFTERBURNER: condition granted from the start of the take-off roll to the end of the climb-out; the afterburner flare overlays require it. Empty: none.")]
		public readonly string AfterburnerCondition = "jetafterburner";

		[Desc("Condition granted while the jet is on the ground inside a hangar bay of an airfield (GeneralsRunway.HangarBay): the hangar hides the jet,",
			"so its shadow is switched off by this condition. Empty: none.")]
		public readonly string InHangarCondition = null;

		public override object Create(ActorInitializer init) { return new RunwayJet(this); }
	}

	public class RunwayJet : ITick, IResolveOrder, INotifyAddedToWorld
	{
		readonly RunwayJetInfo info;
		int idleTicks;
		bool spawnChecked;
		int inHangarToken = Actor.InvalidConditionToken;
		bool fromHangar;

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			UpdateInHangar(self);
		}

		// The jet's shadow is off while it is on the ground inside a hangar bay and the hangar hides it: with ParkInHangars (China) any jet in a bay; without it
		// (USA, where jets park out front with the tail under the arch, retail RunwaynParkingm) only a jet that started at the bay's Hangars point (made there, or
		// placed there) until it leaves the bay, so a landed jet parked out front keeps its shadow.
		void UpdateInHangar(Actor self)
		{
			if (string.IsNullOrEmpty(info.InHangarCondition))
				return;

			var inside = false;
			var inBay = false;
			if (self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length == 0)
			{
				foreach (var f in self.World.ActorsHavingTrait<GeneralsRunway>())
				{
					if (f.IsDead || !f.IsInWorld)
						continue;

					var d = self.CenterPosition - f.CenterPosition;
					var rel = new WVec(d.X, d.Y, 0);
					if (rel.HorizontalLengthSquared > 8192L * 8192)
						continue;

					var runway = f.Trait<GeneralsRunway>();
					var bay = runway.HangarBay(rel);
					if (bay < 0)
						continue;

					inBay = true;
					if (runway.AtHangarPoint(bay, rel, 128))
						fromHangar = true;

					inside = runway.Info.ParkInHangars || fromHangar;
					break;
				}
			}

			if (!inBay)
				fromHangar = false;

			if (inside && inHangarToken == Actor.InvalidConditionToken)
				inHangarToken = self.GrantCondition(info.InHangarCondition);
			else if (!inside && inHangarToken != Actor.InvalidConditionToken)
				inHangarToken = self.RevokeCondition(inHangarToken);
		}

		public RunwayJet(RunwayJetInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			if (self.IsDead || !self.IsInWorld)
				return;

			// A jet made at an airfield belongs to the parking place it appears on (retail exitObjectViaDoor reserves it), so that place's hangar door
			// opens with it and closes when the jet dies or moves to another airfield (RunwayLand releases the places elsewhere).
			if (!spawnChecked)
			{
				spawnChecked = true;
				// a jet just made has the engine's take-off (TakeOffOnCreation) already begun: it is still near the ground
				if (self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length < 1536)
				{
					foreach (var f in self.World.ActorsHavingTrait<GeneralsRunway>().Where(f => f.Owner == self.Owner && !f.IsDead && f.IsInWorld))
					{
						var rel = self.CenterPosition - f.CenterPosition;
						var runway = f.Trait<GeneralsRunway>();
						var at = runway.PlaceAt(new WVec(rel.X, rel.Y, 0), 768);
						if (at < 0)
							continue;

						// the place it appeared on is taken by a jet standing or rolling there: the new jet is put on a free place of the same airfield instead
						if (!runway.ReserveAt(self, at))
						{
							at = runway.ReservePlace(self);
							if (at >= 0)
							{
								var c = f.CenterPosition + runway.MadeSpot(at);
								self.Trait<Aircraft>().SetPosition(self, new WPos(c.X, c.Y, c.Z));
								self.Trait<Aircraft>().Facing = runway.MadeInHangarAt(at, runway.MadeSpot(at), 1) ? runway.HangarFacingOf(at) : runway.ParkFacing(at);
							}
						}

						if (at >= 0)
						{
							Log.Write("debug", "RunwayJet: " + self.Info.Name + " " + self.ActorID + " made at " + f.Info.Name + " place " + at);

							// retail: a new jet taxis out and takes off
							if (info.TakeOffWhenMade)
							{
								self.CancelActivity();
								self.QueueActivity(new RunwayTakeOff(self, f, at, runway.MadeInHangarAt(at, new WVec(self.CenterPosition.X - f.CenterPosition.X, self.CenterPosition.Y - f.CenterPosition.Y, 0), 768)));
							}

							break;
						}
					}
				}
			}

			UpdateInHangar(self);

			if (info.TraceEvery > 0 && self.World.WorldTick % info.TraceEvery == 0)
				Trace(self);


			var returning = false;
			for (var a = self.CurrentActivity; a != null; a = a.ChildActivity)
			{
				if (a is RunwayLand || a is RunwayTakeOff)
				{
					idleTicks = 0;
					return;
				}

				if (a is ReturnToBase)
				{
					returning = true;
					break;
				}
			}

			// Idle in the air: no activity, or only the engine's circling (FlyIdle). Retail sends such a jet home after ReturnToBaseIdleTime.
			var top = self.CurrentActivity;
			var airborne = self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length > 0;
			if (!returning && airborne && (top == null || top is FlyIdle))
				idleTicks++;
			else
				idleTicks = 0;

			var idleReturn = info.IdleReturnTicks > 0 && idleTicks >= info.IdleReturnTicks;
			if (!returning && !idleReturn)
				return;

			idleTicks = 0;

			var rearmable = self.TraitOrDefault<Rearmable>();
			var field = self.World.ActorsHavingTrait<GeneralsRunway>()
				.Where(f => f.Owner == self.Owner && !f.IsDead && f.IsInWorld
					&& (rearmable == null || rearmable.Info.RearmActors.Contains(f.Info.Name))
					&& f.Trait<GeneralsRunway>().HasPlaceFor(self))
				.OrderBy(f => (f.CenterPosition - self.CenterPosition).LengthSquared)
				.FirstOrDefault();

			if (field == null)
				return;

			self.CancelActivity();
			self.QueueActivity(new RunwayLand(self, field, returning));
			Log.Write("debug", "RunwayJet: " + self.Info.Name + " " + self.ActorID + (returning ? " sent home" : " idle " + info.IdleReturnTicks + " ticks, going home"));
		}

		void Trace(Actor self)
		{
			var chain = "";
			for (var a = self.CurrentActivity; a != null; a = a.ChildActivity)
				chain += (chain.Length == 0 ? "" : ">") + a.GetType().Name;

			var field = self.World.ActorsHavingTrait<GeneralsRunway>().Where(f => f.Owner == self.Owner && !f.IsDead && f.IsInWorld)
				.OrderBy(f => (f.CenterPosition - self.CenterPosition).LengthSquared).FirstOrDefault();
			var rel = field == null ? WVec.Zero : self.CenterPosition - field.CenterPosition;
			var place = -1;
			var doors = "";
			if (field != null)
			{
				var runway = field.Trait<GeneralsRunway>();
				for (var i = 0; i < runway.Info.Places.Length; i++)
				{
					if (runway.Holds(self, i))
						place = i;

					doors += (i == 0 ? "" : ",") + runway.DoorOpenness(i) + (runway.PlaceInUse(i) ? "u" : "");
				}
			}

			var alt = self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length;
			Log.Write("debug", "RunwayTrace: tick " + self.World.WorldTick + " " + self.Info.Name + " " + self.ActorID + " rel " + rel.X + "," + rel.Y + " alt " + alt + " place " + place + " doors " + doors + " facing " + self.Trait<IFacing>().Facing.Angle + " " + chain + (inHangarToken != Actor.InvalidConditionToken ? " jetinhangar" : ""));
		}

		// The engine's take-off (Fly, FlyAttack and others queue a TakeOff child for a jet standing on the ground) cannot be cancelled once it runs (TakeOff.Tick ignores
		// IsCanceling), so a parked jet that is given an order is put on the runway BEFORE the order's activity runs: the runway take-off is made current, and it does not let
		// an order cancel it (RunwayTakeOff is not interruptible), so the order the engine queues for it runs behind it, in the air. A parked jet therefore never takes
		// off from its parking place.
		static readonly string[] FlyOrders = { "Attack", "ForceAttack", "Move", "AttackMove", "AssaultMove", "ReturnToBase" };

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (!FlyOrders.Contains(order.OrderString) || self.IsDead || !self.IsInWorld)
				return;

			if (self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length >= 256)
				return;

			for (var a = self.CurrentActivity; a != null; a = a.ChildActivity)
				if (a is RunwayTakeOff || (a is RunwayLand land && !land.IsParked))
					return;

			foreach (var f in self.World.ActorsHavingTrait<GeneralsRunway>().Where(f => f.Owner == self.Owner && !f.IsDead && f.IsInWorld))
			{
				var runway = f.Trait<GeneralsRunway>();
				var rel = self.CenterPosition - f.CenterPosition;
				var place = runway.PlaceAt(new WVec(rel.X, rel.Y, 0), 1024);
				if (place < 0 || !(runway.Holds(self, place) || runway.ReserveAt(self, place)))
					continue;

				Log.Write("debug", "RunwayJet: " + self.Info.Name + " " + self.ActorID + " given " + order.OrderString + " on place " + place + ": the runway take-off first");

				// The engine resolves the order too (before or after this): its activity must end up behind the take-off. Drop what it queued, run the take-off, resolve it again.
				self.CancelActivity();
				self.QueueActivity(new RunwayTakeOff(self, f, place));
				if (order.OrderString != "ReturnToBase")
					self.Trait<Aircraft>().ResolveOrder(self, order);

				return;
			}
		}
	}
}
