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
	// HARV-VALUE-FIRST-FREE-01 (row harv_value_first_free_01): the harvester value is under the learned norm and no queue has a free slot. The harvester is
	// put right behind the item a queue is building, so that queue takes it next, before the units already waiting. Nothing is cancelled or paused.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateHarvValueFirstFree;
		readonly List<(ProductionQueue Queue, ActorInfo Item, int Cost, int Left)> harvFirstOffers = [];

		bool HarvValueFirstFreeOn => switchesActive && Info.HarvValueFirstFree && harvesterByValue
			&& !ablateHarvValueFirstFree.Off(player, AblationIds.HarvValueFirstFree01);

		// True when at least one harvester was ordered. The callers have already asked for the danger hold, the norm and the yard cash hold this visit.
		bool StartHarvFirstFree(IBot bot)
		{
			if (!HarvValueFirstFreeOn || harvesterValue.Held)
				return false;

			var types = harvesterModule.Info.HarvesterTypes;
			harvFirstOffers.Clear();
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				var queue = pair.Trait;
				if (pair.Actor.Owner != player || !queue.Enabled || PaygoPendingOf(queue) > 0
					|| (harvSupplyPending.TryGetValue(queue, out var until) && world.WorldTick < until))
					continue;

				// A parallel queue has no "next item": inserting there would share or pause work.
				var serial = queue is not IHasParallelQueueSlots && queue is not ParallelProductionQueue && queue is not BulkProductionQueue;
				var head = queue.CurrentItem();
				if (!HarvValueFirstFreeCA.Takes(serial, head != null && !head.Paused, queue.AllQueued().Any(i => types.Contains(i.Item)),
					queue.AllQueued().Count(), queue.Info.QueueLimit))
					continue;

				var item = queue.BuildableItems().Where(b => types.Contains(b.Name))
					.OrderBy(b => Cost(queue, b)).ThenBy(b => b.Name, StringComparer.Ordinal).FirstOrDefault();
				if (item != null)
					harvFirstOffers.Add((queue, item, Cost(queue, item), head.RemainingTimeActual));
			}

			harvFirstOffers.Sort(static (a, b) => HarvValueFirstFreeCA.Compare(a.Left, a.Cost, a.Queue.Actor.ActorID, a.Queue.Info.Type,
				b.Left, b.Cost, b.Queue.Actor.ActorID, b.Queue.Info.Type));

			var started = false;
			foreach (var offer in harvFirstOffers)
			{
				// At most one harvester per queue, and only while the value counting the ones already in production is under the learned norm.
				if (!HarvesterValueDemandCA.Due(harvesterValue.Live, harvesterQueuedValue, harvesterValue.Norm) || HarvesterOverCap(offer.Item.Name))
					break;

				// queued: false = the engine puts the item at position 1, right behind the running one.
				bot.QueueOrder(Order.StartProduction(offer.Queue.Actor, offer.Item.Name, 1, false));
#if CAMEO_DEV_LOGGING
				SpendShadow.For(player)?.Started(this, "unit_builder", "harvester_target", offer.Queue, offer.Item, offer.Cost, SpendLanes.Units, SpendLane.Income);
#endif
				NotifyStarted(offer.Item.Name, offer.Queue.Info.Type); // counts it in harvesterQueuedValue (HarvesterStarted)
				PaygoNoteStart(offer.Queue);
				harvSupplyPending[offer.Queue] = world.WorldTick + Math.Max(40, Info.HarvesterOrderLatencyTicks);
				HarvValueRow("started_first_free", offer.Item.Name);
				started = true;
			}

			return started;
		}
	}

	public static partial class AblationIds
	{
		public const string HarvValueFirstFree01 = "harv_value_first_free_01";
	}
}
