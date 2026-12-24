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
		bool prodCapFactoryShort;
		bool prodCapLogged;
		// A' (DESIGN_02 §3): log-only fields carried on the existing prod_cap line. Observation only.
		int prodCapShortSince = -1;
		int prodCapIdle;
		string prodCapAccepted = "none";
		int prodCapAcceptedTick = -1;
			// C2 (DESIGN_05 section 2): idle unit queues from the last scan, the first-seen tick of each feasible idle queue, the unit builder (for the cap guard),
			// and the log-only prod_cap fields (idle_queue_*, candidate_refusal).
			readonly List<ProductionQueue> prodCapIdleQueues = new();
			readonly Dictionary<ProductionQueue, int> prodCapIdleSince = new();
			UnitBuilderBotModuleCA prodCapUnitBuilder;
			int prodCapIdleAge;
			string prodCapIdleUnit = "";
			long prodCapIdleCost;
			string prodCapRefusal = "";
			bool prodCapAnyVetoed;
			int prodCapCounted;
			readonly Dictionary<ProductionQueue, int> prodCapSeen = new();
			string prodCapLoggedRefusal = "";

		bool ProdCapOn => baseBuilder.ProdCapArmed && !ablateProdCap.Off(player, AblationIds.ProdCap01);

		/// <summary>Whether production capacity is short for this sweep's snapshot. False on a defence queue and with the row off (nothing is read then).</summary>
		bool ProdCapShort(BaseBuildSnapshot snapshot)
		{
			prodCapShortSweep = false;
			prodCapFactoryShort = false;
			// C2: the idle-veto state restarts after a row-off or defence sweep (the early return below is unchanged).
			if (snapshot.DefenceQueue || !ProdCapOn)
				prodCapIdleSince.Clear();
			if (snapshot.DefenceQueue || !ProdCapOn)
				return false;

			if (!prodCapKnobsResolved)
			{
				prodCapKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				prodCapUnitBuilder = player.PlayerActor.TraitsImplementing<UnitBuilderBotModuleCA>().FirstEnabledTraitOrDefault();
				prodCapUnitQueues = prodCapUnitBuilder?.Info.UnitQueues;
				prodCapKnobsResolved = true;
			}

			if (prodCapUnitQueues == null || prodCapUnitQueues.Length == 0)
				return false;

			var reserve = CashLedger.BuildingReserve(BaseBuildStage.S8ProductionCycle, snapshot.ProductionCashReserve, snapshot.ReserveLean);
			// M8 B5 F3 (design 5.1): the S8 tier reserve is not read on the armed path, so the capacity trigger's bank term keeps no reserve when S8 is armed.
			var shortReserve = CashLedger.Has(snapshot.Paygo, BaseBuildStage.S8ProductionCycle) ? 0 : reserve;
			var now = world.WorldTick;
			if (now - (long)prodCapScanTick >= ProdCapScanTicks)
			{
				prodCapScanTick = now;
				prodCapBusy = 0;
				prodCapIdle = 0;
				prodCapIdleQueues.Clear();
				richBankQueues.Clear();
				prodCapRateMilli = 0;
				foreach (var q in AIUtils.SharedQueues(world))
				{
					if (q.Actor.Owner != player || !q.Trait.Enabled || Array.IndexOf(prodCapUnitQueues, q.Trait.Info.Type) < 0)
						continue;

					var item = q.Trait.CurrentItem();
					RichBankNote(q.Trait, item);
					if (item == null)
					{
						prodCapIdle++;
						prodCapIdleQueues.Add(q.Trait);
						continue;
					}

					prodCapBusy++;
					// R1: an unstarted head still has the engine placeholder TotalTime = 1; rate it by its real build time (QueueForecastCA).
					prodCapRateMilli += ProdCapCA.RateMilli(item.TotalCost, QueueForecastCA.TotalTicks(q.Trait, item));
				}
				if (LostProducerOn)
					baseBuilder.ProducerHistory.NoteRates(richBankQueues);
				FeasibleIdleCensus(snapshot.Bank, reserve, now);
			}

			var b = baseBuilder.Info;
			var horizon = RefineryLearn.Resolve(prodCapKnobs, ProdCapCA.HorizonKnob, Math.Clamp(b.ProdCapHorizonTicks, ProdCapCA.MinHorizon, ProdCapCA.MaxHorizon),
				ProdCapCA.MinHorizon, ProdCapCA.MaxHorizon);
			var surplus = RefineryLearn.Resolve(prodCapKnobs, ProdCapCA.SurplusKnob, Math.Clamp(b.ProdCapSurplusPermille, ProdCapCA.MinSurplus, ProdCapCA.MaxSurplus),
				ProdCapCA.MinSurplus, ProdCapCA.MaxSurplus);
			var spendable = ProdCapCA.Spendable(prodCapRateMilli, horizon);
			// C2 (DESIGN_05 section 2): the feasible-idle census, the veto, and the unit-cap guard. wouldBeShort is the factory branch (no idle queue counted).
			var capReached = prodCapUnitBuilder != null && prodCapUnitBuilder.IdleAtLimit;
			var wouldBeShort = ProdCapCA.Short(true, snapshot.Bank, shortReserve, prodCapBusy, 0, spendable, surplus);
			var capBlocks = capReached && wouldBeShort;
			prodCapFactoryShort = wouldBeShort && !capReached; // RICH-BANK-01: the bank test alone, without the idle-queue veto
			prodCapShortSweep = !capBlocks && ProdCapCA.Short(true, snapshot.Bank, shortReserve, prodCapBusy, ProdCapCA.CountedFeasibleIdle(capReached, prodCapCounted), spendable, surplus);
#if CAMEO_DEV_LOGGING
			baseBuilder.LearnProdCapLook(snapshot.Bank, shortReserve, spendable, surplus, horizon,
				prodCapBusy > 0 && !capReached && prodCapCounted == 0, prodCapIdleQueues);
#endif
			prodCapRefusal = capBlocks ? "unit_cap" : prodCapShortSweep && prodCapAnyVetoed ? "idle_not_filled" : "";
			ProdCapLog(snapshot.Bank, reserve, spendable, horizon, surplus);
			return prodCapShortSweep;
		}

		/// <summary>A' (DESIGN_02 §3): producers (ProductionInfo) with an in-flight start, from the same in-flight counts the planner reads. Observation only.</summary>
		int PendingProducers() =>
			baseBuilder.BuildingsBeingProduced?.Count(kv => kv.Value > 0 && world.Map.Rules.Actors.TryGetValue(kv.Key, out var info) && info.HasTraitInfo<ProductionInfo>()) ?? 0;

		// C2 (DESIGN_05 section 2): a feasible idle queue is enabled, idle, and holds a buildable unit costing no more than the budget (bank above the reserve).
		// A feasible queue first seen at a tick stays unfilled for IdleVetoTicks and is then vetoed (not counted). Sets the fields of the oldest feasible queue.
		// Runs once per scan, not per sweep. Sets prodCapCounted (feasible, non-vetoed); the caller applies the unit-cap guard. Own queues only; the veto state is rebuilt from the queues seen now.
		void FeasibleIdleCensus(long bank, long reserve, int now)
		{
			// M8 B5 (V1, design 01 section 5.4; Fable F3): with the unit pass armed (B6, which pays every unit start from the live bank) and S8-S10 armed (B5), a feasible
			// queue is one that holds any buildable unit. Either switch off keeps the budget as today. The idle veto stays.
			var budget = baseBuilder.UnitAdmissionB6On && baseBuilder.StageAdmissionB5On ? long.MaxValue : bank - Math.Max(0, reserve);
			prodCapSeen.Clear();
			int feasible = 0, counted = 0;
			prodCapIdleAge = 0;
			prodCapIdleUnit = "";
			prodCapIdleCost = 0;
			prodCapAnyVetoed = false;

			foreach (var pq in prodCapIdleQueues)
			{
				if (pq.CurrentItem() != null)
					continue;

				ActorInfo cheapest = null;
				long cheapestCost = long.MaxValue;
				foreach (var b in pq.BuildableItems())
				{
					var cost = baseBuilder.CashReserveRemovalOn ? baseBuilder.ProductionCost(pq, b) : b.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
					var affordable = baseBuilder.CashReserveRemovalOn ? CashLedger.AdmitWithoutSaving(pq, b, bank, cost) : cost <= budget;
					if (affordable && cost < cheapestCost)
					{
						cheapest = b;
						cheapestCost = cost;
					}
				}

				if (cheapest == null)
					continue;

				var since = prodCapIdleSince.TryGetValue(pq, out var first) ? first : now;
				prodCapSeen[pq] = since;
				feasible++;
				var vetoed = ProdCapCA.Vetoed(since, now, ProdCapCA.IdleVetoTicks);
				if (vetoed)
					prodCapAnyVetoed = true;
				else
					counted++;

				var age = now - since;
				if (feasible == 1 || age > prodCapIdleAge)
				{
					prodCapIdleAge = age;
					prodCapIdleUnit = cheapest.Name;
					prodCapIdleCost = cheapestCost;
				}
			}

			prodCapIdleSince.Clear();
			foreach (var kv in prodCapSeen)
				prodCapIdleSince[kv.Key] = kv.Value;
			prodCapCounted = counted;
		}

		// Decision log, change-only (short on / short off): the USER can see when and why the bot adds production. Observation only.
		void ProdCapLog(long bank, long reserve, long spendable, int horizon, int surplus)
		{
			if (prodCapShortSweep == prodCapLogged && prodCapRefusal == prodCapLoggedRefusal)
				return;

			bool wasShort = prodCapLogged;
			prodCapLogged = prodCapShortSweep;
			prodCapLoggedRefusal = prodCapRefusal;
			// C5: capacity_short_since moves only when the short flag flips, not on a refusal-only write.
			if (prodCapShortSweep != wasShort)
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
				.Int("accepted_tick", prodCapAcceptedTick)
					.Int("idle_queue_age", prodCapIdleAge)
					.Str("idle_queue_unit", prodCapIdleUnit)
					.Long("idle_queue_cost", prodCapIdleCost)
					.Str("candidate_refusal", prodCapRefusal));
		}
	}
}
