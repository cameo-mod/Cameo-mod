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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Support;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>CONSOLIDATE-01 (CONSOLIDATE_01_DESIGN.md section 3.1): the ordered stages of the base-build pipeline. None = no pick.</summary>
	public enum BaseBuildStage
	{
		None = 0,
		S1Power = 1,
		S2ExpansionRefinery = 2,
		S3Opening = 3,
		S4AntiRush = 4,
		S5CoreOnce = 5,
		S6PassiveIncome = 6,
		S7RefineryPerField = 7,
		S8ProductionCycle = 8,
		S9ExtraDefence = 9,
		S10Fractions = 10,
	}

	/// <summary>One candidate of a stage: the building type and the stage that yielded it.</summary>
	public readonly record struct BaseBuildCandidate(string Name, BaseBuildStage Stage);

	/// <summary>
	/// The planner's answer. <see cref="Name"/> is the type to start (the candidate, or the power plant A5 swapped in), null = no pick this sweep.
	/// <see cref="Candidate"/> is the stage candidate that was admitted, <see cref="Tests"/> the feasibility tests run (at most K).
	/// </summary>
	public readonly record struct BaseBuildPick(string Name, BaseBuildStage Stage, string Candidate, int Tests)
	{
		public bool IsNone => Name == null;
	}

	/// <summary>
	/// Step A (A1-A7) and the stage caps that need the world, injected so the planner runs without a World. The base-builder queue manager
	/// implements it with its existing checks. TEST and COMMIT are separate: <see cref="StageAdmits"/> and <see cref="Feasible"/> must leave no
	/// state behind, <see cref="TryClaim"/> is the only step that may hold anything and runs only for the candidate about to be admitted, and
	/// every other side effect of a start (the order, StaticRatio.Record, lastCycledProduction, intervals) belongs to the caller AFTER the
	/// planner returned its pick. A candidate that falls through therefore leaves no partial state.
	/// </summary>
	public interface IBaseBuildFeasibility
	{
		/// <summary>The stage caps of <paramref name="candidate"/>'s stage that need the world. False = the candidate is skipped (it costs no test). No side effect.</summary>
		bool StageAdmits(BaseBuildCandidate candidate);

		/// <summary>
		/// A1-A6: buildable, limits, water and no-space ban, delays, power (A5 may substitute the power plant), affordable. True = feasible,
		/// <paramref name="admitted"/> = the type that would start. No side effect.
		/// </summary>
		bool Feasible(BaseBuildCandidate candidate, out string admitted);

		/// <summary>
		/// A7: the atomic admission claims (crawl link, front defence, refinery reservation) for the candidate that passed everything else.
		/// False = refused: nothing is held and the planner falls through to the next candidate.
		/// </summary>
		bool TryClaim(BaseBuildCandidate candidate, string admitted);

		/// <summary>
		/// S8-CASH-HOLD (row bb_s8_cash_hold): the candidate that just failed A1-A6 failed ONLY the cash test (it is buildable, within its limit, not delayed, no power or space refusal)
		/// and the bank is at least <paramref name="minBankPercent"/> percent of its cost: an eligible factory the bank reaches soon. No side effect. Default false.
		/// </summary>
		bool CashOnlyBlocked(BaseBuildCandidate candidate, int minBankPercent) => false;

#if CAMEO_DEV_LOGGING
		/// <summary>DEV only: the walk reached this stage. For timing; no answer and no effect on the walk.</summary>
		void StageEntered(BaseBuildStage stage) { }
#endif
	}

	/// <summary>
	/// Step 0: the per-sweep snapshot one producer plans from. Plain data plus a few lookups; the planner only looks values up and never
	/// enumerates a dictionary, so its result does not depend on hash order. Delegates may be null (= the stage has nothing to offer).
	/// Fields marked "C4-C6" are carried for the later stages; c2 fills them but no c2 stage reads them.
	/// </summary>
	public sealed class BaseBuildSnapshot
	{
		internal List<TechOffer> TechOffers;
		internal int TechTests;
		internal List<string> TechDefences;
		internal string TechHold;
		internal string McvNeed; // MCV-NEEDS-EARLY-01: the missing MCV prerequisite of this visit, tried ahead of the tech turn
		internal string McvNeedAhead; // MCV-NEEDS-EARLY-01: the refinery of a reached, unserved field, or the power plant it needs, tried ahead of McvNeed
		internal bool McvNeedAheadIsPlant;
#if CAMEO_DEV_LOGGING
		internal string TechChecking;
		internal Dictionary<string, string> TechSkips;
		internal void TechSkip(string name, string reason) => (TechSkips ??= new()).TryAdd(name, reason);
#endif
		public int WorldTick;
		public bool DefenceQueue;
		public string ColonyOffer;
		public bool ColonyStage(BaseBuildStage stage) =>
			QueueSplit && DefenceQueue && ColonyOffer != null && stage == BaseBuildStage.S2ExpansionRefinery;

		// A6: the bank after this sweep's orders (ProdBusyCA.SweepBank) and the tier ProductionCashReserve (-1 = unset = 0).
		public int Bank;
		public int ProductionCashReserve = -1;

		// M8 B1 (design 01 section 2): the stages whose starts carry no A6 test on the armed path (B6 S9, B1 S2 and S7). Built from the switches once per sweep.
		public CashLedger.PaygoStages Paygo = CashLedger.PaygoStages.None;

		// PROD-FIX-01 (row econ_state_01): false = the bot's economy state (EconStateCA) is not Surplus, so S8 and S10 (new production and tech) are closed this sweep.
		// True = open (the row off, today).
		public bool EconGrowthOpen = true;

		// PASSIVE-RANK-01 (row passive_rank_01): true = the economy state is Surplus and the row is on, so S6 is walked directly behind S8 this sweep. False = the order as before.
		public bool PassiveBehind;

		// CONSOLIDATE-03 P2 (b) cl_one_reserve: the personality lean applied to the S8-S10 reserve (1.0 = the unscaled tier line, row off).
		public double ReserveLean = 1.0;

		// C4-C6: the tier line L (BotLimits MaximiseProductionCashRequirement, 0 = none), SUSTAINED-CASH active, the threat-seen latch, and the
		// RATIO-2X inputs (mobile army value and live + queued static defence value; HasArmyValues false = no provider or no usable measure).
		public int TierLine;
		public bool LowCashCut; // c6: R9 (pb_essentials_low_cash): below the tier line only S1-S7 run
		public bool HardFloorPowerFirst;
		public bool SustainedActive;
		public bool DefenceThreatSeen;
		public bool HasArmyValues;
		public long MobileValue;
		public long StaticDefenceValue;

		// The types this queue can build now (queue.BuildableItems(), in queue order).
		public IReadOnlyList<string> Buildable;

		// S1: the resolved power state (PowerManager present, its excess, the margin wanted) and the best power plant this queue can build.
		public bool HasPowerManager;
		public int ExcessPower;
		public int PowerMargin;
		public string PowerType;
		public int PowerTypeAmount;

		// Owned (standing, by actor name) and in-flight (BuildingsBeingProduced, C1 recount) counts; VariantsOf = the PlaceBuildingVariants of a type.
		public IReadOnlyDictionary<string, int> Owned;
		public IReadOnlyDictionary<string, int> InFlight;
		public Func<string, IReadOnlyList<string>> VariantsOf;

		// C3-C6 plug point: the candidate names a world-dependent stage yields, in its own order, read lazily when the planner reaches the stage
		// (S2, S4-S9; null or an empty sequence = the stage offers nothing). S1, S3 and S10 never read it.
		public Func<BaseBuildStage, IEnumerable<string>> StageSource;

		// S3: the opening standard order (BaseFix01CA.StandardOrder) and its per-role status: the role's pick (null = none) and how many it has.
		public bool OpeningActive;
		public IReadOnlyList<OpeningSlot> OpeningOrder;
		public Func<OpeningRole, (string Pick, int Have)> OpeningStatus;
		public Func<OpeningRole, int, bool> OpeningStuck;
		public Action<OpeningRole, int> OpeningSatisfied;

		// S10: the BuildingFractions table (per 100), the standing building count, the knob milli per type (null = neutral) and the interval test.
		public IEnumerable<KeyValuePair<string, int>> Fractions;
		public int BuildingCount;
		public Func<string, int> FractionMilli;

		// The milli that orders the S5 first copies where it differs from the share cap (null = FractionMilli).
		public Func<string, int> OrderMilli;
		public Func<string, bool> IntervalActive;

		// BUILD-ALL-B (row bb_build_all_listed): S5 offers only the listed BuildingFractions first copies (the roll); the depth fallback of unlisted
		// first-copy kinds and listed weight-0 entries is off. False = S5 as before.
		public bool CoreOnceListedOnly;

		// MODE-BIAS-01: the milli weight multiplier of a type's BuildingFractions entry while a mode bias profile is active (1000 = neutral, composed by ModeBias).
		// Null = no profile active: the roll is the uniform shuffle and the share cap is unchanged, exactly as before.
		public Func<string, int> BiasMilli;

		// QUEUE-SPLIT-01 (row bb_queue_split): this player has a defence queue of its own, so the walk keeps to its queue's stages (QueueStageSplit.Allowed).
		// False = every stage, as before.
		public bool QueueSplit;

		// PROD-FIX-02 B (row defence_queue_first_copies_01): a split defence queue also walks S5 and offers its listed first copies for which
		// DefenceQueueFirstCopyKind is true (traits: a building that is no armed defence, wall, fake, yard, refinery, power plant or silo). False/null = S5 offers
		// nothing on the defence queue, as before.
		public bool DefenceFirstCopies;
		public Func<string, bool> DefenceQueueFirstCopyKind;

		// ROLL-BUILDABLE-01 (row roll_buildable_01): the names this queue can build now, the set StageAdmits tests (PipelineFeasibility.Begin). Non-null = the S5 and S10 rolls
		// weigh and draw only the listed types in it (RollKeeps). Null = every listed type is weighed and drawn, as before.
		public HashSet<string> RollBuildable;

		// DEV only: this walk reached S5 (written only by the compiled-out recorder; always false in a release build).
		public bool CoreOnceWalked;

		// REF-LOSS-CANCEL-01 (row ref_loss_cancel_01): the last refinery is lost (none standing or in flight, a yard lives, one can be placed), so S1 (power first)
		// offers nothing and S2's refinery takes the start. False = S1 as before.
		public bool RefineryLostFirst;

		// bb_skip, DEV only: the types this walk actually offered (a candidate that reached the stage's admission or feasibility tests) and rejected, with the
		// offering stage and the reject reason. Null = not collected; only the DEV-only recorder in the queue manager ever sets it.
		public Dictionary<string, (BaseBuildStage Stage, string Reason)> Offered;

		// S8-STARVE-01 (row bb_s8_rejected_fallthrough, Sol 58ADBC25): true = an S8 candidate that was only offered and then rejected no longer holds S9 and S10 back under
		// SUSTAINED cash (an admitted S8 still wins first). False = the offer alone holds them, as before.
		public bool S8RejectedFallthrough;

		// S8-CASH-HOLD (row bb_s8_cash_hold, Opus V08G ruling, S8_STARVE_01 line 35): while an eligible, affordable-soon S8 factory waits only for cash, the S10 fractions of THIS
		// (building) queue are held back for at most S8HoldMaxTicks. S9 (defence), units and upgrades are never held. S8HoldName/S8HoldStart carry the running hold of the
		// previous sweeps (start -1 = none); S8CashBlocked is written by the planner (the blocked type). False/0 = no hold, as before.
		public bool S8CashHold;

		// PROD-CAP-01 (row prod_cap_01): the bank above the reserve exceeds what the busy unit queues spend in the learned horizon (ProdCapCA.Short). False = off, as before.
		public bool ProdCapShort;

		// RICH-BANK-01 (row rich_bank_production_01): the production buildings a rich bank wants now, the one that spends the most first. Null = none, or the row off.
		// RichSlot is true while S2 yields them in front of a further refinery: such a candidate is an S8 start in every test (reserve, votes, cycle, growth).
		public IReadOnlyList<string> RichProducers;
		public bool RichSlot;

		// The part of RichProducers whose last building was lost. It stands first in that list. Null = none, always null without a standing or queued refinery.
		public IReadOnlyList<string> LostProducers;

		// RICH-BANK-BEFORE-TECH-01 (row rich_bank_before_tech_01): true = RichProducers are tried around the tech turn (BaseBuildPlanCA.RichFirst), false = in S2 and S8 only.
		// RichLostOnly: only the lost ones (the core is under attack). RichTechTurn: two starts in a row, so the tech turn goes before the others.
		// RichRefinery: the refinery that never yields to the others, or the plant it needs. Null = none is due.
		public bool RichBeforeTech;
		public bool RichLostOnly;
		public bool RichTechTurn;
		public string RichRefinery;
		public bool RichRefineryIsPlant;

		// RichOpen is true when only that row opened S8 this sweep: S8 keeps its normal place in the walk and offers those buildings alone. Neither flag holds anything back:
		// such an offer takes no test from the sweep's budget, starts no cash hold and does not count as an offer of the ordinary cycle.
		public bool RichOpen;
		public bool RichOpens(BaseBuildStage stage) => RichOpen && stage == BaseBuildStage.S8ProductionCycle;

		// OUTMATCH-01 (row outmatch_01): cash kept for units on top of the S9/S10 building reserve while the seat is behind its outmatch target. 0 = off, as before.
		public int OutmatchReserve;
		public int S8HoldMaxTicks;
		public int S8HoldMinBankPercent;
		public string S8HoldName;
		public int S8HoldStart = -1;
		public string S8CashBlocked;

		// DEV only: how many S8 candidates this walk offered (written only by the compiled-out recorder; always 0 in a release build).
		public int S8Offers;

		// CONSOLIDATE-03 P1 (a): whether an S5 first copy that is no listed BuildingFractions entry is a capture unlock (cs_capture_unlock) rather than a tech-depth
		// first copy. Read only to NAME the deciding rule (BuildingPickArbiter.RuleOf), never to pick. Null = tech depth.
		public Func<string, bool> CaptureUnlockOf;

		// CONSOLIDATE-03 P1 (b), row bb_s5_capture_reason: with CoreOnceListedOnly, S5 still asks its source after the listed roll, and offers only the capture unlocks
		// (CaptureUnlockOf). False = S5 stops after the roll, as before.
		public bool S5CaptureReason;

		// CONSOLIDATE-03 P1 (b), bb_decide_row, DEV only: the refusal list the 3-arg Plan fills (BuildingPickArbiter). Null = not collected; only the DEV-only collector in the
		// queue manager ever sets it, so a release walk records nothing.
		public List<BuildingRefusal> Refusals;
#if CAMEO_DEV_LOGGING
		// ROUTE-REASON-01 (b), DEV only: the building a refused claim was tested on, when the walk tested a swapped-in one (offered name -> tested name).
		public Dictionary<string, string> ClaimSwapIns;
#endif
	}

	/// <summary>
	/// CONSOLIDATE-01 c2 (row bb_pipeline_01): the pure base-build planner. The stages are walked in order; each yields 0..n candidates in its own
	/// order. A candidate that fails its stage caps or the feasibility test falls through to the next candidate, then to the next stage: there is
	/// no veto after the pick. At most <see cref="MaxFeasibilityTests"/> feasibility tests per producer per sweep, then no pick. Deterministic: only
	/// the snapshot, the injected tests and the given synced random are read, keys are sorted ordinally, and the random is drawn lazily in the S10
	/// roll only (the same snapshot and seed give the same pick and the same number of draws).
	/// c2 wires S1 (power), S3 (opening order) and S10 (the fraction roll); S2 and S4-S9 yield only what BaseBuildSnapshot.StageSource offers
	/// (nothing until C3-C6). c6: the cash tiers, i.e. the walk order and which stages are open at the bank (BaseBuildTiersCA: the cut below the tier line,
	/// S8 at the line, the SUSTAINED order).
	/// </summary>
	public static class BaseBuildPlanCA
	{
		/// <summary>K: the feasibility tests one producer may run per sweep (perf bound).</summary>
		public const int MaxFeasibilityTests = 8;

		static readonly BaseBuildStage[] StageOrder =
		[
			BaseBuildStage.S1Power,
			BaseBuildStage.S2ExpansionRefinery,
			BaseBuildStage.S3Opening,
			BaseBuildStage.S4AntiRush,
			BaseBuildStage.S5CoreOnce,
			BaseBuildStage.S6PassiveIncome,
			BaseBuildStage.S7RefineryPerField,
			BaseBuildStage.S8ProductionCycle,
			BaseBuildStage.S9ExtraDefence,
			BaseBuildStage.S10Fractions,
		];

		public static IReadOnlyList<BaseBuildStage> Stages => StageOrder;

		/// <summary>The first candidate, over the ordered stages, that passes its stage caps and A1-A7. None after K failed tests or when every stage is exhausted.</summary>
		public static BaseBuildPick Plan(BaseBuildSnapshot snapshot, IBaseBuildFeasibility feasibility, MersenneTwister rng) => Plan(snapshot, feasibility, rng, snapshot.Refusals);

		/// <summary>
		/// CONSOLIDATE-03 P1 (a): the walk of <see cref="BuildingPickArbiter.Decide"/>. <paramref name="refusals"/> null = exactly the walk above (a release build passes null);
		/// non-null = every refusal of this walk is appended in walk order: a closed stage (queue split, S8 cash hold, tier cut, cycle hold), a refused candidate (stage cap,
		/// infeasible, S8 cash only, claim refused, already failed this sweep) and the K stop. Recording reads only pure functions of the snapshot: the walk, its tests and its
		/// random draws are the same either way.
		/// </summary>
		public static BaseBuildPick Plan(BaseBuildSnapshot snapshot, IBaseBuildFeasibility feasibility, MersenneTwister rng, List<BuildingRefusal> refusals)
		{
			var tests = 0;
			HashSet<string> failed = null;
			snapshot.TechTests = 0;

			// RICH-BANK-BEFORE-TECH-01: every offer of RichFirst is an ordinary candidate. A refused one leaves the slot to the next on this same visit.
			// A lost factory type also goes ahead of the MCV prerequisite: without its factory no MCV can be built.
			if (RichFirst(snapshot, feasibility, refusals, RichTurn.Lost, tests, ref failed) is { } lostFirst)
				return lostFirst;

			// MCV-NEEDS-EARLY-01: what S2 offers first (the refinery of a reached, unserved field, or its power plant), then the MCV's missing prerequisite, go ahead of the tech turn.
			// A refusal falls through on the same visit. A refused plant is not marked as failed: S1 is not under the first-service limit and may still start it.
			for (var i = 0; snapshot.McvNeed != null && i < 2; i++)
			{
				var name = i == 0 ? snapshot.McvNeedAhead : snapshot.McvNeed;
				if (name == null)
					continue;

				var need = new BaseBuildCandidate(name, BaseBuildStage.S2ExpansionRefinery);
				if (!feasibility.StageAdmits(need))
					continue;

				tests++;
				var needOk = feasibility.Feasible(need, out var needStart) && needStart != null;
				if (needOk && feasibility.TryClaim(need, needStart))
					return new BaseBuildPick(needStart, need.Stage, need.Name, tests);

				OfferRejected(snapshot, need, needOk ? "claim_refused" : "infeasible");
				BuildingPickArbiter.Refuse(refusals, snapshot, need, needOk ? BuildingReason.ClaimRefused : BuildingReason.Infeasible);
				if (i != 0 || !snapshot.McvNeedAheadIsPlant)
					(failed ??= new HashSet<string>(StringComparer.Ordinal)).Add(need.Name);
			}

			if (RichFirst(snapshot, feasibility, refusals, RichTurn.BeforeTech, tests, ref failed) is { } richAhead)
				return richAhead;

			if (snapshot.TechOffers != null)
			{
				// A missing defence has priority only if the real S9 checks and claim succeed.
				if (snapshot.DefenceQueue && snapshot.TechDefences != null)
				{
					foreach (var name in snapshot.TechDefences)
					{
						if (tests >= MaxFeasibilityTests - 2)
							break;

						var defence = new BaseBuildCandidate(name, BaseBuildStage.S9ExtraDefence);
						if (!feasibility.StageAdmits(defence))
							continue;

						tests++;
						if (feasibility.Feasible(defence, out var item) && item != null && feasibility.TryClaim(defence, item))
						{
							snapshot.TechHold = "defence_first";
							return new BaseBuildPick(item, defence.Stage, name, tests);
						}

						(failed ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
					}
				}

				// Charge at most two attempts, including stage refusals.
				foreach (var offer in snapshot.TechOffers)
				{
					if (snapshot.TechTests >= 2)
						break;

					snapshot.TechTests++;
					var first = new BaseBuildCandidate(offer.Name, BaseBuildStage.S5CoreOnce);
					if (!feasibility.StageAdmits(first))
					{
#if CAMEO_DEV_LOGGING
						snapshot.TechSkip(offer.Name, "stage_cap");
#endif
						OfferRejected(snapshot, first, "stage_not_admitted");
						BuildingPickArbiter.Refuse(refusals, snapshot, first, BuildingReason.StageCap);
						continue;
					}

					tests++;
#if CAMEO_DEV_LOGGING
					snapshot.TechChecking = offer.Name;
#endif
					var ok = feasibility.Feasible(first, out var start);
#if CAMEO_DEV_LOGGING
					snapshot.TechChecking = null;
#endif
					if (ok && start != null && feasibility.TryClaim(first, start))
						return new BaseBuildPick(start, first.Stage, first.Name, tests);

#if CAMEO_DEV_LOGGING
					if (ok && start != null)
						snapshot.TechSkip(offer.Name, "claim");
#endif
					OfferRejected(snapshot, first, ok ? "claim_refused" : "infeasible");
					BuildingPickArbiter.Refuse(refusals, snapshot, first, ok ? BuildingReason.ClaimRefused : BuildingReason.Infeasible);
#if CAMEO_DEV_LOGGING
					if (ok && start != null && start != first.Name && snapshot.Refusals != null)
						(snapshot.ClaimSwapIns ??= new Dictionary<string, string>(StringComparer.Ordinal))[first.Name] = start;
#endif
					(failed ??= new HashSet<string>(StringComparer.Ordinal)).Add(offer.Name);
				}
			}

			// The tech turn was due and nothing of it could start: the slot is not kept for it.
			if (RichFirst(snapshot, feasibility, refusals, RichTurn.AfterTech, tests, ref failed) is { } richBehind)
				return richBehind;

			if (tests >= MaxFeasibilityTests)
				return new BaseBuildPick(null, BaseBuildStage.None, null, tests);

			var cycleOffered = false;

			// c6: the cash tiers. Below the tier line the walk stops after S7 (S9 only with a threat seen), S8 needs the bank at the line, and SUSTAINED cash moves
			// S8 above S7 and holds S9 and S10 back while the cycle still offers a type (BaseBuildTiersCA).
			foreach (var stage in BaseBuildTiersCA.Order(snapshot.SustainedActive, snapshot.TierLine, snapshot.ProdCapShort, snapshot.PassiveBehind))
			{
				NoteStage(feasibility, stage);
				if (refusals != null)
					BuildingPickArbiter.NoteClosed(refusals, stage, snapshot, cycleOffered);

				if (!snapshot.ColonyStage(stage) && !QueueStageSplit.Allowed(stage, snapshot.QueueSplit, snapshot.DefenceQueue, snapshot.DefenceFirstCopies))
					continue;

				if (stage == BaseBuildStage.S10Fractions && S8CashHoldActive(snapshot))
					continue;

				if (EconHolds(stage, snapshot))
					continue;

				if (!snapshot.RichOpens(stage) && !BaseBuildTiersCA.Open(stage, snapshot.TierLine, snapshot.Bank, snapshot.LowCashCut, snapshot.SustainedActive, snapshot.DefenceThreatSeen, BaseBuildTiersCA.CycleHolds(cycleOffered, snapshot.S8RejectedFallthrough), snapshot.ProdCapShort))
					continue;

				NoteCoreOnce(snapshot, stage);
				if (refusals != null)
					BuildingPickArbiter.NoteFiltered(refusals, stage, snapshot);

				foreach (var offered in StageCandidates(stage, snapshot, rng))
				{
					var candidate = snapshot.RichSlot ? offered with { Stage = BaseBuildStage.S8ProductionCycle } : offered;
					cycleOffered |= stage == BaseBuildStage.S8ProductionCycle && candidate.Name != null;
					var rich = snapshot.RichSlot || snapshot.RichOpens(stage);
					cycleOffered &= !rich;
					NoteS8Offer(snapshot, stage, candidate);

					// A type that already failed A this sweep fails again (the state is the same, the reserve only grows with the stage): no second test.
					if (candidate.Name == null || (failed != null && failed.Contains(candidate.Name)))
					{
						if (candidate.Name != null)
							BuildingPickArbiter.Refuse(refusals, snapshot, candidate, BuildingReason.AlreadyFailed);

						continue;
					}

					if (!feasibility.StageAdmits(candidate))
					{
						OfferRejected(snapshot, candidate, "stage_not_admitted");
						BuildingPickArbiter.Refuse(refusals, snapshot, candidate, BuildingReason.StageCap);
						continue;
					}

					// One test = A1-A6 and, only when those pass, the A7 claim (the single step allowed to hold state).
					if (!rich)
						tests++;

					var feasible = feasibility.Feasible(candidate, out var admitted) && admitted != null;
					if (feasible && feasibility.TryClaim(candidate, admitted))
						return new BaseBuildPick(admitted, candidate.Stage, candidate.Name, tests);

					// S8-CASH-HOLD: the first S8 factory that failed only the cash test, while the row is armed, owns the hold (reason s8_cash_hold in the DEV rows).
					var cashHold = !feasible && !rich && stage == BaseBuildStage.S8ProductionCycle && snapshot.S8CashHold && snapshot.S8CashBlocked == null
						&& !snapshot.DefenceQueue && feasibility.CashOnlyBlocked(candidate, snapshot.S8HoldMinBankPercent);
					if (cashHold)
						snapshot.S8CashBlocked = candidate.Name;

					OfferRejected(snapshot, candidate, cashHold ? "s8_cash_hold" : feasible ? "claim_refused" : "infeasible");
					BuildingPickArbiter.Refuse(refusals, snapshot, candidate, cashHold ? BuildingReason.S8CashOnly : feasible ? BuildingReason.ClaimRefused : BuildingReason.Infeasible);
#if CAMEO_DEV_LOGGING
					if (feasible && admitted != candidate.Name && snapshot.Refusals != null)
						(snapshot.ClaimSwapIns ??= new Dictionary<string, string>(StringComparer.Ordinal))[candidate.Name] = admitted;
#endif

					(failed ??= new HashSet<string>(StringComparer.Ordinal)).Add(candidate.Name);
					if (tests >= MaxFeasibilityTests)
					{
						refusals?.Add(new BuildingRefusal(null, stage, BuildingReason.TestCap, BuildingPickArbiter.RuleOf(stage, snapshot, null)));
						return new BaseBuildPick(null, BaseBuildStage.None, null, tests);
					}
				}
			}

			return new BaseBuildPick(null, BaseBuildStage.None, null, tests);
		}

		enum RichTurn { Lost, BeforeTech, AfterTech }

		/// <summary>
		/// RICH-BANK-BEFORE-TECH-01: the one place that tries the wanted production buildings before (or, on the tech turn's slot, right behind) the tech turn. Each goes through its stage
		/// caps, A1-A6 and the A7 claim as an S8 start. Like the S2 slot of RICH-BANK-01 it takes no test from the sweep's budget; a refused type is not tested again this sweep.
		/// </summary>
		static BaseBuildPick? RichFirst(BaseBuildSnapshot s, IBaseBuildFeasibility feasibility, List<BuildingRefusal> refusals, RichTurn turn, int tests, ref HashSet<string> failed)
		{
			if (!s.RichBeforeTech || s.RichProducers == null)
				return null;

			foreach (var candidate in RichFirstCandidates(s, turn))
			{
				if (failed != null && failed.Contains(candidate.Name))
					continue;

				if (!feasibility.StageAdmits(candidate))
				{
					OfferRejected(s, candidate, "stage_not_admitted");
					BuildingPickArbiter.Refuse(refusals, s, candidate, BuildingReason.StageCap);
					continue;
				}

				var ok = feasibility.Feasible(candidate, out var start) && start != null;
				if (ok && feasibility.TryClaim(candidate, start))
				{
					s.TechHold ??= "rich_first";
					return new BaseBuildPick(start, candidate.Stage, candidate.Name, tests);
				}

				OfferRejected(s, candidate, ok ? "claim_refused" : "infeasible");
				BuildingPickArbiter.Refuse(refusals, s, candidate, ok ? BuildingReason.ClaimRefused : BuildingReason.Infeasible);

				// As with McvNeedAhead: a plant refused in the refinery's place stays open for S1.
				if (candidate.Stage != BaseBuildStage.S2ExpansionRefinery || !s.RichRefineryIsPlant)
					(failed ??= new HashSet<string>(StringComparer.Ordinal)).Add(candidate.Name);
			}

			return null;
		}

		// The lost types behind needed power. Then needed power, the refinery that never yields and the wanted types, which on the tech turn's slot come behind it.
		static IEnumerable<BaseBuildCandidate> RichFirstCandidates(BaseBuildSnapshot s, RichTurn turn)
		{
			if (turn == RichTurn.Lost ? s.LostProducers == null : s.RichLostOnly)
				yield break;

			if (turn != RichTurn.AfterTech)
				foreach (var plant in PowerCandidates(s))
					yield return plant;

			if (turn == RichTurn.BeforeTech && s.RichRefinery != null)
				yield return new BaseBuildCandidate(s.RichRefinery, BaseBuildStage.S2ExpansionRefinery);

			var names = turn == RichTurn.Lost ? s.LostProducers : s.RichTechTurn == (turn == RichTurn.AfterTech) ? s.RichProducers : null;
			if (names != null)
				foreach (var name in names)
					yield return new BaseBuildCandidate(name, BaseBuildStage.S8ProductionCycle);
		}

		/// <summary>PROD-FIX-01 (row econ_state_01): S8 (production cycle) and S10 (fractions: production, tech, superweapon) start only in the Surplus economy state.</summary>
		public static bool EconHolds(BaseBuildStage stage, BaseBuildSnapshot s) =>
			!s.EconGrowthOpen && (stage == BaseBuildStage.S8ProductionCycle || stage == BaseBuildStage.S10Fractions);

		/// <summary>S8-CASH-HOLD: a cash-blocked S8 factory was seen this walk and its hold (counted from the first sweep that saw this type blocked) is younger than S8HoldMaxTicks.</summary>
		public static bool S8CashHoldActive(BaseBuildSnapshot s) =>
			s.S8CashHold && s.S8CashBlocked != null && !s.DefenceQueue
			&& (s.S8HoldName != s.S8CashBlocked || s.S8HoldStart < 0 || s.WorldTick - s.S8HoldStart < s.S8HoldMaxTicks);

		// DEFENCE-CHOICE-SPLIT-01, DEV only: tells the timing which stage the walk is in.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		static void NoteStage(IBaseBuildFeasibility feasibility, BaseBuildStage stage)
		{
#if CAMEO_DEV_LOGGING
			feasibility.StageEntered(stage);
#endif
		}

		// S8-STARVE-01, DEV only: counts the S8 offers of a walk (the queue manager reports the fall-through when the pick comes from S9 or S10).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		static void NoteS8Offer(BaseBuildSnapshot s, BaseBuildStage stage, BaseBuildCandidate candidate)
		{
			if (stage == BaseBuildStage.S8ProductionCycle && candidate.Name != null)
				s.S8Offers++;
		}

		// bb_skip, DEV only (compiled out of a release build with its arguments): the first rejection of an offered type this walk.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		static void OfferRejected(BaseBuildSnapshot s, BaseBuildCandidate candidate, string reason)
		{
			if (s.Offered != null && !s.Offered.ContainsKey(candidate.Name))
				s.Offered[candidate.Name] = (candidate.Stage, reason);
		}

		/// <summary>The candidates of one stage, lazily, in the stage's own order.</summary>
		public static IEnumerable<BaseBuildCandidate> StageCandidates(BaseBuildStage stage, BaseBuildSnapshot s, MersenneTwister rng)
		{
			switch (stage)
			{
				case BaseBuildStage.S1Power: return PowerCandidates(s);
				case BaseBuildStage.S2ExpansionRefinery: return ExpansionRefineryCandidates(s);
				case BaseBuildStage.S3Opening: return OpeningCandidates(s);
				case BaseBuildStage.S4AntiRush: return AntiRushCandidates(s);
				case BaseBuildStage.S5CoreOnce: return CoreOnceCandidates(s, rng);
				case BaseBuildStage.S6PassiveIncome: return PassiveIncomeCandidates(s);
				case BaseBuildStage.S7RefineryPerField: return RefineryPerFieldCandidates(s);
				case BaseBuildStage.S8ProductionCycle: return ProductionCycleCandidates(s);
				case BaseBuildStage.S9ExtraDefence: return ExtraDefenceCandidates(s);
				case BaseBuildStage.S10Fractions: return RollCandidates(s, rng, BaseBuildStage.S10Fractions);
				default: return Enumerable.Empty<BaseBuildCandidate>();
			}
		}

		/// <summary>S1: power is short now (the old low-power override): a power manager, excess under the margin, and a plant that gives power.</summary>
		public static bool PowerShort(BaseBuildSnapshot s) =>
			s.HasPowerManager && s.ExcessPower < s.PowerMargin && s.PowerType != null && s.PowerTypeAmount > 0;

		/// <summary>The fraction roll's count: standing buildings of the type or one of its placement variants, plus the type in flight.</summary>
		public static int CountOf(BaseBuildSnapshot s, string name)
		{
			var count = Lookup(s.Owned, name) + Lookup(s.InFlight, name);
			var variants = s.VariantsOf?.Invoke(name);
			if (variants == null)
				return count;

			for (var i = 0; i < variants.Count; i++)
			{
				var v = variants[i];
				if (v == null || v == name)
					continue;

				// A building is counted once even when a variant is listed twice.
				var seen = false;
				for (var j = 0; j < i && !seen; j++)
					seen = variants[j] == v;

				if (!seen)
					count += Lookup(s.Owned, v);
			}

			return count;
		}

		/// <summary>A6: the reserve the bank must keep after the start. 0 for S1-S7, the tier ProductionCashReserve (unset = 0) for S8-S10.</summary>
		public static int ReserveFor(BaseBuildStage stage, int productionCashReserve) =>
			stage >= BaseBuildStage.S8ProductionCycle ? Math.Max(0, productionCashReserve) : 0;

		/// <summary>A6: the start is affordable with the reserve kept.</summary>
		public static bool Affordable(int bank, int cost, int reserve) => (long)bank - Math.Max(0, cost) >= reserve;

		/// <summary>S10 stage caps that need no world: the build interval and the BuildingFractions share (knob milli, neutral when unset).</summary>
		public static bool FractionStageAdmits(BaseBuildSnapshot s, string name, int fractionPer100)
		{
			if (s.IntervalActive != null && s.IntervalActive(name))
				return false;

			return BaseBuilderQueueEvalCA.FractionAdmits(CountOf(s, name), fractionPer100, CombinedMilli(s, name), s.BuildingCount);
		}

		/// <summary>The ONE combined weight of a type (milli, 1000 = neutral): the knob milli (personality x demand) times the mode bias milli. Used by the share cap
		/// (<see cref="FractionStageAdmits"/>) and by the S5 first-copy order (<see cref="CombinedWeight"/>).</summary>
		public static int CombinedMilli(BaseBuildSnapshot s, string name) => WithBias(s, name, s.FractionMilli?.Invoke(name) ?? BuildOrderKnob.Neutral);

		static int WithBias(BaseBuildSnapshot s, string name, int milli)
		{
			if (s.BiasMilli != null)
				milli = ModeBias.CombineMilli(milli, s.BiasMilli(name)); // MODE-BIAS-01: max(1, milli x bias / 1000)
			return milli;
		}

		/// <summary>The S5 order weight of a listed type: base fraction x <see cref="CombinedMilli"/> (with <see cref="BaseBuildSnapshot.OrderMilli"/> in place
		/// of the share cap milli where given), floored at 1 (every type keeps a chance) and capped.</summary>
		public static int CombinedWeight(BaseBuildSnapshot s, string name, int fractionPer100) =>
			(int)Math.Clamp((long)Math.Max(1, fractionPer100) * (s.OrderMilli == null ? CombinedMilli(s, name) : WithBias(s, name, s.OrderMilli(name))), 1, 1_000_000);

		static int Lookup(IReadOnlyDictionary<string, int> counts, string name) =>
			counts != null && counts.TryGetValue(name, out var n) ? n : 0;

		// S1 (power when short). "Would be short" is A5's swap on every candidate.
		static IEnumerable<BaseBuildCandidate> PowerCandidates(BaseBuildSnapshot s)
		{
			if (s.HardFloorPowerFirst)
			{
				yield return new BaseBuildCandidate(s.PowerType, BaseBuildStage.S1Power);
				yield break;
			}

			if (PowerShort(s) && !s.RefineryLostFirst)
				yield return new BaseBuildCandidate(s.PowerType, BaseBuildStage.S1Power);
		}

		// S3 (opening standard order, BaseFix01CA). NextRole gives the next open step; a step whose pick then fails A is marked tried and NextRole
		// runs again, so the order goes on to the next open step (the old "Can = false" skip) instead of stalling. Each role's status is read once.
		static IEnumerable<BaseBuildCandidate> OpeningCandidates(BaseBuildSnapshot s)
		{
			if (!s.OpeningActive || s.OpeningOrder == null || s.OpeningStatus == null)
				yield break;

			var status = new Dictionary<OpeningRole, (string Pick, int Have)>();
			var tried = new HashSet<OpeningRole>();
			Func<OpeningRole, int, bool> stuck = s.OpeningStuck ?? ((_, _) => false);

			(bool Can, int Have) Status(OpeningRole role)
			{
				if (!status.TryGetValue(role, out var st))
					status[role] = st = s.OpeningStatus(role);

				return (st.Pick != null && !tried.Contains(role), st.Have);
			}

			while (true)
			{
				var next = BaseFix01CA.NextRole(s.OpeningOrder, Status, stuck, s.OpeningSatisfied);
				if (next == OpeningRole.None)
					yield break;

				tried.Add(next);
				yield return new BaseBuildCandidate(status[next].Pick, BaseBuildStage.S3Opening);
			}
		}

		/// <summary>ROLL-BUILDABLE-01: whether the roll of <paramref name="stage"/> runs on this queue and leaves the types the queue cannot build out before the draw: S10 on every
		/// queue, S5 on every queue that rolls it (a defence queue only with its first copies).</summary>
		public static bool RollFilters(BaseBuildSnapshot s, BaseBuildStage stage) =>
			s.RollBuildable != null && (stage == BaseBuildStage.S10Fractions
				|| (stage == BaseBuildStage.S5CoreOnce && (!s.DefenceQueue || (s.DefenceFirstCopies && s.DefenceQueueFirstCopyKind != null))));

		/// <summary>ROLL-BUILDABLE-01: the ONE filter of both rolls: only what is fixed for the whole walk (buildable here, and on S5 of a defence queue the first-copy kind).
		/// Counts, caps and cash are tested after the draw.</summary>
		public static bool RollKeeps(BaseBuildSnapshot s, BaseBuildStage stage, string name) =>
			s.RollBuildable.Contains(name) && OfFirstCopyKind(s, stage, name);

		static bool OfFirstCopyKind(BaseBuildSnapshot s, BaseBuildStage stage, string name) =>
			stage != BaseBuildStage.S5CoreOnce || !s.DefenceQueue || s.DefenceQueueFirstCopyKind(name);

		/// <summary>DEV rows: the S5 roll of this walk would have offered this listed type as a first copy and left it out only because the queue cannot build it.</summary>
		public static bool LeftOutOfFirstCopies(BaseBuildSnapshot s, string name, int fractionPer100) =>
			s.CoreOnceWalked && RollFilters(s, BaseBuildStage.S5CoreOnce) && fractionPer100 > 0 && !s.RollBuildable.Contains(name)
				&& OfFirstCopyKind(s, BaseBuildStage.S5CoreOnce, name) && CountOf(s, name) == 0 && FractionStageAdmits(s, name, fractionPer100);

		// DEV only (compiled out of a release build): the walk reached S5.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		static void NoteCoreOnce(BaseBuildSnapshot s, BaseBuildStage stage) => s.CoreOnceWalked |= stage == BaseBuildStage.S5CoreOnce;

		// The ONE BuildingFractions roll (S5 and S10): ordinal key order, shuffled with the synced random (lazily, one draw per entry reached), then
		// the interval and the fraction share. S5 asks it for first copies only (count 0, weight > 0), S10 for every entry that passes. A type with count 0
		// always passes the share. The world caps (air intel, defence need, refinery safety, RATIO-2X, army share) are StageAdmits.
		static IEnumerable<BaseBuildCandidate> RollCandidates(BaseBuildSnapshot s, MersenneTwister rng, BaseBuildStage stage)
		{
			if (s.Fractions == null)
				yield break;

			// ROLL-BUILDABLE-01: a listed type that StageAdmits refuses in every case is left out here. A weight never depends on the other entries, and both orders draw one
			// entry at a time from what is left, so the kept types keep their order odds.
			var fractions = RollFilters(s, stage) ? s.Fractions.Where(kv => RollKeeps(s, stage, kv.Key)) : s.Fractions;

			// MODE-BIAS-01: with a profile active the order is the weighted one (ModeBias.WeightedOrder, lazy, one draw per entry reached); else the uniform shuffle.
			// BUILD-ALL-B (FullStack finding, Opus ruling): the S5 first-copy order uses the same combined weight as the share cap (base x personality x demand x mode).
			var per100 = stage == BaseBuildStage.S5CoreOnce && (s.BiasMilli != null || s.FractionMilli != null) ? FractionTable(s.Fractions) : null;
			IEnumerable<KeyValuePair<string, int>> order = per100 != null
				? ModeBias.WeightedOrder(fractions, name => CombinedWeight(s, name, per100.TryGetValue(name, out var v) ? v : 0), rng)
				: s.BiasMilli != null
				? ModeBias.WeightedOrder(fractions, s.BiasMilli, rng)
				: fractions.OrderBy(kv => kv.Key, StringComparer.Ordinal).Shuffle(rng);
			foreach (var frac in order)
			{
				if (stage == BaseBuildStage.S5CoreOnce && (frac.Value <= 0 || CountOf(s, frac.Key) != 0))
					continue;

				if (FractionStageAdmits(s, frac.Key, frac.Value))
					yield return new BaseBuildCandidate(frac.Key, stage);
			}
		}

		// Live BuildingFractions already has unique ordinal keys. Keep the enumerable fallback
		// for callers that supply a different comparer or duplicate entries.
		internal static IReadOnlyDictionary<string, int> OrdinalFrozenFractions(IEnumerable<KeyValuePair<string, int>> fractions) =>
			fractions is FrozenDictionary<string, int> table
				&& (ReferenceEquals(table.Comparer, StringComparer.Ordinal) || ReferenceEquals(table.Comparer, EqualityComparer<string>.Default))
				? table : null;

		static IReadOnlyDictionary<string, int> FractionTable(IEnumerable<KeyValuePair<string, int>> fractions)
		{
			if (OrdinalFrozenFractions(fractions) is { } frozen)
				return frozen;

			var table = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var kv in fractions)
				table.TryAdd(kv.Key, kv.Value);

			return table;
		}

		// S5 (every listed building once): the original roll on first copies with a positive weight, then the depth fallback (StageSource) for the
		// types the roll cannot offer (not with CoreOnceListedOnly). On the defence queue (S4 and S9 own the armed defences) nothing, or with PROD-FIX-02 B
		// only the roll's listed first copies of the defence-queue first-copy kind, never the fallback.
		static IEnumerable<BaseBuildCandidate> CoreOnceCandidates(BaseBuildSnapshot s, MersenneTwister rng)
		{
			if (s.DefenceQueue)
			{
				if (!s.DefenceFirstCopies || s.DefenceQueueFirstCopyKind == null)
					yield break;

				foreach (var c in RollCandidates(s, rng, BaseBuildStage.S5CoreOnce))
					if (s.DefenceQueueFirstCopyKind(c.Name))
						yield return c;

				yield break;
			}

			foreach (var c in RollCandidates(s, rng, BaseBuildStage.S5CoreOnce))
				yield return c;

			// BUILD-ALL-B: the build-once set is the listed fractions only (user ruling 11-25), so the fallback is not asked at all.
			// CONSOLIDATE-03 P1 (b) (bb_s5_capture_reason): except for the capture unlocks, the next reason in order (listed > capture_unlock > tech_depth).
			if (s.CoreOnceListedOnly)
			{
				if (!s.S5CaptureReason || s.CaptureUnlockOf == null)
					yield break;

				foreach (var c in SourceCandidates(s, BaseBuildStage.S5CoreOnce))
					if (s.CaptureUnlockOf(c.Name))
						yield return c;

				yield break;
			}

			foreach (var c in SourceCandidates(s, BaseBuildStage.S5CoreOnce))
				yield return c;
		}

		// Stubs, filled by C3-C6 (CONSOLIDATE_01_DESIGN.md section 4). Each yields what the snapshot's StageSource offers for it (nothing in c2).
		static IEnumerable<BaseBuildCandidate> ExpansionRefineryCandidates(BaseBuildSnapshot s) => SourceCandidates(s, BaseBuildStage.S2ExpansionRefinery); // S2 + S2b planner wants (C4)
		static IEnumerable<BaseBuildCandidate> AntiRushCandidates(BaseBuildSnapshot s) => SourceCandidates(s, BaseBuildStage.S4AntiRush); // S4 (C5)
		static IEnumerable<BaseBuildCandidate> PassiveIncomeCandidates(BaseBuildSnapshot s) => SourceCandidates(s, BaseBuildStage.S6PassiveIncome); // S6 (C4)
		static IEnumerable<BaseBuildCandidate> RefineryPerFieldCandidates(BaseBuildSnapshot s) => SourceCandidates(s, BaseBuildStage.S7RefineryPerField); // S7 (C4)
		static IEnumerable<BaseBuildCandidate> ProductionCycleCandidates(BaseBuildSnapshot s) => SourceCandidates(s, BaseBuildStage.S8ProductionCycle); // S8 (C6)
		static IEnumerable<BaseBuildCandidate> ExtraDefenceCandidates(BaseBuildSnapshot s) => SourceCandidates(s, BaseBuildStage.S9ExtraDefence); // S9 (C5)

		// The StageSource is invoked only when the planner reaches the stage (lazy), so an earlier admission never runs a later stage's helper.
		static IEnumerable<BaseBuildCandidate> SourceCandidates(BaseBuildSnapshot s, BaseBuildStage stage)
		{
			var names = s.StageSource?.Invoke(stage);
			if (names == null)
				yield break;

			foreach (var name in names)
				yield return new BaseBuildCandidate(name, stage);
		}
	}
}
