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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CONSOLIDATE-01 c5 (CONSOLIDATE_01_DESIGN.md 3.1): the defence stages of the staged planner. S4 = the anti-rush base set (rows bb_antirush_set), S9 = the extra
	// defences after a seen threat (row bb_extra_defence), and the threat-scaled defence cap (DefenceCapCA, row af2_defence_cap) that bounds S9 and the defences of the S10
	// roll. The sources are QUERIES (a name list, no claim, no record, no marker): the admitted start's side effects stay in AdmitPlanned, and RATIO-2X still records the
	// start there. No PickOrPower result is dereferenced here (the V07 crash: PickOrPower returns null with no power plant buildable): A5 of the planner swaps the power
	// plant in and is itself null-safe.
	partial class BaseBuilderQueueManagerCA
	{
		// The planner falls through at most this many anti-rush candidates (the K bound must not be spent on one stage).
		const int AntiRushStageMaxCandidates = 3;

		bool AntiRushSetOn => baseBuilder.AntiRushSetArmed;

		bool ExtraDefenceOn => baseBuilder.ExtraDefenceArmed;

		// S4 (R3): while fewer than the tier's N ground defences are owned or queued and a production building stands, the ground defences the bank can pay now (with StageAdmissionB7 armed: every ground defence, the rank decides, the bank does not cut),
		// the type with the fewest copies first, then the cheapest (AntiRushCA.Order). Reserve 0 (stage S4 < S8), no need gate, no seen-threat rule, no RATIO-2X (D1).
		// Walls, limits and the no-space ban are filtered here as in ChooseAntiRushBase; A1-A6 test the rest and the planner falls through to the next type.
		IEnumerable<string> PipelineAntiRushStage(ProductionQueue queue, List<ActorInfo> buildable)
		{
			if (!AntiRushSetOn || playerBuildings == null)
				yield break;

			if (!EarlyDefenceWanted())
				yield break;

			var bank = CashLedger.BuildingBank(AllProducersOn, CashLedger.Bank(playerResources), orderedCostThisSweep);
			var candidates = new List<(string Name, int Cost, int OwnedOrQueued)>();
			foreach (var info in buildable)
			{
				if (!IsGroundDefence(info) || NoSpaceBanned(info.Name))
					continue;

				// M8 B7 (design 16ec5bdd section 4, site 1): armed, the bank does not cut a candidate; the rank decides. s4_filter (DEV) records the defence the bank term would have cut.
				if (baseBuilder.ProductionCost(queue, info) > bank)
				{
					S4FilterShadowRecord(info, bank, baseBuilder.ProductionCost(queue, info));
					if (!baseBuilder.StageAdmissionB7On)
						continue;
				}

				var count = OwnedOrQueuedCount([info.Name]);
				if (baseBuilder.TryGetBuildingLimit(info.Name, out var limit) && BaseBuilderQueueEvalCA.LimitReached(count, limit))
					continue;

				// DEF-RATIO-PERS-01 / audit A4: while the waiver holds the start is exempt from RATIO-2X; once it ends the ratio applies to S4 too.
				if (!EarlyDefenceWaiverNow() && MobileStaticRatioCA.Holds(RatioGate(info, out _)))
					continue;

				candidates.Add((info.Name, ValuedCost(info), count));
			}

			foreach (var name in AntiRushCA.Order(candidates, AntiRushStageMaxCandidates))
				yield return name;
		}

		// M8 B7 shadow (s4_filter), DEV only: an S4 ground defence the old bank term cuts (its cost is above the bank). Armed, the start is admitted and the rank decides;
		// the row shows which defence started below its cost. Rate limited per name, as the other shadow rows, and written through the B1 shadow observer row (reason s4_filter).
		Dictionary<string, int> s4FilterLogged;

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void S4FilterShadowRecord(ActorInfo info, int bank, int cost)
		{
			if (!baseBuilder.StageAdmissionB7On)
				return;

			var now = world.WorldTick;
			s4FilterLogged ??= new Dictionary<string, int>();
			if (!TechChainPaygo.HoldLogDue(s4FilterLogged.TryGetValue(info.Name, out var last) ? last : -1, now))
				return;

			s4FilterLogged[info.Name] = now;
			foreach (var o in PickObservers)
				o.BuildingB1Shadow(player, now, info.Name, BaseBuildStage.S4AntiRush.ToString(), "s4_filter", true, bank, cost);
		}

		// CONSOLIDATE-03 P1 (a): the ONE early-defence test (EarlyDefencePlan), read by S4 above and by the MODE-BIAS antirush profile (AntiRushWantedNow). The ground
		// defences owned (standing) or queued (in flight) against the plan's count, once a production building stands.
		bool EarlyDefenceWanted()
		{
			if (playerBuildings == null)
				return false;

			var b = baseBuilder.Info;
			var hasProduction = playerBuildings.Any(a => b.ProductionTypes.Contains(a.Info.Name));
			if (hasProduction && baseBuilder.EarlyFirstProductionTick < 0)
				baseBuilder.EarlyFirstProductionTick = world.WorldTick;

			// EARLY-DEF-SET-01: the early set does not wait for a sighting.
			if (baseBuilder.EarlyDefenceSetArmed)
			{
				EarlyDefenceSetResult();
				return EarlyDefenceSetWanted(hasProduction);
			}

			// DEFENCE-ON-SIGHT-01: nothing is wanted before the second refinery while no danger to the base was seen (a turtle may start one).
			return EarlyDefencePlan.Wanted(hasProduction, EarlyDefenceHave(), EarlyDefenceCount()) && !EarlyDefenceUnseen();
		}

		// EARLY-DEF-SET-01: never before the first refinery stands; on a long way the set starts later.
		bool EarlyDefenceSetWanted(bool hasProduction)
		{
			var b = baseBuilder.Info;
			// The first refinery must stand: a queued one still takes its payments, and the set would share them (order item 5).
			if (b.RefineryTypes.Count > 0 && AIUtils.CountActorByCommonName(baseBuilder.RefineryBuildings) <= 0)
				return false;

			var distance = baseBuilder.EarlyDefenceMapDistance();
			var offset = distance < 0 ? 0 : EarlyDefencePlan.ByDistance(distance, b.EarlyDefenceSetNearCells, b.EarlyDefenceSetMidCells, b.EarlyDefenceSetFarCells,
				0, EarlyDefencePlan.MaxStartOffsetTicks / 2, EarlyDefencePlan.MaxStartOffsetTicks);

			return EarlyDefencePlan.StartOpen(hasProduction, baseBuilder.EarlyFirstProductionTick, world.WorldTick, offset)
				&& EarlyDefencePlan.Wanted(hasProduction, EarlyDefenceHave(), EarlyDefenceCount());
		}

		// EARLY-DEF-SET-01 (order item 6): a defence never takes a cell kept for a refinery or a planned crawl building, also while the local sites are off.
		bool EarlyDefenceKept(string item, BuildingInfo bi, CPos cell) => baseBuilder.EarlyDefenceSetArmed
			&& baseBuilder.PlacementMasked(item, cell, bi, baseBuilder.RefineryLawProvider(), out _);

		// EARLY-DEF-SET-01: DEV only, the values of the result row.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void EarlyDefenceSetResult() => baseBuilder.EarlyDefenceSetResult(EarlyDefenceCount(), EarlyDefenceHave(),
			playerBuildings.Where(a => IsGroundDefence(a.Info)).Sum(a => ValuedCost(a.Info)));

		// The ground defences owned (standing) or queued (in flight): the count the S4 test and the waiver both read.
		int EarlyDefenceHave()
		{
			var have = playerBuildings.Count(a => IsGroundDefence(a.Info));
			foreach (var kv in baseBuilder.BuildingsBeingProduced)
				if (world.Map.Rules.Actors.TryGetValue(kv.Key, out var queued) && IsGroundDefence(queued))
					have += kv.Value;

			return have;
		}

		// The early-defence count: the prior, times M(map) and L when early_def_learn is armed (neutral until a learned snapshot exists).
		int EarlyDefenceCount()
		{
			var b = baseBuilder.Info;
			var count = EarlyDefencePlan.Count(botLimits != null ? botLimits.Info.ArmyShareTargetPermille : -1, b.AntiRushBaseMin, b.AntiRushBaseMax);

			// EARLY-DEF-SET-01: the size follows the map; the tier line (personality, difficulty) still picks between min and max.
			var distance = baseBuilder.EarlyDefenceSetArmed ? baseBuilder.EarlyDefenceMapDistance() : -1;
			if (distance >= 0)
			{
				var min = EarlyDefencePlan.ByDistance(distance, b.EarlyDefenceSetNearCells, b.EarlyDefenceSetMidCells, b.EarlyDefenceSetFarCells,
					b.EarlyDefenceSetNearMin, b.AntiRushBaseMin, b.EarlyDefenceSetFar);
				var max = EarlyDefencePlan.ByDistance(distance, b.EarlyDefenceSetNearCells, b.EarlyDefenceSetMidCells, b.EarlyDefenceSetFarCells,
					b.EarlyDefenceSetNearMax, b.AntiRushBaseMax, b.EarlyDefenceSetFar);
				count = EarlyDefencePlan.Count(botLimits != null ? botLimits.Info.ArmyShareTargetPermille : -1, min, max);
			}

			if (baseBuilder.EarlyDefLearnArmed)
				count = EarlyDefencePlan.LearnedCount(count, EarlyDefencePlan.MapMilli(0, b.EarlyDefReferencePathCells), EarlyDefencePlan.Neutral, b.EarlyDefCountMax);

			return count;
		}

		// DEF-RATIO-PERS-01 / audit A4: the early-defence waiver. S4 starts are RATIO-2X exempt while it holds; it ends when the early count is built or the
		// waiver ticks have passed since the first production building stood (EarlyDefencePlan.WaiverActive).
		bool EarlyDefenceWaiverNow()
		{
			if (playerBuildings == null)
				return false;

			return EarlyDefencePlan.WaiverActive(EarlyDefenceHave(), EarlyDefenceCount(), baseBuilder.EarlyFirstProductionTick,
				world.WorldTick, baseBuilder.Info.EarlyDefWaiverTicks);
		}

		/// <summary>DOCTRINE-FINISH-01: fills in the buildable anti-air types while the bot has seen enemy aircraft and owns too few. AA-FIRST-01 implements it; without that
		/// row's code the call compiles to nothing and the hold keeps all of S9 closed.</summary>
		partial void AntiAirStillNeeded(HashSet<string> buildableNames, ref string[] antiAir);

		string[] HeldAntiAir(List<ActorInfo> buildable)
		{
			var names = buildable.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
			string[] antiAir = [];
			AntiAirStillNeeded(names, ref antiAir);
			return TierFinishHold.Passing(names, antiAir);
		}

		// S9 (R6): the armed defences of BuildingFractions that this queue can build, ordinal-sorted then shuffled with the synced bot random (lazily, one draw per entry
		// reached); the stage caps (need gate, defence cap, RATIO-2X with FLOAT, air intel) are StageAdmits, so a refused defence costs no feasibility test. Defence
		// queue only, and nothing at all while the cap is reached.
		IEnumerable<string> PipelineExtraDefenceStage(List<ActorInfo> buildable)
		{
			if (!ExtraDefenceOn || baseBuilder.Info.BuildingFractions == null || !baseBuilder.Info.DefenseQueues.Contains(Category) || PipelineDefenceCapHolds())
			{
				if (CoverOfferAtCap() is string requested)
					yield return requested;
				yield break;
			}

			// DOCTRINE-FINISH-01: a tier doctrine that cannot be paid goes first. The early defences (S4) and the planner's front defence (S2) stay open,
			// and so does the anti-air that is still missing after an air sighting (HeldAntiAir).
			if (baseBuilder.TierFinishHolds())
			{
				foreach (var name in HeldAntiAir(buildable))
					yield return name;

				yield break;
			}

			var names = pipelineFeasibility.VisitNames;
			var law = baseBuilder.RefineryLawProvider();
			var objective = law?.WantedFrontDefence;
			var offeredObjective = objective != null && names.Contains(objective)
				&& law is IBotFrontDefenseObjectiveProvider cover && cover.TryGetFrontDefenseRequest(objective, out _)
				&& !NoSpaceBanned(objective) && !PlannerTypeInFlight(objective);
			// AA-FIRST-01 (row aa_first_01): empty unless armed, enemy aircraft were seen and the own anti-air count is below the learned need.
			var antiAir = AaFirstNames(names);
			foreach (var name in antiAir)
				yield return name;

			if (offeredObjective && Array.IndexOf(antiAir, objective) < 0)
				yield return objective;

			var defences = baseBuilder.Info.BuildingFractions
				.Where(kv => names.Contains(kv.Key) && world.Map.Rules.Actors.TryGetValue(kv.Key, out var info) && IsArmedDefenceInfo(info))
				.OrderBy(kv => kv.Key, StringComparer.Ordinal);
			foreach (var kv in defences.Shuffle(BotRng.For(player, nameof(BaseBuilderQueueManagerCA))))
				if ((!offeredObjective || kv.Key != objective) && Array.IndexOf(antiAir, kv.Key) < 0)
					yield return kv.Key;
		}

		// The stage caps that need the world, per stage: S4 none (D1: RATIO-2X exempt, no need gate; the cap counts the set but never vetoes it), S5 buildable and not a yard or refinery, S8 the admission votes (Pipeline01Cycle.cs), S9 as above plus the admission votes, S10 the old
		// caps plus the defence cap for a defence (so the cap holds whichever stage reaches it, and after the af02 votes are retired). Other stages: no cap.
		bool PipelineStageAdmits(ProductionQueue queue, HashSet<string> buildableNames, BaseBuildCandidate candidate)
		{
#if CAMEO_DEV_LOGGING
			using var planStep = BbPlanScope.Step(baseBuilder.BbSpikeActive, candidate.Stage, BbPlanScope.Admit);
#endif
			if (DefenceUnseen(candidate))
				return false;

			switch (candidate.Stage)
			{
				case BaseBuildStage.S2ExpansionRefinery:
					// An objective can also be produced by a shared or general building queue.
					// Keep the same defence admission on that route as on S9.
					var law = baseBuilder.RefineryLawProvider();
					if (ColonyWant(law, candidate.Name))
						return buildableNames.Contains(candidate.Name) && !NoSpaceBanned(candidate.Name) && !PlannerTypeInFlight(candidate.Name);
					return law is not IBotFrontDefenseObjectiveProvider cover || !cover.TryGetFrontDefenseRequest(candidate.Name, out _)
						|| (!NoSpaceBanned(candidate.Name) && !PlannerTypeInFlight(candidate.Name)
							&& PipelineExtraDefenceAdmits(queue, buildableNames, candidate.Name));
				case BaseBuildStage.S5CoreOnce:
					// No army-share, RATIO or need cap: S5 is never vetoed by later rules. Only a type this player cannot build (a doctrine alternative) or a
					// type with a stage of its own (yard, refinery) is skipped, at no test cost.
					// BUILD-ALL-B (bb_build_all_listed): a listed refinery is a first copy like any other entry (S5 offers count 0 only), so a base whose last
					// refinery died gets one back; S2 and S7 keep the second and later copies.
					baseBuilder.BuildableFilterRow(queue, buildableNames.Contains(candidate.Name), candidate.Name); // DEV only
					return buildableNames.Contains(candidate.Name)
						&& !baseBuilder.Info.ConstructionYardTypes.Contains(candidate.Name)
						&& (baseBuilder.BuildAllListedArmed
							|| (!baseBuilder.Info.RefineryTypes.Contains(candidate.Name) || (baseBuilder.CaptureUnlockArmed && captureUnlockOffered.Contains(candidate.Name)))); // CAPTURE-TECH-01: an unlock refinery
				// DEF-RATIO-PERS-01 / audit A4: S4 is held by the AF2 defence cap throughout (the per-type limits are checked in its candidate filter); the RATIO-2X exemption is the waiver.
				case BaseBuildStage.S4AntiRush:
					return !PipelineDefenceCapHolds();
				case BaseBuildStage.S8ProductionCycle:
					return PipelineCycleAdmits(queue, candidate.Name);
				case BaseBuildStage.S9ExtraDefence:
					return PipelineExtraDefenceAdmits(queue, buildableNames, candidate.Name);
				case BaseBuildStage.S10Fractions:
					return PipelineFractionCapsAdmit(queue, buildableNames, candidate.Name)
						&& !(world.Map.Rules.Actors.TryGetValue(candidate.Name, out var info) && IsArmedDefenceInfo(info) && PipelineDefenceCapHolds());
				default:
					return true;
			}
		}

		// The last cap is the admission votes (the pause votes and the mobile spend floor, VotesAdmit), as the old roll's defence picks ran them (class General).
		bool PipelineExtraDefenceAdmits(ProductionQueue queue, HashSet<string> buildableNames, string name)
		{
			if (!buildableNames.Contains(name) || !world.Map.Rules.Actors.TryGetValue(name, out var info) || !IsArmedDefenceInfo(info))
				return false;

			if (!BaseBuilderQueueEvalCA.AirDefenceAdmits(baseBuilder.IsGatedAirDefence(name), baseBuilder.DedicatedAntiAirAllowed))
				return false;

			// CASH-LIVENESS-01 (cl_cap_spend): at the unit cap with spare cash the need gate is waived; the cap, the ratio and the votes below still apply.
			if (DefenceNeedOn && BaseFix01CA.DefenceNeedHolds(true, IsGroundDefence(info), DefenceThreatSeen()) && !baseBuilder.UnitCapSpare())
				return false;

			if (PipelineDefenceCapHolds())
				if (!CoverCapAdmits(info))
					return false;

			return !MobileStaticRatioCA.Holds(RatioGate(info, out _))
				&& VotesAdmit(queue, info, RecoverySpendPolicyCA.Admission.General);
		}

		// PROD-FIX-02 B (row defence_queue_first_copies_01): only on a split defence queue; the snapshot flag also opens S5 there (QueueStageSplit.Allowed).
		AblationLatch ablateDefenceQueueFirstCopies;
		Func<string, bool> defenceQueueFirstCopyKind;
		readonly Dictionary<string, bool> defenceQueueFirstCopyKinds = new(StringComparer.Ordinal);

		bool DefenceQueueFirstCopiesOn => baseBuilder.DefenceQueueFirstCopiesArmed && baseBuilder.Info.DefenseQueues.Contains(Category)
			&& !ablateDefenceQueueFirstCopies.Off(player, AblationIds.DefenceQueueFirstCopies01);

		/// <summary>The defence-queue first-copy kind of a type, from its traits (DefenceQueueFirstCopyCA.Kind), cached per name. Unknown type = false.</summary>
		bool DefenceQueueFirstCopyKindOf(string name)
		{
			if (defenceQueueFirstCopyKinds.TryGetValue(name, out var kind))
				return kind;

			kind = world.Map.Rules.Actors.TryGetValue(name, out var info) && DefenceQueueFirstCopyCA.Kind(
				isBuilding: info.HasTraitInfo<BuildingInfo>(),
				armedDefence: IsArmedDefenceInfo(info),
				wallOrFake: info.HasTraitInfo<LineBuildInfo>() || info.TraitInfos<GivesBuildableAreaInfo>().Any(g => g.AreaTypes.Contains("fake")),
				ownStage: info.HasTraitInfo<BaseBuildingInfo>() || info.HasTraitInfo<RefineryInfo>() || info.HasTraitInfo<StoresPlayerResourcesInfo>()
					|| info.TraitInfos<PowerInfo>().Where(p => p.EnabledByDefault).Sum(p => p.Amount) > 0);
			defenceQueueFirstCopyKinds[name] = kind;
			return kind;
		}

		static bool IsArmedDefenceInfo(ActorInfo info) => DefenceCapCA.IsArmedDefence(info.HasTraitInfo<BuildingInfo>(), info.HasTraitInfo<AttackBaseInfo>());

		int? visitArmedDefences;

		// The armed defences owned (standing) or in flight (queued, C1 recount; an admitted start counts at once with every producer served): what the cap counts,
		// the S4 set included.
		int PipelineArmedDefenceCount()
		{
			if (visitArmedDefences is int count)
				return count;

			var n = 0;
			foreach (var kv in pipelineOwned)
				if (world.Map.Rules.Actors.TryGetValue(kv.Key, out var info) && IsArmedDefenceInfo(info))
					n += kv.Value;

			foreach (var kv in baseBuilder.BuildingsBeingProduced)
				if (world.Map.Rules.Actors.TryGetValue(kv.Key, out var queued) && IsArmedDefenceInfo(queued))
					n += kv.Value;

			visitArmedDefences = n;
			return n;
		}

		bool PipelineDefenceCapHolds() => baseBuilder.DefenceCapArmed && DefenceCapCA.Holds(PipelineDefenceCap(), PipelineArmedDefenceCount());

		int pipelineCapTick = -1;
		int pipelineCapValue = -1;
		IBotCurrentPersonality pipelinePersonality;
		bool pipelinePersonalityResolved;

		// base + floor(perThreat x intensity), turtle bonus early to mid game; the threat is read once per tick (the cap moves only with the analysis).
		int PipelineDefenceCap()
		{
			var now = world.WorldTick;
			if (pipelineCapTick == now)
				return pipelineCapValue;

			var b = baseBuilder.Info;
			if (!defenceThreatResolved)
			{
				defenceThreatAnalysis = player.PlayerActor.TraitsImplementing<IBotThreatAnalysis>().FirstOrDefault();
				defenceThreatResolved = true;
			}

			var intensity = 0.0;
			if (defenceThreatAnalysis != null)
			{
				var saturation = Math.Max(100, b.DefenceThreatSaturationPercent) / 100f;
				intensity = DefenceCapCA.Intensity(defenceThreatAnalysis.GetThreatIntensity(BotThreatRoles.AntiAir, saturation),
					defenceThreatAnalysis.GetThreatIntensity(BotThreatRoles.AntiArmour, saturation),
					defenceThreatAnalysis.GetThreatIntensity(BotThreatRoles.AntiInfantry, saturation));
			}

			if (!pipelinePersonalityResolved)
			{
				pipelinePersonality = player.PlayerActor.TraitsImplementing<IBotCurrentPersonality>().FirstOrDefault();
				pipelinePersonalityResolved = true;
			}

			var turtle = DefenceCapCA.TurtleBonus(now, b.TurtleDefenceUntilTick, pipelinePersonality?.CurrentPersonality);
			pipelineCapValue = DefenceCapCA.Cap(b.DefenceCapBase, b.DefenceCapPerThreat, intensity, turtle, b.TurtleDefenceCapPercent);
			pipelineCapTick = now;
			return pipelineCapValue;
		}
	}
}
