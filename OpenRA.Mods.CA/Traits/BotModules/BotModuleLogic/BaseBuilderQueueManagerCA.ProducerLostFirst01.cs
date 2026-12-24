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
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string ProducerLostFirst01 = "producer_lost_first_01";
	}

	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateProducerLoss;
		RichBankCA.ProducerHistory producerHistory;
		readonly Dictionary<ActorInfo, string[]> producerUnitTypes = new();
		HashSet<string> unitProducerQueues;
		int producerStandingTick = -1;

		internal RichBankCA.ProducerHistory ProducerHistory => producerHistory ??= new();
		internal string ProducerReplacement { get; set; }
		internal int NextProducerCancellation { get; set; }
		internal bool ProducerLossTracking => ProducerLostFirstArmed && RichBankArmed
			&& !ablateProducerLoss.Off(player, AblationIds.ProducerLostFirst01);

		internal string[] UnitTypesProducedBy(ActorInfo building)
		{
			if (producerUnitTypes.TryGetValue(building, out var types))
				return types;

			unitProducerQueues ??= player.PlayerActor.TraitsImplementing<UnitBuilderBotModuleCA>()
				.FirstEnabledTraitOrDefault()?.Info.UnitQueues.ToHashSet(StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
			types = building.HasTraitInfo<BuildingInfo>() ? building.TraitInfos<ProductionInfo>()
				.SelectMany(p => p.Produces).Where(unitProducerQueues.Contains).Distinct(StringComparer.Ordinal).ToArray() : [];
			producerUnitTypes.Add(building, types);
			return types;
		}

		bool TracksProducerReplacement(ActorInfo building) => ProducerLossTracking && UnitTypesProducedBy(building).Length > 0;

		internal void ObserveProducerBuildings(Actor[] buildings)
		{
			if (buildings == null || producerStandingTick == world.WorldTick)
				return;

			producerStandingTick = world.WorldTick;
			ProducerHistory.BeginStanding();
			foreach (var building in buildings)
				if (building.IsInWorld && !building.IsDead && building.Owner == player)
					foreach (var type in UnitTypesProducedBy(building.Info))
						ProducerHistory.NoteStanding(type);
		}

		internal IReadOnlyList<string> WantedProducerReplacements(IEnumerable<ActorInfo> candidates)
		{
			if (!ProducerHistory.HasLoss || RefineryCountWithQueued() == 0
				|| !ConstructionYardBuildings.Actors.Any(a => a.IsInWorld && !a.IsDead && a.Owner == player))
				return null;

			RefreshStarts();
			if (ProducerReplacement is { } inFlight && startLedger.PendingOrQueued(inFlight))
				return null;

			ProducerReplacement = null;
			var pending = new HashSet<string>(StringComparer.Ordinal);
			foreach (var name in startLedger.PendingNames())
				if (world.Map.Rules.Actors.TryGetValue(name, out var queued))
					pending.UnionWith(UnitTypesProducedBy(queued));

			return ProducerHistory.Wants(candidates.Select(c => new RichBankCA.Producer(c.Name, UnitTypesProducedBy(c))), pending);
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
		ProductionItem preemptedForProducer;
		int nextProducerPreemptCheck;

		bool LostProducerOn => PipelineOn && RichBankOn && baseBuilder.ProducerLossTracking;

		static bool LostProducerOffer(BaseBuildSnapshot snapshot, BaseBuildCandidate candidate) =>
			candidate.Stage == BaseBuildStage.S8ProductionCycle && snapshot.LostProducers?.Contains(candidate.Name) == true;

		IReadOnlyList<string> LostProducerWants(IEnumerable<ActorInfo> buildable) =>
			baseBuilder.WantedProducerReplacements(buildable.Where(a => baseBuilder.UnitTypesProducedBy(a).Length > 0
				&& !baseBuilder.Info.ConstructionYardTypes.Contains(a.Name) && !NoSpaceBanned(a.Name)
				&& !BuildingStillDelayed(a.Name) && !NavalNeedsWater(a)));

		bool LostProducerPreempt(IBot bot, ProductionQueue queue, ProductionItem current)
		{
			if (current == null || current.Done || ReferenceEquals(preemptedForProducer, current)
				|| !baseBuilder.ProducerHistory.HasLoss || world.WorldTick < nextProducerPreemptCheck
				|| world.WorldTick < baseBuilder.NextProducerCancellation || !RichBankCA.HasFirstTwoRefineries(baseBuilder.RefineryCountWithQueued()))
				return false;

			var name = current.Item;
			var b = baseBuilder.Info;
			var protectedItem = b.ConstructionYardTypes.Contains(name) || b.PowerTypes.Contains(name)
				|| b.RefineryTypes.Contains(name) || b.DefenseTypes.Contains(name) || IsArmedDefenceInfo(current.ActorInfo)
				|| baseBuilder.UnitTypesProducedBy(current.ActorInfo).Length > 0
				|| baseBuilder.DemandForQueuedItem(name, queue.Actor) != null;
			if (protectedItem || !RichBankCA.MayPreempt(current.Done, protectedItem, current.TotalCost, current.RemainingCost, 1))
				return false;

			nextProducerPreemptCheck = world.WorldTick + 25;
			var sameName = queue.Actor.TraitsImplementing<ProductionQueue>().Where(q => q.Enabled)
				.Sum(q => q.AllQueued().Count(i => i.Item == name));
			if (sameName != 1)
				return false;

			var wants = LostProducerWants(queue.BuildableItems());
			if (wants == null)
				return false;

			var bank = CashLedger.BuildingBank(AllProducersOn, CashLedger.Bank(playerResources), orderedCostThisSweep);
			var wantedLink = baseBuilder.RefineryLawProvider()?.WantedLinkBuilding;
			foreach (var candidate in wants)
			{
				// LOST-PREEMPT-LINK-01: the claim of the current crawl link can refuse this start, and the building cancelled for it would be started again.
				if (candidate == wantedLink)
					continue;

				var replacement = world.Map.Rules.Actors[candidate];
				var cost = baseBuilder.ProductionCost(queue, replacement);
				if (!CashLedger.AdmitWithoutSaving(queue, replacement, bank, cost) || !baseBuilder.StartAllowed(replacement)
					|| !PowerBeforeAllows(queue, replacement) || !baseBuilder.PowerAllowsPick(queue, replacement, null))
					continue;

				preemptedForProducer = current;
				baseBuilder.NextProducerCancellation = world.WorldTick + 250;
				NotePendingTerminal(queue, current, name, BotQueueTransitionKind.Cancelled,
					BotQueueTransitionReason.None, BotQueueCancellationClass.Production);
				AIUtils.BotDebug($"{player} cancels {name}: replacing lost producer {candidate} at tick {world.WorldTick}");
				bot.QueueOrder(Order.CancelProduction(queue.Actor, name, 1));
				return true;
			}

			return false;
		}
	}
}
