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
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PROD-CAP-01 (row prod_cap_01, FIX_PLAN_20261209B F2): the wiring of ProdCapCA into the staged planner. Once per ProdCapScanTicks the own unit queues are read
	// (the unit builder's UnitQueues list: current item cost over build time); the snapshot then carries ProdCapShort and the walk uses BaseBuildTiersCA.ProdCapOrder.
	// Own state only. One scan of the player's production queues per ProdCapScanTicks, never per sweep.
	partial class BaseBuilderQueueManagerCA
	{
		/// <summary>Ticks between two reads of the unit queues (the answer changes at the pace of a unit build, not of a tick).</summary>
		const int ProdCapScanTicks = 25;

		AblationLatch ablateProdCap;
		IBotLearnedKnobs prodCapKnobs;
		bool prodCapKnobsResolved;
		string[] prodCapUnitQueues;
		int prodCapScanTick = int.MinValue;
		int prodCapBusy;
		long prodCapRateMilli;
		bool prodCapShortSweep;
		bool prodCapLogged;
		// A' (DESIGN_02 §3): log-only fields carried on the existing prod_cap line. Observation only.
		int prodCapShortSince = -1;
		int prodCapIdle;
		string prodCapAccepted = "none";
		int prodCapAcceptedTick = -1;

		bool ProdCapOn => baseBuilder.ProdCapArmed && !ablateProdCap.Off(player, AblationIds.ProdCap01);

		/// <summary>Whether production capacity is short for this sweep's snapshot. False on a defence queue and with the row off (nothing is read then).</summary>
		bool ProdCapShort(BaseBuildSnapshot snapshot)
		{
			prodCapShortSweep = false;
			if (snapshot.DefenceQueue || !ProdCapOn)
				return false;

			if (!prodCapKnobsResolved)
			{
				prodCapKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				prodCapUnitQueues = player.PlayerActor.TraitsImplementing<UnitBuilderBotModuleCA>().FirstEnabledTraitOrDefault()?.Info.UnitQueues;
				prodCapKnobsResolved = true;
			}

			if (prodCapUnitQueues == null || prodCapUnitQueues.Length == 0)
				return false;

			var now = world.WorldTick;
			if (now - (long)prodCapScanTick >= ProdCapScanTicks)
			{
				prodCapScanTick = now;
				prodCapBusy = 0;
				prodCapIdle = 0;
				prodCapRateMilli = 0;
				foreach (var q in world.ActorsWithTrait<ProductionQueue>())
				{
					if (q.Actor.Owner != player || !q.Trait.Enabled || Array.IndexOf(prodCapUnitQueues, q.Trait.Info.Type) < 0)
						continue;

					var item = q.Trait.CurrentItem();
					if (item == null)
						prodCapIdle++;
					if (item == null)
						continue;

					prodCapBusy++;
					prodCapRateMilli += ProdCapCA.RateMilli(item.TotalCost, item.TotalTime);
				}
			}

			var b = baseBuilder.Info;
			var horizon = RefineryLearn.Resolve(prodCapKnobs, ProdCapCA.HorizonKnob, Math.Clamp(b.ProdCapHorizonTicks, ProdCapCA.MinHorizon, ProdCapCA.MaxHorizon),
				ProdCapCA.MinHorizon, ProdCapCA.MaxHorizon);
			var surplus = RefineryLearn.Resolve(prodCapKnobs, ProdCapCA.SurplusKnob, Math.Clamp(b.ProdCapSurplusPermille, ProdCapCA.MinSurplus, ProdCapCA.MaxSurplus),
				ProdCapCA.MinSurplus, ProdCapCA.MaxSurplus);
			var reserve = CashLedger.BuildingReserve(BaseBuildStage.S8ProductionCycle, snapshot.ProductionCashReserve, snapshot.ReserveLean);
			var spendable = ProdCapCA.Spendable(prodCapRateMilli, horizon);
			// C2 feasible-idle census is not wired yet (DESIGN_05 section 2): 0 keeps the result identical to the pre-C2 rule.
			prodCapShortSweep = ProdCapCA.Short(true, snapshot.Bank, reserve, prodCapBusy, 0, spendable, surplus);
			ProdCapLog(snapshot.Bank, reserve, spendable, horizon, surplus);
			return prodCapShortSweep;
		}

		/// <summary>A' (DESIGN_02 §3): producers (ProductionInfo) with an in-flight start, from the same in-flight counts the planner reads. Observation only.</summary>
		int PendingProducers() =>
			baseBuilder.BuildingsBeingProduced?.Count(kv => kv.Value > 0 && world.Map.Rules.Actors.TryGetValue(kv.Key, out var info) && info.HasTraitInfo<ProductionInfo>()) ?? 0;

		// Decision log, change-only (short on / short off): the USER can see when and why the bot adds production. Observation only.
		void ProdCapLog(long bank, long reserve, long spendable, int horizon, int surplus)
		{
			if (prodCapShortSweep == prodCapLogged)
				return;

			prodCapLogged = prodCapShortSweep;
			prodCapShortSince = prodCapShortSweep ? world.WorldTick : -1;
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", "prod_cap")
				.Str("reason", prodCapShortSweep ? "capacity_short" : "capacity_ok")
				.Str("queue", Category)
				.Int("bank", (int)Math.Min(int.MaxValue, bank))
				.Int("reserve", (int)Math.Min(int.MaxValue, reserve))
				.Int("spendable", (int)Math.Min(int.MaxValue, spendable))
				.Int("busy_queues", prodCapBusy)
				.Int("horizon", horizon)
				.Int("surplus_permille", surplus)
				.Int("capacity_short_since", prodCapShortSweep ? prodCapShortSince : -1)
				.Int("idle_queues", prodCapIdle)
				.Int("pending_producers", PendingProducers())
				.Long("unpaid_commitments", SpendCommitmentsCA.UnpaidQueued(world, player))
				.Str("accepted_order", prodCapAccepted)
				.Int("accepted_tick", prodCapAcceptedTick));
		}
	}
}
