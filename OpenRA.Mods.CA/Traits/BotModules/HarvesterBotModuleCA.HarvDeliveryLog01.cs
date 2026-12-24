#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class HarvesterBotModuleCA : IHarvesterDeliveryObserver, ITick
	{
		const int DeliveryWindowTicks = 1500;
		const int DeliveryDockLimit = 12;
		static readonly int2 UnknownDeliveryRegion = new(-1, -1);

		readonly record struct DeliveryCargo(int2 Region, string Resource, int Count);
		readonly record struct DeliveryKey(string Truck, int2 Region);

		sealed class DeliveryState
		{
			public readonly List<DeliveryCargo> Cargo = [];
			public CPos? LookupCell;
			public int2 LookupRegion = UnknownDeliveryRegion;
			public int2 RecentRegion = UnknownDeliveryRegion;
			public int LastReroute = -1;
		}

		sealed class DeliveryTotals
		{
			public long Credits, Bales, Outbound, Returning, DockQueue, Harvesting, Lost, Reroutes, OtherDockCredits;
			public readonly Dictionary<uint, (CPos Cell, long Credits)> Docks = [];

			public void Delivered(Actor dock, int amount, int credits)
			{
				Bales += amount;
				Credits += credits;
				if (Docks.TryGetValue(dock.ActorID, out var previous))
					Docks[dock.ActorID] = (dock.Location, previous.Credits + credits);
				else if (Docks.Count < DeliveryDockLimit)
					Docks.Add(dock.ActorID, (dock.Location, credits));
				else
					OtherDockCredits += credits;
			}
		}

		readonly ConditionalWeakTable<Actor, DeliveryState> deliveryStates = new();
		readonly Dictionary<DeliveryKey, DeliveryTotals> deliveryTotals = [];
		int nextDeliveryFlush = -1;
		int deliveryWindowFrom;

		bool IHarvesterDeliveryObserver.DeliveryLogging => HarvDeliveryActive;
		bool HarvDeliveryActive => !IsTraitDisabled && resourceMapModule != null && decisionHub?.Decisions.Enabled == true;

		DeliveryState TruckDelivery(Actor actor) => deliveryStates.GetValue(actor, static _ => new DeliveryState());

		int2 DeliveryRegion(DeliveryState state, CPos cell)
		{
			if (state.LookupCell != cell)
			{
				state.LookupCell = cell;
				state.LookupRegion = resourceMapModule.FindClosestIndiceFromCPos(cell)?.IndiceIndex ?? UnknownDeliveryRegion;
			}

			return state.LookupRegion;
		}

		DeliveryTotals DeliveryBucket(Actor actor, int2 region)
		{
			var key = new DeliveryKey(actor.Info.Name, region);
			if (!deliveryTotals.TryGetValue(key, out var totals))
			{
				totals = new DeliveryTotals();
				deliveryTotals.Add(key, totals);
			}

			return totals;
		}

		void IHarvesterDeliveryObserver.Collected(Actor actor, CPos cell, string resourceType)
		{
			var state = TruckDelivery(actor);
			var region = DeliveryRegion(state, cell);
			state.RecentRegion = region;
			var cargo = state.Cargo;
			if (cargo.Count > 0 && cargo[^1] is { } last && last.Region == region && last.Resource == resourceType)
				cargo[^1] = last with { Count = last.Count + 1 };
			else
				cargo.Add(new DeliveryCargo(region, resourceType, 1));
		}

		void IHarvesterDeliveryObserver.Phase(Actor actor, HarvesterDeliveryPhase phase, CPos? source)
		{
			var state = TruckDelivery(actor);
			var region = source is { } cell ? DeliveryRegion(state, cell) : state.RecentRegion;
			var totals = DeliveryBucket(actor, region);
			switch (phase)
			{
				case HarvesterDeliveryPhase.OutboundWalk: totals.Outbound++; break;
				case HarvesterDeliveryPhase.ReturnWalk: totals.Returning++; break;
				case HarvesterDeliveryPhase.DockQueue: totals.DockQueue++; break;
				case HarvesterDeliveryPhase.Harvest: totals.Harvesting++; break;
			}
		}

		void IHarvesterDeliveryObserver.Unloaded(Actor actor, Actor dock, string resourceType, int amount, int credits)
		{
			var cargo = TruckDelivery(actor).Cargo;
			for (var i = 0; i < cargo.Count && amount > 0;)
			{
				var lot = cargo[i];
				if (lot.Resource != resourceType)
				{
					i++;
					continue;
				}

				var bales = Math.Min(lot.Count, amount);
				var share = (int)((long)credits * bales / amount);
				DeliveryBucket(actor, lot.Region).Delivered(dock, bales, share);
				amount -= bales;
				credits -= share;
				if (bales == lot.Count)
					cargo.RemoveAt(i);
				else
					cargo[i++] = lot with { Count = lot.Count - bales };
			}

			if (amount > 0)
				DeliveryBucket(actor, UnknownDeliveryRegion).Delivered(dock, amount, credits);
		}

		void IHarvesterDeliveryObserver.Lost(Actor actor, int cargo)
		{
			if (deliveryStates.TryGetValue(actor, out var state))
			{
				foreach (var lot in state.Cargo)
				{
					var bales = Math.Min(cargo, lot.Count);
					if (bales <= 0)
						break;

					DeliveryBucket(actor, lot.Region).Lost += bales;
					cargo -= bales;
				}

				deliveryStates.Remove(actor);
			}

			if (cargo > 0)
				DeliveryBucket(actor, UnknownDeliveryRegion).Lost += cargo;
		}

		void IHarvesterDeliveryObserver.Forget(Actor actor) => deliveryStates.Remove(actor);

		void NoteDeliveryReroute(Actor actor)
		{
			if (!HarvDeliveryActive)
				return;

			var state = TruckDelivery(actor);
			if (state.LastReroute == world.WorldTick)
				return;

			state.LastReroute = world.WorldTick;
			DeliveryBucket(actor, state.RecentRegion).Reroutes++;
		}

		void ITick.Tick(Actor self)
		{
			if (!HarvDeliveryActive)
				return;

			var now = world.WorldTick;
			if (nextDeliveryFlush < 0)
			{
				// Stagger seat flushes. Timing windows thereafter are exactly 1500 world ticks.
				nextDeliveryFlush = DeliveryWindowTicks + Math.Max(0, Seat) * 7;
				deliveryWindowFrom = now;
			}

			if (now < nextDeliveryFlush)
				return;

			foreach (var entry in deliveryTotals.OrderBy(kv => kv.Key.Truck, StringComparer.Ordinal)
				.ThenBy(kv => kv.Key.Region.X).ThenBy(kv => kv.Key.Region.Y))
			{
				var (key, totals) = entry;
				var docks = string.Join(";", totals.Docks.OrderBy(kv => kv.Key)
					.Select(kv => $"{kv.Key}:{kv.Value.Cell.X},{kv.Value.Cell.Y}:{kv.Value.Credits}"));
				var row = BotDecisionLine.Begin("decision", now, ModuleId)
					.Int("seat", Seat).Str("decision", "harv_delivery_window").Str("truck", key.Truck)
					.Int("region_x", key.Region.X).Int("region_y", key.Region.Y).Int("from_tick", deliveryWindowFrom)
					.Long("credits_unloaded", totals.Credits).Long("bales_unloaded", totals.Bales).Str("docks", docks)
					.Long("other_dock_credits", totals.OtherDockCredits)
					.Long("out_walk_ticks", totals.Outbound).Long("return_walk_ticks", totals.Returning)
					.Long("dock_queue_ticks", totals.DockQueue).Long("harvest_ticks", totals.Harvesting)
					.Long("cargo_lost", totals.Lost).Long("under_fire_reroutes", totals.Reroutes);
				decisionHub.Decisions.Commit(row);
			}

			deliveryTotals.Clear();
			deliveryWindowFrom = now;
			nextDeliveryFlush = now + DeliveryWindowTicks;
		}
	}
}
#endif
