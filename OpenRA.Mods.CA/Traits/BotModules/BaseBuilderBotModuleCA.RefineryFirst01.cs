#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REFINERY-FIRST-01 (row refinery_first_01), the owner side: is a refinery due, which plant may go before it, and the first call on cash until it is paid.
	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateRefineryFirst;
		public bool RefineryFirstArmed => Info.RefineryFirst && switchesActive && Pipeline01Armed && !ablateRefineryFirst.Off(player, AblationIds.RefineryFirst01);

		ProductionQueue refineryFirstQueue;
		string refineryFirstItem;
		int refineryFirstTick = -1;
		int refineryFirstHoldTick = -1;
		bool refineryFirstHold;
		IBotThreatAnalysis refineryFirstThreat;
		bool refineryFirstThreatResolved;

		/// <summary>True while more reached, unserved, safe fields wait than refineries are on the way; <paramref name="anchor"/> = the first of them in the planner's order.</summary>
		internal bool RefineryFirstDue(out CPos anchor)
		{
			anchor = default;
			if (!RefineryFirstArmed)
				return false;

			var fields = RefineryLawProvider()?.RefineryFirstFields(out anchor) ?? 0;
			if (fields <= 0)
				return false;

			var standing = AIUtils.CountActorByCommonName(RefineryBuildings);
			var inFlight = Info.RefInFlightUnbound ? RefineryUnboundInFlight() : RefineryCountWithQueued() - standing;
			return RefineryFirstCA.Due(fields, standing, inFlight);
		}

		// The power exception: the refinery would stay below the power floor and no plant is affordable at its full price. The queue pays as it builds, so the cheapest
		// pure plant starts all the same (USER games g2, g4, g5: with a bank of 2 to 404 the refinery was dropped and the lane went to an item that draws no power).
		// One plant at a time: with one in any queue the refinery waits for it.
		ActorInfo RefineryFirstPlant(ProductionQueue queue, ActorInfo load)
		{
			if (load == null || !Info.RefineryTypes.Contains(load.Name) || queue.Info.PayUpFront || powerTargetPlantIssuedThisBotTick || hardFloorPlantIssued
				|| hardFloorOrders.Contains(queue) || !RefineryFirstDue(out _))
				return null;

			foreach (var queued in hardFloorQueuedBuildings.Keys)
				if (HardFloorPowerTypes.Contains(queued))
					return null;

			ActorInfo best = null;
			var bestCost = 0;
			foreach (var item in queue.AllItems())
			{
				if (!HardFloorPowerTypes.Contains(item.Name))
					continue;

				var power = PowerArbiter.PowerChange(item);
				if (power.Supply <= 0 || power.Demand > 0 || !queue.CanBuild(item) || !HardFloorPlantRuleAllows(queue, item) || !queue.CanQueue(item, out _, out _))
					continue;

				var cost = ProductionCost(queue, item);
				if (EarlierPlant(item, cost, best, bestCost))
				{
					best = item;
					bestCost = cost;
				}
			}

			return best;
		}

		internal void RefineryFirstStarted(ProductionQueue queue, ActorInfo item, CPos anchor)
		{
			refineryFirstQueue = queue;
			refineryFirstItem = item.Name;
			refineryFirstTick = world.WorldTick;
			refineryFirstHoldTick = -1;
			RefineryFirstStartRow(queue, item, anchor);
		}

		/// <summary>
		/// The started refinery is not paid and the bank does not cover the rest: no new unit and no new building starts (a plant and another refinery may). Nothing
		/// in production is cancelled or paused. Ends when it is paid, gone, under attack, or after a fixed time.
		/// </summary>
		public bool RefineryFirstCashHold
		{
			get
			{
				if (refineryFirstTick < 0)
					return false;

				var now = world.WorldTick;
				if (refineryFirstHoldTick == now)
					return refineryFirstHold;

				refineryFirstHoldTick = now;
				refineryFirstHold = false;
				var remaining = RefineryFirstRemaining();
				if (!RefineryFirstArmed || RefineryFirstCA.CashHoldEnds(now - refineryFirstTick, remaining))
				{
					refineryFirstTick = -1;
					refineryFirstQueue = null;
					return false;
				}

				if (!refineryFirstThreatResolved)
				{
					refineryFirstThreat = player.PlayerActor.TraitsImplementing<IBotThreatAnalysis>().FirstOrDefault();
					refineryFirstThreatResolved = true;
				}

				return refineryFirstHold = RefineryFirstCA.CashHolds(CashLedger.Bank(playerResources), remaining, refineryFirstThreat != null && refineryFirstThreat.HasActiveThreat());
			}
		}

		int RefineryFirstRemaining()
		{
			if (refineryFirstQueue == null || refineryFirstQueue.Actor.IsDead || !refineryFirstQueue.Actor.IsInWorld || refineryFirstQueue.Actor.Owner != player)
				return -1;

			foreach (var item in refineryFirstQueue.AllQueued())
				if (item.Item == refineryFirstItem)
					return item.Done ? 0 : item.RemainingCost;

			return -1;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefineryFirstStartRow(ProductionQueue queue, ActorInfo item, CPos anchor)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", System.Array.IndexOf(world.Players, player)).Str("topic", "refinery_first").Str("decision", "ref_started")
				.Str("item", item.Name).Long("yard_id", queue.Actor.ActorID).Int("ax", anchor.X).Int("ay", anchor.Y)
				.Int("bank", CashLedger.Bank(playerResources)).Int("cost", ProductionCost(queue, item)));
#endif
		}
	}
}
