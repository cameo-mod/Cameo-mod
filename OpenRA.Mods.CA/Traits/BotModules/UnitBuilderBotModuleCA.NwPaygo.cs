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
	// NW-REGRESS-01 fix 1 (USER 11-28; rows unit_afford_weight, harv_paygo, mcv_paygo; each off in code, armed in the generic yaml block, own ablation row, classic byte-identical).
	// Cause (NW r_04: 12 Hard seats asked for an expansion MCV 13-33 times, one was ever queued): every unit order passed afford + reserve at the FULL price, so a 4650-4920 MCV never
	// met a bank of 0-1200 and expensive units never met a poor bank either; the bots built only the cheap ones.
	//   unit_afford_weight: no unit is excluded for its price. The afford, reserve and depth gates read cost 0 (the flat reserve line and the unpaid-queue overhang stay: they are not a price test);
	//     instead a candidate whose price is at most the bank left this pass gets its roll weight times the affordable multiplier, as the LAST step on the weights.
	//   harv_paygo: a harvester is always built (no bank minimum on the HARV-01 target path; a waiting harvester request starts before the pause votes, with no price, reserve or share test).
	//     HarvesterOverCap stays (the Orchestrator's ruling).
	//   mcv_paygo: a construction-MCV request starts before the pause votes: a REBUILD (no yard) always, an EXPANSION only with the expansion cash (counted as 1000 credits) in hand at that moment (MCV-PAYGO-CASH-01: unless mcv_paygo_no_cash is armed, then the opportunity only);
	//     afterwards it builds pay-as-you-go. At most one MCV in production per bot. A harvester takes a shared free slot before the MCV.
	// The two numbers are PRIORS of learned values (4-value rule; knobs ub.afford_mult and ub.mcv_expand_cash); until the learnables registry and the IBotLearnedKnobs seam land (the LA02
	// integration commit) they are the yaml priors, clamped.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateUnitAfford, ablateHarvPaygo, ablateMcvPaygo, ablateMcvNoCash;
		bool UnitAffordOn => switchesActive && Info.UnitAffordWeight && !ablateUnitAfford.Off(player, AblationIds.UnitAffordWeight);
		bool HarvPaygoOn => switchesActive && Info.HarvPaygo && !ablateHarvPaygo.Off(player, AblationIds.HarvPaygo);
		bool McvPaygoOn => switchesActive && Info.McvPaygo && !ablateMcvPaygo.Off(player, AblationIds.McvPaygo);

		// MCV-PAYGO-CASH-01: true = the expansion admission drops the cash term (mcv_paygo_no_cash). Off in code; armed in the generic block.
		bool McvNoCashOn => switchesActive && Info.McvPaygoNoCash && !ablateMcvNoCash.Off(player, AblationIds.McvPaygoNoCash);

		// TODO(LA02, knobs ub.afford_mult / ub.mcv_expand_cash): read through IBotLearnedKnobs with the yaml prior as the fallback once the seam lands. ub.mcv_expand_cash is read only while mcv_paygo_no_cash is off (MCV-PAYGO-CASH-01).
		int AffordPercentNow() => McvPaygoCA.ClampAffordPercent(Info.UnitAffordWeightPercent);
		int McvExpansionCashNow() => Math.Max(0, Info.McvExpansionCash);

		/// <summary>The cost the unit afford, reserve and depth gates read: 0 under unit_afford_weight (the price is a weight, not a gate), otherwise the cost the caller computed.</summary>
		int UnitGateCost(int admittedCost) => UnitAffordOn ? 0 : admittedCost;

		/// <summary>The same for a whole admission (its gate cost reads 0 under unit_afford_weight; the paygo and lean flags stay for the trace).</summary>
		UnitPickArbiter.Admission UnitAdmission(UnitPickArbiter.Admission admission) => UnitAffordOn ? admission with { GateCost = 0 } : admission;

		// ---- unit_afford_weight: the weight (the last step on the roll weights) ----

		Func<double[], double[]> affordLiftCached;
		Func<double[], double[]> affordLiftCore;
		double[] affordLiftBuffer;
#if CAMEO_DEV_LOGGING
		int nextAffordLogTick;
#endif

		/// <summary>The lift the arbiter applies to the weights: the core lift (may be null) and then the affordable multiplier. Row off = the core lift itself (same delegate, same draw).</summary>
		Func<double[], double[]> ComposeAffordLift(Func<double[], double[]> core)
		{
			if (!UnitAffordOn)
				return core;

			affordLiftCore = core;
			return affordLiftCached ??= RollAffordLift;
		}

		double[] RollAffordLift(double[] weights)
		{
			var lifted = affordLiftCore != null ? affordLiftCore(weights) : weights;
			var pool = rollLiftPool;
			var queue = rollLiftQueue;
			var batch = rollCash.Batch;
			if (B6On || pool == null || queue == null || batch == null || lifted.Length != pool.Count) // B6 (addendum 07:23): no affordable multiplier on the armed path; the virtual bank never reaches a weight
				return lifted;

			var percent = AffordPercentNow();
			if (affordLiftBuffer == null || affordLiftBuffer.Length != lifted.Length)
				affordLiftBuffer = new double[lifted.Length];

			var bank = batch.BankLeft;
#if CAMEO_DEV_LOGGING
			var affordable = 0;
#endif
			for (var i = 0; i < lifted.Length; i++)
			{
				var yes = McvPaygoCA.Affordable(Cost(queue, pool[i]), bank);
#if CAMEO_DEV_LOGGING
				affordable += yes ? 1 : 0;
#endif
				affordLiftBuffer[i] = McvPaygoCA.AffordWeight(lifted[i], yes, percent);
			}

#if CAMEO_DEV_LOGGING
			if (world.WorldTick >= nextAffordLogTick)
			{
				nextAffordLogTick = world.WorldTick + 1500;
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): UNIT-AFFORD-WEIGHT queue {queue.Info.Type} x{percent}% on {affordable}/{lifted.Length} candidates, bank {bank}, tick {world.WorldTick}");
			}
#endif

			return affordLiftBuffer;
		}

		/// <summary>The gate cost of an external unit request (BuildUnit): the full price, or 0 under unit_afford_weight.</summary>
		int RequestGateCost(ProductionQueue queue, ActorInfo info) => UnitGateCost(Cost(queue, info));

		// ---- harv_paygo / mcv_paygo: the paygo request step ----

		// Orders this visit has started, per queue (the batch does not exist before the pause votes): a harvester started by the target step or the request step takes its slot, so the MCV takes another.
		int paygoPendingTick = -1;
		readonly Dictionary<ProductionQueue, int> paygoPending = [];
		int mcvStartTick = int.MinValue / 2;

		// The ticks a started MCV may stay out of the queue scan before another start is allowed (the same latency the harvester counts use).
		const int McvOrderLatencyTicks = 30;

		int PaygoPendingOf(ProductionQueue queue) =>
			paygoPendingTick == world.WorldTick && paygoPending.TryGetValue(queue, out var n) ? n : 0;

		void PaygoNoteStart(ProductionQueue queue)
		{
			if (paygoPendingTick != world.WorldTick)
			{
				paygoPendingTick = world.WorldTick;
				paygoPending.Clear();
			}

			paygoPending[queue] = paygoPending.GetValueOrDefault(queue) + 1;
		}

		/// <summary>Free slots of a queue after what this visit's paygo steps already started in it (the live slots alone with both rows off).</summary>
		int PaygoFreeSlots(ProductionQueue queue) => LiveFreeSlots(queue) - PaygoPendingOf(queue);

		/// <summary>
		/// CR-009 / batch-seed FIX: the orders the recovery and paygo steps started this visit (MCV rebuild, HARV-01 target, the paygo request step) ran BEFORE the pass's reservation batch existed, and the live queue does
		/// not show an order that is still in the outgoing list. Without this the external-request scan (batch.SlotsFree) and the unit roll (SlotAvailable / held = queued + PendingOf) hand the same slot out again.
		/// Each start takes its slot in the batch; the cash is left alone (a paygo start is paid progressively by the engine, not reserved from the bank). Empty with both rows off: nothing is ever noted then.
		/// </summary>
		void SeedBatchWithPaygoStarts(ProducerServiceBatch batch)
		{
			if (batch == null || paygoPendingTick != world.WorldTick)
				return;

			foreach (var pair in paygoPending)
				for (var i = 0; i < pair.Value; i++)
					batch.Reserve(pair.Key, 0);
		}

		bool IsPaygoHarvesterRequest(string name) =>
			HarvPaygoOn && RefreshHarvesterCounts() && harvesterModule.Info.HarvesterTypes.Contains(name);

		// The construction-MCV types (as TryRebuildMcv reads them); null when the engine's MCV module is absent or lists none.
		ISet<string> PaygoMcvTypes()
		{
			mcvManager ??= player.PlayerActor.TraitsImplementing<McvExpansionManagerBotModule>().FirstEnabledTraitOrDefault();
			if (mcvManager == null)
				return null;

			var info = mcvManager.Info;
			var set = info.ConstructionMcvTypes.Count > 0 ? info.ConstructionMcvTypes : info.McvTypes;
			return set.Count == 0 ? null : set;
		}

		/// <summary>mcv_paygo IDENTITY (Sol FIX_STATIC 2c0cd0b4): the row is on and the name is a construction MCV. Says nothing about whether it may start now; BuildUnit defers a recognised MCV that is not admitted.</summary>
		bool IsPaygoMcvRequest(string name)
		{
			if (!McvPaygoOn)
				return false;

			var types = PaygoMcvTypes();
			return types != null && types.Contains(name);
		}

		/// <summary>mcv_paygo ADMISSION: this construction-MCV request may start now (see McvPaygoCA.McvAdmits). False for any other name or with the row off; the yard and queue scans run only for an MCV name.</summary>
		bool McvPaygoAdmitsNow(string name)
		{
			if (!IsPaygoMcvRequest(name))
				return false;

			var types = PaygoMcvTypes();
			var hasYard = HasConstructionYard();
			var inQueues = 0;
			foreach (var pair in AIUtils.SharedQueues(world))
				if (pair.Actor.Owner == player)
					foreach (var item in pair.Trait.AllQueued())
						if (types.Contains(item.Item))
							inQueues++;

			// an MCV order of the last ticks has not reached the queue scan yet: it counts as in production (every MCV start path stamps mcvStartTick)
			inQueues = McvPaygoCA.McvInProduction(inQueues, world.WorldTick - mcvStartTick, McvOrderLatencyTicks);

			var hasLongMcvOpportunity = !hasYard
				|| player.PlayerActor.TraitsImplementing<IBotMcvExpansionOpportunityProvider>().Any(p => p.HasLongMcvOpportunity());
			var admits = McvPaygoCA.McvAdmits(true, hasYard, inQueues, CashLedger.Bank(playerResources), McvExpansionCashNow(), hasLongMcvOpportunity, !McvNoCashOn);

			// MCV-PROMO-GATE-01 (row mcv_promo_gate_01): an expansion MCV (a yard stands) also needs the army floor and a spare factory, or the max hold; a rebuild never waits.
			// The hold clock counts only consults where the other legs admit: a gap without an opportunity ends it (Sonnet F1, 5c2a3c23).
			if (!admits)
				mcvGateHeldSince = -1;

			// MCV-ONLY-FACTORY-01 (row mcv_only_factory_01): with one factory for it, the START of an expansion MCV waits while the seen enemy army is the stronger one. A rebuild never waits.
			if (admits && hasYard && McvOnlyFactoryOn && McvOnlyFactoryHolds(name))
			{
				// The older gate is still asked, so its own hold clock keeps running beside this one.
				if (McvPromoGateOn)
					McvGateAdmits(name);

				return false;
			}

			return admits && (!hasYard || !McvPromoGateOn || McvGateAdmits(name));
		}

		/// <summary>MCV-DELAY-01: the one yard test. True when no construction yard type is configured, or when a live one of the player's exists. Admission and the paygo MCV delay both read it.</summary>
		bool HasConstructionYard()
		{
			var info = mcvManager.Info;
			return info.ConstructionYardTypes.Count == 0
				|| world.ActorsHavingTrait<Building>().Any(a => a.Owner == player && !a.IsDead && info.ConstructionYardTypes.Contains(a.Info.Name));
		}

		/// <summary>
		/// BuildUnit's veto of one external request. A paygo harvester (harv_paygo) skips every delay, interval, limit, share and cap test and keeps only the over-cap guard; a paygo MCV (mcv_paygo admitted it) skips the paygo gates. With a construction yard it keeps its unit and building delays (MCV-DELAY-01); with no yard it starts at once.
		/// any other name, and every name with the rows off, takes the original ShouldBuild test.
		/// </summary>
		bool RequestShouldBuild(string name, bool paygoHarvester, bool paygoMcv)
		{
			// MCV-DELAY-01: a paygo MCV skips the paygo gates. With a construction yard it also waits for its unit or building delay (the test an ordinary request uses); with no yard it starts at once.
			if (paygoMcv)
				return !McvPaygoCA.PaygoMcvDelayed(HasConstructionYard(), UnitDelayRunning(name), BuildingDelayRunning(name));

			if (paygoHarvester)
				return !(HarvesterTargetOn && HarvesterOverCap(name));

			return ShouldBuild(name, true);
		}

#if CAMEO_DEV_LOGGING
		internal static int McvDelayRemainingForLog(int deadline, int tick) => deadline < 0 ? -1 : Math.Max(0, deadline - tick);

		internal static BotDecisionLine McvDelayGateLine(int tick, int seat, string item, string queue, uint producer, bool yard, int unitDeadline, int buildingDeadline) =>
			BotDecisionLine.Begin("decision", tick, "unit_builder")
				.Int("seat", seat).Str("topic", "mcv_delay_gate_pass").Str("reason", "order_emitted").Str("stage", "order_emitted")
				.Str("item", item).Str("queue", queue).Long("producer_actor_id", producer).Bool("yard", yard)
				.Int("unit_deadline", unitDeadline).Int("unit_remaining", McvDelayRemainingForLog(unitDeadline, tick))
				.Int("building_deadline", buildingDeadline).Int("building_remaining", McvDelayRemainingForLog(buildingDeadline, tick));

		void McvDelayGateSnapshot(string name, ProductionQueue queue)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var unitDeadline = Info.UnitDelays != null && Info.UnitDelays.TryGetValue(name, out var delay)
				? delay * unitDelayModifier / 100 : -1;
			var buildingDeadline = baseBuilder?.BuildingDelayDeadlineForLog(name) ?? -1;
			sink.Commit(McvDelayGateLine(world.WorldTick, Array.IndexOf(world.Players, player), name,
				queue.Info.Type, queue.Actor.ActorID, HasConstructionYard(), unitDeadline, buildingDeadline));
		}
#endif

		/// <summary>MCV-DELAY-01: the unit delay of <paramref name="name"/> still runs. ShouldBuildRejectCore and a paygo MCV read this one test.</summary>
		bool UnitDelayRunning(string name) =>
			Info.UnitDelays != null && Info.UnitDelays.ContainsKey(name) && McvPaygoCA.DelayRunning(Info.UnitDelays[name], unitDelayModifier, world.WorldTick);

		/// <summary>MCV-DELAY-01: the BuildingDelays test of <paramref name="name"/> (the base builder's queue test). A paygo MCV is refused while it runs.</summary>
		bool BuildingDelayRunning(string name) => baseBuilder != null && baseBuilder.BuildingDelayRunning(name);

		// Before the pause votes, the cash floor and the shares: the waiting harvester requests first (economy first), then the waiting construction-MCV request. Every start counts as emitted
		// (EmitIntentProduction) so the requester does not ask again, and takes its slot for the other.
		void TryServePaygoRequests(IBot bot)
		{
			if (!(HarvPaygoOn || McvPaygoOn) || !FairService || !buildIntents.HasWaiting)
				return;

			var waiting = buildIntents.WaitingSnapshot();
			if (HarvPaygoOn && RefreshHarvesterCounts())
			{
				var harvesterTypes = harvesterModule.Info.HarvesterTypes;
				foreach (var intent in waiting)
				{
					if (!harvesterTypes.Contains(intent.Name))
						continue;

					// the over-cap guard stays: at or above target + slack no harvester starts on any path
					if (HarvesterTargetOn && HarvesterOverCap(intent.Name))
						continue;

					// YARD-RECOVERY-01: with the yard gone the MCV is paid first; the last harvester is still replaced
					if (harvestersLive > 0 && YardCashHold())
						break;

					if (TryStartPaygoRequest(bot, intent))
						AIUtils.BotDebug("AI: {0} decided to build {1}: harvester request, pay-as-you-go (harv_paygo).", player, intent.Name);
				}
			}

			if (McvPaygoOn)
			{
				foreach (var intent in waiting)
				{
					if (!McvPaygoAdmitsNow(intent.Name))
						continue;

					// MCV-DELAY-01: the queued route refuses while a construction yard exists and the same unit or building delay runs that BuildUnit's paygo MCV veto reads.
					if (McvPaygoCA.PaygoMcvDelayed(HasConstructionYard(), UnitDelayRunning(intent.Name), BuildingDelayRunning(intent.Name)))
						continue;

					if (TryStartPaygoRequest(bot, intent))
					{
						mcvStartTick = world.WorldTick;
						AIUtils.BotDebug("AI: {0} decided to build {1}: construction MCV request, pay-as-you-go (mcv_paygo).", player, intent.Name);
						break; // at most one MCV in production
					}
				}
			}
		}

		// The first enabled queue that can build the requested actor and still has a free slot this visit (cheapest first, then queue order); false when none.
		// earlyHarvester (HARV-EARLY-SLOT-01): the caller may also use a top-up slot (HarvTopUpFree).
		bool TryStartPaygoRequest(IBot bot, BuildIntent intent, bool earlyHarvester = false)
		{
			if (!world.Map.Rules.Actors.TryGetValue(intent.Name, out var info))
				return false;

			var mcv = IsPaygoMcvRequest(intent.Name); // YARD-RECOVERY-01: an MCV also takes a top-up slot (McvTopUpFree)
			var queues = new List<ProductionQueue>();
			var free = new List<int>();
			var costs = new List<int>();
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				var queue = pair.Trait;
				if (pair.Actor.Owner != player || !queue.Enabled || (PaygoFreeSlots(queue) <= 0 && !(mcv && McvTopUpFree(queue)) && !(earlyHarvester && HarvTopUpFree(queue))) || !queue.BuildableItems().Any(b => b.Name == intent.Name)) // PERF-ALLOC-FIX2: a full queue never wins (CheapestFree), so it is not priced
					continue;

				queues.Add(queue);
				free.Add(Math.Max(1, PaygoFreeSlots(queue))); // the skip above passed only queues with a slot
				costs.Add(Cost(queue, info));
			}

			var index = McvPaygoCA.CheapestFree(free, costs);
			if (index < 0)
				return false;

			var best = queues[index];
#if CAMEO_DEV_LOGGING
			var cash = CashLedger.Bank(playerResources);
			if (cash < costs[index])
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): PAYGO admitted {intent.Name} in {best.Info.Type} at cash {cash} < price {costs[index]}, tick {world.WorldTick}");
#endif

			SetUnitInterval(intent.Name);
			EmitIntentProduction(bot, best.Actor, intent);
#if CAMEO_DEV_LOGGING
			SpendShadow.For(player)?.Started(this, "unit_builder", "paygo", best, info, costs[index], SpendLanes.Units,
				mcv ? SpendLane.Grow : SpendLane.Income);
			if (PaygoMcvTypes()?.Contains(intent.Name) == true)
				McvDelayGateSnapshot(intent.Name, best);
#endif
			NotifyStarted(intent.Name, best.Info.Type);
			PaygoNoteStart(best);
			F0McvStarted(best, intent.Name); // IDLE-QUEUE F0 (DEV only, [Conditional]): mcv_paygo start (a harvester is ignored)
			return true;
		}
	}
}
