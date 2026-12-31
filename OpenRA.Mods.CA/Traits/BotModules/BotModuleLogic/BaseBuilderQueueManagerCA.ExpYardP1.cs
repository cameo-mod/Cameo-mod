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
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// EXP-FOLLOWUP-01 (c) (row exp_yard_p1_refinery; EXP_FOLLOWUP_01_RULING A1 + A2; walk C:/cameo-wt/_scripts/exp_followup_01_step0_walk_01.md). Playtest E: 14 expansion
	// yards, 7 stuck on picked_in_queue: the refinery was picked and then dropped by A6 (full-price cash test, Pipeline01.cs), entered the failed set and was excluded
	// from the QUEUE-BUSY rescue. The engine pays as it goes (PayUpFront false), so the full-price test was never needed.
	// The pre-step runs at the top of TickQueue (after the relocation hold, before the busy/latch test), on the classic and the pipeline path alike. For the yard this
	// queue serves (RefineryHandoffYard: the yard itself, or the bound yard a shared player queue serves next) it starts the yard's own refinery through AdmitPlanned,
	// ahead of every bot-side gate; it keeps only producibility, the engine's own admission (ProductionQueue.CanQueue: BuildLimit, queue limits) and the existing
	// placement (LawRefineryPlacement, then HandoffFartherPlacement). A busy queue gets the refinery appended, and the start takes the sweep's start on that queue.
	// The ONLY hold is A2's truly-unsafe site (ExpYardP1RefineryCA.TrulyUnsafe); a hold cancels nothing and is re-checked every sweep.
	// Switch off (ExpYardP1RefineryEnabled false or the row ablated): nothing here runs, ChooseWantedRefinery is unchanged.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateExpYardP1;

		bool ExpYardP1On => baseBuilder.ExpYardP1RefineryArmed && !ablateExpYardP1.Off(player, AblationIds.ExpYardP1Refinery);

		IBotRegionThreatProvider[] p1ThreatProviders;
		IBotThreatPredictionProvider[] p1PredictionProviders;
		IBotFightThresholds[] p1FightThresholds;

		// The A2 hold of this sweep (yard, tick): ChooseWantedRefinery reads it, so the ordinary path cannot start the held refinery on the same sweep.
		uint p1HeldYard;
		int p1HeldTick = -1;

		// The tick of the last P1 start per yard (ExpYardP1RefineryCA.RestartGuardTicks).
		readonly Dictionary<uint, int> p1StartTick = new();

		// The per-site strength scans, reused for SiteScanCacheTicks (one circle scan and one queued-defence walk per site and window, never per sweep).
		struct P1SiteScan
		{
			public int Tick;
			public int VisibleEnemy;
			public bool VisibleInRadius;
			public int OwnArmed;
			public int AlliedArmed;

			// S19-R2: the site's queued defences as (predicted finish in ticks at Tick, value); judged against the enemy ETA when the verdict is made.
			public List<(long Finish, int Value)> QueuedDefences;
		}

		readonly Dictionary<uint, P1SiteScan> p1SiteScans = new();

		bool ExpYardP1HeldNow(uint yardId) => p1HeldTick == world.WorldTick && p1HeldYard == yardId;

		bool ExpYardP1StartInFlight(uint yardId) =>
			p1StartTick.TryGetValue(yardId, out var startedAt) && world.WorldTick - (long)startedAt < ExpYardP1RefineryCA.RestartGuardTicks;

		/// <summary>EXP-FOLLOWUP-01 (c2): true = the fraction roll (S10 cap, classic roll) skips this rolled refinery, because the yard this queue serves is under the
		/// A2 hold this sweep or its P1 start is in flight. The same hold S2/S7 obey through ChooseWantedRefinery. Switch off or not a refinery: false, nothing read.</summary>
		bool ExpYardP1BlocksRoll(ProductionQueue queue, string name)
		{
			if (!baseBuilder.Info.RefineryTypes.Contains(name) || !ExpYardP1On)
				return false;

			var law = baseBuilder.RefineryLawProvider();
			if (law == null)
				return false;

			var yardId = law.RefineryHandoffYard(queue.Actor.ActorID, out _);
			var heldNow = ExpYardP1HeldNow(yardId);
			var inFlight = ExpYardP1StartInFlight(yardId);
			return ExpYardP1RefineryCA.RollHolds(true, true, (heldNow || inFlight) && law.RefineryHandoffWanted(yardId), heldNow, inFlight);
		}

		/// <summary>The P1 pre-step. True =the yard's refinery was started and took this sweep's start on the queue (TickQueue returns at once).</summary>
		bool ExpYardP1Refinery(IBot bot, ProductionQueue queue)
		{
			if (!ExpYardP1On || baseBuilder.Info.DefenseQueues.Contains(Category))
				return false;

			var law = baseBuilder.RefineryLawProvider();
			if (law == null)
				return false;

			var now = world.WorldTick;
			var yardId = law.RefineryHandoffYard(queue.Actor.ActorID, out var yardCell);
			if (!law.RefineryHandoffWanted(yardId))
				return false;

			var refineryQueued = false;
			foreach (var i in queue.AllQueued())
			{
				if (baseBuilder.Info.RefineryTypes.Contains(i.Item))
				{
					refineryQueued = true;
					break;
				}
			}

			var prebuilt = !refineryQueued && YardHasPrebuiltRefinery(yardId);
			var guarded = ExpYardP1StartInFlight(yardId);
			ActorInfo refinery = null;
			var engineAdmits = false;
			if (!refineryQueued && !prebuilt && !guarded)
			{
				// No random draw: the most valuable producible refinery type (one per faction in practice).
				refinery = GetProducibleBuilding(baseBuilder.Info.RefineryTypes, queue.BuildableItems(), ValuedCost);
				engineAdmits = refinery != null && queue.CanQueue(refinery, out _, out _)
					&& (!baseBuilder.CashReserveRemovalOn || CashLedger.AdmitWithoutSaving(queue, refinery, CashLedger.Bank(playerResources), baseBuilder.ProductionCost(queue, refinery)));
			}

			var want = new ExpYardP1RefineryCA.Want(true, true, refineryQueued, prebuilt, guarded, refinery != null, engineAdmits);
			if (!ExpYardP1RefineryCA.Wants(want))
				return false;

			if (!baseBuilder.HardFloorAllows(queue, refinery, allowRefineryRecovery: false))
				return false;

			var verdict = ExpYardP1Verdict(queue, refinery, yardId, yardCell, law);
			var step = ExpYardP1RefineryCA.Decide(want, verdict);
			if (step == ExpYardP1RefineryCA.Step.Hold)
			{
				// A2: hold the refinery only. Nothing is cancelled; the blocker goes to the yard's txn record (not a held gate, so a shared queue does not yield the
				// yard and the next sweep tests it again). The yard is already a persistent defence objective (exp_yard_defence), which asks again while its cover is short.
				p1HeldYard = yardId;
				p1HeldTick = now;
				law.RefineryHandoffBlocked(yardId, "truly_unsafe");
				ExpRefUnsafeObserved(yardId, verdict);
				return false;
			}

			var enforceFloor = baseBuilder.HardFloorActive;
			if (enforceFloor && !AdmitPlanned(bot, queue, refinery))
				return false;

			cashClock.Reset(queue.Actor.ActorID);
			p1StartTick[yardId] = now;
			if (p1StartTick.Count > 64)
				foreach (var stale in p1StartTick.Where(kv => now - (long)kv.Value >= ExpYardP1RefineryCA.RestartGuardTicks).Select(kv => kv.Key).ToArray())
					p1StartTick.Remove(stale);

			law.RefineryHandoffBlocked(yardId, "picked_in_queue"); // the shared queue's pin: the item is placed for the yard it was started for
			law.RefineryPickOffered();
			if (!enforceFloor)
				AdmitPlanned(bot, queue, refinery);
			ExpRefQueuedObserved(queue, yardId, refinery, verdict);
			return !ExpYardP1RefineryCA.OtherStartAllowed(step);
		}

		ExpYardP1RefineryCA.Verdict ExpYardP1Verdict(ProductionQueue queue, ActorInfo refinery, uint yardId, CPos yardCell, IBotExpansionTargetProvider law)
		{
			var now = world.WorldTick;
			var yard = world.GetActorById(yardId);
			var liveYard = yard != null && !yard.IsDead && yard.IsInWorld ? yard : null;
			// CRASH-BBQ-01: the last fallback must not read Location off a shared queue's player actor (it occupies no space); the base centre stands in.
			var site = liveYard?.Location ?? (yardCell != default ? yardCell
				: law.RefineryHandoffField(yardId) ?? CellOf(queue.Actor) ?? baseBuilder.GetBaseCenterForActor(refinery));

			// The refinery's ETA: the queue's build time, or the time income needs to cover the cost the bank does not hold (pay as you go).
			var bi = BuildableInfo.GetTraitForQueue(refinery, queue.Info.Type);
			var buildTicks = bi != null ? queue.GetBuildTime(refinery, bi) : 0;
			var bank = CashLedger.BuildingBank(AllProducersOn, CashLedger.Bank(playerResources), orderedCostThisSweep);
			var buildEta = ExpYardP1RefineryCA.RefineryEtaTicks(buildTicks, baseBuilder.ProductionCost(queue, refinery), bank, baseBuilder.ProjectedIncomePerTick);

			p1ThreatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			p1PredictionProviders ??= player.PlayerActor.TraitsImplementing<IBotThreatPredictionProvider>().ToArray();
			p1FightThresholds ??= player.PlayerActor.TraitsImplementing<IBotFightThresholds>().ToArray();
			var prediction = p1PredictionProviders.FirstEnabledTraitOrDefault();
			var providersPresent = prediction != null && p1ThreatProviders.Any(p => p != null && p.IsTraitEnabled());

			var radiusCells = Math.Max(1, baseBuilder.Info.ExpansionSafetyScanCells);
			var radiusSq = (long)radiusCells * radiusCells;
			var scan = ExpYardP1Scan(yardId, liveYard, site, radiusCells, radiusSq, law);
			(int Value, int Eta) predicted = prediction == null ? (0, -1)
				: ExpYardP1RefineryCA.FoldPredictions(ExpYardP1Predictions(prediction, site, now), radiusSq, buildEta);

			var threat = new ExpYardP1RefineryCA.Threat(providersPresent, p1ThreatProviders.MergedThreatAt(site), scan.VisibleEnemy, scan.VisibleInRadius,
				predicted.Value, predicted.Eta);
			var margin = p1FightThresholds.FirstEnabledTraitOrDefault()?.EngageMarginPct(player.Faction.InternalName, "", ExpYardP1RefineryCA.EngageMarginFallbackPct)
				?? ExpYardP1RefineryCA.EngageMarginFallbackPct;

			// S19-R2: a queued defence counts only when it finishes before the enemy arrives (same ETA the verdict uses); unknown ETA = before the refinery completes.
			var queuedTimely = ExpYardP1TimelyQueued(scan, now, ExpYardP1RefineryCA.EnemyEta(threat), buildEta);
			return ExpYardP1RefineryCA.TrulyUnsafe(threat, ExpYardP1RefineryCA.Friendly(scan.OwnArmed, scan.AlliedArmed, queuedTimely), margin, buildEta);
		}

		// S19-R2: the sum of the scan's queued defences that SiteDefenceValue rates timely committed at this tick (the cached finish ages with the scan).
		static int ExpYardP1TimelyQueued(in P1SiteScan scan, int now, int enemyEta, int buildEta)
		{
			if (scan.QueuedDefences == null)
				return 0;

			var elapsed = Math.Max(0, now - scan.Tick);
			var sum = 0L;
			foreach (var (finish, value) in scan.QueuedDefences)
				if (SiteDefenceValue.Counts(SiteDefenceValue.QueuedPart(Math.Max(0, finish - elapsed), enemyEta, buildEta)))
					sum += value;

			return (int)Math.Min(int.MaxValue, sum);
		}

		static IEnumerable<(long DistSq, int RemainingEta, int Value)> ExpYardP1Predictions(IBotThreatPredictionProvider provider, CPos site, int now)
		{
			var list = provider.PredictedThreats;
			if (list == null)
				yield break;

			foreach (var p in list)
				yield return ((p.Target - site).LengthSquared, ExpYardP1RefineryCA.RemainingEta(p.EtaTicks, p.PredictedAtTick, now), p.Value);
		}

		// One circle scan per site and window: armed enemy actors this player SEES now (fog-honest) and own and allied armed actors (standing defences and units) in range,
		// plus the queued defences for the site that finish before the refinery.
		P1SiteScan ExpYardP1Scan(uint yardId, Actor yard, CPos site, int radiusCells, long radiusSq, IBotExpansionTargetProvider law)
		{
			var now = world.WorldTick;
			if (p1SiteScans.TryGetValue(yardId, out var cached) && now - (long)cached.Tick < ExpYardP1RefineryCA.SiteScanCacheTicks)
				return cached;

			if (p1SiteScans.Count > 32)
				p1SiteScans.Clear();

			long enemy = 0, own = 0, allied = 0;
			var seen = false;
			foreach (var a in world.FindActorsInCircle(world.Map.CenterOfCell(site), WDist.FromCells(radiusCells)))
			{
				if (a.IsDead || !a.IsInWorld || a.Owner == null || !a.Info.HasTraitInfo<AttackBaseInfo>())
					continue;

				var isOwn = a.Owner == player;
				var isAlly = !isOwn && BotTeam.SameTeam(player, a.Owner);
				var isEnemy = !isOwn && !isAlly && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy;
				if (ClearPlanOn)
				{
					// CLEAR-PLAN 1b part 2a (N3): one occupant classifier; differs from the copy above only for non-combatant owners (listed in the commit message)
					var relation = PlanCellOccupant.Of(player, a);
					isOwn = relation == PlanCellOccupant.Relation.Own;
					isAlly = relation == PlanCellOccupant.Relation.Ally;
					isEnemy = relation == PlanCellOccupant.Relation.Enemy;
				}
				if (isEnemy && SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
					continue;

				switch (ExpYardP1RefineryCA.SideOf(isOwn, isAlly, isEnemy, isEnemy && a.CanBeViewedByPlayer(player)))
				{
					case ExpYardP1RefineryCA.Side.Friendly:
						// ORCH K2: friendly protection is read only through the DEF-Q9 site-defence accessor (ValuedCost until T4, then the Operational effect).
						if (isOwn)
							own += SiteDefenceValue.Friendly(a.Info, a);
						else
							allied += SiteDefenceValue.Friendly(a.Info, a);
						break;
					case ExpYardP1RefineryCA.Side.Enemy:
						enemy += ValuedCost(a.Info);
						seen = true;
						break;
				}
			}

			var scan = new P1SiteScan
			{
				Tick = now,
				VisibleEnemy = (int)Math.Min(int.MaxValue, enemy),
				VisibleInRadius = seen,
				OwnArmed = (int)Math.Min(int.MaxValue, own),
				AlliedArmed = (int)Math.Min(int.MaxValue, allied),
				QueuedDefences = ExpYardP1QueuedDefence(yard, site, radiusSq, law),
			};

			p1SiteScans[yardId] = scan;
			return scan;
		}

		// The site's queued defences: the planner's published front/expansion defence when its cell lies within the site radius (the P2 want), and armed
		// buildings queued at the yard's own queues (the Multi queue type). S19-R2: predicted finish = the wait behind the items ahead of it in its queue plus its own
		// remaining time (a parallel queue builds them side by side: own remaining time only). Not modelled: paused or cash-starved progress, and a finished
		// building waiting for placement, which blocks a serial queue.
		List<(long Finish, int Value)> ExpYardP1QueuedDefence(Actor yard, CPos site, long radiusSq, IBotExpansionTargetProvider law)
		{
			var siteDefence = law.FrontDefenceCell is CPos cell && (cell - site).LengthSquared <= radiusSq ? law.WantedFrontDefence : null;
			List<(long Finish, int Value)> found = null;

			// S20-R1: an unstarted item's RemainingTime is the engine placeholder 1; read every item through QueueTimeCA. Paused, waiting for placement or
			// cash-short = unknown (never timely), and in a serial queue everything behind it is unknown too.
			var lowPower = QueueTimeCA.LowPower(player);
			var bank = CashLedger.Bank(playerResources);
			foreach (var category in baseBuilder.Info.BuildingQueues.Concat(baseBuilder.Info.DefenseQueues).Distinct())
			{
				foreach (var q in AIUtils.FindQueues(player, category))
				{
					var atYard = yard != null && q.Actor == yard;
					if (siteDefence == null && !atYard)
						continue;

					// Fable ef067251 N3, corrected by Fable 962dfefc F2: only a slot queue (IHasParallelQueueSlots, e.g. the Zerg larva queue, which never holds
					// more items than slots) progresses every item at once: own remaining time. ClassicParallelProductionQueue (TickInner :88-115) and the engine
					// ParallelProductionQueue (TickInner :30-44 moves ALL items of the ticked name to the queue end) both tick one item per tick, rotating between
					// distinct types (their RemainingTimeActual already scales by that sharing), and run items of the SAME type one after another: own time plus
					// the same-type items ahead of it. No loaded building/defence queue is parallel today.
					var shape = q is IHasParallelQueueSlots ? ExpYardP1RefineryCA.QueueShape.Parallel
						: q is ClassicParallelProductionQueue || q is ParallelProductionQueue ? ExpYardP1RefineryCA.QueueShape.ClassicParallel
						: ExpYardP1RefineryCA.QueueShape.Serial;
					var finishes = new ExpYardP1RefineryCA.FinishWalk(shape);
					foreach (var item in q.AllQueued())
					{
						var finish = finishes.Next(item.Item, QueueTimeCA.ItemTicks(q, item, lowPower),
							QueueTimeCA.FinishUnknown(item.Paused, item.Done, item.RemainingCost, bank));

						if (!world.Map.Rules.Actors.TryGetValue(item.Item, out var info))
							continue;

						if (item.Item != siteDefence && !(atYard && info.HasTraitInfo<AttackBaseInfo>() && info.HasTraitInfo<BuildingInfo>()))
							continue;

						(found ??= new List<(long Finish, int Value)>()).Add((finish, SiteDefenceValue.Friendly(info))); // ORCH K2: a queued (committed) item, standing = null
					}
				}
			}

			return found;
		}

		// DEV rows (decision log, CAMEO_DEV_LOGGING only; release builds compile the calls out).
#if CAMEO_DEV_LOGGING
		readonly BotDecisionReasonTracker expRefQueuedLog = new("exp_ref_queued");
		readonly BotDecisionReasonTracker expRefUnsafeLog = new("exp_ref_unsafe");
		readonly BotDecisionReasonTracker expRefDroppedLog = new("exp_ref_pick_dropped");
#endif

		// exp_ref_queued{yard}: every P1 start (an event row), so the txn tells "queued" apart from "ordered" (placement) and "placed" (receipt).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ExpRefQueuedObserved(ProductionQueue queue, uint yardId, ActorInfo refinery, ExpYardP1RefineryCA.Verdict verdict)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var line = expRefQueuedLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), "queued", true);
			var cost = baseBuilder.ProductionCost(queue, refinery);
			// The start has passed its gates: off = no reserve removal, pay_as_you_go = the bank is not tested, up_front = the bank covered the cost.
			var gate = !baseBuilder.CashReserveRemovalOn ? "off" : CashLedger.AdmitWithoutSaving(queue, refinery, 0, cost) ? "pay_as_you_go" : "up_front";
			sink.Commit(line.Str("decision", "exp_ref_queued").Long("yard_id", yardId).Long("producer_id", queue.Actor.ActorID).Str("queue", Category)
				.Str("item", refinery.Name).Int("bank", CashLedger.Bank(playerResources)).Int("queued_items", queue.AllQueued().Count())
				.Str("safety", verdict.Reason).Int("enemy", verdict.Enemy).Int("friendly", verdict.Friendly).Int("eta", verdict.Eta).Int("build_eta", verdict.BuildEta)
				.Int("memory_threat", verdict.Memory).Int("cost", cost).Str("cash_gate", gate)
				.Int("allied", p1SiteScans.TryGetValue(yardId, out var scan) ? scan.AlliedArmed : -1));
#endif
		}

		// exp_ref_unsafe{enemy, friendly, eta, build_eta}: an A2 hold (the first sweep of a hold, and again every state period while it lasts).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ExpRefUnsafeObserved(uint yardId, ExpYardP1RefineryCA.Verdict verdict)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var line = expRefUnsafeLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), "hold_" + yardId);
			if (line == null)
				return;

			sink.Commit(line.Str("decision", "exp_ref_unsafe").Long("yard_id", yardId).Int("enemy", verdict.Enemy).Int("friendly", verdict.Friendly)
				.Int("eta", verdict.Eta).Int("build_eta", verdict.BuildEta).Int("memory_threat", verdict.Memory).Str("path", "a2_truly_unsafe"));
#endif
		}

		// exp_ref_pick_dropped{cause} (regression row): the staged planner's feasibility refused an S2/S7 refinery candidate. The cause is classified without
		// re-running the gates that write their own rows: no_space, delay and power are read from the last test the feasibility walk noted (REFINERY-FIRST-01).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ExpRefPickDroppedObserved(ProductionQueue queue, HashSet<string> buildableNames, BaseBuildSnapshot s, BaseBuildCandidate c, int cashCost)
		{
#if CAMEO_DEV_LOGGING
			if ((c.Stage != BaseBuildStage.S2ExpansionRefinery && c.Stage != BaseBuildStage.S7RefineryPerField) || c.Name == null
				|| !baseBuilder.Info.RefineryTypes.Contains(c.Name))
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			string cause;
			if (cashCost > 0)
				cause = "a6_cash";
			else if (!world.Map.Rules.Actors.TryGetValue(c.Name, out var info) || !buildableNames.Contains(c.Name))
				cause = "not_buildable";
			else if (baseBuilder.TryGetBuildingLimit(c.Name, out var limit) && BaseBuilderQueueEvalCA.LimitReached(BaseBuildPlanCA.CountOf(s, c.Name), limit))
				cause = "building_limit";
			else if (baseBuilder.HasMaxRefineriesFor(info) && !(baseBuilder.BuildAllListedArmed && baseBuilder.RefineryCountWithQueued() <= 0))
				cause = "refinery_max";
			else if (baseBuilder.ExpansionPrebuildEnabled && baseBuilder.DemandForQueuedItem(c.Name, queue.Actor) != null)
				cause = "demand_bound";
			else
				cause = RefineryFirstCA.DropCause(failedTests.GetValueOrDefault(c.Name));

			var law = baseBuilder.RefineryLawProvider();
			var line = expRefDroppedLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), c.Stage + ":" + cause);
			if (line == null)
				return;

			sink.Commit(line.Str("decision", "exp_ref_pick_dropped").Str("cause", cause).Str("stage", c.Stage.ToString()).Str("item", c.Name)
				.Long("yard_id", law != null ? law.RefineryHandoffYard(queue.Actor.ActorID, out _) : queue.Actor.ActorID).Str("queue", Category)
				.Int("bank", s.Bank).Int("cost", cashCost));
#endif
		}
	}
}
