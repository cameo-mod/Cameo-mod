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

namespace OpenRA.Mods.CA.Traits
{
	// CONSOLIDATE-01 (CONSOLIDATE_01_DESIGN.md 3.1): the world-dependent stage sources of the staged planner, one owner per commit. c4: S2 expansion
	// refinery + S2b planner wants, S6 passive income + silo, S7 refinery per field. BaseBuildSnapshot.StageSource is bound to PipelineStageNames in
	// PipelineSnapshot; the planner reads it lazily, only when it reaches the stage. Every source here is a QUERY (no admission side effect): the
	// admitted start, its claims and its records belong to the planner's caller (AdmitPlanned, PipelineTryClaim). ChooseWantedRefinery keeps its
	// existing observation clocks (refinery gate rise / first-stood / yield), which the old ladder advanced on every sweep too.
	partial class BaseBuilderQueueManagerCA
	{
		bool PassiveIncomeOn => baseBuilder.PassiveIncomeArmed;

		// MCV-START-01 (row mcv_start_01): the due MCV prerequisite leads the S2 stage, so it takes the next Building-queue slot instead of the refinery demand. Off in code (trait), armed in yaml.
		AblationLatch ablateMcvStart;
		bool McvStartOn => baseBuilder.McvStartArmed && PipelineOn && !ablateMcvStart.Off(player, AblationIds.McvStart01);

		// CAPTURE-TECH-01: the types the last S5 sweep offered as capture unlocks (PipelineStageAdmits lets an unlock refinery through).
		readonly HashSet<string> captureUnlockOffered = new(StringComparer.Ordinal);

		IEnumerable<string> PipelineStageNames(BaseBuildStage stage, ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power,
			IBotExpansionTargetProvider law, BaseBuildSnapshot snapshot)
		{
			switch (stage)
			{
				case BaseBuildStage.S2ExpansionRefinery: return PipelineExpansionStage(queue, buildable, power, law, snapshot);
				case BaseBuildStage.S4AntiRush: return PipelineAntiRushStage(queue, buildable);
				case BaseBuildStage.S5CoreOnce: return PipelineCoreOnceStage(queue, buildable, snapshot);
				case BaseBuildStage.S6PassiveIncome: return PipelinePassiveIncomeStage(queue, buildable, power, law);
				case BaseBuildStage.S7RefineryPerField: return PipelineRefineryStage(queue, buildable, power);
				case BaseBuildStage.S8ProductionCycle: return PipelineProductionCycleStage(buildable);
				case BaseBuildStage.S9ExtraDefence: return PipelineExtraDefenceStage(buildable);
				default: return null;
			}
		}

		// S2: a yard with no refinery gets its refinery first (designer: the expansion refinery is the very next item, exempt from the interval; REF-YARD-01: the main yard only until
		// its first refinery stands, after that the opening's war factory and S7 own its refineries), through the
		// existing wanted-refinery helper (refinery law, safety over all claims, max, economy gate, bank-free). S2b: the planner's own wants after it
		// (the due MCV's prerequisite, the crawl front defence, the crawl link; claims are taken at admission, A7). Types in flight are not asked again.
		IEnumerable<string> PipelineExpansionStage(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, IBotExpansionTargetProvider law, BaseBuildSnapshot snapshot)
		{
			if (snapshot.ColonyStage(BaseBuildStage.S2ExpansionRefinery))
			{
				var colony = snapshot.ColonyOffer;
				if (ColonyWant(law, colony) && PipelinePlannerWant(colony, buildable, power)?.Name == colony)
					yield return colony;
				yield break;
			}

			if (baseBuilder.EconLowCashFirstRefineryApplies(queue))
			{
				var firstRefinery = FirstBuildableRefineryForCash(queue, buildable);
				if (firstRefinery != null && FirstRefineryCashPriority(queue, firstRefinery, snapshot.Bank, power))
				{
					RefFirstServiceS2Row(queue, "opening_first_refinery_cash");
					yield return firstRefinery.Name;
					yield break;
				}
			}

			// REFINERY-FIRST-01 (row refinery_first_01, USER 12-22): a reached, safe field without a refinery: its refinery is the next start, ahead of the MCV prerequisite and every later stage.
			// S1 (power) stays ahead, and A5 puts the plant in its place when the refinery would stay below the power floor. The law, max, safety and the first war factory still hold it.
			var dueRefinery = RefineryAheadOfPrerequisite(queue, buildable, power, snapshot, out var refineryFirst);
			if (dueRefinery != null)
				yield return dueRefinery.Name;

			// MCV-START-01: the due MCV prerequisite first (its own delay, cost, power and limits are still checked by the planner). Off = the S2b want after the refinery demand.
			if (McvStartOn && law != null)
			{
				var due = PipelinePlannerWant(law.WantedMcvPrerequisite, buildable, power);
				if (due != null)
					yield return due.Name;
			}

			if (refineryFirst)
			{
				if (dueRefinery == null)
					S2RefineryHeldObserved(buildable); // ref_s2_hold_log, DEV only: offered above, not twice
			}
			else if (baseBuilder.YardWantsFirstRefinery())
			{
				// POWER-FIRST-REFINERY-01: the opening's first barracks comes before the first refinery; S3 offers both in that order on this same sweep.
				var barracksFirst = OpeningHoldsFirstRefinery(queue, buildable, snapshot);
				var refinery = barracksFirst ? null : ChooseWantedRefinery(queue, buildable, power);
				RefFirstServiceS2Row(queue, barracksFirst ? "opening_barracks" : refinery == null ? lastRefineryGate.ToString()
					: baseBuilder.Info.RefineryTypes.Contains(refinery.Name) ? "offered" : "power_first");
				if (refinery != null)
					yield return refinery.Name;
				else if (!barracksFirst)
					RefineryHeldObserved(RefineryHoldGate(buildable)); // BUILD-ALL-B, DEV only
			}
			else if (ZoneDemandAtS2(law))
			{
				// REF-S2-01 (row bb_refinery_s2): unmet refinery zone demand on the building queue, ahead of S3-S5; the helper keeps the law, safety, max and economy gate.
				var refinery = ChooseWantedRefinery(queue, buildable, power);
				RefFirstServiceS2Row(queue, refinery == null ? lastRefineryGate.ToString()
					: baseBuilder.Info.RefineryTypes.Contains(refinery.Name) ? "offered" : "power_first");

				// RICH-BANK-01: a rich bank's production building goes first, but never ahead of refinery 1 or 2 or while a reached field has none (RichBankGoesFirst).
				// Nothing is saved up: a producer that cannot start leaves the slot to the refinery on this same visit.
				if (refinery != null && RichBankGoesFirst(queue, refinery, snapshot, law))
				{
					snapshot.RichSlot = true;
					try
					{
						foreach (var producer in snapshot.RichProducers)
							yield return producer;
					}
					finally
					{
						snapshot.RichSlot = false;
					}
				}

				if (refinery != null)
					yield return refinery.Name;
				else
					S2RefineryHeldObserved(buildable); // ref_s2_hold_log, DEV only
			}

			else
				RefFirstServiceS2Row(queue, "no_demand");

			if (law == null)
				yield break;

			// MCV-START-01: when armed, the MCV prerequisite was already offered first above; here it is not offered twice.
			var wants = McvStartOn
				? PlannerWantsCA.Order(null, law.WantedFrontDefence, law.WantedLinkBuilding)
				: PlannerWantsCA.Order(law.WantedMcvPrerequisite, law.WantedFrontDefence, law.WantedLinkBuilding);
			// BQ-ORDER-01: the crawl link waits behind a wanted production building (the MCV prerequisite and the front defence keep their place).
			wants = BqOrderWants(wants, law);
			foreach (var want in wants)
			{
				var pick = PipelinePlannerWant(want, buildable, power);
				if (pick != null)
					yield return pick.Name;
			}
		}

		internal static bool HasPlannerTypeInFlight(bool queued, int held) => queued || held > 0;

		bool PlannerTypeInFlight(string item)
		{
			var law = baseBuilder.RefineryLawProvider();
			var held = law is IBotFrontDefenseObjectiveProvider cover ? cover.HeldReleasedFrontDefenses(item) : 0;
			var queued = baseBuilder.BuildingsBeingProduced != null && baseBuilder.BuildingsBeingProduced.ContainsKey(item);
			return HasPlannerTypeInFlight(queued, held);
		}

		// The planner want as the old ladder's PlannerWantPick: skipped while the type is in production, else the producible building, power-resolved.
		ActorInfo PipelinePlannerWant(string want, List<ActorInfo> buildable, ActorInfo power)
		{
			if (want == null || NoSpaceBanned(want) || PlannerTypeInFlight(want))
				return null;

			// REFINERY-FIRST-01: the planner's want is older than this visit; a prerequisite that stands by now is not bought again.
			if (RefineryFirstStalePrerequisite(want))
				return null;

			var pick = GetProducibleBuilding(new HashSet<string> { want }, buildable, a => 0);
			// Keep the concrete load through S2b so A5 sees its draw and can attribute the plant.
			if (pick != null && baseBuilder.RefineryLawProvider()?.WaitingCrawlPower?.Load == pick)
				return pick;

			return pick == null ? null : BaseBuilderQueueEvalCA.PickOrPower(pick, power, HasSufficientPowerForActor);
		}

		// S5 (c3c): every listed building once. The first pass is the ORIGINAL BuildingFractions roll on first copies (BaseBuildPlanCA.RollCandidates: count 0,
		// weight > 0, the same shuffle as S10), so the fraction weights decide. This method is only the fallback for what the roll cannot offer: buildable types
		// with owned + in flight = 0 that are a BuildingFractions entry with weight 0, or a first-copy kind (FirstCopyKind: no wall, defence, fake or proxy) that
		// is not listed. Ordered by tech depth, cost, name (CoreOnceCA.Order). Nothing vetoes S5 later; only step A applies (BuildingDelays on every stage, X14).
		// The pipeline ignores TechChainTypes: the derived depth replaces it. The defence queue gets nothing (S4 and S9 own it). Construction yards and refineries
		// keep their own stages (S2, S7). A doctrine alternative this player cannot build is not in queue.BuildableItems(), so it is absent here, and
		// PipelineStageAdmits skips it at no test cost.
		IEnumerable<string> PipelineCoreOnceStage(ProductionQueue queue, List<ActorInfo> buildable, BaseBuildSnapshot snapshot)
		{
			var b = baseBuilder.Info;
			if (snapshot.DefenceQueue)
				return Array.Empty<string>();

			var depths = baseBuilder.SemanticTechTiersArmed ? null : CoreDepths();
			var inputs = new List<CoreOnceInput>(buildable.Count);
			var captureOn = baseBuilder.CaptureUnlockArmed;
			captureUnlockOffered.Clear();
			Dictionary<string, bool> lacksCache = null;
			foreach (var item in buildable)
			{
				var name = item.Name;
				var weight = -1;
				if (b.BuildingFractions != null && b.BuildingFractions.TryGetValue(name, out var listed))
					weight = Math.Max(0, listed);

				var firstCopy = FirstCopyKind(item);
				var unlock = false;
				if (!firstCopy && captureOn)
				{
					lacksCache ??= new Dictionary<string, bool>(StringComparer.Ordinal);
					unlock = CaptureUnlockType(item, snapshot, lacksCache);
					if (unlock)
						captureUnlockOffered.Add(name);
				}

				if (!firstCopy && !unlock)
					continue;

				inputs.Add(new CoreOnceInput(
					name,
					Buildable: true,
					weight,
					firstCopy || unlock,
					OwnRuleStage: b.ConstructionYardTypes.Contains(name) || (b.RefineryTypes.Contains(name) && !unlock),
					Count: BaseBuildPlanCA.CountOf(snapshot, name),
					Depth: depths == null ? SemanticTechTier.Classify(b, item).FirstCopyOrder
						: depths.TryGetValue(name, out var depth) ? depth : 0,
					Cost: baseBuilder.ProductionCost(queue, item)));
			}

			baseBuilder.NoteCrawlPath5Core(inputs); // CRAWL-PATH5-01: a forecast for the plan, read by no pick
			return CoreOnceCA.Order(inputs);
		}

		// CAPTURE-TECH-01 (cs_capture_unlock): an unowned power plant, silo or refinery type of another faction that gives a prerequisite this player lacks, which gates
		// another building type, while the player already owns one of that category (CaptureUnlockCA.IsUnlock). The TechTree is asked only for these candidate
		// types, once per token per sweep (lacksCache).
		bool CaptureUnlockType(ActorInfo item, BaseBuildSnapshot snapshot, Dictionary<string, bool> lacksCache)
		{
			var b = baseBuilder.Info;
			var name = item.Name;
			var category = b.PowerTypes.Contains(name) ? b.PowerTypes : b.SiloTypes.Contains(name) ? b.SiloTypes : b.RefineryTypes.Contains(name) ? b.RefineryTypes : null;
			if (category == null || BaseBuildPlanCA.CountOf(snapshot, name) > 0)
				return false;

			var owned = 0;
			foreach (var other in category)
				owned += BaseBuildPlanCA.CountOf(snapshot, other);

			if (owned <= 0)
				return false;

			var maps = CaptureMaps();
			if (!maps.ProvidedBy.TryGetValue(name, out var provided))
				return false;

			var tree = player.PlayerActor.TraitOrDefault<TechTree>();
			if (tree == null)
				return false;

			return CaptureUnlockCA.IsUnlock(provided,
				token =>
				{
					if (!lacksCache.TryGetValue(token, out var lacks))
						lacksCache[token] = lacks = !tree.HasPrerequisites(new[] { token });

					return lacks;
				},
				token => maps.GatesOther(token, name),
				owned);
		}

		// The provided tokens and gates of every building type, no faction filter, once per player (the Buildable prerequisites against every ProvidesPrerequisite).
		CaptureUnlockMapsCA CaptureMaps()
		{
			if (baseBuilder.CaptureUnlockMaps != null)
				return baseBuilder.CaptureUnlockMaps;

			return baseBuilder.CaptureUnlockMaps = baseBuilder.RuleMetadata.CaptureMaps();
		}

		// The tech depth of every building type, computed once per player from the rules (not the world): Buildable prerequisites against the
		// ProvidesPrerequisite traits of the building types this player's faction can get. ~ strips, ! negations add no depth (TechDepthCA.Positive).
		IReadOnlyDictionary<string, int> CoreDepths()
		{
			if (baseBuilder.CoreTechDepth != null)
				return baseBuilder.CoreTechDepth;

			return baseBuilder.CoreTechDepth = baseBuilder.RuleMetadata.CoreDepths(player.Faction.InternalName, baseBuilder.Info.ConstructionYardTypes);
		}

		// S6 (row bb_passive_income): the cash tricklers up to their limit (PassiveIncomeCA.Order), then a silo when storage is nearly full
		// (RefineryLawSilo, none already in production). Reserve 0, so a poor bank still gets its income buildings (R8, R9).
		IEnumerable<string> PipelinePassiveIncomeStage(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, IBotExpansionTargetProvider law)
		{
			if (!PassiveIncomeOn)
				yield break;

			var tricklers = new List<(string Name, int Cost, int Count, int Limit)>();
			foreach (var info in buildable)
			{
				if (!info.HasTraitInfo<CashTricklerInfo>())
					continue;

				tricklers.Add((info.Name, baseBuilder.ProductionCost(queue, info), OwnedOrQueuedCount([info.Name]),
					baseBuilder.TryGetBuildingLimit(info.Name, out var limit) ? limit : -1));
			}

			foreach (var name in PassiveIncomeCA.Order(tricklers))
				yield return name;

			var siloInProduction = baseBuilder.BuildingsBeingProduced?.Keys.Any(baseBuilder.Info.SiloTypes.Contains) ?? false;
			if (!RefineryLawSilo.Wanted(law != null, CashLedger.Stored(playerResources), CashLedger.StoredCapacity(playerResources), siloInProduction))
				yield break;

			var silo = GetProducibleBuilding(baseBuilder.Info.SiloTypes, buildable);
			var siloPick = BaseBuilderQueueEvalCA.PickOrPower(silo, power, HasSufficientPowerForActor);
			if (siloPick != null)
				yield return siloPick.Name;
		}

		// S7: the refinery per field (R4): the same wanted-refinery helper, whose law anchors, per-field cap with loss lock (rf_field_gate), spacing
		// ref1 -> war factory -> ref2, interval and the first-copy yield (rf_economy_gate) stay as they are. A refinery S2 or S3 already offered and A
		// refused is skipped by the planner's failed set (no second test).
		// ChooseWantedRefinery may run twice in one sweep (S2 and S7): its only state is RefineryEconomyHolds' observation clocks (rise on a higher count, first-stood,
		// yield-since), each written only on a change, so the second call in the same tick moves nothing; the old ladder advanced the same clocks on every sweep and queue.
		IEnumerable<string> PipelineRefineryStage(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power)
		{
			var refinery = ChooseWantedRefinery(queue, buildable, power);
			if (refinery != null)
				yield return refinery.Name;
			else
				RefineryHeldObserved(RefineryHoldGate(buildable)); // BUILD-ALL-B, DEV only
		}

		// BUILD-ALL-B, DEV only (its one caller, RefineryHeldObserved, is compiled out of a release build together with this argument): the gate of the ChooseWantedRefinery call just made
		// (CONSOLIDATE-03 P3: recorded by that call, no longer a second copy of the chain). The economy verdict of that call is read from lastRefineryEconomyVerdict.
		string RefineryHoldGate(List<ActorInfo> buildable) =>
			RefineryWant.Label(lastRefineryGate, RefineryEconomyGateOn, lastRefineryEconomyVerdict.ToString());

		// ref_s2_hold_log (REF-GATE-V08F, Opus 11-25, REF_PEAK_RCA_01): the S2 zone-demand branch asked for the refinery and got none; record the gate that held it,
		// as a bb_refinery_held row (the DEV writer dedupes per seat on a gate change or 750 ticks, so S2 and S7 asking in the same pass with the same gate write one row;
		// an "s2_" prefix would flip the gate on every pass and flood the file, so the stage is not part of the row). DEV only: compiled out of a release build with its
		// argument. Off (ablated) = no S2 row, as in V08E.
		AblationLatch ablateS2HoldLog;

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void S2RefineryHeldObserved(List<ActorInfo> buildable)
		{
			if (ablateS2HoldLog.Off(player, AblationIds.RefS2HoldLog))
				return;

			RefineryHeldObserved(RefineryHoldGate(buildable));
		}
	}
}
