#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public sealed class HarvRegionOrdersInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new HarvRegionOrders(init.Self);
	}

	// This player trait runs on all peers. Bot modules may only change it by issuing orders.
	public sealed partial class HarvRegionOrders : IHarvestRegionPolicy, IResolveOrder, IWorldLoaded, ITick, ISync
	{
		public const int MaxClosureTicks = 3000;
		public const int MaxTripTicks = 2250;
		public const int MaxTrips = 2;
		public const string SetClosure = "BotHarvRegionClosure";
		public const string GrantTrip = "BotHarvRegionTrip";

		readonly Actor playerActor;
		readonly HarvRegionOrderState state = new();
		ResourceMapBotModule regions;

		[VerifySync]
		int stateHash;

		[VerifySync]
		int revision;
		public int Revision => revision;

		public HarvRegionOrders(Actor playerActor) { this.playerActor = playerActor; }

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer wr)
		{
			if (!playerActor.Owner.IsBot)
				return;

			// Both resource maps have the same stride. Trait enablement is host-only.
			regions = playerActor.TraitsImplementing<ResourceMapBotModule>().FirstOrDefault();
			regions?.PrepareHarvestRegionIndex();
		}

		public bool HasClosures => state.HasClosures;
		public int RegionAt(CPos cell) => regions?.HarvestRegionAt(cell) ?? -1;
		public int ClosureEnds(int region) => state.ClosureEnds(region);
		public int StampEnds(int region) => state.StampEnds(region);
		public int FallingEnds(int region) => state.FallingEnds(region);
		public bool TryTrip(uint truck, out HarvRegionOrderState.Trip trip) => state.TryTrip(truck, out trip);
		public int Trips => state.Trips;

		static bool AppliesTo(Actor truck) => !truck.Info.HasTraitInfo<BaseSpawnerSlaveInfo>();
		bool IHarvestRegionPolicy.ActiveFor(Actor harvester) => state.HasClosures && AppliesTo(harvester);
		bool IHarvestRegionPolicy.Allows(Actor harvester, CPos cell) =>
			state.Allows(harvester.ActorID, RegionAt(cell), harvester.World.WorldTick);

		internal static Order ClosureOrder(Actor player, int region, int end) =>
			new(SetClosure, player, false) { TargetString = region.ToString(CultureInfo.InvariantCulture), ExtraData = (uint)end };

		internal static Order TripOrder(Actor player, Actor truck, int region, int end) =>
			new(GrantTrip, player, Target.FromActor(truck), false) { TargetString = region.ToString(CultureInfo.InvariantCulture), ExtraData = (uint)end };

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString == Withdraw)
			{
				ResolveWithdrawal(self, order);
				return;
			}

			if (order.OrderString is not (SetClosure or GrantTrip or SetFalling) || regions == null || !self.Owner.IsBot
				|| self != self.Owner.PlayerActor || self.Owner.WinState != WinState.Undefined
				|| !int.TryParse(order.TargetString, NumberStyles.None, CultureInfo.InvariantCulture, out var region)
				|| region >= regions.HarvestRegionCount)
				return;

			// UnitOrders has already validated that the issuer controls this subject.
			var now = self.World.WorldTick;
			if (order.ExtraData != 0 && order.ExtraData <= now)
				return;

			bool changed;
			var opened = false;
			if (order.OrderString == SetFalling)
			{
				var end = ClampEnd(order.ExtraData, now, MaxClosureTicks);
				changed = state.SetClosure(region, end, falling: true);
				opened = changed && end == 0;
			}
			else if (order.OrderString == SetClosure)
			{
				var end = ClampEnd(order.ExtraData, now, MaxClosureTicks);
				changed = state.SetClosure(region, end);
				opened = changed && end == 0;
			}
			else
			{
				if (order.Target.Type != TargetType.Actor || !ValidTruck(self, order.Target.Actor))
					return;

				var id = order.Target.Actor.ActorID;
				var end = ClampEnd(order.ExtraData, now, MaxTripTicks);
				changed = end == 0 ? state.EndTrip(id, region)
					: state.ClosureEnds(region) > now && state.TryGrant(id, region, end);
			}

			if (changed)
				StateChanged(opened);
		}

		static int ClampEnd(uint requested, int now, int span) =>
			requested <= now ? 0 : (int)Math.Min(requested, Math.Min(int.MaxValue, (long)now + span));

		static bool ValidTruck(Actor self, Actor truck) =>
			truck != null && truck.Owner == self.Owner && truck.IsInWorld && !truck.IsDead && AppliesTo(truck)
				&& truck.TraitOrDefault<Harvester>() is { IsTraitDisabled: false, IsFull: false };

		void ITick.Tick(Actor self)
		{
			if (state.Expire(self.World.WorldTick, out var opened, self))
				StateChanged(opened);
		}

		void StateChanged(bool opened)
		{
			if (opened)
				revision = unchecked(revision + 1);

			stateHash = state.StableHash();
		}

		public sealed class HarvRegionOrderState
		{
			public readonly record struct Trip(int Region, int End);
			readonly Dictionary<int, int> closed = new();
			readonly Dictionary<int, int> falling = new();
			readonly Dictionary<uint, Trip> trips = new();
			readonly List<int> expired = new();
			int nextClosureEnd = int.MaxValue;
			public bool HasClosures => closed.Count > 0 || falling.Count > 0;
			public int Trips => trips.Count;

			public int StampEnds(int region) => closed.GetValueOrDefault(region);
			public int FallingEnds(int region) => falling.GetValueOrDefault(region);
			public int ClosureEnds(int region) => Math.Max(StampEnds(region), FallingEnds(region));
			public bool AllowsDock(int region, int now) => FallingEnds(region) <= now;
			public bool TryTrip(uint truck, out Trip trip) => trips.TryGetValue(truck, out trip);

			public bool Allows(uint truck, int region, int now)
			{
				if (!AllowsDock(region, now))
					return false;

				if (trips.TryGetValue(truck, out var permit) && permit.End > now && ClosureEnds(permit.Region) > now)
					return region == permit.Region || ClosureEnds(region) <= now;

				return ClosureEnds(region) <= now;
			}

			public bool SetClosure(int region, int end, bool falling = false)
			{
				var table = falling ? this.falling : closed;
				if (end == 0)
					return table.Remove(region);

				if (table.GetValueOrDefault(region) == end)
					return false;

				table[region] = end;
				nextClosureEnd = Math.Min(nextClosureEnd, end);
				return true;
			}

			public bool TryGrant(uint truck, int region, int end) =>
				trips.Count < MaxTrips && trips.TryAdd(truck, new Trip(region, end));

			public bool EndTrip(uint truck, int region) =>
				trips.TryGetValue(truck, out var trip) && trip.Region == region && trips.Remove(truck);

			bool ExpireClosures(Dictionary<int, int> table, int now)
			{
				foreach (var (region, end) in table)
					if (end <= now)
						expired.Add(region);
					else
						nextClosureEnd = Math.Min(nextClosureEnd, end);

				foreach (var region in expired)
					table.Remove(region);
				var changed = expired.Count > 0;
				expired.Clear();
				return changed;
			}

			public bool Expire(int now, out bool opened, Actor owner = null)
			{
				opened = false;
				if (now >= nextClosureEnd)
				{
					nextClosureEnd = int.MaxValue;
					opened = ExpireClosures(closed, now) | ExpireClosures(falling, now);
				}
				var removeCount = 0;
				uint firstTripToRemove = 0;
				uint secondTripToRemove = 0;
				foreach (var (id, permit) in trips)
				{
					if (permit.End > now && ClosureEnds(permit.Region) > now
						&& (owner == null || ValidTruck(owner, owner.World.GetActorById(id))))
						continue;

					if (removeCount++ == 0)
						firstTripToRemove = id;
					else
						secondTripToRemove = id;
				}

				if (removeCount > 0)
					trips.Remove(firstTripToRemove);
				if (removeCount > 1)
					trips.Remove(secondTripToRemove);

				return opened || removeCount > 0;
			}

			public int StableHash()
			{
				static int Mix(int a, int b, int c)
				{
					unchecked
					{
						var n = (uint)(a * 73856093 ^ b * 19349663 ^ c * 83492791);
						n = (n ^ (n >> 16)) * 0x7feb352d;
						n = (n ^ (n >> 15)) * 0x846ca68b;
						return (int)(n ^ (n >> 16));
					}
				}

				var hash = Mix(closed.Count, trips.Count, 0);
				foreach (var (region, end) in closed)
					hash ^= Mix(region, end, 1);
				foreach (var (truck, trip) in trips)
					hash ^= Mix(unchecked((int)truck), trip.Region, trip.End);

				foreach (var (region, end) in falling)
					hash ^= Mix(region, end, 2);

				return hash;
			}
		}
	}
}
