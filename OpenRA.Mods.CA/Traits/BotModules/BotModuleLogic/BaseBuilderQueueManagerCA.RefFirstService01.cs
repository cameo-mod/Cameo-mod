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
	partial class BaseBuilderQueueManagerCA
	{
		RefineryAnchorClaim? firstServiceClaim;
		bool firstServiceBudgetEnabled;
		bool firstServiceBudgetActive;
		bool firstServiceBudgetFull;
		(ActorInfo Offer, bool Due)? refineryAhead; // the answer of RefineryAheadOfPrerequisite at this queue visit

		void RefFirstServiceVisit(ProductionQueue queue, IBotExpansionTargetProvider law, List<ActorInfo> buildable, bool opening)
		{
			firstServiceClaim = null;
			refineryAhead = null;
			firstServiceBudgetEnabled = firstServiceBudgetActive = firstServiceBudgetFull = false;
			if (!baseBuilder.RefFirstServiceArmed)
				return;

			var pending = baseBuilder.FirstServiceClaim();
			var eligible = law != null && pending.HasValue;
			var canOffer = eligible && ThisQueueKind != QueueKind.Defence
				&& !law.RefineryHandoffField(law.RefineryHandoffYard(queue.Actor.ActorID, out _)).HasValue
				&& buildable.Any(i => baseBuilder.Info.RefineryTypes.Contains(i.Name) && !baseBuilder.HasMaxRefineriesFor(i));
			firstServiceClaim = canOffer ? pending : null;
			firstServiceBudgetEnabled = !opening && baseBuilder.PowerPlantConditionMet();
			baseBuilder.FirstServiceVisit(queue, eligible, canOffer && !opening);
			RefFirstServiceRefreshBudget();
		}

		/// <summary>
		/// The refinery S2 offers ahead of the MCV prerequisite, for a reached field without one (REFINERY-FIRST-01, or this row's claim). The one rule for S2 and for the early MCV slot (MCV-NEEDS-EARLY-01).
		/// <paramref name="due"/> with null = a gate of the refinery pick holds it. It can also be the power plant the refinery needs. Asked once per queue visit; the second caller gets the same answer.
		/// </summary>
		ActorInfo RefineryAheadOfPrerequisite(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, BaseBuildSnapshot s, out bool due)
		{
			if (refineryAhead is { } known)
			{
				due = known.Due;
				return known.Offer;
			}

			var firstService = firstServiceClaim.HasValue && !s.OpeningActive;
			due = RefineryFirstDueNow || firstService;
			var refinery = due ? ChooseWantedRefinery(queue, buildable, power, firstService) : null;
			RefFirstServiceS2Outcome(queue, refinery);
			if (due)
				RefFirstServiceS2Row(queue, refinery == null ? lastRefineryGate.ToString()
					: baseBuilder.Info.RefineryTypes.Contains(refinery.Name) ? "offered" : "power_first");

			refineryAhead = (refinery, due);
			return refinery;
		}

		RefineryAnchorClaim? RefFirstServiceForStart(ProductionQueue queue, ActorInfo item)
		{
			if (!baseBuilder.RefFirstServiceArmed || firstServiceClaim is not { } claim
				|| !baseBuilder.Info.RefineryTypes.Contains(item.Name))
				return null;

			var law = baseBuilder.RefineryLawProvider();
			if (law == null || law.RefineryHandoffField(law.RefineryHandoffYard(queue.Actor.ActorID, out _)).HasValue
				|| !law.FirstServiceCurrent(claim))
				return null;

			return claim;
		}

		// Called only for a refinery tested by the actual S2 candidate walk. A different gate failing does not create a saving hold.
		void RefFirstServiceFeasible(ProductionQueue queue, BaseBuildCandidate candidate, string admitted, int cashCost, int bank)
		{
			if (!firstServiceBudgetEnabled || candidate.Stage != BaseBuildStage.S2ExpansionRefinery || firstServiceClaim is not { } claim
				|| !baseBuilder.Info.RefineryTypes.Contains(candidate.Name))
				return;

			var canStart = admitted == candidate.Name;
			if (canStart && baseBuilder.RefineryBeforeTechArmed && world.Map.Rules.Actors.TryGetValue(candidate.Name, out var affordableRefinery))
				baseBuilder.NoteRefineryBeforeTech(claim, bank >= baseBuilder.ProductionCost(queue, affordableRefinery), false);

			var cashOnly = admitted == null && cashCost > bank && cashCost > 0
				&& (!baseBuilder.ExpansionPrebuildEnabled || baseBuilder.DemandForQueuedItem(candidate.Name, queue.Actor) == null)
				&& world.Map.Rules.Actors.TryGetValue(candidate.Name, out var refinery) && baseBuilder.PowerAllowsPick(queue, refinery, null)
				&& (baseBuilder.HardFloorActive || HasSufficientPowerForActor(refinery));
			baseBuilder.FirstServiceCheck(queue, claim, canStart, cashOnly);
			RefFirstServiceRefreshBudget();
		}

		void RefFirstServiceS2Outcome(ProductionQueue queue, ActorInfo offered)
		{
			if (offered == null && firstServiceClaim is { } claim && lastRefineryGate is (RefineryGate.NoTypes
				or RefineryGate.Met or RefineryGate.NoYard or RefineryGate.UnsafeAll or RefineryGate.UnsafeField))
				baseBuilder.NoteRefineryBeforeTech(claim, false, true);

			if (!firstServiceBudgetEnabled || offered != null && baseBuilder.Info.RefineryTypes.Contains(offered.Name))
				return;

			baseBuilder.FirstServiceCheck(queue, firstServiceClaim, false, false);
			RefFirstServiceRefreshBudget();
		}

		void RefFirstServiceRefreshBudget()
		{
			firstServiceBudgetActive = firstServiceBudgetEnabled && baseBuilder.FirstServiceBudgetActive();
			firstServiceBudgetFull = firstServiceBudgetActive && baseBuilder.FirstServiceBudgetFull();
		}

		bool RefineryBeforeTechBlocks(BaseBuildSnapshot snapshot, BaseBuildStage stage, ActorInfo item)
		{
			if (snapshot.OpeningActive || snapshot.SustainedActive
				|| stage is not (BaseBuildStage.S5CoreOnce or BaseBuildStage.S8ProductionCycle or BaseBuildStage.S10Fractions)
				|| !baseBuilder.RefineryBeforeTechWaiting() || !baseBuilder.RefineryBeforeTechLoad(item)
				|| snapshot.DefenceThreatSeen && (IsGroundDefence(item) || baseBuilder.IsGatedAirDefence(item.Name)))
				return false;

			var personality = Ref2Personality();
			if (IsRadarProvider(item) && OwnedRadarProviders() == 0
				&& string.Equals(personality, Ref2First.TechPersonality, StringComparison.OrdinalIgnoreCase))
				return false;

			if (baseBuilder.Info.ProductionTypes.Contains(item.Name) && Ref2RoleCount(item.Name) == 1
				&& string.Equals(personality, Ref2First.RushPersonality, StringComparison.OrdinalIgnoreCase))
				return false;

			return baseBuilder.HoldStartForRefinery(item.Name);
		}

		bool RefFirstServiceBlocks(ActorInfo item, BaseBuildStage stage, bool defenceThreat, bool powerRelief) =>
			firstServiceBudgetFull && RefFirstServiceCounted(item, stage, defenceThreat, powerRelief);

		bool RefFirstServiceCounted(ActorInfo item, BaseBuildStage stage, bool defenceThreat, bool powerRelief)
		{
			if (!firstServiceBudgetActive || stage == BaseBuildStage.None || stage == BaseBuildStage.S3Opening
				|| baseBuilder.Info.RefineryTypes.Contains(item.Name))
				return false;

			if (baseBuilder.Info.PowerTypes.Contains(item.Name)
				&& (powerRelief || stage == BaseBuildStage.S1Power || baseBuilder.HardFloorWantsPlant || baseBuilder.PowerAssessment.ImmediateShortage(0)))
				return false;

			if (defenceThreat && (IsGroundDefence(item) || baseBuilder.IsGatedAirDefence(item.Name)))
				return false;

			var personality = Ref2Personality();
			if (IsRadarProvider(item) && OwnedRadarProviders() == 0
				&& string.Equals(personality, Ref2First.TechPersonality, StringComparison.OrdinalIgnoreCase))
				return false;

			return !baseBuilder.Info.ProductionTypes.Contains(item.Name) || Ref2RoleCount(item.Name) != 1
				|| !string.Equals(personality, Ref2First.RushPersonality, StringComparison.OrdinalIgnoreCase);
		}

#if CAMEO_DEV_LOGGING
		readonly Dictionary<uint, (string Reason, CPos? Claim, bool Capped)> firstServiceS2Rows = new();
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefFirstServiceS2Row(ProductionQueue queue, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (!baseBuilder.RefFirstServiceArmed)
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			var state = (Reason: reason, Claim: firstServiceClaim?.Anchor, Capped: firstServiceBudgetFull);
			if (sink?.Enabled != true || firstServiceS2Rows.TryGetValue(queue.Actor.ActorID, out var last) && last == state)
				return;

			firstServiceS2Rows[queue.Actor.ActorID] = state;
			var row = BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "ref_first_service_s2")
				.Long("yard_id", queue.Actor.ActorID).Str("gate", reason).Bool("budget_full", state.Capped);
			if (state.Claim is { } anchor)
				row.Int("ax", anchor.X).Int("ay", anchor.Y);

			sink.Commit(row);
#endif
		}
	}
}
