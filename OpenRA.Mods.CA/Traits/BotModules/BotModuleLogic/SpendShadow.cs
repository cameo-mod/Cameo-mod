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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// An admission voter may annotate the actual start, but is not a second issuer.
	public interface ISpendShadowVoter
	{
		string SpendShadowOrigin { get; }
	}

	internal sealed class SpendShadow
	{
		const int PositionTicks = 25;
		const int WindowTicks = 250;

		readonly Actor self;
		readonly CashBook cashBook;
		readonly PlayerResources resources;
		readonly int seat;
		readonly Dictionary<object, int> buyers = new(ReferenceEqualityComparer.Instance);
		readonly Dictionary<ProductionQueue, int> orderedQueues = new(ReferenceEqualityComparer.Instance);
		readonly List<ProductionQueue> expiredQueues = [];
		readonly List<(ProductionQueue Queue, string Item)> expiredOrders = [];
		int nextOrderSweep;
		readonly HashSet<ProductionQueue> buildingQueues = new(ReferenceEqualityComparer.Instance);
		readonly Dictionary<ActorInfo, SpendLane> lanes = [];
		readonly Dictionary<(ProductionQueue Queue, string Item), Queue<(SpendLane Lane, int Tick)>> orderLanes = [];
		readonly Dictionary<ProductionItem, SpendLane> itemLanes = [];
		readonly long[] payments = new long[5];
		readonly int[] stalls = new int[5];
		readonly int[] unknownHigherStarts = new int[5];
		readonly bool[] incomplete = new bool[5];

		int serial;
		int low;
		int high;
		int position = -1;
		int nextPosition;
		int nextWindow = -1;
		int lastIncomeTick = -1;
		int incomeTicks;
		long earnedWindow;
		StarvationState starvation;
		long bank;
		long unpaid = -1;

		internal SpendShadow(Actor self, CashBook cashBook)
		{
			this.self = self;
			this.cashBook = cashBook;
			resources = self.TraitOrDefault<PlayerResources>();
			seat = Array.IndexOf(self.World.Players, self.Owner);
		}

		CameoLogHub Hub => self.World.WorldActor.TraitOrDefault<CameoLogHub>();

		internal static SpendShadow For(Player player)
		{
			var hub = player.World.WorldActor.TraitOrDefault<CameoLogHub>();
			return hub?.Decisions.Enabled == true ? player.PlayerActor.TraitOrDefault<CashBook>()?.ShadowOwner : null;
		}

		internal void NoteHarvesterPrice(ProductionQueue queue, int price)
		{
			if (price <= 0 || queue.Faction != self.Owner.Faction.InternalName || low != 0 && low <= price)
				return;

			low = price;
		}

		internal void NoteIncome(int tick, long income)
		{
			var elapsed = lastIncomeTick < 0 ? WindowTicks : tick - lastIncomeTick;
			lastIncomeTick = tick;
			earnedWindow = income;
			incomeTicks = elapsed;
			if (low > 0 && resources != null)
				starvation = EconStarvation.Step(starvation, StarvationPolicy.FromCheapestHarvester(low), IncomeReading.Rate, elapsed, tick,
					CashLedger.Bank(resources), income, elapsed, false);
		}

		void Refresh(int tick)
		{
			if (resources == null || tick < nextPosition)
				return;

			nextPosition = tick + PositionTicks;
			bank = CashLedger.Bank(resources);
			unpaid = cashBook.ReadSpendShadowUnpaid(tick, PositionTicks);
			if (high <= 0)
				high = self.TraitsImplementing<BotLimits>().FirstEnabledTraitOrDefault()?.Info.BankSaturationCash ?? 0;

			position = low > 0 && high > 0
				? SpendOwnerCA.Position(bank, earnedWindow, incomeTicks, low, high, EconStarvation.Pressure(starvation, StarvationPolicy.FromCheapestHarvester(low)))
				: -1;
		}

		internal void Started(object instance, string buyer, string origin, ProductionQueue queue, ActorInfo actor, int cost,
			SpendLanes supported, SpendLane? lane = null, IBotRequestPauseBuildingProduction[] voters = null)
		{
			var tick = self.World.WorldTick;
			orderedQueues[queue] = tick;
			Refresh(tick);
			var defaultLane = LaneOf(actor);
			var startedLane = lane ?? defaultLane;
			if (startedLane != defaultLane || orderLanes.ContainsKey((queue, actor.Name)))
			{
				var key = (queue, actor.Name);
				if (!orderLanes.TryGetValue(key, out var waiting))
					orderLanes.Add(key, waiting = new Queue<(SpendLane, int)>());
				while (waiting.TryPeek(out var old) && tick - old.Tick > WindowTicks)
					waiting.Dequeue();
				waiting.Enqueue((startedLane, tick));
			}
			if (startedLane == SpendLane.Income && actor.HasTraitInfo<HarvesterInfo>())
				NoteHarvesterPrice(queue, cost);

			var number = ++serial;
			WriteStart(tick, number, instance, buyer, origin, queue, actor.Name, cost, supported, startedLane, true);
			if (voters != null)
				foreach (var voter in voters)
					if (voter is ISpendShadowVoter reporter && reporter.SpendShadowOrigin is { } named)
						WriteStart(tick, number, voter, "army_first", named, queue, actor.Name, cost, supported, startedLane, false);
		}

		void WriteStart(int tick, int number, object instance, string buyer, string origin, ProductionQueue queue, string item,
			int cost, SpendLanes supported, SpendLane lane, bool issuer)
		{
			if (!buyers.TryGetValue(instance, out var identity))
			{
				identity = buyers.Count;
				buyers.Add(instance, identity);
			}

			var first = position < 0 ? (SpendLane?)null : SpendOwnerCA.First(position, supported);
			if (issuer && first != lane)
				unknownHigherStarts[(int)lane]++;
			Hub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "spend_owner")
				.Str("decision", "spend_shadow").Int("seat", seat).Str("buyer", buyer).Int("buyer_instance", identity)
				.Str("origin", origin).Bool("issuer", issuer).Str("queue", queue.Info.Type).Long("queue_actor", queue.Actor.ActorID)
				.Int("queue_slot", QueueSlot(queue))
				.Int("serial", number).Str("item", item).Int("cost", cost).Str("lane", SpendOwnerCA.Name(lane))
				.Int("e", position).Long("bank", bank).Long("unpaid", unpaid)
				.Long("income_milli_per_tick", incomeTicks > 0 ? 1000L * earnedWindow / incomeTicks : -1)
				.Str("owner_first", first.HasValue ? SpendOwnerCA.Name(first.Value) : "unknown")
				.Str("higher_seen", first == lane ? "no" : "unknown"));
		}

		static int QueueSlot(ProductionQueue queue)
		{
			var index = 0;
			foreach (var candidate in queue.Actor.TraitsImplementing<ProductionQueue>())
			{
				if (ReferenceEquals(candidate, queue))
					return index;
				index++;
			}

			return -1;
		}

		internal void IncludeOrderedQueues(List<ProductionQueue> queues, Dictionary<ProductionQueue, Production[]> producerTraits, int tick)
		{
			buildingQueues.Clear();
			buildingQueues.UnionWith(queues);
			expiredQueues.Clear();
			foreach (var (queue, issued) in orderedQueues)
			{
				var actor = queue.Actor;
				if (actor.IsDead || !actor.IsInWorld || actor.Owner != self.Owner || (tick - issued > 250 && queue.CurrentItem() == null))
				{
					expiredQueues.Add(queue);
					continue;
				}

				if (!buildingQueues.Contains(queue))
					queues.Add(queue);
			}

			foreach (var expired in expiredQueues)
			{
				orderedQueues.Remove(expired);
				if (!buildingQueues.Contains(expired))
					producerTraits.Remove(expired);
			}

			if (tick < nextOrderSweep)
				return;

			nextOrderSweep = tick + WindowTicks;
			expiredOrders.Clear();
			foreach (var (key, waiting) in orderLanes)
			{
				while (waiting.TryPeek(out var entry) && tick - entry.Tick > WindowTicks)
					waiting.Dequeue();
				if (waiting.Count == 0)
					expiredOrders.Add(key);
			}

			foreach (var expired in expiredOrders)
				orderLanes.Remove(expired);
		}

		internal int LegacyQueueId(ProductionQueue queue, int id) => buildingQueues.Contains(queue) ? id : -1;

		internal void SampleStall(ProductionItem item)
		{
			stalls[(int)ItemLane(item)]++;
		}

		internal void SamplePayment(ProductionItem item, long delta, bool unknown, bool first)
		{
			if (first)
			{
				var key = (item.Queue, item.Item);
				if (orderLanes.TryGetValue(key, out var waiting))
				{
					while (waiting.TryPeek(out var old) && self.World.WorldTick - old.Tick > WindowTicks)
						waiting.Dequeue();
					if (waiting.TryDequeue(out var order))
						itemLanes.Add(item, order.Lane);
					if (waiting.Count == 0)
						orderLanes.Remove(key);
				}
			}

			if (delta == 0 && !unknown)
				return;

			var lane = (int)ItemLane(item);
			payments[lane] += delta;
			incomplete[lane] |= unknown;
		}

		SpendLane ItemLane(ProductionItem item) => itemLanes.TryGetValue(item, out var lane) ? lane : LaneOf(item.ActorInfo);

		internal void ItemDeparted(object value, bool unfinished)
		{
			if (value is not ProductionItem item)
				return;

			if (unfinished)
				incomplete[(int)ItemLane(item)] = true;

			itemLanes.Remove(item);
		}

		internal void Close(int tick)
		{
			if (nextWindow < 0)
				nextWindow = tick + WindowTicks;
			if (tick < nextWindow)
				return;

			nextWindow = tick + WindowTicks;
			Refresh(tick);
			for (var i = 0; i < payments.Length; i++)
			{
				Hub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "spend_owner")
					.Str("decision", "spend_lane").Int("seat", seat).Str("lane", SpendOwnerCA.Name((SpendLane)i))
					.Long("paid", payments[i]).Int("unpaid_ticks", stalls[i]).Bool("incomplete", incomplete[i])
					.Int("unknown_higher_starts", unknownHigherStarts[i])
					.Int("e", position).Long("starvation_ticks", starvation.LowTicks).Int("window", WindowTicks));
				payments[i] = 0;
				stalls[i] = 0;
				unknownHigherStarts[i] = 0;
				incomplete[i] = false;
			}
		}

		SpendLane LaneOf(ActorInfo actor)
		{
			if (!lanes.TryGetValue(actor, out var lane))
			{
				var building = actor.HasTraitInfo<BuildingInfo>();
				lane = actor.HasTraitInfo<HarvesterInfo>() || actor.HasTraitInfo<RefineryInfo>()
					|| actor.HasTraitInfo<CapturesInfo>() || actor.TraitInfos<PowerInfo>().Any(power => power.Amount > 0) ? SpendLane.Income
					: building && (actor.HasTraitInfo<AttackBaseInfo>() || actor.HasTraitInfo<RepairsUnitsInfo>()) ? SpendLane.Defence
					: actor.HasTraitInfo<AircraftInfo>() || actor.HasTraitInfo<TransformsInfo>() || (building && actor.HasTraitInfo<ProductionInfo>()) ? SpendLane.Grow
					: building || !actor.HasTraitInfo<IOccupySpaceInfo>() ? SpendLane.Tech
					: SpendLane.Army;
				lanes.Add(actor, lane);
			}

			return lane;
		}
	}
}
#endif
