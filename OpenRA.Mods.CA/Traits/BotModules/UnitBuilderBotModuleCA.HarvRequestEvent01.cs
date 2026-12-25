#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateHarvRequestEvent;
		bool harvSupplyDirty;
		int harvSupplyCheckedTick = -1;
		readonly List<(ProductionQueue Queue, int Slots)> harvSlotWatch = [];
		readonly List<(ProductionQueue Queue, ActorInfo Item, int Cost, int Slots)> harvSlotOffers = [];
		readonly Dictionary<ProductionQueue, int> harvSupplyPending = [];

		internal bool HarvRequestEventOn => switchesActive && Info.HarvRequestEvent01
			&& !ablateHarvRequestEvent.Off(player, AblationIds.HarvRequestEvent01);

		internal int HarvSupplyRevision { get; private set; }

		void StartHarvSupplyEvents()
		{
			if (!Info.HarvRequestEvent01)
				return;

			world.ActorAdded += HarvSupplyActorChanged;
			world.ActorRemoved += HarvSupplyActorChanged;
		}

		void StopHarvSupplyEvents()
		{
			if (!Info.HarvRequestEvent01)
				return;

			world.ActorAdded -= HarvSupplyActorChanged;
			world.ActorRemoved -= HarvSupplyActorChanged;
		}

		void HarvSupplyActorChanged(Actor actor)
		{
			if (actor.Owner == player && actor.Info.HasTraitInfo<BuildingInfo>())
				harvSupplyDirty = true;
		}

		bool CheckHarvSupply()
		{
			var now = world.WorldTick;
			if (harvSupplyCheckedTick == now)
				return false;

			harvSupplyCheckedTick = now;
			var changed = harvSupplyDirty;
			harvSupplyDirty = false;
			for (var i = 0; i < harvSlotWatch.Count; i++)
			{
				var (queue, oldSlots) = harvSlotWatch[i];
				var owned = queue.Actor.Owner == player && queue.Actor.IsInWorld && !queue.Actor.IsDead;
				if (harvSupplyPending.TryGetValue(queue, out var until) && (!owned || now >= until))
					harvSupplyPending.Remove(queue);
				var slots = owned && queue.Enabled ? HarvSupplySlots(queue) : 0;
				if (slots == oldSlots)
					continue;

				harvSlotWatch[i] = (queue, slots);
				changed = true;
			}

			if (changed)
				HarvSupplyRevision++;

			return changed;
		}

		bool HarvSupplyTopUp(ProductionQueue queue) =>
			HarvTopUpOn && DepthOn && queue is not IHasParallelQueueSlots && PaygoPendingOf(queue) == 0
			&& queue.AllQueued().Count() == 1;

		int HarvSupplySlots(ProductionQueue queue) =>
			Math.Max(PaygoFreeSlots(queue), HarvSupplyTopUp(queue) ? 1 : 0);

		void CollectHarvSupply(ProductionQueue queue, ISet<string> types, bool early)
		{
			ActorInfo item = null;
			var cost = int.MaxValue;
			foreach (var candidate in queue.BuildableItems())
			{
				if (!types.Contains(candidate.Name))
					continue;

				var price = Cost(queue, candidate);
				if (item == null || price < cost || price == cost && string.CompareOrdinal(candidate.Name, item.Name) < 0)
				{
					item = candidate;
					cost = price;
				}
			}

			if (item == null)
				return;
#if CAMEO_DEV_LOGGING
			SpendShadow.For(player)?.NoteHarvesterPrice(queue, cost);
#endif

			var slots = early ? (HarvSupplyTopUp(queue) ? 1 : 0) : HarvSupplySlots(queue);
			if (!early)
				harvSlotWatch.Add((queue, HarvSupplySlots(queue)));

			if (slots > 0 && (!harvSupplyPending.TryGetValue(queue, out var until) || world.WorldTick >= until))
				harvSlotOffers.Add((queue, item, cost, slots));
		}

		void StartHarvSupply(IBot bot, bool early, long queuedRest)
		{
			if (harvSlotOffers.Count == 0)
			{
				if (!early && !StartHarvFirstFree(bot))
					HarvValueRow("no_free_queue", null);
				return;
			}

			harvSlotOffers.Sort(static (a, b) =>
			{
				var cost = a.Cost.CompareTo(b.Cost);
				if (cost != 0)
					return cost;

				var actor = a.Queue.Actor.ActorID.CompareTo(b.Queue.Actor.ActorID);
				return actor != 0 ? actor : string.CompareOrdinal(a.Queue.Info.Type, b.Queue.Info.Type);
			});
			var bank = CashLedger.Bank(playerResources);
			foreach (var offer in harvSlotOffers)
			{
				for (var slot = 0; slot < offer.Slots; slot++)
				{
					var due = HarvesterPlan.TargetDue(harvestersLive, harvestersQueued, harvesterTarget, bank,
						HarvPaygoOn ? 0 : Info.HarvesterTargetMinCash, recoverLastHarvester: true);
					if (harvesterValue.Held || !HarvesterValueDemandCA.FirstStart(harvesterByValue, due,
						harvesterValue.Live, harvesterQueuedValue, harvesterValue.Norm) || HarvesterOverCap(offer.Item.Name))
						return;

					if (Info.HarvesterFirstOnlyWhileMoneyShort && HarvesterPlan.FirstWaits(
						harvestersLive, harvestersQueued, harvesterPlainQuota, bank, queuedRest, offer.Cost))
						continue;

					bot.QueueOrder(Order.StartProduction(offer.Queue.Actor, offer.Item.Name, 1));
#if CAMEO_DEV_LOGGING
					SpendShadow.For(player)?.Started(this, "unit_builder", "harvester_target", offer.Queue, offer.Item, offer.Cost, SpendLanes.Units, SpendLane.Income);
#endif
					NotifyStarted(offer.Item.Name, offer.Queue.Info.Type);
					PaygoNoteStart(offer.Queue);
					queuedRest += offer.Cost;
					harvSupplyPending[offer.Queue] = world.WorldTick + Math.Max(40, Info.HarvesterOrderLatencyTicks);
					HarvValueRow("started", offer.Item.Name);
					if (early || PaygoFreeSlots(offer.Queue) < 0 && offer.Queue is not IHasParallelQueueSlots)
						HarvEarlyRow(offer.Queue, offer.Item.Name, "target");
				}
			}
		}
	}

	public static partial class AblationIds
	{
		public const string HarvRequestEvent01 = "harv_request_event_01";
	}
}
