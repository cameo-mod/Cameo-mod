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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CONSOLIDATE-01 c2 (row bb_pipeline_01, CONSOLIDATE_01_DESIGN.md 3.1): the queue manager side of the staged planner. TickQueue enters
	// TickQueuePlanned only while the switch is armed (genericbot with BbPipeline01, not ablated); off, nothing here runs and the old ladder
	// (ChooseBuildingToBuild + the post-pick vetoes) is unchanged. The planner (BaseBuildPlanCA) is pure; this file builds its snapshot, implements
	// the feasibility tests A1-A7 with the existing checks, and performs the admitted start's side effects (the same tail as TickQueue's).
	partial class BaseBuilderQueueManagerCA
	{
		bool PipelineOn => baseBuilder.Pipeline01Armed;

		PipelineFeasibility pipelineFeasibility;

		// CONSOLIDATE-03 P1: the capture-unlock lookup of the snapshot, one delegate per manager (captureUnlockOffered is refilled by every S5 source walk).
		Func<string, bool> captureUnlockOf;

		// Owned (standing) count by actor name, rebuilt once per sweep (playerBuildings is re-read at every sweep start).
		readonly Dictionary<string, int> pipelineOwned = new();
		Actor[] pipelineOwnedFor;

		// ALLOC-BOT-REUSE-01 site 3: the lists of one queue visit, refilled at the next. Queues are visited one after the other and a visit is over when
		// TickQueuePlanned returns; the snapshot that still names them afterwards is not read before the next visit replaces it.
		readonly List<ActorInfo> pipelineBuildable = [];
		readonly List<string> pipelineBuildableNames = [];

		// The S3 airfield role: a set of yaml types, the same for the whole game and never changed by a reader.
		HashSet<string> pipelineAirRole;
		ActorInfo pipelineCurrentPower;
		readonly Dictionary<OpeningRole, (string Pick, int Have)> pipelineOpeningStatusCache = new();

		bool TickQueuePlanned(IBot bot, ProductionQueue queue)
		{
#if CAMEO_DEV_LOGGING
			using var bbStep = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.Choice);
			ChoicePart(BbChoicePart.Observers);
			foreach (var observer in PickObservers)
				observer.BuildingVisit(player, world.WorldTick, queue);
#endif
			ChoicePart(BbChoicePart.Rest);
			RefineryFirstVisit(); // REFINERY-FIRST-01
			// A6 replaces the building cash floor and its starvation clock, and S1-S7 ride at reserve 0 by construction: no clock run and no
			// exemption marker is kept on this path (RatioGate reads antiRushPickName, so it is cleared here as ChooseBuildingToBuild does).
			cashClock.Reset(queue.Actor.ActorID);
			sustainedPickName = null;
			openingPickName = null;
			antiRushPickName = null;

			// B03: without pb_all_building_producers one start per category per sweep. A sweep-level limit, not a candidate veto.
			if (ProdBusyCA.QueuedThisSweepBlocks(AllProducersOn, itemQueuedThisTick))
				return false;

			if (!baseBuilder.Info.DefenseQueues.Contains(Category))
				baseBuilder.OpeningPowerMargin01ResetContext();

			ChoicePart(BbChoicePart.List);
			var buildable = pipelineBuildable;
			buildable.Clear();
			buildable.AddRange(queue.BuildableItems());
			buildable.RemoveAll(actor => !baseBuilder.StartAllowed(actor));
			if (baseBuilder.NoFoundationArmed)
				buildable = FoundationExclusion.Without(buildable, baseBuilder.FoundationTypes); // BUILD-ALL-B: no concrete on any stage
			var power = GetProducibleBuilding(baseBuilder.Info.PowerTypes, buildable,
				a => a.TraitInfos<PowerInfo>().Where(i => i.EnabledByDefault).Sum(p => p.Amount));
			var law = baseBuilder.RefineryLawProvider();
			pipelineCurrentPower = power;
			ChoicePart(BbChoicePart.Snapshot);
			var snapshot = PipelineSnapshot(queue, buildable, power, law);
			OpeningPowerMargin01Prepare(snapshot);
			var hardFloorPlant = baseBuilder.HardFloorPlant(queue);
			if (baseBuilder.HardFloorWantsPlant)
				power = hardFloorPlant;
			coverRelief = null;
			if (baseBuilder.CoverCapOn && CurrentCoverWait() is ActorInfo waiting
				&& ThisQueueKind != QueueKind.Defence && hardFloorPlant == null && !baseBuilder.HardFloorWantsPlant
				&& !RefineryFirstDueNow && !baseBuilder.YardWantsFirstRefinery() && !TechRef2Due(buildable, false)
				&& !(baseBuilder.RefFirstServiceArmed && baseBuilder.FirstServiceClaim().HasValue)
				&& baseBuilder.HardFloorPlantForLoad(queue, waiting) is ActorInfo plant && buildable.Contains(plant))
			{
				coverRelief = waiting;
				power = hardFloorPlant = plant;
			}
			PowerBeforeBegin(queue, buildable, ref hardFloorPlant);
			if (powerBeforeChoice != null)
				power = hardFloorPlant;

			pipelineCurrentPower = power;
			snapshot.PowerType = power?.Name;
			snapshot.PowerTypeAmount = power == null ? 0 : power.TraitInfos<PowerInfo>().Where(i => i.EnabledByDefault).Sum(p => p.Amount);
			baseBuilder.OpeningPowerMargin01Observed(queue);

			snapshot.HardFloorPowerFirst = hardFloorPlant != null;

			ChoicePart(BbChoicePart.Plan);
			pipelineFeasibility ??= new PipelineFeasibility(this);
			RefFirstServiceVisit(queue, law, buildable, snapshot.OpeningActive);
			pipelineFeasibility.Begin(queue, buildable, power, law, snapshot);
			ChoicePart(BbChoicePart.Observers);
#if CAMEO_DEV_LOGGING
			baseBuilder.BbSpikeActive?.ObserverMark(BbObserverPart.Collect);
#endif
			OfferedCollect(snapshot); // bb_skip, DEV only
			RefusalsCollect(snapshot); // bb_decide_row, DEV only
#if CAMEO_DEV_LOGGING
			baseBuilder.BbSpikeActive?.ObserverMark(BbObserverPart.Rest);
#endif
			ChoicePart(BbChoicePart.Plan);
			crawlProbeRefused = null; // CRAWL-FIX-E X6: a probe refusal belongs to this sweep only
			// Owned and in-flight counts cannot change until admission. The next producer starts cold.
			visitArmedDefences = null;
			PrepareTechTurn(queue, snapshot, buildable, power);
			RichBeforeTechPrepare(queue, snapshot, buildable, power, law); // RICH-BANK-BEFORE-TECH-01
			var pick = BaseBuildPlanCA.Plan(snapshot, pipelineFeasibility, BotRng.For(player, nameof(BaseBuilderQueueManagerCA)));
			ChoicePart(BbChoicePart.Plan); // the last stage ends here
			FinishTechTurn(snapshot);
			ChoicePart(BbChoicePart.Observers);
			SkipsObserved(buildable, snapshot, pick); // bb_skip, DEV only
			S8FallthroughObserved(snapshot, pick); // bb_s8_rejected_fallthrough, DEV only
			DecideObserved(snapshot, pick); // bb_decide_row, DEV only
			RollObserved(queue, snapshot, pick); // ROLL-BUILDABLE-01, DEV only
			ChoicePart(BbChoicePart.Rest);
			S8HoldUpdate(snapshot, pick); // bb_s8_cash_hold
			var pickName = pick.Name;
			var pickStage = pick.Stage;
			var pickCandidate = pick.Candidate;
			var rescued = false; // PROD-FIX-01: a non-power rescue start spends the Surplus token
			if (pick.IsNone)
			{
				// QUEUE-BUSY-01 (playtest 12-09, USER: the building queue should never stay empty): the queue is empty here (TickQueue only plans for an empty queue). The rescue pick runs on this
				// same sweep through the planner's own feasibility; nothing feasible = the empty sweep is classified for the decision log.
				if (!QueueBusyOn)
				{
#if CAMEO_DEV_LOGGING
					TechDecision(queue, snapshot, BaseBuildStage.None, null, null);
#endif
					baseBuilder.HardFloorNoStart(queue);
					CrawlLinkWaitObserved(queue, buildable, law, null, null, snapshot.Bank);
					return false;
				}

				ChoicePart(BbChoicePart.Rescue);
				var rescue = QueueBusyRescue(queue, buildable, power, snapshot, law);
				rescued = rescue != null && rescue.Value.Stage != BaseBuildStage.S2ExpansionRefinery && rescue.Value.Stage != BaseBuildStage.S5CoreOnce; // PROD-FIX-01: the MCV prerequisite want (S2) and a first copy (S5) are not growth

				// CRAWL-FIX-E X6 K1 (row crawl_exhausted_keep_cash): the probe refused the crawl link and the rescue found nothing feasible: the link is admitted as master admits it when it is
				// affordable with a legal base cell. Without a refusal on this sweep this returns null at once.
				rescue ??= CrawlProbeNoAlternative(queue, buildable, power, snapshot, law);
				ChoicePart(BbChoicePart.Observers);
				if (rescue == null)
				{
					CrawlProbeSettle(law, null); // X6: the lane idles for a USER reason, the want stays (no park)
					QueueBusyLogEmpty(queue, buildable, snapshot);
#if CAMEO_DEV_LOGGING
					TechDecision(queue, snapshot, BaseBuildStage.None, null, null);
#endif
					baseBuilder.HardFloorNoStart(queue);
					CrawlLinkWaitObserved(queue, buildable, law, null, null, snapshot.Bank);
					return false;
				}

				(pickName, pickStage, pickCandidate) = rescue.Value;
			}

			ChoicePart(BbChoicePart.Observers);
#if CAMEO_DEV_LOGGING
			TechDecision(queue, snapshot, pickStage, pickName, pickCandidate);
#endif
			CrawlLinkWaitObserved(queue, buildable, law, pickName, pickStage, snapshot.Bank);
			var item = world.Map.Rules.Actors[pickName];
			ChoicePart(BbChoicePart.Rest);
			if (!baseBuilder.StartAllowed(item))
				return false;
			// Also cover any alternate or rescue pick before it can emit a same-type start.
			if (baseBuilder.ObjectiveDefenceTypeHeld(item.Name))
				return false;
			ActorInfo load = null;
			if (baseBuilder.HardFloorActive && pickCandidate != null && pickCandidate != pickName
				&& baseBuilder.HardFloorPowerTypes.Contains(item.Name))
				world.Map.Rules.Actors.TryGetValue(pickCandidate, out load);
			var coverPowerPick = coverRelief != null && pickStage == BaseBuildStage.S1Power && item == hardFloorPlant;
			if (coverPowerPick)
				load = coverRelief;

			var powerAdmitted = FirstRefineryCashPriority(queue, item, snapshot.Bank, power)
				|| baseBuilder.PowerAllowsPick(queue, item, load);
			ChoicePart(BbChoicePart.Observers);
#if CAMEO_DEV_LOGGING
			if (CameoTelemetry.Enabled(world))
				baseBuilder.LogPowerPick(queue, item, pickStage, pickCandidate, load, powerAdmitted);
#endif
			ChoicePart(BbChoicePart.Rest);
			var replacesProducer = pickStage == BaseBuildStage.S8ProductionCycle && snapshot.LostProducers?.Contains(pickCandidate) == true;
			if (replacesProducer)
			{
				if (!powerAdmitted)
					return false;
			}
			else if (!powerAdmitted || RefFirstServiceBlocks(item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))
				return false;

			if (coverPowerPick)
				load = null; // No crawl token was spent by this S1 order.

			CrawlProbeSettle(law, item.Name); // X6: another item took the lane = the exhausted target parks; the K1 link = no park
			ChoicePart(BbChoicePart.Observers);
#if CAMEO_DEV_LOGGING
			AIUtils.BotDebug("{0} decided to build {1}: pipeline {2} (candidate {3}, {4} tests)", queue.Actor.Owner, item.Name, pick.Stage, pick.Candidate, pick.Tests);
#endif
			PickObserved(item.Name, pickStage, pickCandidate, snapshot.Bank);
			ChoicePart(BbChoicePart.Rest);
			if (!AdmitPlanned(bot, queue, item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))
				return false;

			if (replacesProducer && pickName == pickCandidate)
				baseBuilder.ProducerReplacement = pickName;

			if (load != null)
				law?.WaitingCrawlPower?.NotePlantOrdered(load, baseBuilder.PlayerPower.PowerProvided);

			// c6: only the admitted S8 candidate moves the cycle (the stage source is a query); the production type tried, also when A5 built the power plant instead.
			if (pickStage == BaseBuildStage.S8ProductionCycle)
				lastCycledProduction = pickCandidate;

			if (baseBuilder.CoverCapOn && baseBuilder.WaitingCoverLoad == item)
				baseBuilder.WaitingCoverLoad = null;

			if (pickStage == BaseBuildStage.S5CoreOnce && load != null && baseBuilder.BuildForwardOn)
				baseBuilder.BuildForwardStarted(load.Name, RefineryLearn.Resolve(CrawlKnobs(), "bb.power_relief_retry_ticks", 750, 250, 2250));

#if CAMEO_DEV_LOGGING
			if (pickStage == BaseBuildStage.S1Power && load == null && ReferenceEquals(item, hardFloorPlant))
				baseBuilder.NotePowerDecision(item, queue.Actor.ActorID);
			DefenceStartObserved(queue, item, pickStage, snapshot.DefenceThreatSeen); // DEFENCE-ON-SIGHT-01, DEV row only
#endif
			EconGrowthStarted(item, pickStage, rescued); // PROD-FIX-01: one growth start per Surplus, then Balanced
			RichBeforeTechStarted(snapshot, item.Name, pickStage, pickCandidate); // RICH-BANK-BEFORE-TECH-01: two factories, then one tech building

			prodCapAccepted = item.Name; prodCapAcceptedTick = world.WorldTick; // A' (DESIGN_02 §3): last accepted start and its tick, carried on the prod_cap line. Observation only.
#if CAMEO_DEV_LOGGING
			foreach (var observer in PickObservers)
				observer.BuildingOrder(player, world.WorldTick, queue, item.Name, pickCandidate, pickStage.ToString());
#endif
			return true;
		}

		// CRAWL-FIX-C6 slice 0 (crawl_link_wait, log only): at each empty-lane decision while the planner's crawl link is published and this lane can build it,
		// the decision log learns who took the lane (or that nothing started) and why the link was not the pick. Called AFTER the planner (and the QUEUE-BUSY
		// rescue) chose; it reads the pick and the in-flight counts and writes one row, so the candidate order, the random draws and the orders are untouched.
		// The first test is the log's own Active flag: with the sink off (release, master) nothing below it runs and nothing is allocated.
		void CrawlLinkWaitObserved(ProductionQueue queue, List<ActorInfo> buildable, IBotExpansionTargetProvider law, string chosen, BaseBuildStage? chosenStage, int bank)
		{
			if (law == null || !baseBuilder.CrawlLog.Active)
				return;

			var published = law.WantedLinkBuilding;
			// Fable N1: while a crawl goal exists (its aim is set) but the link is not published (the TF-1 progress barrier after a placed link), the lane decision is still
			// logged, naming the last link item, so a long item that takes the lane in that gap (playtest C t=5114, the radar dome) is visible.
			var link = published ?? (law.CrawlTargetEdge.HasValue ? baseBuilder.CrawlLog.LastLinkItem : null);
			if (link == null)
				return;

			var buildableHere = false;
			foreach (var a in buildable)
			{
				if (a.Name == link)
				{
					buildableHere = true;
					break;
				}
			}

			if (!buildableHere)
				return;

			var inProduction = baseBuilder.BuildingsBeingProduced?.ContainsKey(link) ?? false;
			var outcome = published != null
				? CrawlDecisionLog.LinkWaitOutcome(link, inProduction, chosen, law.WantedMcvPrerequisite, law.WantedFrontDefence)
				: CrawlDecisionLog.LinkWaitOutcomeUnpublished(link, chosen);
			if (outcome == null)
				return;

			var cost = world.Map.Rules.Actors.TryGetValue(link, out var linkInfo) ? baseBuilder.ProductionCost(queue, linkInfo) : -1;
			baseBuilder.CrawlLog.LinkWait(link, outcome, chosen, chosenStage?.ToString(), bank, cost, world.WorldTick);
		}

		// Step 0. Bank and in-flight counts are per producer (an earlier start of this sweep is already in them); the owned counts once per sweep.
		BaseBuildSnapshot PipelineSnapshot(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, IBotExpansionTargetProvider law)
		{
#if CAMEO_DEV_LOGGING
			using var bbPlace = BbPlaceScope.Open(baseBuilder.BbSpikeActive, BbPlacePart.SnapshotValues);
#endif
			pipelineCurrentPower = power;
			var b = baseBuilder.Info;
			var now = world.WorldTick;
			if (baseBuilder.OpeningPowerMargin01Armed)
				pipelineOpeningStatusCache.Clear();
			if (!ReferenceEquals(pipelineOwnedFor, playerBuildings))
			{
				pipelineOwned.Clear();
				foreach (var a in playerBuildings)
					pipelineOwned[a.Info.Name] = (pipelineOwned.TryGetValue(a.Info.Name, out var n) ? n : 0) + 1;

				pipelineOwnedFor = playerBuildings;
			}

			if (!staticValuesResolved)
			{
				staticValues = player.PlayerActor.TraitsImplementing<IBotMobileStaticValues>().FirstOrDefault();
				staticValuesResolved = true;
			}

			pipelineBuildableNames.Clear();
			foreach (var a in buildable)
				pipelineBuildableNames.Add(a.Name);

			var armyValues = staticValues != null && MobileStaticRatioCA.MeasureUsable(staticValues.HasSnapshot, staticValues.SnapshotTick, now);
			var s = new BaseBuildSnapshot
			{
				WorldTick = now,
				DefenceQueue = b.DefenseQueues.Contains(Category),
				QueueSplit = baseBuilder.QueueSplitArmed && ThisQueueKind != QueueKind.Shared && SeparateDefenceQueue(),
				ColonyOffer = b.DefenseQueues.Contains(Category) && ColonyWant(law, law?.WantedLinkBuilding)
					&& pipelineBuildableNames.Contains(law.WantedLinkBuilding) ? law.WantedLinkBuilding : null,
				Bank = CashLedger.BuildingBank(AllProducersOn, CashLedger.Bank(playerResources), orderedCostThisSweep),
				ProductionCashReserve = botLimits != null ? botLimits.Info.ProductionCashReserve : -1,
				Paygo = baseBuilder.PaygoArmed,
				ReserveLean = baseBuilder.CashOneReserveArmed ? baseBuilder.ReserveLean() : 1.0,
				TierLine = TierLine,
				LowCashCut = EssentialsOn && !PaygoDefenceQueueOn,
				SustainedActive = SustainedActive,
				DefenceThreatSeen = DefenceThreatSeen(),
				HasArmyValues = armyValues,
				MobileValue = armyValues ? staticValues.MobileValue : 0,
				StaticDefenceValue = armyValues ? StaticDefenceValue(now) : 0,
				Buildable = pipelineBuildableNames,
				HasPowerManager = playerPower != null,
				ExcessPower = EmergencyExcess(),
				PowerMargin = minimumExcessPower,
				PowerType = power?.Name,
				PowerTypeAmount = power == null ? 0 : power.TraitInfos<PowerInfo>().Where(i => i.EnabledByDefault).Sum(p => p.Amount),
				Owned = pipelineOwned,
				InFlight = baseBuilder.BuildingsBeingProduced,
				VariantsOf = PipelineVariantsOf,
				Fractions = b.BuildingFractions,
				BuildingCount = playerBuildings.Length,
				FractionMilli = FractionMilli,
				OrderMilli = OrderMilli,
				IntervalActive = name => b.BuildingIntervals != null && b.BuildingIntervals.ContainsKey(name) && activeBuildingIntervals.ContainsKey(name),
				CoreOnceListedOnly = baseBuilder.BuildAllListedArmed,
				S8RejectedFallthrough = baseBuilder.S8RejectedFallthroughArmed,
				S5CaptureReason = baseBuilder.S5CaptureReasonArmed,
				CaptureUnlockOf = captureUnlockOf ??= name => captureUnlockOffered.Contains(name), // CONSOLIDATE-03 P1: names the S5 reason; bb_s5_capture_reason filters by it
				S8CashHold = baseBuilder.S8CashHoldArmed && !baseBuilder.StageAdmissionB5On,
				S8HoldMaxTicks = b.S8HoldMaxTicks,
				S8HoldMinBankPercent = b.S8HoldMinBankPercent,
				S8HoldName = s8HoldName,
				S8HoldStart = s8HoldStart,
				EconGrowthOpen = EconGrowthOpen(), // PROD-FIX-01 (row econ_state_01): S8/S10 only in Surplus; true with the row off
				PassiveBehind = PassiveRankWaits(), // PASSIVE-RANK-01 (row passive_rank_01): S6 behind S8 in Surplus; false with the row off (read after the line above sampled the state)
				RefineryLostFirst = RefineryLost(queue), // REF-LOSS-CANCEL-01: S1 offers no power plant while the last refinery is lost; false with the row off
			};
#if CAMEO_DEV_LOGGING
			baseBuilder.BbSpikeActive?.PlaceMark(BbPlacePart.SnapshotRules);
#endif
			if (baseBuilder.CashReserveRemovalOn)
			{
				s.ProductionCashReserve = 0;
				s.Paygo = queue.Info.PayUpFront ? CashLedger.PaygoStages.None : CashLedger.PaygoFor(true, true, true, true);
				s.LowCashCut = false;
				s.S8CashHold = false;
			}


			// PROD-FIX-02 B (row defence_queue_first_copies_01): only a split defence queue walks S5 for its listed non-armed first copies; a Shared queue keeps today's walk.
			if (s.QueueSplit && s.DefenceQueue && DefenceQueueFirstCopiesOn)
			{
				s.DefenceFirstCopies = true;
				s.DefenceQueueFirstCopyKind = defenceQueueFirstCopyKind ??= DefenceQueueFirstCopyKindOf;
			}

			// PROD-CAP-01 (row prod_cap_01): production capacity short = the cycle is walked right behind the opening and is open without the tier line.
			s.ProdCapShort = ProdCapShort(s);

			// OUTMATCH-01 (row outmatch_01): behind the outmatch target = extra defence and fraction buildings wait for more cash (units first). 0 with the row off.
			if (!baseBuilder.CashReserveRemovalOn)
				s.OutmatchReserve = OutmatchReserve();

			// CASH-LIVENESS-01 (cl_cap_spend): at the unit cap with spare cash the reserve that keeps cash for units is 0.
			if (baseBuilder.UnitCapSpare())
				s.ProductionCashReserve = 0;

			// c3, c4, c5: S2, S2b, S4, S5, S6, S7, S9 (Pipeline01Stages.cs); S5 reads the counts of this snapshot.
			s.StageSource = stage => PipelineStageNames(stage, queue, buildable, pipelineCurrentPower, law, s);

			// S3: the same gate as ChooseOpeningStandard (switch, building queue, before OpeningStandardMaxTicks, one yard, no front defence want; a want held before first sight does not count).
			if (OpeningStepOn && !s.DefenceQueue && now < b.OpeningStandardMaxTicks
				&& OwnedOrQueuedCount(b.ConstructionYardTypes) <= 1 && !FrontDefenceWanted(law))
			{
				var airRole = pipelineAirRole ??= BaseFix01CA.AirRole(b.ProductionTypes, b.BarracksTypes, b.VehiclesFactoryTypes, b.NavalProductionTypes, b.ConstructionYardTypes);
				s.OpeningActive = true;
				s.OpeningOrder = BaseFix01CA.StandardOrder(b.OpeningSecondBarracksFirstFactions.Contains(player.Faction.InternalName),
					b.OpeningTechBeforeDuplicatesFactions.Contains(player.Faction.InternalName));
				s.OpeningStatus = role =>
				{
					if (!baseBuilder.OpeningPowerMargin01Armed)
						return PipelineOpeningStatus(role, queue, buildable, pipelineCurrentPower, airRole);
					if (!pipelineOpeningStatusCache.TryGetValue(role, out var status))
						pipelineOpeningStatusCache[role] = status = PipelineOpeningStatus(role, queue, buildable, pipelineCurrentPower, airRole);
					return status;
				};
				s.OpeningStuck = PipelineOpeningStuck;
				s.OpeningSatisfied = (role, required) => openingStepSince.Remove((role, required));
			}

			// BQ-ORDER-01 (row bq_order_01): a wanted production building keeps the crawl link out of S2b (and, in Surplus, lifts S8); read after the opening and the capacity read above.
			BqOrderUpdate(s, buildable, law);

			// RICH-BANK-01 (row rich_bank_production_01): reads the capacity test, the opening and the lift above.
			RichBankUpdate(s, queue, buildable, law);

			// MODE-BIAS-01: null (the old uniform roll) unless an armed profile's trigger holds this tick.
			s.BiasMilli = ModeBiasFor(buildable, s);

			return s;
		}

		void OpeningPowerMargin01Prepare(BaseBuildSnapshot snapshot)
		{
#if CAMEO_DEV_LOGGING
			using var bbPlace = BbPlaceScope.Open(baseBuilder.BbSpikeActive, BbPlacePart.SnapshotPower);
#endif
			if (!baseBuilder.OpeningPowerMargin01Armed || snapshot.DefenceQueue || baseBuilder.OpeningPowerMargin01Finished)
				return;

			var factoryRole = baseBuilder.Info.VehiclesFactoryTypes.Count > 0;
			if (factoryRole && OwnedOrQueuedCount(baseBuilder.Info.VehiclesFactoryTypes) > 0)
			{
				baseBuilder.OpeningPowerMargin01FactoryPresent();
				return;
			}

			if (!snapshot.OpeningActive)
			{
				// A front defence request pauses S3. Only a second yard or the tick limit ends it here.
				var b = baseBuilder.Info;
				baseBuilder.OpeningPowerMargin01Inactive(snapshot.WorldTick, OwnedOrQueuedCount(b.ConstructionYardTypes));
				return;
			}

			var next = BaseFix01CA.NextRole(snapshot.OpeningOrder, role =>
			{
				var status = snapshot.OpeningStatus(role);
				return (status.Pick != null, status.Have);
			}, snapshot.OpeningStuck, snapshot.OpeningSatisfied);
			var plants = OwnedOrQueuedCount(baseBuilder.Info.PowerTypes);
			if (next == OpeningRole.None)
			{
				if (!factoryRole)
					baseBuilder.OpeningPowerMargin01ListFinished();
				else
					baseBuilder.OpeningPowerMargin01SetContext(null, 0, BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(next, plants));
				return;
			}

			var name = snapshot.OpeningStatus(next).Pick;
			if (name == null || !world.Map.Rules.Actors.TryGetValue(name, out var nextItem))
				return;

			var firstPower = BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(next, plants);
			baseBuilder.OpeningPowerMargin01SetContext(name, PowerArbiter.PowerChange(nextItem).Demand, firstPower);
		}

		IReadOnlyList<string> PipelineVariantsOf(string name)
		{
			var variants = world.Map.Rules.Actors.TryGetValue(name, out var info) ? info.TraitInfoOrDefault<PlaceBuildingVariantsInfo>() : null;
			if (variants == null || variants.Actors.IsDefaultOrEmpty)
				return null;

			return variants.Actors;
		}

		// S3 role status: the same role -> pick mapping as ChooseOpeningStandard's Status, without the admission votes (A decides instead).
		(string Pick, int Have) PipelineOpeningStatus(OpeningRole role, ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, HashSet<string> airRole)
		{
			var b = baseBuilder.Info;
			switch (role)
			{
				case OpeningRole.Power:
					return (power?.Name, OwnedOrQueuedCount(b.PowerTypes));
				case OpeningRole.Barracks:
					return (OpeningCheapest(queue, buildable, a => b.BarracksTypes.Contains(a.Name), false)?.Name, OwnedOrQueuedCount(b.BarracksTypes));
				case OpeningRole.Refinery:
					// The wanted-refinery rung's pick (refinery law, safety, max and economy gate all apply), as the old slot test.
					return (ChooseWantedRefinery(queue, buildable, power)?.Name, OwnedOrQueuedCount(b.RefineryTypes));
				case OpeningRole.WarFactory:
					return (OpeningCheapest(queue, buildable, a => b.VehiclesFactoryTypes.Contains(a.Name), false)?.Name, OwnedOrQueuedCount(b.VehiclesFactoryTypes));
				case OpeningRole.Radar:
					return (OpeningCheapest(queue, GetRadarProducibles(buildable), a => true, true)?.Name, OwnedRadarProviders());
				case OpeningRole.Airfield:
					return (OpeningCheapest(queue, buildable, a => airRole.Contains(a.Name), false)?.Name, OwnedOrQueuedCount(airRole));
				case OpeningRole.TechCenter:
					return (OpeningCheapest(queue, buildable, a => b.TechChainTypes.Contains(a.Name), true)?.Name, OwnedOrQueuedCount(b.TechChainTypes));
				default:
					var have = playerBuildings.Count(a => a.Info.HasTraitInfo<CashTricklerInfo>())
						+ baseBuilder.BuildingsBeingProduced.Count(kv => kv.Value > 0 && world.Map.Rules.Actors.TryGetValue(kv.Key, out var info) && info.HasTraitInfo<CashTricklerInfo>());
					return (OpeningCheapest(queue, buildable, a => a.HasTraitInfo<CashTricklerInfo>(), true)?.Name, have);
			}
		}

		// ChooseOpeningStandard's Stuck, on the same openingStepSince ledger: cumulative since the step first became the next step.
		bool PipelineOpeningStuck(OpeningRole role, int required)
		{
			var now = world.WorldTick;
			if (!openingStepSince.TryGetValue((role, required), out var since))
			{
				openingStepSince[(role, required)] = now;
				return false;
			}

			return now - since > baseBuilder.Info.OpeningStepStuckTicks;
		}

		// S10 stage caps that need the world: the old roll's in-loop filters (air intel, refinery safety, defence need, RATIO-2X) and the
		// army-share/reserve votes as a cap instead of a post-pick veto. An entry this queue cannot build is no candidate of this queue.
		bool PipelineFractionCapsAdmit(ProductionQueue queue, HashSet<string> buildableNames, string name)
		{
			if (!buildableNames.Contains(name) || !world.Map.Rules.Actors.TryGetValue(name, out var info))
				return false;

			if (!BaseBuilderQueueEvalCA.AirDefenceAdmits(baseBuilder.IsGatedAirDefence(name), baseBuilder.DedicatedAntiAirAllowed))
				return false;

			if (SafetyOn && SafetyAllOn && baseBuilder.Info.RefineryTypes.Contains(name) && baseBuilder.ExpansionRefineryBlockedByAllUnsafe())
				return false;

			// EXP-FOLLOWUP-01 (c2): the yard's P1 refinery under the A2 hold (or with its start in flight) is not rolled in either (BaseBuilderQueueManagerCA.ExpYardP1.cs).
			if (ExpYardP1BlocksRoll(queue, name))
				return false;

			if (DefenceNeedOn && BaseFix01CA.DefenceNeedHolds(true, IsGroundDefence(info), DefenceThreatSeen()))
				return false;

			if (MobileStaticRatioCA.Holds(RatioGate(info, out _)))
				return false;

			return VotesAdmit(queue, info, RecoverySpendPolicyCA.Admission.General);
		}

		// A1-A4 for one type: buildable here, BuildingLimits / ProductionTypeLimit / refinery max (owned + variants + in flight), water and the
		// no-space ban, BuildingDelays (every stage).
		bool PipelineBasicFeasible(HashSet<string> buildableNames, BaseBuildSnapshot s, ActorInfo info, bool producerRecovery = false)
		{
			var name = info.Name;
			if (!buildableNames.Contains(name))
				return false;

			var count = BaseBuildPlanCA.CountOf(s, name);
			if (botLimits != null && baseBuilder.Info.ProductionTypes.Contains(name) && BaseBuilderQueueEvalCA.LimitReached(count, ProductionTypeLimit))
				return false;

			if (baseBuilder.TryGetBuildingLimit(name, out var limit) && BaseBuilderQueueEvalCA.LimitReached(count, limit))
				return false;

			// BUILD-ALL-B: with no refinery standing or in flight at all, the anchor law's max does not hold the listed first copy (V08: seat_8 lost its
			// only refinery at tick 5156 and never built another).
			if (baseBuilder.Info.RefineryTypes.Contains(name) && baseBuilder.HasMaxRefineriesFor(info)
				&& !(baseBuilder.BuildAllListedArmed && baseBuilder.RefineryCountWithQueued() <= 0))
				return false;

#if CAMEO_DEV_LOGGING
			// G-REF-0 (row ref_owner_shadow, log data only): the BUILD-ALL-B bypass overrode a max verdict here.
			if (baseBuilder.Info.RefineryTypes.Contains(name) && baseBuilder.BuildAllListedArmed && baseBuilder.RefineryCountWithQueued() <= 0 && baseBuilder.HasMaxRefineriesFor(info))
				baseBuilder.RefOwnerShadowDev("build_all_b_bypass", info, -1, true, nameof(PipelineBasicFeasible));
#endif

			NoteFailedTest(name, "no_space");
			if (NavalNeedsWater(info) || NoSpaceBanned(name))
				return false;

			// The lost-producer offer protects refinery one before it reaches this point.
			if (producerRecovery)
				return !BuildingStillDelayed(name);

			// REFINERY-FIRST-01: what a due refinery waits for (the lane, the cash) does not go to another item. A refinery and a power plant always pass.
			NoteFailedTest(name, "refinery_first");
			if (RefineryFirstRefuses(info))
				return false;

			// REF2-FIRST-01 (rows ref2_before_radar, ref2_before_prod2): a NEW radar or 2nd production start is not offered while ref2 is due. Every stage passes here, nothing in flight is cancelled.
			NoteFailedTest(name, "ref2");
			if (Ref2Holds(info, buildableNames.Contains))
			{
#if CAMEO_DEV_LOGGING
				if (s.TechChecking != null)
					s.TechSkip(s.TechChecking, "ref2");
#endif
				return false;
			}

			NoteFailedTest(name, "delay");
			return !BuildingStillDelayed(name);
		}

		// S8-CASH-HOLD (row bb_s8_cash_hold): the running hold of this queue manager (the S8 type waiting for cash and the tick the wait was first seen; -1 = none). The state lives
		// across sweeps so the hold ends after HoldMaxTicks even while the type stays unaffordable; it is cleared as soon as a walk no longer finds an S8 type blocked only by cash or an S8 start is admitted.
		string s8HoldName;
		int s8HoldStart = -1;

		void S8HoldUpdate(BaseBuildSnapshot s, BaseBuildPick pick)
		{
			if (!s.S8CashHold)
				return;

			var blocked = pick.Stage == BaseBuildStage.S8ProductionCycle ? null : s.S8CashBlocked;
			if (blocked == null)
			{
				s8HoldName = null;
				s8HoldStart = -1;
				return;
			}

			if (blocked != s8HoldName || s8HoldStart < 0)
			{
				s8HoldName = blocked;
				s8HoldStart = s.WorldTick;
			}

			S8HoldObserved(s, blocked, pick);
		}

		// DEV only, one line per queue and 750 ticks: the type waiting for cash, the bank, the hold age and whether the hold still blocks S10 (reason s8_cash_hold).
#if CAMEO_DEV_LOGGING
		int s8HoldLogged = -750;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void S8HoldObserved(BaseBuildSnapshot s, string blocked, BaseBuildPick pick)
		{
#if CAMEO_DEV_LOGGING
			if (s.WorldTick - s8HoldLogged < 750)
				return;

			s8HoldLogged = s.WorldTick;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): BB-S8-HOLD queue {Category} tick {s.WorldTick} reason s8_cash_hold type {blocked} bank {s.Bank} age {s.WorldTick - s8HoldStart} max {s.S8HoldMaxTicks} active {BaseBuildPlanCA.S8CashHoldActive(s)} stage {pick.Stage}");
#endif
		}

		bool FirstRefineryCashPriority(ProductionQueue queue, ActorInfo item, int bank, ActorInfo power)
		{
			if (!baseBuilder.EconLowCashFirstRefineryApplies(queue) || item == null
				|| !baseBuilder.Info.RefineryTypes.Contains(item.Name) || baseBuilder.RefineryCountWithQueued() > 0)
				return false;

			var refineryCost = Math.Max(0, baseBuilder.ProductionCost(queue, item));
			if (bank < refineryCost)
				return true;

			return power != null && !baseBuilder.FirstRefinerySpendAllowed(queue, power.Name, bank, baseBuilder.ProductionCost(queue, power));
		}

		bool PipelineFeasible(ProductionQueue queue, HashSet<string> buildableNames, ActorInfo power, BaseBuildSnapshot s, BaseBuildCandidate c, out string admitted)
		{
#if CAMEO_DEV_LOGGING
			using var planStep = BbPlanScope.Step(baseBuilder.BbSpikeActive, c.Stage, BbPlanScope.Test);
#endif
			var feasible = PipelineFeasibleCore(queue, buildableNames, power, s, c, out admitted, out var cashCost);
			if (!feasible && baseBuilder.CoverCapOn && ThisQueueKind == QueueKind.Defence
				&& CoverGaps(c.Name, out var asset) > 0 && world.Map.Rules.Actors.TryGetValue(c.Name, out var blocked)
				&& PipelineBasicFeasible(buildableNames, s, blocked) && baseBuilder.HardFloorCrawlGap(blocked))
			{
				if (baseBuilder.WaitingCoverLoad != blocked || baseBuilder.WaitingCoverAsset != asset)
					baseBuilder.WaitingCoverTick = world.WorldTick;
				baseBuilder.WaitingCoverLoad = blocked;
				baseBuilder.WaitingCoverAsset = asset;
			}
			RefFirstServiceFeasible(queue, c, admitted, cashCost, s.Bank);
			if (feasible && !LostProducerOffer(s, c) && RefFirstServiceBlocks(world.Map.Rules.Actors[admitted], c.Stage, s.DefenceThreatSeen, c.Name != admitted))
			{
				NoteFailedTest(c.Name, "first_service_budget");
				admitted = null;
				feasible = false;
			}

			var keepRefineryHold = !LostProducerOffer(s, c) || !RichBankCA.HasFirstTwoRefineries(baseBuilder.RefineryCountWithQueued());
			if (feasible && c.Name == admitted && keepRefineryHold && RefineryBeforeTechBlocks(s, c.Stage, world.Map.Rules.Actors[admitted]))
			{
				NoteFailedTest(c.Name, "refinery_before_tech");
				admitted = null;
				feasible = false;
			}
#if CAMEO_DEV_LOGGING
			if (!feasible && s.TechChecking == c.Name)
				s.TechSkip(c.Name, cashCost > 0 ? "cash" : "feasibility");
#endif

			// EXP-FOLLOWUP-01 (c), DEV row exp_ref_pick_dropped{cause} (regression): a refused S2/S7 refinery candidate (BaseBuilderQueueManagerCA.ExpYardP1.cs). Compiled out of a release.
			if (!feasible)
			{
				ExpRefPickDroppedObserved(queue, buildableNames, s, c, cashCost);
				RefineryFirstNoteRefused(c.Name); // REFINERY-FIRST-01: the lane guard of this visit
			}

			return feasible;
		}

		// S8-CASH-HOLD: A1-A5 pass and only the A6 cash test fails (cost > 0), and the bank is at least minBankPercent percent of that cost.
		bool PipelineCashOnly(ProductionQueue queue, HashSet<string> buildableNames, ActorInfo power, BaseBuildSnapshot s, BaseBuildCandidate c, int minBankPercent)
		{
			if (PipelineFeasibleCore(queue, buildableNames, power, s, c, out _, out var cashCost))
				return false;

			return cashCost > 0 && (long)s.Bank * 100 >= (long)cashCost * minBankPercent;
		}

		// A1-A6, side-effect free in a release build (DEV only: TechChainA6HoldRecord writes its rate-limit map techChainHoldLogged). A5: a start that would leave power short builds the power plant instead (the plant passes A1-A4 itself);
		// with no plant that gives power the candidate goes as the fraction roll did. cashCost > 0 = the start failed ONLY the A6 cash test, at that cost.
		bool PipelineFeasibleCore(ProductionQueue queue, HashSet<string> buildableNames, ActorInfo power, BaseBuildSnapshot s, BaseBuildCandidate c, out string admitted, out int cashCost)
		{
			admitted = null;
			cashCost = 0;
			var replacesProducer = LostProducerOffer(s, c);
			NoteFailedTest(c.Name, "a1_a4_basic"); // DEV only: the last mark before a refusal names the test on the bb_skip row
			if (!world.Map.Rules.Actors.TryGetValue(c.Name, out var info) || !PipelineBasicFeasible(buildableNames, s, info, replacesProducer))
				return false;

			if (!PowerBeforeAllows(queue, info))
				return false;

			var start = info;
			var firstRefineryCashPriority = FirstRefineryCashPriority(queue, info, s.Bank, power);
			// A5 chooses from the same census using the actual blocked load.
			// The lost-last-refinery exception keeps its existing priority.
			var relief = firstRefineryCashPriority ? null : baseBuilder.HardFloorActive
				? baseBuilder.HardFloorPlantForLoad(queue, info)
				: !HasSufficientPowerForActor(info) ? power : null;
			if (relief != null && relief != info
				&& relief.TraitInfos<PowerInfo>().Where(i => i.EnabledByDefault).Sum(p => p.Amount) > 0
				&& !RefLossRefineryFirst(queue, info))
			{
				if (c.Stage == BaseBuildStage.S5CoreOnce && baseBuilder.BuildForwardHold(info.Name))
				{
					NoteFailedTest(c.Name, "a5_relief_hold");
					return false;
				}

				NoteFailedTest(c.Name, "a5_relief_basic");
				if (!PipelineBasicFeasible(buildableNames, s, relief))
					return false;

				start = relief;
			}

			NoteFailedTest(c.Name, "a5_power");
			if (!firstRefineryCashPriority && !(coverRelief != null && c.Stage == BaseBuildStage.S1Power && start == power
				? baseBuilder.PowerAllowsPick(queue, start, coverRelief)
				: baseBuilder.PowerAllowsPick(queue, start, start == info ? null : info)))
				return false;

			var startCost = baseBuilder.ProductionCost(queue, start);
			NoteFailedTest(c.Name, "a6_first_refinery");
			if (!baseBuilder.FirstRefinerySpendAllowed(queue, start.Name, s.Bank, startCost))
			{
				cashCost = startCost;
				return false;
			}

			NoteFailedTest(c.Name, "a6_ledger");
			if (!firstRefineryCashPriority && baseBuilder.CashReserveRemovalOn && !CashLedger.AdmitWithoutSaving(queue, start, s.Bank, startCost))
			{
				FrontObjectiveCashLog(queue, c.Name, s.Bank, startCost, "ledger");
				cashCost = startCost;
				return false;
			}

			NoteFailedTest(c.Name, "a6_stage");

			// CONSOLIDATE-03 P2 (a): A6 is the cash ledger's building admission (the same test, CashLedger.AdmitBuilding).
			var a6Reserve = OutmatchCA.StageReserve(c.Stage, CashLedger.BuildingReserve(c.Stage, s.ProductionCashReserve, s.ReserveLean), s.OutmatchReserve);
			StageAdmitShadowRecord(c, s.Bank, startCost, a6Reserve, s.Paygo, queue, start, s); // M8 B1 shadow (DEV only, compiled out of a release build)
			if (replacesProducer)
			{
				if (!CashLedger.AdmitWithoutSaving(queue, start, s.Bank, startCost))
				{
					cashCost = startCost;
					return false;
				}
			}
			else if (!firstRefineryCashPriority && !CashLedger.AdmitStage(s.Paygo, c.Stage, s.Bank, startCost, a6Reserve)) // B6 gate 19 + M8 B1 (design 01 section 2): an armed stage (S9 with B6; S2 and S7 with B1; S4 with B7; S1, S3, S5, S6, S8 and S10 with B5) has no A6 test on the armed path; the need hold and its UnitCapSpare waiver stay upstream
			{
				// TECHCHAIN-PAYGO-01 (bb_techchain_paygo): an S3/S5 tech-chain start rides with any bank above 0 while no other tech-chain item is in flight.
				// Off, or any other start: the full-cost test as before. A held tech-chain start writes the DEV row pipeline_a6_hold.
				// BUILD-ALL-B (bb_build_all_listed): every S5 start (a listed first copy, or the power plant A5 put in its place) rides the same way while no
				// other listed first copy is in flight, so the high-tech factory no longer needs a place on the TechChainTypes list.
				var techChainStart = baseBuilder.Info.TechChainTypes.Contains(start.Name);
				var listedWaived = baseBuilder.BuildAllListedArmed && BuildAllListed.Waives(c.Stage, s.Bank, ListedFirstCopiesInFlight(queue, s));
				if (baseBuilder.PowerBeforeDrain01AOn && c.Stage == BaseBuildStage.S1Power
					&& powerBeforeChoice != null && start == powerBeforeChoice
					&& powerBeforeVisit.MayIssue(world.WorldTick)
					&& CashLedger.AdmitWithoutSaving(queue, start, s.Bank, startCost))
					listedWaived = true;
				if (!listedWaived && (!techChainStart || !(baseBuilder.TechChainPaygoArmed && TechChainPaygo.Waives(c.Stage, s.Bank, TechChainInFlight()))))
				{
					if (techChainStart || c.Stage == BaseBuildStage.S5CoreOnce)
						TechChainA6HoldRecord(start.Name, c.Stage, s.Bank, startCost);

					FrontObjectiveCashLog(queue, c.Name, s.Bank, startCost, "stage_cash");
					cashCost = startCost;
					return false;
				}
			}

			NoteFailedTest(c.Name, "a7_demand");

			// ECON-A-FIX (R5) exclusivity, a pure query: never duplicate a demand-bound name on this producer.
			if (baseBuilder.ExpansionPrebuildEnabled && baseBuilder.DemandForQueuedItem(start.Name, queue.Actor) != null)
				return false;

			admitted = start.Name;
			return true;
		}

		// TECHCHAIN-PAYGO-01: tech-chain items queued or in production (any producer), so a pay-as-you-go start never stacks on another one.
		int TechChainInFlight()
		{
			var n = 0;
			foreach (var kv in baseBuilder.BuildingsBeingProduced)
				if (kv.Value > 0 && baseBuilder.Info.TechChainTypes.Contains(kv.Key))
					n += kv.Value;

			return n;
		}

		// BUILD-ALL-B: listed first copies queued or in production in THIS queue only (Opus ruling: separate queues never gate each other), and none of the
		// type (variants counted) stands. Owned-only on purpose: an in-flight copy of a type that already stands is a second copy, not a first one.
		int ListedFirstCopiesInFlight(ProductionQueue queue, BaseBuildSnapshot s) =>
			BuildAllListed.FirstCopiesInQueue(queue.AllQueued().Select(i => i.Item), baseBuilder.Info.BuildingFractions, name => BaseBuildPlanCA.CountOf(s, name));

		// BUILD-ALL-B, DEV only: the admitted start goes to the record-only planner observers (the DEV player telemetry). Compiled out of a release build.
		IBotBuildingPickObserver[] pickObservers;

		IBotBuildingPickObserver[] PickObservers => pickObservers ??= world.WorldActor.TraitsImplementing<IBotBuildingPickObserver>().ToArray();

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void PickObserved(string actor, BaseBuildStage stage, string candidate, int bank)
		{
			foreach (var o in PickObservers)
				o.BuildingPicked(player, world.WorldTick, actor, stage.ToString(), candidate, bank);

#if CAMEO_DEV_LOGGING
			// CRAWL-FIX-E X5 (crawl_refinery_follow): the stage that won this start, for the planner's follow row (log data only).
			if (!baseBuilder.Info.DefenseQueues.Contains(Category))
			{
				baseBuilder.LastBuildingPickStage = stage;
				baseBuilder.LastBuildingPickTick = world.WorldTick;
			}
#endif
		}

		// bb_skip (Opus ruling 11-25, Haiku V08C RCA: 17 of 18 missing buildings were never offered), DEV only: every listed BuildingFractions type this queue
		// can build now with no copy owned or in flight that the walk did not start, as offered_rejected (the stage that offered it, and why it was rejected)
		// or not_offered (the stage that returned, None = no pick, and why). The observer dedupes per (player, queue, type) and rate-limits. Compiled out of a release build together with its arguments.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void SkipsObserved(List<ActorInfo> buildable, BaseBuildSnapshot s, BaseBuildPick pick)
		{
#if CAMEO_DEV_LOGGING
			using var bbPlace = BbPlaceScope.Open(baseBuilder.BbSpikeActive, BbPlacePart.ObserverSkips);
#endif
			if (PickObservers.Length == 0 || s.Fractions == null)
				return;

			var names = pipelineFeasibility.VisitNames;
			var stage = pick.IsNone ? "None" : pick.Stage.ToString();
			var walkReason = pick.IsNone ? "no_pick" : pick.Stage < BaseBuildStage.S5CoreOnce ? "earlier_stage" : pick.Stage == BaseBuildStage.S5CoreOnce ? "other_first_copy"
				: "not_admitted_s5";
			// Retain the same stable ordinal order, sorting only possible skip rows.
#if CAMEO_DEV_LOGGING
			// OrderBy filters and sorts on its first MoveNext. Do not time the per-key callbacks as sort.
			var sorting = baseBuilder.BbSpikeActive;
			sorting?.ObserverMark(BbObserverPart.Sort);
#endif
			foreach (var kv in s.Fractions.Where(pair => pair.Value > 0 && pair.Key != pick.Name && names.Contains(pair.Key))
				.OrderBy(pair => pair.Key, StringComparer.Ordinal))
			{
#if CAMEO_DEV_LOGGING
				if (sorting != null)
				{
					sorting.ObserverMark(BbObserverPart.Rest);
					sorting = null;
				}
#endif
				if (BaseBuildPlanCA.CountOf(s, kv.Key) != 0)
					continue;

				// The ACTUAL offered set of this walk: an offered type was rejected (stage = the offering stage); a type no stage offered is not_offered (stage =
				// the stage that returned, detail = why the walk ended there).
				var offered = false;
				(BaseBuildStage Stage, string Reason) rejection = default;
				if (s.Offered != null)
					offered = s.Offered.TryGetValue(kv.Key, out rejection);

				foreach (var o in PickObservers)
					o.BuildingSkipped(player, world.WorldTick, kv.Key, Category, offered ? rejection.Stage.ToString() : stage, offered ? "offered_rejected" : "not_offered",
						offered ? FailedTestDetail(kv.Key, rejection.Reason) : walkReason);
			}
#if CAMEO_DEV_LOGGING
			sorting?.ObserverMark(BbObserverPart.Rest); // Empty result.
#endif
		}

		// S8-STARVE-01 (row bb_s8_rejected_fallthrough), DEV only: the walk offered S8 types under SUSTAINED cash, none was admitted, and S9 or S10 picked instead (the exact
		// case the row opens). One debug line per queue and 750 ticks: queue, tick, bank, tier line, S8 offers, the stage and candidate that won. Compiled out of a release build.
#if CAMEO_DEV_LOGGING
		int s8FallthroughLogged = -750;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void S8FallthroughObserved(BaseBuildSnapshot s, BaseBuildPick pick)
		{
#if CAMEO_DEV_LOGGING
			if (!s.S8RejectedFallthrough || !s.SustainedActive || s.TierLine <= 0 || s.S8Offers == 0 || pick.IsNone)
				return;

			if (pick.Stage != BaseBuildStage.S9ExtraDefence && pick.Stage != BaseBuildStage.S10Fractions)
				return;

			var now = world.WorldTick;
			if (now - s8FallthroughLogged < 750)
				return;

			s8FallthroughLogged = now;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): BB-S8-FALLTHROUGH queue {Category} tick {now} bank {s.Bank} line {s.TierLine} s8_offers {s.S8Offers} stage {pick.Stage} candidate {pick.Candidate} tests {pick.Tests}");
#endif
		}

		// CONSOLIDATE-03 P1 (b), bb_decide_row, DEV only: arms the per-walk refusal list of the arbiter when a recorder is present.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefusalsCollect(BaseBuildSnapshot s)
		{
#if CAMEO_DEV_LOGGING
			// Even a changed signature cannot emit sooner. Keep Offered independent for bb_skip.
			if (PickObservers.Length > 0 && world.WorldTick - decideLogged >= 25)
				s.Refusals = new List<BuildingRefusal>();
#endif
		}

#if CAMEO_DEV_LOGGING
		string decideSignature;
		int decideLogged = -750;
#endif

		// CONSOLIDATE-03 P1 (b), bb_decide_row (S8_STARVE_01 telemetry ask), DEV only: the walk's winner, its deciding named rule and every refusal, as one bb_decide row per queue
		// when the decision changes (at most one per 25 ticks) or every 750 ticks while it stays the same. Compiled out of a release build with its arguments.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void DecideObserved(BaseBuildSnapshot s, BaseBuildPick pick)
		{
#if CAMEO_DEV_LOGGING
			using var bbPlace = BbPlaceScope.Open(baseBuilder.BbSpikeActive, BbPlacePart.ObserverDecide);
			if (s.Refusals == null || PickObservers.Length == 0)
				return;

			var probe = baseBuilder.BbSpikeActive;
			probe?.ObserverMark(BbObserverPart.Format, s.Refusals.Count);
			var decider = pick.IsNone ? BuildingRule.None : BuildingPickArbiter.RuleOf(pick.Stage, s, pick.Candidate);
			// ROUTE-REASON-01 (b): a refused claim names the building tested in place of the offer, e.g. handofnod>nuke:ClaimRefused.
			var named = s.Refusals;
			if (s.ClaimSwapIns != null)
				named = s.Refusals.Select(r => r.Reason == BuildingReason.ClaimRefused && r.Name != null && s.ClaimSwapIns.TryGetValue(r.Name, out var swap)
					? (r with { Name = r.Name + ">" + swap }) : r).ToList();
			var refusals = BuildingPickArbiter.Summary(named, 24);
			var signature = $"{(pick.IsNone ? "-" : pick.Candidate)}|{decider}|{refusals}";
			probe?.ObserverMark(BbObserverPart.Rest);
			var now = world.WorldTick;
			if (now - decideLogged < (signature == decideSignature ? 750 : 25))
				return;

			decideSignature = signature;
			decideLogged = now;
			probe?.ObserverMark(BbObserverPart.Write);
			foreach (var o in PickObservers)
				o.BuildingDecided(player, now, Category, s.SustainedActive, s.Bank, s.TierLine, pick.IsNone ? "" : pick.Name, pick.IsNone ? "None" : pick.Stage.ToString(),
					decider.ToString(), s.S8Offers, s.Refusals.Count, refusals);
			probe?.ObserverMark(BbObserverPart.Rest);
#endif
		}

		// bb_skip: the feasibility test each candidate of this walk last stopped at. The marks are written in a DEV build only (the calls are compiled out).
		readonly Dictionary<string, string> failedTests = new(StringComparer.Ordinal);

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void NoteFailedTest(string name, string test) => failedTests[name] = test;

		string FailedTestDetail(string name, string reason) =>
			reason == "infeasible" && failedTests.TryGetValue(name, out var test) ? reason + ":" + test : reason;

		// bb_skip, DEV only: arms the per-walk offered-set collector when a recorder is present.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void OfferedCollect(BaseBuildSnapshot s)
		{
			failedTests.Clear();
			if (PickObservers.Length > 0)
				s.Offered = new Dictionary<string, (BaseBuildStage Stage, string Reason)>(StringComparer.Ordinal);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefineryHeldObserved(string gate)
		{
			var refineries = baseBuilder.RefineryCountWithQueued();
			foreach (var o in PickObservers)
				o.RefineryHeld(player, world.WorldTick, gate, refineries, Category);
		}

		// TECHCHAIN-PAYGO-01, DEV only: last pipeline_a6_hold tick per name. Null until the first row, and always null in a release build (its only writer is compiled out).
		Dictionary<string, int> techChainHoldLogged;

		// M8 B1 shadow limiter (DEV only): last logged tick per name. Null until the first row; its only writer is compiled out of a release build.
		Dictionary<string, int> stageShadowLogged;

		// M8 B5 F4 (DEV shadow only, evaluated after the shadow limiter): whether the OLD path's waiver would have started this candidate once the A6 test fails.
		// Mirrors PipelineFeasibleCore's waiver branch: BuildAllListed, or TechChainPaygo for a tech-chain start. The row field old_waived reads it.
		bool OldWaived(ProductionQueue queue, ActorInfo start, BaseBuildCandidate c, BaseBuildSnapshot s)
		{
			var techChainStart = baseBuilder.Info.TechChainTypes.Contains(start.Name);
			var listedWaived = baseBuilder.BuildAllListedArmed && BuildAllListed.Waives(c.Stage, s.Bank, ListedFirstCopiesInFlight(queue, s));
			return listedWaived || (techChainStart && baseBuilder.TechChainPaygoArmed && TechChainPaygo.Waives(c.Stage, s.Bank, TechChainInFlight()));
		}

		// M8 B1 shadow (M8-1), DEV only: every S2 or S7 start the armed set lets through, with the old A6 result (would_refuse_today). Reason refinery_a6 for a
		// refinery candidate, s2b_a6 for any other S2 want (a link, a due MCV prerequisite, a front defence). M8 B7 (s4_a6): every S4 start the armed set lets through, with the same old A6 result.
		// Keyed by the ORIGINAL candidate, before any A5 swap.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void StageAdmitShadowRecord(BaseBuildCandidate c, int bank, int cost, int reserve, CashLedger.PaygoStages paygo, ProductionQueue queue, ActorInfo start, BaseBuildSnapshot s)
		{
			// M8 B5 shadow: the same row for S1, S3, S5, S6, S8 and S10 (reason b5_a6, observer BuildingB5Shadow). B6's S9 has no shadow. B7's S4 keeps the B1 row (reason s4_a6).
			var b1Stage = c.Stage == BaseBuildStage.S2ExpansionRefinery || c.Stage == BaseBuildStage.S7RefineryPerField;
			var b5Stage = c.Stage == BaseBuildStage.S1Power || c.Stage == BaseBuildStage.S3Opening || c.Stage == BaseBuildStage.S5CoreOnce
				|| c.Stage == BaseBuildStage.S6PassiveIncome || c.Stage == BaseBuildStage.S8ProductionCycle || c.Stage == BaseBuildStage.S10Fractions;
			if (!CashLedger.Has(paygo, c.Stage) || (!b1Stage && !b5Stage && c.Stage != BaseBuildStage.S4AntiRush))
				return;

			// Rate limit per name, as pipeline_a6_hold: checked before the row is built, so a refused candidate costs one row per window, not one per sweep.
			var now = world.WorldTick;
			stageShadowLogged ??= new Dictionary<string, int>();
			// Keyed by name, stage and the old A6 result (Fable N2, F4): a row with would_refuse_today=false must not hide a true row for the same name, and one name
			// can be offered at two stages (a power plant at S1 and S10, a refinery at S2 and S5), so the stage is in the key too.
			var wouldRefuse = !CashLedger.AdmitBuilding(bank, cost, reserve).Ok;
			var shadowKey = c.Name + "|" + c.Stage + (wouldRefuse ? "|old_refuse" : "|old_pass");
			if (!TechChainPaygo.HoldLogDue(stageShadowLogged.TryGetValue(shadowKey, out var last) ? last : -1, now))
				return;

			stageShadowLogged[shadowKey] = now;
			if (b5Stage)
			{
				foreach (var o in PickObservers)
					o.BuildingB5Shadow(player, now, c.Name, c.Stage.ToString(), "b5_a6", wouldRefuse, OldWaived(queue, start, c, s), bank, cost);
				return;
			}

			var reason = c.Stage == BaseBuildStage.S4AntiRush ? "s4_a6" : baseBuilder.Info.RefineryTypes.Contains(c.Name) ? "refinery_a6" : "s2b_a6";
			foreach (var o in PickObservers)
				o.BuildingB1Shadow(player, now, c.Name, c.Stage.ToString(), reason, wouldRefuse, bank, cost);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechChainA6HoldRecord(string name, BaseBuildStage stage, int bank, int cost)
		{
			techChainHoldLogged ??= new Dictionary<string, int>();
			var now = world.WorldTick;
			if (!TechChainPaygo.HoldLogDue(techChainHoldLogged.TryGetValue(name, out var last) ? last : -1, now))
				return;

			techChainHoldLogged[name] = now;
			AIUtils.BotDebug("{0} pipeline_a6_hold name={1} stage={2} bank={3} cost={4} paygo={5} tick={6}",
				player, name, stage, bank, cost, baseBuilder.TechChainPaygoArmed, now);

			// BUILD-ALL-B: the same row into the DEV telemetry file (BotDebug alone reaches only the in-game chat, so V08 had no such row on disk).
			foreach (var o in PickObservers)
				o.BuildingA6Held(player, now, name, stage.ToString(), bank, cost);
		}

		// A7: the atomic claims of TickQueue (crawl link, front defence), taken only for the candidate the planner is about to admit. A refused
		// claim holds nothing (the claim contract of IBaseBuildFeasibility). The demand refinery reservation does not apply: the pipeline makes no demand picks.
		// CRAWL-FIX-E X6 (row crawl_exhausted_keep_cash): before the crawl link's claim the pre-start probe may refuse it (a proven exhausted forward search keeps the cash); stage = the planner
		// candidate's stage, null = the QUEUE-BUSY rescue. Row off (or this queue's rescue off) = master's claim.
		bool PipelineTryClaim(ProductionQueue queue, IBotExpansionTargetProvider law, string admitted, BaseBuildStage? stage = null)
		{
#if CAMEO_DEV_LOGGING
			using var planStep = BbPlanScope.Step(baseBuilder.BbSpikeActive, stage ?? BaseBuildStage.None, BbPlanScope.Commit);
#endif
			if (law == null)
				return true;

			var info = world.Map.Rules.Actors[admitted];
			if (ColonyWant(law, admitted) && stage != BaseBuildStage.S2ExpansionRefinery)
				return admitted != law.WantedFrontDefence || law.TryClaimFrontDefence(queue.Actor, admitted, baseBuilder.ProductionCost(queue, info));
			if (ColonyWant(law, admitted) && (PlannerTypeInFlight(admitted) || !baseBuilder.HardFloorAllowsCrawlWant(info)))
				return false;
			if (admitted == law.WantedLinkBuilding && CrawlProbeRefuses(queue, law, admitted, stage))
				return false;

			if (admitted == law.WantedLinkBuilding && !law.TryClaimCrawlLink(queue.Actor, admitted, baseBuilder.ProductionCost(queue, info)))
				return false;

			if (admitted == law.WantedLinkBuilding && CrawlKeepCashOn(law) && (stage == null || stage == BaseBuildStage.S2ExpansionRefinery))
				CrawlProbeObserved(admitted, CrawlProbeCA.Choice.Start, admitted); // DEV only: a found or pending probe let the link start

			if (ColonyWant(law, admitted))
			{
#if CAMEO_DEV_LOGGING
				if (CameoTelemetry.Enabled(world))
					Log.Write("debug", $"ZERG-CREEP-CRAWL t={world.WorldTick} seat={player.InternalName} link={admitted} gives_requires={ExtendsArea(info)} queue={Category}");
#endif
				return true;
			}

			return admitted != law.WantedFrontDefence || law.TryClaimFrontDefence(queue.Actor, admitted, baseBuilder.ProductionCost(queue, info));
		}

		// RATIO-2X-01: whether an admitted start is a static defence the tracker records (RatioGate's isDefence, without a verdict).
		bool PipelineRatioRecords(ActorInfo item)
		{
			if (!RatioActive())
				return false;

			if (!staticValuesResolved)
			{
				staticValues = player.PlayerActor.TraitsImplementing<IBotMobileStaticValues>().FirstOrDefault();
				staticValuesResolved = true;
			}

			return staticValues != null && staticValues.IsStaticDefence(item);
		}

		// The admitted start: the same tail as TickQueue's admission (order, storage observation, ratio record, share bookkeeping, producer order,
		// sweep cost, in-flight count, interval). The only place the planned path writes state besides the A7 claim. Keep in step with TickQueue.
		bool AdmitPlanned(IBot bot, ProductionQueue queue, ActorInfo item, BaseBuildStage stage = BaseBuildStage.None, bool defenceThreat = false, bool powerRelief = false)
		{
			// The planner checks the actual pick before settling the probe. ExpYardP1 checks its stricter
			// no-recovery rule before handoff. Do not charge a second power margin at emission.
			pauseBuilding ??= player.PlayerActor.TraitsImplementing<IBotRequestPauseBuildingProduction>().ToArray();
			var cost = baseBuilder.ProductionCost(queue, item);
			var ratioDefence = PipelineRatioRecords(item);
			RefineryFirstNoteStart(queue, item); // REFINERY-FIRST-01: before the start counts as in flight

			baseBuilder.RecordOpeningStructureQueued(queue, item);
			baseBuilder.BuildOrderKnobs?.NotifyQueued(item.Name);

			var storageReservation = baseBuilder.StorageAdmissionObserving
				? baseBuilder.StorageObservation.ObserveEmitting(world, playerResources, queue, item.Name, cost, baseBuilder.Info)
				: null;
			baseBuilder.HardFloorNoteOrder(queue, item);
			var produceOrder = Order.StartProduction(queue.Actor, item.Name, 1);
#if CAMEO_DEV_LOGGING
			if (SpendShadow.For(player) is { } spend)
			{
				var spendLaw = baseBuilder.RefineryLawProvider();
				var link = spendLaw?.WantedLinkBuilding == item.Name;
				var origin = link ? "crawl_link" : spendLaw?.WantedMcvPrerequisite == item.Name ? "mcv_prerequisite" : "unknown";
				spend.Started(this, "base_builder", origin, queue, item, cost, SpendLanes.Buildings, link ? SpendLane.Grow : null, pauseBuilding);
			}
#endif
			var firstService = RefFirstServiceForStart(queue, item);
			var observer = baseBuilder.TrackStart(queue, item, produceOrder, storageReservation, firstService);
			if (observer == null || !(bot is IBotOrderTracking tracking && tracking.QueueOrderTracked(produceOrder, observer)))
			{
				baseBuilder.UntrackedStart(produceOrder);
				bot.QueueOrder(produceOrder);
			}
			PowerBeforeIssued(item);

			if (storageReservation != null)
				baseBuilder.StorageObservation.NoteEmitted(storageReservation, world.WorldTick);

			if (baseBuilder.RefFirstServiceArmed)
				baseBuilder.FirstServiceStarted(baseBuilder.Info.RefineryTypes.Contains(item.Name), RefFirstServiceCounted(item, stage, defenceThreat, powerRelief));

			queuedAt[queue.Actor.ActorID] = (item.Name, world.WorldTick);
			if (stage == BaseBuildStage.S2ExpansionRefinery || !baseBuilder.CreepCrawlOn || !CreepLinkCA.Colony(item))
				baseBuilder.RefineryLawProvider()?.NoteCrawlLinkOrdered(queue.Actor, item.Name); // D5: the order uses the planner's admission (one link per admission)

			if (ratioDefence)
				baseBuilder.StaticRatio.Record(world.WorldTick, item.Name, ValuedCost(item));

			foreach (var p in pauseBuilding)
				p.BuildingAdmitted(item, cost);

			baseBuilder.RecordProducerOrder(queue.Actor, item.Name);
			itemQueuedThisTick = true;
			orderedCostThisSweep += Math.Max(0, cost);

			// As TickQueue (PROD-BUSY-01): with every producer served in one sweep a start counts as in flight at once.
			if (AllProducersOn)
				baseBuilder.BuildingsBeingProduced[item.Name] = (baseBuilder.BuildingsBeingProduced.TryGetValue(item.Name, out var inFlight) ? inFlight : 0) + 1;

			// G-REF-1: the same start, for the unbound refinery count (this world tick only).
			if (AllProducersOn)
				baseBuilder.NoteRefineryStart(item.Name);

			SetBuildingInterval(item.Name);
#if CAMEO_DEV_LOGGING
			LogRefineryFieldStateQueueAccepted(queue, item.Name, stage.ToString(), firstService);
#endif
			return true;
		}

		// IBaseBuildFeasibility over the queue manager's own checks, rebound to the producer at every planned sweep.
		sealed class PipelineFeasibility : IBaseBuildFeasibility
		{
			readonly BaseBuilderQueueManagerCA qm;
			readonly HashSet<string> buildableNames = new(StringComparer.Ordinal);
			ProductionQueue queue;
			ActorInfo power;
			IBotExpansionTargetProvider law;
			BaseBuildSnapshot snapshot;

			public HashSet<string> VisitNames => buildableNames;

			public PipelineFeasibility(BaseBuilderQueueManagerCA qm)
			{
				this.qm = qm;
			}

			public void Begin(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, IBotExpansionTargetProvider law, BaseBuildSnapshot snapshot)
			{
				this.queue = queue;
				this.power = power;
				this.law = law;
				this.snapshot = snapshot;
				buildableNames.Clear();
				foreach (var a in buildable)
					buildableNames.Add(a.Name);
				snapshot.RollBuildable = qm.RollBuildableOn ? buildableNames : null; // ROLL-BUILDABLE-01 (row roll_buildable_01)
			}

			public bool StageAdmits(BaseBuildCandidate candidate)
			{
				if (LostProducerOffer(snapshot, candidate))
					return buildableNames.Contains(candidate.Name);

				var admits = qm.PipelineStageAdmits(queue, buildableNames, candidate);
				if (!admits && candidate.Stage == BaseBuildStage.S2ExpansionRefinery
					&& qm.baseBuilder.Info.RefineryTypes.Contains(candidate.Name))
					qm.RefFirstServiceS2Outcome(queue, null);

				return admits;
			}

			public bool Feasible(BaseBuildCandidate candidate, out string admitted) =>
				qm.PipelineFeasible(queue, buildableNames, power, snapshot, candidate, out admitted);

			public bool TryClaim(BaseBuildCandidate candidate, string admitted) => qm.PipelineTryClaim(queue, law, admitted, candidate.Stage);

			public bool CashOnlyBlocked(BaseBuildCandidate candidate, int minBankPercent) =>
				qm.PipelineCashOnly(queue, buildableNames, power, snapshot, candidate, minBankPercent);

#if CAMEO_DEV_LOGGING
			public void StageEntered(BaseBuildStage stage) => qm.baseBuilder.BbSpikeActive?.PlanMark(BbPlanScope.Cell(stage, BbPlanScope.Offer));
#endif
		}
	}
}
