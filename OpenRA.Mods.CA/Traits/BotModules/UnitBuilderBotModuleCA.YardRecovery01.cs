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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// YARD-RECOVERY-01 (USER 12-22: "with the yard dead and an MCV affordable the bot may cancel the queue head"; every MCV expands at once).
	// Rows mcv_topup_slot_01, yard_first_01, yard_cancel_head_01. The rules are in YardRecoveryCA; the callers are TryRebuildMcv and TryStartPaygoRequest.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateMcvTopUp;
		AblationLatch ablateYardFirst;
		AblationLatch ablateYardCancel;
		bool McvTopUpOn => switchesActive && Info.McvTopUpSlot && !ablateMcvTopUp.Off(player, AblationIds.McvTopUpSlot01);
		bool YardFirstOn => switchesActive && Info.YardFirst && !ablateYardFirst.Off(player, AblationIds.YardFirst01);
		bool YardCancelOn => switchesActive && Info.YardCancelHead && !ablateYardCancel.Off(player, AblationIds.YardCancelHead01);

		int mcvVisitTick = -1; // TryRebuildMcv runs once per tick, whichever of its two calls comes first
		bool yardDead; // no yard and no MCV, as of the last need check
		int yardDeadSince;
		int yardMcvPrice; // the cheapest MCV an own queue offers, busy or not; int.MaxValue = none does
		int yardCancelTick = int.MinValue / 2;
		int yardHoldTick = -1;
		bool yardHold;

		/// <summary>
		/// A serial queue takes the MCV under the rule the unit roll tops it up with (QueueDepthCA): the running work ends before the next pass. The roll asks after
		/// the MCV step, so an MCV that needs an empty queue never finds one. False for a parallel queue and for a queue that got a start this visit.
		/// </summary>
		bool McvTopUpFree(ProductionQueue queue) => McvTopUpOn && TopUpSlot(queue);

		// The rule itself, shared with HARV-EARLY-SLOT-01 (HarvTopUpFree).
		bool TopUpSlot(ProductionQueue queue) =>
			DepthOn && queue is not IHasParallelQueueSlots && PaygoPendingOf(queue) <= 0
				&& QueueDepthCA.FreeSlots(queue.AllQueued().Count(), LoadedBuildTicks(queue), visitGapTicks) > 0;

		void YardNote(int yards, int mcvs)
		{
			var dead = yards <= 0 && mcvs <= 0;
			if (dead && !yardDead)
				yardDeadSince = world.WorldTick;

			yardDead = dead;
		}

		/// <summary>The rebuild may run before the harvester steps (YardRecoveryCA.McvFirst). Asked only while yardDead: the visit that finds the yard gone keeps the normal order.</summary>
		bool YardMcvFirst() =>
			!RefreshHarvesterCounts() || YardRecoveryCA.McvFirst(harvestersLive, CashLedger.Bank(playerResources), yardMcvPrice);

		/// <summary>
		/// yard_first_01: no yard, no MCV, and the MCV (in a queue, or offered by one) still needs more than the bank holds. No hold when no queue offers one, nor
		/// while low power freezes the queue that holds it: waiting buys nothing there. Read once per tick.
		/// </summary>
		bool YardCashHold()
		{
			if (!yardDead || !YardFirstOn)
				return false;

			var now = world.WorldTick;
			if (yardHoldTick == now)
				return yardHold;

			yardHoldTick = now;
			yardHold = false;
			var types = PaygoMcvTypes();
			if (types == null)
				return false;

			var need = yardMcvPrice == int.MaxValue ? 0 : yardMcvPrice;
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				if (pair.Actor.Owner != player)
					continue;

				var item = pair.Trait.AllQueued().FirstOrDefault(i => types.Contains(i.Item));
				if (item == null)
					continue;

				need = pair.Trait.Info.LowPowerModifier >= 1000 && QueueTimeCA.LowPower(player) ? 0 : item.RemainingCost;
				break;
			}

			yardHold = YardRecoveryCA.HoldCash(need, CashLedger.Bank(playerResources), now - Math.Max(yardDeadSince, mcvStartTick), now - yardDeadSince);
			return yardHold;
		}

		/// <summary>
		/// yard_cancel_head_01: every serial queue that offers an MCV is busy. The one with the least cash paid into its running item gives it up: the MCV is ordered
		/// first and lands behind the head (index 1), then every item with the head's name is cancelled with its refund. The last harvester is never cancelled.
		/// </summary>
		bool TryYardCancelHead(IBot bot, ProductionQueue[] queues)
		{
			var now = world.WorldTick;
			var types = PaygoMcvTypes();
			if (types == null || now - yardCancelTick < YardRecoveryCA.CancelGapTicks)
				return false;

			var wait = RefineryLearn.Resolve(PromoKnobs(), YardRecoveryCA.CancelWaitKnob, Info.YardCancelWaitTicks, YardRecoveryCA.MinCancelWait, YardRecoveryCA.MaxCancelWait);
			var bank = CashLedger.BankLong(playerResources);
			var lowPower = QueueTimeCA.LowPower(player);
			var keepHarvester = RefreshHarvesterCounts() && harvestersLive <= 0;

			ProductionQueue best = null;
			ProductionItem bestHead = null;
			ActorInfo bestMcv = null;
			var bestPaid = 0;
			foreach (var queue in queues)
			{
				var head = queue is IHasParallelQueueSlots ? null : queue.CurrentItem();
				if (head == null || head.Done || types.Contains(head.Item) || PaygoPendingOf(queue) > 0
					|| (keepHarvester && harvesterModule.Info.HarvesterTypes.Contains(head.Item)))
					continue;

				var mcv = queue.BuildableItems().Where(b => types.Contains(b.Name)).OrderBy(b => Cost(queue, b)).ThenBy(b => b.Name, StringComparer.Ordinal).FirstOrDefault();
				if (mcv == null)
					continue;

				var paid = head.TotalCost - head.RemainingCost;
				if (!YardRecoveryCA.CancelHead(QueueTimeCA.ItemTicks(queue, head, lowPower), wait, bank, paid, Cost(queue, mcv)) || (best != null && paid >= bestPaid))
					continue;

				best = queue;
				bestHead = head;
				bestMcv = mcv;
				bestPaid = paid;
			}

			if (best == null)
				return false;

			yardCancelTick = now;
			mcvNeeded = false; // as after a plain rebuild start: re-evaluated in 25 ticks
			mcvNeedCheckTick = now;
			mcvStartTick = now;
			YardCancelRow(best, bestHead, bestMcv.Name, bestPaid, wait);
			bot.QueueOrder(Order.StartProduction(best.Actor, bestMcv.Name, 1, false)); // not queued = behind the running item, ahead of the waiting ones
#if CAMEO_DEV_LOGGING
			SpendShadow.For(player)?.Started(this, "unit_builder", "mcv_recovery", best, bestMcv, Cost(best, bestMcv), SpendLanes.Units, SpendLane.Grow);
#endif
			bot.QueueOrder(Order.CancelProduction(best.Actor, bestHead.Item, best.AllQueued().Count(i => i.Item == bestHead.Item)));
			NotifyStarted(bestMcv.Name, best.Info.Type);
			PaygoNoteStart(best);
			AIUtils.BotDebug("AI: {0} cancelled {1} for {2}: yard and MCV are gone (yard_cancel_head_01).", player, bestHead.Item, bestMcv.Name);
			F0McvStarted(best, bestMcv.Name); // IDLE-QUEUE F0 (DEV only, [Conditional])
			return true;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void YardCancelRow(ProductionQueue queue, ProductionItem head, string mcv, int paid, int wait)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("decision", "yard_cancel_head")
				.Str("queue", queue.Info.Type)
				.Str("cancelled", head.Item)
				.Str("mcv", mcv)
				.Int("refund", paid)
				.Int("head_ticks", QueueTimeCA.ItemTicks(queue, head, QueueTimeCA.LowPower(player)))
				.Int("wait", wait)
				.Int("bank", CashLedger.Bank(playerResources)));
#endif
		}

#if CAMEO_DEV_LOGGING
		int nextYardPowerTick;
#endif

		// DEV only: every 250 ticks the power balance and the slowest running item of the own queues, to prove or refute a queue frozen by low power
		// (LowPowerModifier 10000 = 100 times slower).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void YardPowerRow(ProductionQueue[] queues)
		{
#if CAMEO_DEV_LOGGING
			var now = world.WorldTick;
			if (now < nextYardPowerTick || decisionHub?.Decisions.Enabled != true)
				return;

			nextYardPowerTick = now + 250;
			var power = player.PlayerActor.TraitOrDefault<PowerManager>();
			var lowPower = QueueTimeCA.LowPower(player);
			ProductionQueue slow = null;
			var slowTicks = -1;
			foreach (var queue in queues)
			{
				var head = queue.CurrentItem();
				if (head == null || head.Done)
					continue;

				var ticks = QueueTimeCA.ItemTicks(queue, head, lowPower);
				if (ticks <= slowTicks)
					continue;

				slow = queue;
				slowTicks = ticks;
			}

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("decision", "yard_power")
				.Int("provided", power?.PowerProvided ?? -1)
				.Int("drained", power?.PowerDrained ?? -1)
				.Bool("low_power", lowPower)
				.Bool("yard_dead", yardDead)
				.Bool("mcv_needed", mcvNeeded)
				.Bool("cash_hold", yardHold && yardHoldTick >= now - 25)
				.Int("bank", CashLedger.Bank(playerResources))
				.Str("slow_queue", slow?.Info.Type ?? "none")
				.Str("slow_item", slow?.CurrentItem().Item ?? "none")
				.Int("slow_ticks", slowTicks)
				.Int("slow_modifier", slow?.Info.LowPowerModifier ?? -1));
#endif
		}
	}
}
