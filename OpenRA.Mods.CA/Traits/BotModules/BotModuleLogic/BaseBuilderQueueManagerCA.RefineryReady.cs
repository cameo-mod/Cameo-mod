#region Copyright & License Information
/*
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
	// PROTOSS-STALL-FIX-01: a READY refinery the ready watchdog hands off. A Ready Assimilator used to be dropped and
	// returned to silently, so the queue head sat for the rest of the game. Every exit is now a DEV row, the first
	// retries are visible holds, and a spent whole-area pass with no cell cancels and refunds the refinery.
	public partial class BaseBuilderQueueManagerCA
	{
		// Per queue: the READY item the watchdog handed off and how many handoffs it has had.
		readonly Dictionary<ProductionQueue, (ProductionItem Item, int Handoffs)> refineryHandoffs = new();

		// ref.handoff_retries (learnable, rank 338): the retries before the whole-area pass. Prior = RefineryHandoffRetries.
		public const string RefineryHandoffKnob = "ref.handoff_retries";
		IBotLearnedKnobs refineryHandoffKnobs;
		bool refineryHandoffKnobsResolved;

		int RefineryHandoffRetriesLearned()
		{
			if (!refineryHandoffKnobsResolved)
			{
				refineryHandoffKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				refineryHandoffKnobsResolved = true;
			}

			return RefineryLearn.Resolve(refineryHandoffKnobs, RefineryHandoffKnob, baseBuilder.Info.RefineryHandoffRetries, 0, 6);
		}

		bool IsRefineryItem(string item) => baseBuilder.Info.RefineryTypes.Contains(item);

		int NoteRefineryHandoff(ProductionQueue queue, ProductionItem item)
		{
			var handoffs = refineryHandoffs.TryGetValue(queue, out var entry) && ReferenceEquals(entry.Item, item)
				? entry.Handoffs + 1 : 1;
			refineryHandoffs[queue] = (item, handoffs);
			return handoffs;
		}

		int RefineryHandoffsOf(ProductionQueue queue, ProductionItem item) =>
			refineryHandoffs.TryGetValue(queue, out var entry) && ReferenceEquals(entry.Item, item) ? entry.Handoffs : 0;

		// A handed-off refinery whose retries are spent and whose whole-area pass ran to its end with no cell.
		bool RefineryWholeAreaCancel(ProductionQueue queue, ProductionItem item) =>
			RefineryHandoffsOf(queue, item) > RefineryHandoffRetriesLearned()
			&& RefineryReadyPolicy.OnWholeAreaResult(false, placeAnywhereComplete) == RefineryReadyAction.CancelRefund;

		// The watchdog's handoff for a READY refinery. The item stays in the queue: retries are visible holds, and the
		// whole-area pass only runs after they are spent.
		bool RefineryWatchdogHandoff(IBot bot, ProductionQueue queue, PendingPlacement search, ActorInfo info)
		{
			var handoffs = NoteRefineryHandoff(queue, search.Item);
			// The whole-area pass resumes across sweeps only through the pending entry (OneScanPerTick). Without that row
			// the search would stop silently, so the handoff degrades to a visible hold.
			var action = RefineryReadyPolicy.OnWatchdogHandoff(handoffs, RefineryHandoffRetriesLearned(),
				PlaceAnywhereOn && OneScanOn);
			RefineryExitLog("watchdog_handoff", search.Item.Item, handoffs, action.ToString());

			if (action == RefineryReadyAction.WholeAreaSearch)
				return FinishReadyPlacement(bot, queue, search.Item, info, null, search.Type, null,
					0, "PlaceBuilding", false, false, 0, false);

			RefineryHold(queue, search.Item, search.Type);
			return false;
		}

		void RefineryHold(ProductionQueue queue, ProductionItem item, BuildingType type)
		{
			EmitQueueTransition(queue, queue.Actor, item, item.Item, type, BotQueueTransitionKind.Held, refineryHoldReason);
		}

		// The engine cancels the READY refinery and refunds it. The cancel is authorised by the whole-area pass that ran
		// to its end with no legal cell, not by a budget.
		void RefineryCancelRefund(IBot bot, ProductionQueue queue, ProductionItem currentBuilding, int? retryBanTicks = null)
		{
			var cancelTarget = BaseBuilderQueueEvalCA.CancelBindTarget(
				queue.AllQueued(), i => i.Item, currentBuilding.Item, currentBuilding);
			NotePendingTerminal(queue, cancelTarget, currentBuilding.Item, BotQueueTransitionKind.Cancelled,
				BotQueueTransitionReason.RefineryDomainExhausted, BotQueueCancellationClass.Production);
			baseBuilder.TraceNoCancel(NoCancelRowOn, "CANCEL-UNPLACEABLE", 7, currentBuilding.Item, queue.Actor);
			bot.QueueOrder(Order.CancelProduction(queue.Actor, currentBuilding.Item, 1));

			// F1 (PROTOSS-STALL-FIX-01 review): the same ban as site 5. Without it the refinery is re-bought at once and the
			// watchdog cycle repeats. The ban lifts after NoSpaceBanTicks or when a new base provider appears.
			if (NoSpaceBanOn)
				noSpaceBan[currentBuilding.Item] = (world.WorldTick + (retryBanTicks ?? baseBuilder.Info.NoSpaceBanTicks), world.ActorsHavingTrait<BaseProvider>().Count(a => a.Owner == player));

			EmitQueueTransition(queue, queue.Actor, currentBuilding, currentBuilding.Item, QueueCategoryOf(currentBuilding.Item),
				BotQueueTransitionKind.Held, BotQueueTransitionReason.RefineryDomainExhausted);
			refineryHandoffs.Remove(queue);
		}

		// DEV rows for every silent refinery exit (PROTOSS-STALL-FIX-01). Release builds write nothing.
		void RefineryExitLog(string site, string item, int handoffs, string detail)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "refinery_exit")
				.Str("site", site).Str("item", item).Int("handoffs", handoffs).Str("detail", detail));
#endif
		}
	}
}
