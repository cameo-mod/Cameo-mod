#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	partial class BaseBuilderQueueManagerCA
	{
		readonly ConditionalWeakTable<ProductionQueue, PowerBeforeDrain01AHold> powerBeforeHolds = new();
		PowerBeforeDrain01AHold powerBeforeVisit;
		ActorInfo powerBeforeChoice;
		bool powerBeforeHolding;

		// One pass over the already-buildable list. The expensive queue check
		// remains outside this method and is made only for the final offer.
		ActorInfo PowerBeforeBest(ProductionQueue queue, IReadOnlyList<ActorInfo> buildable)
		{
			ActorInfo best = null;
			bool bestCloses = false;
			long bestCost = 0, bestTicks = 0, bestOutput = 0;
			foreach (var item in buildable)
			{
				if (!baseBuilder.PowerBeforeRank.ContainsKey(item.Name)
					|| PowerBeforeDrain01ACompare.IsRefinery(item, baseBuilder.Info.RefineryTypes.Contains(item.Name)))
					continue;

				var bi = BuildableInfo.GetTraitForQueue(item, queue.Info.Type);
				if (bi == null || !PowerBeforeDrain01APick.AllowedLimit(bi.BuildLimit)
					|| !baseBuilder.PowerBeforePlantLegal(queue, item))
					continue;

				var change = PowerArbiter.PowerChange(item);
				var output = change.Supply - change.Demand;
				var cost = item.TraitInfo<ValuedInfo>().Cost;
				var ticks = queue.GetBuildTime(item, bi);
				var closes = baseBuilder.PowerBeforePlantCloses(item);
				if (!PowerBeforeDrain01ACompare.Better(closes, cost, ticks, output, item.Name,
					bestCloses, bestCost, bestTicks, bestOutput, best?.Name))
					continue;

				best = item;
				bestCloses = closes;
				bestCost = cost;
				bestTicks = ticks;
				bestOutput = output;
			}

			return best;
		}

		// Called once after the ordinary list and hard-floor census are ready,
		// before the planner snapshot. coverRelief must already have been chosen.
		void PowerBeforeBegin(ProductionQueue queue, IReadOnlyList<ActorInfo> buildable, ref ActorInfo hardFloorPlant)
		{
			powerBeforeVisit = null;
			powerBeforeChoice = null;
			powerBeforeHolding = false;
			if (!baseBuilder.PowerBeforeDrain01AOn)
				return;

			var shortage = baseBuilder.HardFloorNeedsPower;
			var choice = shortage && coverRelief == null ? PowerBeforeBest(queue, buildable) : null;
			// BuildLimit is known zero here: this CanQueue does not call the
			// engine's world-wide BuildLimitCount. It is the only new call.
			var available = choice != null && queue.Enabled && queue.CanQueue(choice, out _, out _)
				&& CashLedger.AdmitWithoutSaving(queue, choice, CashLedger.Bank(playerResources), baseBuilder.ProductionCost(queue, choice));
			if (!available)
			{
				if (powerBeforeHolds.TryGetValue(queue, out var old))
					old.Observe(shortage, false, false);
				return;
			}

			var state = powerBeforeHolds.GetValue(queue, static _ => new PowerBeforeDrain01AHold());
			state.Observe(true, true, false);
			powerBeforeVisit = state;
			powerBeforeHolding = state.Hold(world.WorldTick);
			if (!PowerBeforeDrain01A.OfferPlant(shortage, available, powerBeforeHolding, state.MayIssue(world.WorldTick)))
				return;

			powerBeforeChoice = choice;
			hardFloorPlant = choice;
		}

		void PowerBeforeObserveQueue(ProductionQueue queue, ProductionItem current)
		{
			if (!baseBuilder.PowerBeforeDrain01AOn || current == null || !powerBeforeHolds.TryGetValue(queue, out var state))
				return;

			var change = PowerArbiter.PowerChange(current.ActorInfo);
			if (change.Supply > change.Demand)
				state.Observe(true, true, true);
		}

		bool PowerBeforeAllows(ProductionQueue queue, ActorInfo item)
		{
			if (powerBeforeVisit == null)
				return true;

			var power = PowerArbiter.PowerChange(item);
			var refinery = baseBuilder.Info.RefineryTypes.Contains(item.Name);
			var armedDefence = baseBuilder.Info.DefenseQueues.Contains(queue.Info.Type) && item.HasTraitInfo<AttackBaseInfo>();
			var noYardMcv = item.Name == baseBuilder.RefineryLawProvider()?.WantedMcvPrerequisite
				&& AIUtils.CountActorByCommonName(baseBuilder.ConstructionYardBuildings) == 0;
			if (PowerBeforeDrain01A.SuppressPower(powerBeforeVisit.MayIssue(world.WorldTick), refinery,
				armedDefence, noYardMcv, power.Supply, power.Demand))
				return false; // no second local power order while the first may land

			if (!PowerBeforeDrain01A.HoldZero(powerBeforeHolding, refinery, armedDefence, noYardMcv,
				power.Supply, power.Demand))
				return true;

			baseBuilder.PowerBeforeRefusal(item.Name);
			return false;
		}

		void PowerBeforeIssued(ActorInfo item)
		{
			if (powerBeforeVisit != null && item == powerBeforeChoice)
				powerBeforeVisit.NoteIssue(world.WorldTick);
		}
	}
}
