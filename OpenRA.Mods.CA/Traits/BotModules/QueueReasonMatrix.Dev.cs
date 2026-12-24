#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// One small value per owner, no per-queue dictionary or traversal. Every row is
	// explicitly partial; a missing suppression/terminal row never proves zero loss.
	struct QueueReasonBudget
	{
		const int MaxRowsPerTick = 32;
		int tick;
		int admitted;
		int suppressed;
		bool initialized;

		public bool Admit(int now, out int priorSuppressed, out int priorTick)
		{
			priorSuppressed = 0;
			priorTick = tick;
			if (!initialized || tick != now)
			{
				priorSuppressed = suppressed;
				tick = now;
				admitted = 0;
				suppressed = 0;
				initialized = true;
			}

			if (admitted >= MaxRowsPerTick)
			{
				if (suppressed < int.MaxValue)
					suppressed++;
				return false;
			}

			admitted++;
			return true;
		}

		public int Drain(out int suppressedTick)
		{
			suppressedTick = tick;
			var pending = suppressed;
			suppressed = 0;
			return pending;
		}
	}

	public partial class UnitBuilderBotModuleCA
	{
		QueueReasonBudget unitReasonBudget;

		void QueueReasonFlush()
		{
			if (!Info.QueueReasonMatrix || !DecisionLogOn)
				return;

			var suppressed = unitReasonBudget.Drain(out var suppressedTick);
			if (suppressed > 0)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("queue_reason_suppressed", world.WorldTick, ModuleId)
					.Int("seat", DecisionSeat).Int("count", suppressed).Int("first_tick", suppressedTick).Int("last_tick", suppressedTick)
					.Bool("count_saturated", suppressed == int.MaxValue).Str("coverage", "partial"));
		}
		void QueueReasonObserve(ProductionQueue queue, string source, string reason,
			string unit, int cost, int refused, bool sampled, bool forced)
		{
			if (!Info.QueueReasonMatrix || !DecisionLogOn)
				return;

			var now = world.WorldTick;
			if (!unitReasonBudget.Admit(now, out var suppressed, out var suppressedTick))
				return;

			if (suppressed > 0)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("queue_reason_suppressed", now, ModuleId)
					.Int("seat", DecisionSeat).Int("count", suppressed).Int("first_tick", suppressedTick).Int("last_tick", suppressedTick).Bool("count_saturated", suppressed == int.MaxValue).Str("coverage", "partial"));

			// Use an already-created F0 tally if present; never enumerate traits for
			// the receipt. -1 means unknown rather than a guessed occurrence.
			var occurrence = -1;
			if (queue != null && f0Tallies.TryGetValue(queue, out var tally))
				occurrence = tally.Occurrence;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("queue_reason", now, ModuleId)
				.Int("seat", DecisionSeat).Str("source", source).Str("reason", reason)
				.Str("coverage", "partial").Str("visit", "unknown").Str("unsampled", "unknown_unsampled")
				.Str("queue", queue?.Info.Type).Long("factory_id", queue == null ? -1L : queue.Actor.ActorID)
				.Int("occurrence", occurrence).Bool("sampled", sampled).Bool("forced", forced)
				.Str("unit", unit).Int("cost", cost).Bool("cost_known", unit != null && cost >= 0)
				.Int("refused", refused));
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
		QueueReasonBudget baseReasonBudget;

		void QueueReasonBase(IBotDecisionSink sink, ProductionQueue queue, string reason, string gate, int bank)
		{
			if (!baseBuilder.Info.QueueReasonMatrix)
				return;

			if (sink == null || !sink.Enabled)
				return;

			var now = world.WorldTick;
			if (!baseReasonBudget.Admit(now, out var suppressed, out var suppressedTick))
				return;

			var seat = Array.IndexOf(world.Players, player);
			if (suppressed > 0)
				sink.Commit(BotDecisionLine.Begin("queue_reason_suppressed", now, "base_builder")
					.Int("seat", seat).Int("count", suppressed).Int("first_tick", suppressedTick).Int("last_tick", suppressedTick).Bool("count_saturated", suppressed == int.MaxValue).Str("coverage", "partial"));
			sink.Commit(BotDecisionLine.Begin("queue_reason", now, "base_builder")
				.Int("seat", seat).Str("source", "base_empty_classification").Str("reason", reason)
				.Str("gate", gate).Str("coverage", "partial").Str("visit", "unknown").Str("unsampled", "basebuilder_path_unobserved")
				.Str("queue", Category).Long("factory_id", queue == null ? -1L : queue.Actor.ActorID)
				.Int("occurrence", -1).Int("bank", bank));
		}
	}
}
#endif