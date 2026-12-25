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

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA
	{
		// Order delivery is unproven until an engine receipt exists. A census is
		// a snapshot of actual queue contents. The same-tick reservations are
		// discarded on the next census and are never reconciled by item name.
		readonly Dictionary<ProductionQueue, (ActorInfo Item, int Cost)> hardFloorPlants = new();
		readonly List<(ProductionQueue Queue, ActorInfo Item, int Cost)> hardFloorMixedPlants = new();
		readonly HashSet<ProductionQueue> hardFloorOrders = new();
		readonly List<ProductionQueue> hardFloorFreeQueues = new();
		readonly Dictionary<string, int> hardFloorOwnedBuildings = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> hardFloorQueuedBuildings = new(StringComparer.Ordinal);
		int hardFloorCensusTick = -1;
		bool hardFloorPlantIssued;
		bool hardFloorProjectionKnown;
		long hardFloorSupply;
		long hardFloorDemand;
		long hardFloorReservedDrain;
		bool hardFloorRefineryQueued;
		bool hardFloorRefinerySeen;
		int hardFloorRefineryToken = -1;
		const int HardFloorRefineryTokenTicks = 72;

		internal bool HardFloorActive => PowerTargetArmed && PlayerPower != null;

		public bool HardFloorNeedsPower
		{
			get
			{
				if (!HardFloorActive)
					return false;

				RefreshHardFloorCensus();
				return hardFloorProjectionKnown && !HardFloorFits(default);
			}
		}

		internal bool HardFloorWantsPlant
		{
			get
			{
				if (!HardFloorActive)
					return false;

				RefreshHardFloorCensus();
				return hardFloorProjectionKnown && hardFloorReservedDrain <= long.MaxValue - hardFloorDemand
					&& OpeningPowerMargin01AtOrBelow(hardFloorSupply, hardFloorDemand + hardFloorReservedDrain);
			}
		}

		void RefreshHardFloorCensus()
		{
#if CAMEO_DEV_LOGGING
			var start = System.Diagnostics.Stopwatch.GetTimestamp();
			RefreshHardFloorCensusBody();
			PowerCensusTimingEnd(start);
#else
			RefreshHardFloorCensusBody();
#endif
		}

		void RefreshHardFloorCensusBody()
		{
			var now = world.WorldTick;
			if (hardFloorCensusTick == now)
				return;

			hardFloorCensusTick = now;
			hardFloorPlants.Clear();
			hardFloorMixedPlants.Clear();
			hardFloorProjectionKnown = true;
			hardFloorOrders.Clear();
			hardFloorFreeQueues.Clear();
			hardFloorOwnedBuildings.Clear();
			hardFloorQueuedBuildings.Clear();
			hardFloorPlantIssued = false;
			hardFloorReservedDrain = 0;
			hardFloorSupply = Math.Max(0, PlayerPower.PowerProvided);
			hardFloorDemand = Math.Max(0, PlayerPower.PowerDrained);
			hardFloorRefineryQueued = false;
			var bank = CashLedger.Bank(playerResources);

			foreach (var building in world.ActorsHavingTrait<Building>())
				if (building.Owner == player && !building.IsDead && building.IsInWorld)
					hardFloorOwnedBuildings[building.Info.Name] = hardFloorOwnedBuildings.GetValueOrDefault(building.Info.Name) + 1;

			foreach (var pair in AIUtils.SharedQueues(world))
			{
				var queue = pair.Trait;
				if (pair.Actor.Owner != player || pair.Actor.IsDead || !pair.Actor.IsInWorld)
					continue;

				var head = queue.CurrentItem();
				var progressing = queue.Enabled && head != null && !head.Paused
					&& (head.Done
						? !readyPowerPlantSinceTicks.TryGetValue(head, out var since) || now - (long)since <= PowerRescueReadyGraceTicks
						: PowerArbiter.QueueHeadCanStart(queue, head, playerResources));
				foreach (var queued in queue.AllQueued())
				{
					var power = PowerArbiter.PowerChange(queued.ActorInfo);
					hardFloorProjectionKnown &= TryAccumulate(ref hardFloorDemand, power.Demand);
					// An actual unpaused pay-as-you-go power head can wait for income.
					// Do not credit a plant hidden behind a stalled head or an expired
					// unplaceable READY item.
					var paygoPowerHead = PowerBeforeDrain01AOn && head != null && PowerBeforeDrain01A.CreditProgressivePowerHead(
						true, ReferenceEquals(queued, head), queue.Enabled, head.Paused, head.Done,
						!queue.Info.PayUpFront && (!head.ActorInfo.HasTraitInfo<InstantlyPlacedInfo>()
							|| queue.Actor.Info.HasTraitInfo<BuilderUnitInfo>()), power.Supply, power.Demand);
					if (progressing || paygoPowerHead)
						hardFloorProjectionKnown &= TryAccumulate(ref hardFloorSupply, power.Supply);

					hardFloorRefineryQueued |= Info.RefineryTypes.Contains(queued.Item);
					hardFloorQueuedBuildings[queued.Item] = hardFloorQueuedBuildings.GetValueOrDefault(queued.Item) + 1;
				}

				if (queue.Enabled && head == null && (Info.BuildingQueues.Contains(queue.Info.Type) || Info.DefenseQueues.Contains(queue.Info.Type)))
					hardFloorFreeQueues.Add(queue);
			}

			foreach (var queue in hardFloorFreeQueues)
			{
				foreach (var item in queue.AllItems())
				{
					if (!HardFloorPowerTypes.Contains(item.Name))
						continue;

					var power = PowerArbiter.PowerChange(item);
					if (power.Supply <= power.Demand || !queue.CanBuild(item) || !HardFloorPlantRuleAllows(queue, item))
						continue;

					var cost = ProductionCost(queue, item);
					if (cost > bank || !queue.CanQueue(item, out _, out _))
						continue;

					if (power.Demand > 0)
						hardFloorMixedPlants.Add((queue, item, cost));
					else if (!hardFloorPlants.TryGetValue(queue, out var best) || EarlierPlant(item, cost, best.Item, best.Cost))
						hardFloorPlants[queue] = (item, cost);
				}
			}

			var refineryStanding = AIUtils.CountActorByCommonName(RefineryBuildings) > 0;
			hardFloorRefinerySeen |= refineryStanding;
			if (refineryStanding || hardFloorRefineryQueued)
				hardFloorRefineryToken = -1;
			else if (hardFloorRefineryToken >= 0 && now - (long)hardFloorRefineryToken >= HardFloorRefineryTokenTicks)
			{
				hardFloorRefineryToken = -1;
				HardFloorObserved("power_floor_refinery_token_expired", null);
			}
		}

		bool HardFloorPlantRuleAllows(ProductionQueue queue, ActorInfo item)
		{
			var manager = builders.FirstOrDefault(b => b != null && b.Category == queue.Info.Type);
			if (manager != null && !manager.HardFloorPlantRuleAllows(item))
				return false;

			if (!TryGetBuildingLimit(item.Name, out var limit))
				return true;

			var standing = hardFloorOwnedBuildings.GetValueOrDefault(item.Name);
			var committed = hardFloorQueuedBuildings.GetValueOrDefault(item.Name);
			return !BaseBuilderQueueEvalCA.LimitReached(standing + committed, limit);
		}

		static bool TryAccumulate(ref long value, long delta)
		{
			if (delta > long.MaxValue - value)
				return false;

			value += delta;
			return true;
		}

		static bool EarlierPlant(ActorInfo item, int cost, ActorInfo incumbent, int incumbentCost) =>
			incumbent == null || cost < incumbentCost || (cost == incumbentCost && string.CompareOrdinal(item.Name, incumbent.Name) < 0);

		internal ActorInfo HardFloorPlant(ProductionQueue queue) =>
			HardFloorWantsPlant ? SelectHardFloorPlant(queue, hardFloorSupply, hardFloorDemand + hardFloorReservedDrain) : null;

		// Only the strict gap above the current floor belongs to the crawl handoff.
		// The ordinary power stage already handles deficit and equality.
		public bool HardFloorCrawlGap(ActorInfo item) =>
			TryHardFloorBlockedLoad(item, out _, out _) && !HardFloorWantsPlant &&
			!hardFloorQueuedBuildings.ContainsKey(item.Name);

		bool CrawlReliefSpent(ActorInfo load) =>
			RefineryLawProvider()?.WaitingCrawlPower?.SpentForBlockedLoad(load, PlayerPower.PowerProvided) == true;

		internal ActorInfo HardFloorPlantForLoad(ProductionQueue queue, ActorInfo load) =>
			TryHardFloorBlockedLoad(load, out var supply, out var demand) && !CrawlReliefSpent(load)
				? SelectHardFloorPlant(queue, supply, demand) ?? RefineryFirstPlant(queue, load) : null; // REFINERY-FIRST-01: a due refinery gets a plant the bank cannot pay at once

		ActorInfo SelectHardFloorPlant(ProductionQueue queue, long supply, long demand)
		{
			if (powerTargetPlantIssuedThisBotTick || hardFloorPlantIssued || hardFloorOrders.Contains(queue))
				return null;

			hardFloorPlants.TryGetValue(queue, out var best);
			foreach (var offer in hardFloorMixedPlants)
			{
				if (!ReferenceEquals(offer.Queue, queue) || !EarlierPlant(offer.Item, offer.Cost, best.Item, best.Cost))
					continue;

				var power = PowerArbiter.PowerChange(offer.Item);
				if (OpeningPowerMargin01Improves(supply, demand, power.Supply, power.Demand,
					offer.Item.Name, allowAtTarget: true))
					best = (offer.Item, offer.Cost);
			}

			return best.Item;
		}

		// ARMYMEN-POWER-EXIT-01: a named pick that is no plant passes while nothing draws; plants and the unnamed shortage test are judged as before.
		bool HardFloorFits((long Supply, long Demand) power, string candidateName = null) =>
			hardFloorProjectionKnown && hardFloorReservedDrain <= long.MaxValue - hardFloorDemand
			&& ((candidateName != null && power.Supply <= 0 && PowerArbiter.NothingDraws(power.Demand, hardFloorDemand + hardFloorReservedDrain))
				|| OpeningPowerMargin01Admits(hardFloorSupply, hardFloorDemand + hardFloorReservedDrain,
					power.Supply, power.Demand, candidateName));

		bool HardFloorImproves((long Supply, long Demand) power, string candidateName = null) =>
			hardFloorProjectionKnown && hardFloorReservedDrain <= long.MaxValue - hardFloorDemand
			&& OpeningPowerMargin01Improves(hardFloorSupply, hardFloorDemand + hardFloorReservedDrain,
				power.Supply, power.Demand, candidateName, allowAtTarget: true);

		bool HardFloorHasAffordablePlant()
		{
			if (hardFloorPlantIssued || hardFloorPlants.Keys.Any(q => !hardFloorOrders.Contains(q)))
				return true;

			foreach (var offer in hardFloorMixedPlants)
				if (!hardFloorOrders.Contains(offer.Queue) && HardFloorImproves(PowerArbiter.PowerChange(offer.Item), offer.Item.Name))
					return true;

			return false;
		}

		internal bool RefineryEverOwned => hardFloorRefinerySeen || refineryEverOwned;

		bool HardFloorCanDeferForRefinery(ProductionQueue queue, ActorInfo item) =>
			Info.RefineryTypes.Contains(item.Name) && RefineryEverOwned
			&& hardFloorRefineryToken < 0 && !hardFloorRefineryQueued
			&& RefineryCountWithQueued() == 0 && AIUtils.CountActorByCommonName(ConstructionYardBuildings) > 0
			&& !HardFloorHasAffordablePlant()
			&& queue.CanBuild(item) && queue.CanQueue(item, out _, out _)
			&& ProductionCost(queue, item) <= CashLedger.Bank(playerResources);

		internal bool HardFloorRefineryRecovery(ProductionQueue queue, ActorInfo item)
		{
			if (!HardFloorNeedsPower || !Info.RefineryTypes.Contains(item.Name))
				return false;

			return !HardFloorFits(PowerArbiter.PowerChange(item), item.Name) && HardFloorCanDeferForRefinery(queue, item);
		}

		internal bool HardFloorAllows(ProductionQueue queue, ActorInfo item, bool allowRefineryRecovery = true)
		{
			if (!HardFloorActive)
				return true;

			RefreshHardFloorCensus();
			if (hardFloorOrders.Contains(queue))
				return false;

			var power = PowerArbiter.PowerChange(item);
			var refinery = Info.RefineryTypes.Contains(item.Name);
			if (power.Supply > power.Demand || Info.PowerTypes.Contains(item.Name))
				return PowerPlantFitsTarget(item);

			if (power.Demand == 0 && !refinery)
				return true;

			if (HardFloorFits(power, item.Name) || ReferenceEquals(HardFloorPlant(queue), item))
				return true;

			return hardFloorProjectionKnown && refinery && allowRefineryRecovery && HardFloorCanDeferForRefinery(queue, item);
		}

		// The census already counts queued draw. Add only the next unqueued load
		// that has reached A5 and fails the projected floor with its own power deltas.
		bool TryHardFloorBlockedLoad(ActorInfo load, out long supply, out long demand)
		{
			supply = demand = 0;
			if (!HardFloorActive || load == null || Info.PowerTypes.Contains(load.Name))
				return false;

			RefreshHardFloorCensus();
			supply = hardFloorSupply;
			demand = hardFloorDemand;
			var use = PowerArbiter.PowerChange(load);
			return hardFloorProjectionKnown && use.Demand > use.Supply
				&& TryAccumulate(ref supply, use.Supply)
				&& TryAccumulate(ref demand, hardFloorReservedDrain)
				&& TryAccumulate(ref demand, use.Demand)
				&& !OpeningPowerMargin01Admits(supply, demand, 0, 0, load.Name);
		}

		internal bool PowerAllowsPick(ProductionQueue queue, ActorInfo item, ActorInfo load)
		{
			if (load == null || !HardFloorActive)
				return HardFloorAllows(queue, item);

			if (!TryHardFloorBlockedLoad(load, out var supply, out var demand) || CrawlReliefSpent(load)
				|| hardFloorOrders.Contains(queue) || hardFloorPlantIssued
				|| powerTargetPlantIssuedThisBotTick || !HardFloorPowerTypes.Contains(item.Name))
				return false;

			var plant = PowerArbiter.PowerChange(item);
			return plant.Supply > plant.Demand
				&& OpeningPowerMargin01Improves(supply, demand, plant.Supply, plant.Demand, item.Name);
		}

		// Crawl publishes a want independently of the queue that will serve it.
		// The issuer rechecks the full queue-specific guard before the order.
		public bool HardFloorAllowsCrawlWant(ActorInfo item)
		{
			if (!HardFloorActive)
				return true;

			RefreshHardFloorCensus();
			var power = PowerArbiter.PowerChange(item);
			return power.Supply > power.Demand ? PowerPlantFitsTarget(item) : HardFloorFits(power, item.Name);
		}

		internal void HardFloorNoteOrder(ProductionQueue queue, ActorInfo item)
		{
			if (!HardFloorActive)
				return;

			RefreshHardFloorCensus();
			var power = PowerArbiter.PowerChange(item);
#if CAMEO_DEV_LOGGING
			if (power.Supply > 0 && learnPower?.Active == true)
				learnPower.Cancel(world.WorldTick);
#endif
			OpeningPowerMargin01NoteStarted(item.Name);
			var deferredRefinery = Info.RefineryTypes.Contains(item.Name) && !HardFloorFits(power, item.Name);
			hardFloorOrders.Add(queue);
			hardFloorPlantIssued |= power.Supply > power.Demand;
			hardFloorProjectionKnown &= TryAccumulate(ref hardFloorReservedDrain, power.Demand);
			if (deferredRefinery)
			{
				hardFloorRefineryToken = world.WorldTick;
				HardFloorObserved("power_floor_deferred_econ_recovery", item.Name);
			}
		}

		internal bool HardFloorPreserveBeforeRefineryCancel(ProductionQueue queue, ActorInfo item)
		{
			if (!HardFloorActive)
				return false;

			var law = RefineryLawProvider();
			if (HardFloorPowerTypes.Contains(item.Name) || item.HasTraitInfo<CashTricklerInfo>()
				|| item.Name == law?.WantedLinkBuilding || item.Name == law?.WantedMcvPrerequisite)
				return true;

			RefreshHardFloorCensus();
			// A cancel cannot buy progress while another eligible queue can
			// restore power or when even the replacement refinery is unaffordable.
			if (HardFloorHasAffordablePlant())
				return true;

			foreach (var refinery in queue.AllItems())
				if (Info.RefineryTypes.Contains(refinery.Name) && queue.CanBuild(refinery)
					&& (HardFloorFits(PowerArbiter.PowerChange(refinery), refinery.Name) || HardFloorCanDeferForRefinery(queue, refinery))
					&& ProductionCost(queue, refinery) <= CashLedger.Bank(playerResources))
					return false;

			return true;
		}

		internal void HardFloorNoStart(ProductionQueue queue)
		{
			if (!HardFloorActive)
				return;

			RefreshHardFloorCensus();
			if (!hardFloorProjectionKnown || hardFloorReservedDrain > long.MaxValue - hardFloorDemand)
				HardFloorObserved("power_floor_projection_unknown", null);
			else if (HardFloorWantsPlant && !HardFloorHasAffordablePlant())
				HardFloorObserved("power_floor_infeasible", queue.Info.Type);
		}

#if CAMEO_DEV_LOGGING
		internal void LogPowerPick(ProductionQueue queue, ActorInfo item, BaseBuildStage stage, string candidate, ActorInfo load, bool admitted)
		{
			var active = HardFloorActive;
			var next = PowerArbiter.PowerChange(item);
			var use = load == null ? (Supply: 0L, Demand: 0L) : PowerArbiter.PowerChange(load);
			var known = active && hardFloorCensusTick == world.WorldTick && hardFloorProjectionKnown;
			var demand = hardFloorDemand;
			known &= TryAccumulate(ref demand, hardFloorReservedDrain) && TryAccumulate(ref demand, use.Demand);
			if (load == null && next.Supply <= next.Demand)
				known &= TryAccumulate(ref demand, next.Demand);
			var target = known ? OpeningPowerMargin01Target(demand) : -1;
			var margin = OpeningPowerMargin01Active ? 0 : Math.Max(PowerArbiter.HardFloorMargin, powerTargetMargin);
			var reason = !active ? "off" : !known ? "unknown" : !admitted ? "veto" : load != null ? "load_gap"
				: next.Supply > next.Demand ? "target_gap" : "consumer";
			Log.Write("debug", $"AI ({player.ClientIndex}): power_pick tick={world.WorldTick} queue={queue.Info.Type} producer={queue.Actor.ActorID} "
				+ $"stage={stage} candidate={candidate} item={item.Name} reason={reason} live_supply={PlayerPower?.PowerProvided} live_drain={PlayerPower?.PowerDrained} admitted={admitted} "
				+ $"supply={hardFloorSupply} demand={hardFloorDemand} reserved={hardFloorReservedDrain} load_supply={use.Supply} load_drain={use.Demand} "
				+ $"target={target} factor={Math.Max(PowerArbiter.HardFloorFactorPermille, powerTargetFactorPermille)} margin={margin} item_supply={next.Supply} item_drain={next.Demand}");
		}
#endif

#if CAMEO_DEV_LOGGING
		int hardFloorLastInfeasibleTick = -25;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HardFloorObserved(string reason, string item)
		{
#if CAMEO_DEV_LOGGING
			if (!CameoTelemetry.Enabled(world))
				return;

			var now = world.WorldTick;
			if (reason is "power_floor_infeasible" or "power_floor_projection_unknown")
			{
				if (now - (long)hardFloorLastInfeasibleTick < 25)
					return;

				hardFloorLastInfeasibleTick = now;
			}

			Log.Write("debug", $"AI ({player.ClientIndex}): {reason} tick={now} item={item ?? "-"} "
				+ $"projected_supply={hardFloorSupply} projected_demand={hardFloorDemand} "
				+ $"reserved_demand={hardFloorReservedDrain}");
#endif
		}
	}
}
