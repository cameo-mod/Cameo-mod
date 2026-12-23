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
	// QUEUE-BUSY-01 (playtest 12-09, USER: "the building queue should never stay empty"). The planner (BaseBuildPlanCA) stays the one picker. Only when it returns nothing for an
	// EMPTY Building queue does this rescue run, on the same sweep, through the planner's own feasibility (A1-A6: limits, no-space ban, BuildingDelays, power, the cash reserve)
	// and its own claim and admission tail. No parallel builder, no bypass of BuildingDelays or BuildingLimits. A placement latch no longer stops the pick.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateQueueBusy;
		bool QueueBusyOn => baseBuilder.QueueBusyArmed && PipelineOn && !ablateQueueBusy.Off(player, AblationIds.QueueBusy01) && !baseBuilder.Info.DefenseQueues.Contains(Category);

		readonly BotDecisionReasonTracker queueEmptyLog = new("queue_empty");

		// A type the rescue may start: a building that is not a wall, fake, defence, refinery, silo or construction yard (those have their own stages), or a power plant.
		bool QueueBusyEligible(ActorInfo info)
		{
			var b = baseBuilder.Info;
			if (!info.HasTraitInfo<BuildingInfo>() || b.ConstructionYardTypes.Contains(info.Name) || b.RefineryTypes.Contains(info.Name))
				return false;

			return b.PowerTypes.Contains(info.Name) || FirstCopyKind(info);
		}

		// The rescue pick of an empty Building queue whose planner found nothing: the MCV prerequisite want first, then the cheapest legal, affordable, unbanned first copy,
		// then the cheapest other eligible type. Returns the admitted type (the power plant when A5 swaps it in) with its stage; null = nothing feasible (the caller logs why).
		(string Name, BaseBuildStage Stage, string Candidate)? QueueBusyRescue(ProductionQueue queue, List<ActorInfo> buildable, ActorInfo power, BaseBuildSnapshot snapshot, IBotExpansionTargetProvider law)
		{
			var names = new HashSet<string>(buildable.Select(a => a.Name), StringComparer.Ordinal);
			string admitted = null;
			var stage = BaseBuildStage.S10Fractions;

			// The MCV prerequisite want rides like the planner's own wants (reserve 0, its claim at admission).
			var want = law == null ? null : PipelinePlannerWant(law.WantedMcvPrerequisite, buildable, power)?.Name;
			var candidates = buildable.Where(QueueBusyEligible)
				.Select(a => new QueueBusyCA.Candidate(a.Name, !OwnedOrQueued(a), baseBuilder.ProductionCost(queue, a)))
				.ToList();

			// QUEUE-BUSY-02 (row queue_busy_02): a first copy rides as the planner's own first copies do (S5, reserve 0); the further copies are ranked by need, not by price.
			var needRank = QueueBusy02On;
			var firstCopyNames = new HashSet<string>(candidates.Where(c => c.FirstCopy).Select(c => c.Name), StringComparer.Ordinal);
			var firstCopies = needRank ? firstCopyNames : null;
			Func<string, bool> feasible = n =>
			{
				// PROD-FIX-01 (row econ_state_01): outside Surplus the rescue starts no new production or tech: only a first copy (S5 stays open in every state, as on
				// the planned path), a power plant or the MCV prerequisite want.
				if (EconRescueHolds(n, want, snapshot, firstCopyNames.Contains(n)))
					return false;

				var s = n == want ? BaseBuildStage.S2ExpansionRefinery : QueueBusyCA.RescueStage(needRank, needRank && firstCopies.Contains(n));
				if (!PipelineFeasible(queue, names, power, snapshot, new BaseBuildCandidate(n, s), out var a) || !PipelineTryClaim(queue, law, a))
					return false;

				admitted = a;
				stage = s;
				return true;
			};

			var name = needRank
				? QueueBusyCA.PickByNeed(want, candidates.Select(c => new QueueBusyCA.RankedCandidate(c.Name, c.FirstCopy, c.Cost, QueueBusyKind(c.Name))), QueueBusyNeed(snapshot), feasible)
				: QueueBusyCA.Pick(want, candidates, feasible);

			return name == null ? null : (admitted, stage, name);
		}

		// PROD-FIX-01 (row econ_state_01): a rescue candidate the economy state holds: not a first copy (Sonnet a94933f4 F2: S5 is open in every state), not the MCV
		// prerequisite want, not a power plant, and the state is not Surplus.
		bool EconRescueHolds(string name, string want, BaseBuildSnapshot snapshot, bool firstCopy) =>
			!snapshot.EconGrowthOpen && !firstCopy && name != want && !baseBuilder.Info.PowerTypes.Contains(name);

		// QUEUE-BUSY-02 (row queue_busy_02; ChatGPT S10 triage row 7, R_CHATGPT_S10_FABLE_01 A3). Row off = QUEUE-BUSY-01 exactly (cheapest first, S10 reserve for every rescue).
		AblationLatch ablateQueueBusy02;
		bool QueueBusy02On => QueueBusyOn && baseBuilder.QueueBusyNeedRankArmed && !ablateQueueBusy02.Off(player, AblationIds.QueueBusy02);
		IBotLearnedKnobs queueBusyKnobs;
		bool queueBusyKnobsResolved;

		QueueBusyCA.RescueKind QueueBusyKind(string name)
		{
			var b = baseBuilder.Info;
			return b.PowerTypes.Contains(name) ? QueueBusyCA.RescueKind.Power
				: b.ProductionTypes.Contains(name) ? QueueBusyCA.RescueKind.Production : QueueBusyCA.RescueKind.Other;
		}

		// The need input of this sweep: the snapshot's power and bank, the S10 reserve, and the three learned weights (4-value rule through the learned-knob seam; without a
		// provider the Info priors stand).
		QueueBusyCA.NeedInput QueueBusyNeed(BaseBuildSnapshot snapshot)
		{
			if (!queueBusyKnobsResolved)
			{
				queueBusyKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				queueBusyKnobsResolved = true;
			}

			var b = baseBuilder.Info;
			int Weight(string knob, int prior) => RefineryLearn.Resolve(queueBusyKnobs, knob, Math.Clamp(prior, QueueBusyCA.MinNeedWeight, QueueBusyCA.MaxNeedWeight),
				QueueBusyCA.MinNeedWeight, QueueBusyCA.MaxNeedWeight);

			return new QueueBusyCA.NeedInput(snapshot.ExcessPower, snapshot.PowerMargin, snapshot.Bank,
				CashLedger.Has(snapshot.Paygo, BaseBuildStage.S10Fractions) ? 0 : CashLedger.BuildingReserve(BaseBuildStage.S10Fractions, snapshot.ProductionCashReserve, snapshot.ReserveLean),
				Weight(QueueBusyCA.PowerWeightKnob, b.QueueBusyNeedPower), Weight(QueueBusyCA.ProductionWeightKnob, b.QueueBusyNeedProduction),
				Weight(QueueBusyCA.OtherWeightKnob, b.QueueBusyNeedOther));
		}

		// Why this empty sweep started nothing: exactly one of the three valid reasons, else bug_other with the blocking gate. Observation only; runs only while the decision log is on.
		void QueueBusyLogEmpty(ProductionQueue queue, List<ActorInfo> buildable, BaseBuildSnapshot snapshot)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			// Crawl R1 (Fable d96dd32d F1): while K1's bounded walk for a buildable link is unfinished the sweep has no verdict yet; no row (else a false rescue_missed_feasible).
			if (CrawlProbeCA.EmptyRowWaits(crawlProbeWalking, name => buildable.Any(a => a.Name == name)))
				return;

			int feasible = 0, cash = 0, space = 0, limited = 0, delayed = 0, other = 0, econHeld = 0;
			string otherGate = null;
			var names = new HashSet<string>(buildable.Select(a => a.Name), StringComparer.Ordinal);
			var reserve = CashLedger.BuildingReserve(BaseBuildStage.S10Fractions, snapshot.ProductionCashReserve, snapshot.ReserveLean);
			// QUEUE-BUSY-02: a first copy is judged with the reserve the rescue admits it under (row off: the same S10 reserve).
			var firstReserve = CashLedger.BuildingReserve(QueueBusyCA.RescueStage(QueueBusy02On, true), snapshot.ProductionCashReserve, snapshot.ReserveLean);
			foreach (var info in buildable.Where(QueueBusyEligible))
			{
				var count = BaseBuildPlanCA.CountOf(snapshot, info.Name);
				if ((botLimits != null && baseBuilder.Info.ProductionTypes.Contains(info.Name) && BaseBuilderQueueEvalCA.LimitReached(count, ProductionTypeLimit))
					|| (baseBuilder.TryGetBuildingLimit(info.Name, out var limit) && BaseBuilderQueueEvalCA.LimitReached(count, limit)))
					limited++;
				else if (NoSpaceBanned(info.Name) || NavalNeedsWater(info) || info.Name == crawlProbeNoBaseCell) // CRAWL-FIX-E X6: a refused crawl link with no legal base cell (K1)
					space++;
				else if (info.Name == crawlProbeVetoed) // CRAWL-LINK-01 F1: the vetoed link has no legal cell that advances the frontier
					space++;
				else if (BuildingStillDelayed(info.Name))
					delayed++;
				else if (Ref2Holds(info, names.Contains, true))
				{
					other++;
					otherGate ??= "ref2_holds";
				}
				else if (EconRescueHolds(info.Name, null, snapshot, !OwnedOrQueued(info)))
					econHeld++; // PROD-FIX-01: the economy state is not Surplus; PROD-FIX-02 E: econ_hold_no_justified_item, not a bug
				// M8 B5 (design 01 section 5.4): the verdict reads the stage the start would be admitted under; an armed stage has no cash test, so it is never 'cash'.
				else if (baseBuilder.CashReserveRemovalOn
					? !CashLedger.AdmitWithoutSaving(queue, info, snapshot.Bank, baseBuilder.ProductionCost(queue, info))
					: !CashLedger.AdmitStage(snapshot.Paygo, OwnedOrQueued(info) ? BaseBuildStage.S10Fractions : QueueBusyCA.RescueStage(QueueBusy02On, true),
					snapshot.Bank, baseBuilder.ProductionCost(queue, info), OwnedOrQueued(info) ? reserve : firstReserve))
					cash++;
				else if (baseBuilder.ExpansionPrebuildEnabled && baseBuilder.DemandForQueuedItem(info.Name, queue.Actor) != null)
				{
					other++;
					otherGate ??= "demand_bound";
				}
				else
					feasible++;
			}

			var (reason, gate) = QueueBusyCA.Classify(new QueueBusyCA.Counts(feasible, cash, space, limited, delayed, other, otherGate, econHeld));
#if CAMEO_DEV_LOGGING
			if (baseBuilder.Info.QueueReasonMatrix)
				QueueReasonBase(sink, queue, reason, gate, snapshot.Bank);
#endif
			var key = gate == null ? reason : reason + ":" + gate;
			var line = queueEmptyLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), key);
			if (line == null)
				return;

			sink.Commit(line.Str("queue", Category).Int("bank", snapshot.Bank).Int("cash_blocked", cash).Int("space_blocked", space)
				.Int("limit_blocked", limited).Int("delayed", delayed).Int("other", other).Int("econ_held", econHeld).Int("fail_count", failCount));
		}
	}
}
