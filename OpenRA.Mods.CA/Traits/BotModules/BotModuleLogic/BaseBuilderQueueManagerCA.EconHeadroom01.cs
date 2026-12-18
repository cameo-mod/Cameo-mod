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

namespace OpenRA.Mods.CA.Traits
{
	// PROD-OPENER-01 (USER 12-18: production too slow and too little early; 12-17 NW: army ~10k, bank 15-19k unspent; row econ_headroom_01). The inputs of the production
	// headroom, read inside the economy state's own sample (EconStateUpdate: one pass over the own unit queues per SampleTicks, no new scan). The decision is the pure rule in
	// EconStateCA (HeadroomOpens / HeadroomHolds); the state machine stays the only owner of whether growth opens. Nothing is ordered or reserved here.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateEconHeadroom;
		readonly BotDecisionReasonTracker econHeadroomLog = new("production_headroom");
		readonly Dictionary<string, long> econHeadroomTypeRates = new(StringComparer.Ordinal);
		long econHeadroomRateMilli;
		int econHeadroomBusy;
		int econHeadroomPending;

		bool EconHeadroomOn => EconStateOn && baseBuilder.EconHeadroomArmed && !ablateEconHeadroom.Off(player, AblationIds.EconHeadroom01);

		/// <summary>
		/// What the busy unit queues spend per 1000 ticks (cost over build time of the current item, ProdCapCA.RateMilli: one definition for the capacity trigger and the headroom),
		/// how many are busy, the production buildings started and not yet standing, and the bank horizon (the prod_cap.horizon_ticks knob). Default (no reading) with the row off.
		/// </summary>
		EconStateCA.HeadroomInput EconHeadroomRead(EconStateCA.Policy policy)
		{
			econHeadroomTypeRates.Clear();
			econHeadroomRateMilli = 0;
			econHeadroomBusy = 0;
			econHeadroomPending = 0;
			if (!EconHeadroomOn || econUnitQueues == null || econUnitQueues.Length == 0)
				return default;

			foreach (var q in AIUtils.SharedQueues(world))
			{
				if (q.Actor.Owner != player || !q.Trait.Enabled || Array.IndexOf(econUnitQueues, q.Trait.Info.Type) < 0)
					continue;

				var item = q.Trait.CurrentItem();
				if (item == null)
					continue;

				var rate = ProdCapCA.RateMilli(item.TotalCost, QueueForecastCA.TotalTicks(q.Trait, item));
				econHeadroomRateMilli += rate;
				econHeadroomBusy++;
				econHeadroomTypeRates[q.Trait.Info.Type] = (econHeadroomTypeRates.TryGetValue(q.Trait.Info.Type, out var have) ? have : 0) + rate;
			}

			econHeadroomPending = PendingProducers();
			var horizon = RefineryLearn.Resolve(econKnobs, ProdCapCA.HorizonKnob, Math.Clamp(baseBuilder.Info.ProdCapHorizonTicks, ProdCapCA.MinHorizon, ProdCapCA.MaxHorizon),
				ProdCapCA.MinHorizon, ProdCapCA.MaxHorizon);
			return new EconStateCA.HeadroomInput(econHeadroomRateMilli, econHeadroomBusy, econHeadroomPending, horizon, policy.HeadroomPendingWeightPermille);
		}

		// DEV only (the decision sink is off in a release build): the headroom verdict of each full window, written on a change and once per 300 ticks while it holds.
		void EconHeadroomLogRow(EconStateCA.Policy policy, EconStateCA.Reading reading, int now)
		{
			if (policy.HeadroomEnterPermille <= 0 || !reading.FullWindow)
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var verdict = EconStateCA.HeadroomOpens(policy, reading, now) ? "open" : EconStateCA.HeadroomHolds(policy, reading) ? "hold" : "closed";
			var line = econHeadroomLog.Note(now, "base_builder", Array.IndexOf(world.Players, player), verdict);
			if (line == null)
				return;

			sink.Commit(line.Long("income", reading.Income).Long("bank", CashLedger.Bank(playerResources)).Long("supply", reading.HeadroomSupply).Long("capacity", reading.HeadroomCapacity)
				.Int("enter_permille", policy.HeadroomEnterPermille).Int("exit_permille", policy.HeadroomExitPermille).Int("pending_producers", econHeadroomPending)
				.Int("busy_queues", econHeadroomBusy).Long("rate_milli", econHeadroomRateMilli).Bool("queues_busy", reading.AllQueuesBusy)
				.Str("type_rates", string.Join(";", econHeadroomTypeRates.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value)))
				.Str("state", baseBuilder.EconMachine.Current.State.ToString()));
		}
	}
}
