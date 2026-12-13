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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// R1 (Orchestrator triage 84fa7c38 + addendum dfa3cb50 section 4): the ONE reading of a queued production item for every bot reader (ProdCap01, PowerArbiter and, later, M8).
	/// A pure static reader: no tick, no order, no state, no decision of its own; the callers keep deciding. ExpansionDefenceRecovery is NOT a reader on purpose: it compares
	/// the engine's RemainingTime as a progress KEY (equality only), and the key must stay constant for an unstarted item, whereas the real build time moves with modifiers.
	///
	/// Progress is not a forecast. A change of any forecast value (the build-time modifiers read through GetBuildTime, the parallel share, low power) moves the numbers without any
	/// build progress, so no caller may treat it as progress: progress is a change of Started, Done, RemainingCost or ResourcesPaid, read from the engine fields. A parallel queue
	/// is not read here either: ClassicParallelProductionQueue.RemainingTimeActual indexes its penalty table with the number of running items minus 1, which is -1 when every item is
	/// paused or done, but this class uses GetBuildTime and the item's own fields only, and that engine path is not reachable in the loaded content (its only use in the rules is
	/// commented out; StarportBatchProductionQueue overrides RemainingTimeActual), so there is no engine change (R1-PAR classification, Code Monkey).
	///
	/// Why it exists. The engine constructs a ProductionItem with RemainingTime = TotalTime = 1 and only sets the real build time on the item's first Tick as the head of its
	/// queue (engine ProductionQueue.cs, ProductionItem ctor and Tick). Until then the item reads as a one-tick job, and the engine's own cost formula
	/// (RemainingTime == 1 means "pay everything that is left") does not apply to it: its first Tick draws NOTHING, because the item takes its real time first and the expected
	/// remaining cost is then the full cost. Three readers tripped over the placeholder; QueueTimeCA (S20-R1) already fixed the tick reading for two others and is reused here.
	///
	/// The states (QueuePhase): Waiting (queue disabled or not the head), Unstarted (head, will take its real time and pay nothing on its first frame), Running, Paused,
	/// PaymentStalled (head, the cash this frame draws is not in the bank), Ready (finished, waits for placement) and DeliveryBlocked (Ready and the caller knows it cannot be
	/// delivered). Low power is not a phase: it scales the remaining ticks (QueueTimeCA.LowPowerScaled), as the engine scales a started item.
	/// </summary>
	public static class QueueForecastCA
	{
		public enum QueuePhase : byte
		{
			Waiting,
			Unstarted,
			Running,
			Paused,
			PaymentStalled,
			Ready,
			DeliveryBlocked,
		}

		/// <param name="Phase">What the item is doing now.</param>
		/// <param name="TotalTicks">The build time in ticks: the item's own once started, the queue's real build time before (never the placeholder 1, unless the item really builds in one tick or is instant).</param>
		/// <param name="RemainingTicks">The finish reading of QueueTimeCA.ItemTicks (started: the queue's RemainingTimeActual; unstarted: the full time), low power included.</param>
		/// <param name="FrameCost">The cash the engine's next Tick draws for this item on a pay-as-you-go queue (0 for the first frame of an unstarted item with a real build time).</param>
		public readonly record struct Forecast(QueuePhase Phase, int TotalTicks, int RemainingTicks, long FrameCost)
		{
			/// <summary>The head will progress on its next Tick: it is neither paused, nor finished, nor short of the cash that Tick draws.</summary>
			public bool CanAdvance => Phase == QueuePhase.Unstarted || Phase == QueuePhase.Running;
		}

		// ---- pure rules (tested) ----

		/// <summary>The build time of an item in ticks: its own TotalTime once started, else the queue's real build time; at least 1 (the engine keeps 1 for an instant item).</summary>
		public static int TotalTicks(bool started, int totalTime, int buildTime) => started ? Math.Max(1, totalTime) : Math.Max(1, buildTime);

		/// <summary>
		/// The cash the engine's next ProductionItem.Tick draws on a pay-as-you-go queue (RemainingCost minus the expected remaining cost). An UNSTARTED item first takes its real
		/// build time (RemainingTime = TotalTime = buildTime, kept 1 when buildTime is 0 or 1), so its expected remaining cost is the full cost on a real build time: nothing
		/// is drawn on its first frame. RemainingTime == 1 is the LAST tick of a started item (pay what is left), or an instant or one-tick item. Widened to long: the engine's own
		/// product TotalCost * RemainingTime is int.
		/// </summary>
		public static long FrameCost(bool started, int totalCost, int remainingCost, int totalTime, int remainingTime, int buildTime)
		{
			var total = started ? totalTime : Math.Max(1, buildTime);
			var remaining = started ? remainingTime : total;
			var expectedRemainingCost = remaining == 1 ? 0L : (long)totalCost * remaining / Math.Max(1, total);
			return remainingCost - expectedRemainingCost;
		}

		/// <summary>
		/// Whether the head of a queue can progress on its next Tick: the queue is enabled, the item is the head, not paused, not finished, and the bank covers what the Tick draws
		/// (pay-up-front queues: a started item has paid; an unstarted one needs the full remaining cost).
		/// Individual eligibility, not simultaneous: each item of a parallel queue is asked on its own against the same bank.
		/// </summary>
		public static bool CanAdvance(bool queueEnabled, bool isHead, bool paused, bool done, bool payUpFront, bool started, int remainingCost, long frameCost, long bank)
		{
			if (!queueEnabled || !isHead || paused || done)
				return false;

			return payUpFront ? started || remainingCost <= bank : frameCost <= bank;
		}

		/// <summary>
		/// LANE-IDLE-03: a started pay-as-you-go item is payment-stalled when this frame's draw is not in the bank (the CanPayNow test the engine's Tick faces).
		/// Pay-up-front queues drew at the start, so nothing is stalled there. Head-independent on purpose: each started slot of a parallel queue draws its own installment.
		/// </summary>
		public static bool PaymentStalled(bool payUpFront, bool started, long frameCost, long bank) =>
			!payUpFront && started && !CashLedger.CanPayNow(bank, frameCost);

		/// <summary>The phase of an item from the facts above. A finished item is Ready (or DeliveryBlocked when the caller knows it cannot be delivered), whatever else holds.</summary>
		public static QueuePhase Classify(bool queueEnabled, bool isHead, bool started, bool paused, bool done, bool deliveryBlocked, bool canAdvance)
		{
			if (done)
				return deliveryBlocked ? QueuePhase.DeliveryBlocked : QueuePhase.Ready;

			if (paused)
				return QueuePhase.Paused;

			if (!queueEnabled || !isHead)
				return QueuePhase.Waiting;

			if (!canAdvance)
				return QueuePhase.PaymentStalled;

			return started ? QueuePhase.Running : QueuePhase.Unstarted;
		}

		// ---- adapters over the engine objects (the only place that touches ProductionQueue / ProductionItem) ----

		static int BuildTimeOf(ProductionQueue queue, ProductionItem item) => item.Started ? 0 : queue.GetBuildTime(item.ActorInfo, item.BuildableInfo);

		/// <summary>The build time in ticks of an item, the real one before it starts (ProdCap01's rate).</summary>
		public static int TotalTicks(ProductionQueue queue, ProductionItem item) => TotalTicks(item.Started, item.TotalTime, BuildTimeOf(queue, item));

		/// <summary>Whether `item` can progress on its next Tick given `bank` (cash and resources) (PowerArbiter.QueueHeadCanStart).</summary>
		public static bool CanAdvance(ProductionQueue queue, ProductionItem item, long bank)
		{
			var payUpFront = queue.Info.PayUpFront;
			var frameCost = payUpFront ? 0L : FrameCost(item.Started, item.TotalCost, item.RemainingCost, item.TotalTime, item.RemainingTime, BuildTimeOf(queue, item));
			return CanAdvance(queue.Enabled, queue.CurrentItem() == item, item.Paused, item.Done, payUpFront, item.Started, item.RemainingCost, frameCost, bank);
		}

		/// <summary>
		/// LANE-IDLE-03 (the one parallel-aware reader for the lane-idle test; replaces UnitBuilderBotModuleCA.PayStall and the CashLedger installment helpers).
		/// Counts every started item that is neither done nor paused, head or not, and stalls each one whose frame draw is not in the bank. Pay-up-front queues count nothing.
		/// Read from the item's fields now: no state across ticks.
		/// </summary>
		public static PayStallCount PayStall(ProductionQueue queue, long bank)
		{
			if (queue.Info.PayUpFront)
				return default;

			var started = 0;
			var stalled = 0;
			foreach (var item in queue.AllQueued())
			{
				if (!item.Started || item.Done || item.Paused)
					continue;

				started++;
				var frameCost = FrameCost(true, item.TotalCost, item.RemainingCost, item.TotalTime, item.RemainingTime, BuildTimeOf(queue, item));
				if (PaymentStalled(false, true, frameCost, bank))
					stalled++;
			}

			return new PayStallCount(started, stalled);
		}

		/// <summary>The whole reading of one item (M8 and the diagnostics); the three readers above use the narrow adapters.</summary>
		public static Forecast Read(ProductionQueue queue, ProductionItem item, long bank, bool lowPower, bool deliveryBlocked = false)
		{
			var buildTime = BuildTimeOf(queue, item);
			var payUpFront = queue.Info.PayUpFront;
			var isHead = queue.CurrentItem() == item;
			var frameCost = payUpFront ? 0L : FrameCost(item.Started, item.TotalCost, item.RemainingCost, item.TotalTime, item.RemainingTime, buildTime);
			var canAdvance = CanAdvance(queue.Enabled, isHead, item.Paused, item.Done, payUpFront, item.Started, item.RemainingCost, frameCost, bank);
			var phase = Classify(queue.Enabled, isHead, item.Started, item.Paused, item.Done, deliveryBlocked, canAdvance);
			return new Forecast(phase, TotalTicks(item.Started, item.TotalTime, buildTime), QueueTimeCA.ItemTicks(queue, item, lowPower), frameCost);
		}
	}
}
