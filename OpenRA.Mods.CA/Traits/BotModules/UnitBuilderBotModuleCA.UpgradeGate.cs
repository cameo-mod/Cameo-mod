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

using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// UPGRADE-GATE-01: the glue between the upgrade service (<see cref="ServeUpgradeQueues"/>) and the pure rule <see cref="UpgradeGateCA"/>.
	/// The facts are read once per service visit (<see cref="UpgradeGateBegin"/>); each candidate is then judged on numbers only, and every start of a paid
	/// item updates the facts in place (one more item in flight, its cost no longer affordable), so a visit can never start two paid items.
	/// The two floors are learned knobs (ub.upg_cash_reserve, ub.upg_army_floor) read through IBotLearnedKnobs with the yaml prior as the fallback.
	/// </summary>
	public partial class UnitBuilderBotModuleCA
	{
		const int UpgradeGateReserveMax = 20000;
		const int UpgradeGateArmyFloorMax = 50000;

		// A perf budget, not a behaviour number: the two learned floors are read once per this many ticks (the same cadence as the roll knobs, RollKnobsPeriod).
		const int UpgradeGateKnobsPeriod = 250;
		int upgradeGateKnobsTick = int.MinValue;

		AblationLatch ablateUpgradeGate;
		bool UpgradeGateOn => switchesActive && Info.UpgradeGate && !ablateUpgradeGate.Off(player, AblationIds.UpgradeGate);

		IBotLearnedKnobs upgradeGateKnobs;
		IBotMobileStaticValues upgradeGateArmy;
		bool upgradeGateResolved;

		// Paid starts whose order the queues have not shown yet (name, order tick). Released when seen or after UpgradePendingTimeout.
		readonly List<(string Name, int Tick)> upgradeGateOutstanding = new();

		// The facts of the current visit (valid only between UpgradeGateBegin and the end of ServeUpgradeQueues).
		int upgradeGatePaidInFlight;
		long upgradeGateSpendable;
		long upgradeGateCommitments;
		int upgradeGateReserve;
		bool upgradeGateArmyApplies;
		bool upgradeGateArmyMeasured;
		long upgradeGateArmyValue;
		int upgradeGateArmyFloor;
		long upgradeGateAffordable;

		// The first held paid candidate of the visit (for the decision log), and whether a paid item started in this visit.
		string upgradeGateHeldReason;
		string upgradeGateHeldItem;
		int upgradeGateHeldCost;
		bool upgradeGateBoughtThisVisit;

		// Cumulative cost of every paid upgrade-like item this gate let start (logged next to the current cash, never mixed with it).
		long upgradeGateOrderedTotal;

		/// <summary>Reads the facts of this visit. <paramref name="queuedIn"/> = the items the served queues hold now; <paramref name="paidQueued"/> = how many of them still draw cash.</summary>
		void UpgradeGateBegin(Dictionary<string, string> queuedIn, int paidQueued)
		{
			if (!upgradeGateResolved)
			{
				upgradeGateResolved = true;
				upgradeGateKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				upgradeGateArmy = player.PlayerActor.TraitsImplementing<IBotMobileStaticValues>().FirstOrDefault();
			}

			var now = world.WorldTick;
			for (var i = upgradeGateOutstanding.Count - 1; i >= 0; i--)
			{
				var o = upgradeGateOutstanding[i];
				if (queuedIn.ContainsKey(o.Name) || UpgradeGateCA.OutstandingExpired(o.Tick, now, Info.UpgradePendingTimeout))
					upgradeGateOutstanding.RemoveAt(i);
			}

			upgradeGatePaidInFlight = paidQueued + upgradeGateOutstanding.Count;
			upgradeGateSpendable = CashLedger.Bank(playerResources);
			upgradeGateCommitments = cashBook.Unpaid(CashScope.All);
			// The learned floors are re-read once per UpgradeGateKnobsPeriod ticks; a visit in between keeps the last values (the same numbers while no provider is armed).
			if (upgradeGateKnobsTick == int.MinValue || now - upgradeGateKnobsTick >= UpgradeGateKnobsPeriod)
			{
				upgradeGateKnobsTick = now;
				upgradeGateReserve = CashReserveRemovalOn ? 0 : RefineryLearn.Resolve(upgradeGateKnobs, "ub.upg_cash_reserve", Info.UpgradeGateCashReserve, 0, UpgradeGateReserveMax);
				upgradeGateArmyFloor = RefineryLearn.Resolve(upgradeGateKnobs, "ub.upg_army_floor", Info.UpgradeGateArmyFloor, 0, UpgradeGateArmyFloorMax);
			}

			// A disabled provider counts as no provider (Fable R_UPGRADE_GATE_01 N2): its snapshot never comes, so "unmeasured" would hold every paid item for good.
			upgradeGateArmyApplies = upgradeGateArmy != null && upgradeGateArmy.IsTraitEnabled();
			upgradeGateArmyMeasured = upgradeGateArmyApplies && MobileStaticRatioCA.MeasureUsable(upgradeGateArmy.HasSnapshot, upgradeGateArmy.SnapshotTick, now);
			upgradeGateArmyValue = upgradeGateArmyMeasured ? upgradeGateArmy.MobileValue : -1;

			upgradeGateAffordable = UpgradeGateCA.Affordable(upgradeGateSpendable, upgradeGateCommitments, upgradeGateReserve);
#if CAMEO_DEV_LOGGING
			if (DecisionLogOn)
				serviceCashBeforeBypass = upgradeGateAffordable;
#endif

			// M8-CASHGATE-01 row paygo_upgrade: the cash leg of the verdict always passes (no reserve, no full-cost test).
			if (PaygoUpgradeOn)
				upgradeGateAffordable = long.MaxValue;
#if CAMEO_DEV_LOGGING
			if (DecisionLogOn)
				serviceBypass = upgradeGateAffordable == long.MaxValue && serviceCashBeforeBypass != long.MaxValue;
#endif

			upgradeGateHeldReason = null;
			upgradeGateHeldItem = null;
			upgradeGateHeldCost = 0;
			upgradeGateBoughtThisVisit = false;

			var floorSince = upgradeArmyFloorHeldSince; // UPG-ARMY-BEHIND-01: read before the floor ends its own hold

			// PROD-FIX-02 D (row upg_army_floor_exit_01): the hold timer and the learned limit (UnitBuilderBotModuleCA.UpgradeArmyFloorExit.cs).
			UpgradeArmyFloorExitBegin(upgradeGateKnobsTick == now);
			UpgradeArmyBehindBegin(floorSince);
		}

		/// <summary>True when the item may be offered to the chooser. A held paid item is remembered (first one per visit) for the decision log.</summary>
		bool UpgradeGateAdmits(string name, int cost, bool tierUnlock)
		{
			var verdict = UpgradeGateCA.Verdict(cost, upgradeGatePaidInFlight, upgradeGateArmyApplies, upgradeGateArmyMeasured, upgradeGateArmyValue,
				upgradeGateArmyFloor, CashReserveRemovalOn ? long.MaxValue : upgradeGateAffordable);

			// TECH-UPGRADE-01: the next tech level never waits for the army floor, with the row below on or off (on: that row lifts it and notes the waiver).
			// Only the army floor is skipped: one at a time, the unmeasured army and the cash leg stay.
			if (tierUnlock && verdict == UpgradeGateCA.ArmyFloor && !UpgradeArmyFloorExitOn)
				verdict = UpgradeGateCA.Verdict(cost, upgradeGatePaidInFlight, false, false, 0, 0, CashReserveRemovalOn ? long.MaxValue : upgradeGateAffordable);

			// UPG-ARMY-BEHIND-01: a paid item also waits while the own army is behind the enemy army seen and the bank cannot pay for it on top of the queue.
			verdict = UpgradeArmyBehindHold(verdict, name, cost, tierUnlock);

			// PROD-FIX-02 D: an unlock, or a floor hold older than the learned limit, passes the army floor (row off = the verdict as is).
			verdict = UpgradeArmyFloorExit(verdict, name, cost);
#if CAMEO_DEV_LOGGING
			if (DecisionLogOn)
				serviceVerdict = verdict;
#endif
			if (verdict == UpgradeGateCA.Open)
				return true;

			if (upgradeGateHeldReason == null)
			{
				upgradeGateHeldReason = verdict;
				upgradeGateHeldItem = name;
				upgradeGateHeldCost = cost;
			}

			return false;
		}

		/// <summary>A start went out. A paid one is in flight from now on, and its full cost is no longer affordable in this visit.</summary>
		void UpgradeGateStarted(string name, int cost)
		{
			if (cost <= 0)
				return;

			upgradeGateOutstanding.Add((name, world.WorldTick));
			upgradeGatePaidInFlight++;
			upgradeGateAffordable -= cost;
			upgradeGateOrderedTotal += cost;
			upgradeGateBoughtThisVisit = true;
			upgradeArmyBehindSince = -1;
			NoteUpgradeGate("buy", name, cost);

			// PROD-FIX-02 D: the start restarts the floor hold timer; a start the exit let past the floor is also noted with its reason (waive_<reason>).
			var waiver = UpgradeArmyFloorExitStarted(name);
			if (waiver != null)
				NoteUpgradeGate("waive_", name, cost, waiver);
		}

		/// <summary>End of the visit: a held paid item with no paid start in the same visit is logged as a hold (change-only).</summary>
		void UpgradeGateEnd()
		{
			if (upgradeGateHeldReason != null && !upgradeGateBoughtThisVisit)
				NoteUpgradeGate("hold_", upgradeGateHeldItem, upgradeGateHeldCost, upgradeGateHeldReason);

			TechUpgradePaidSlot();
		}

		// TECH-UPGRADE-01, DEV only: decision rows with topic tech_upgrade, written on change only. Per queue: what was started, or what held it
		// (a tier-unlocking item's refusal before any other). Per seat (queue "paid_slot"): which item holds the one paid start, and for how long the previous one did.
#if CAMEO_DEV_LOGGING
		readonly BotDecisionReasonTracker techUpgradeLog = new("tech_upgrade");
		readonly Dictionary<string, (string Reason, string Item)> techUpgradeRows = new();
		string techPaidQueued, techPaidItem, techHeldReason, techHeldItem;
		bool techHeldTier, techStarted;
		int techPaidSince;

		string TechPaidHolder => techPaidQueued ?? (upgradeGateOutstanding.Count > 0 ? upgradeGateOutstanding[0].Name : null);

		void TechUpgradeRow(string queueKey, string queueType, string reason, string item, string holder)
		{
			var row = (reason, item);
			if (!DecisionLogOn || (techUpgradeRows.TryGetValue(queueKey, out var last) && last == row))
				return;

			techUpgradeRows[queueKey] = row;
			decisionHub.Decisions.Commit(techUpgradeLog.Note(world.WorldTick, ModuleId, DecisionSeat, reason, forceEmit: true)
				.Str("queue", queueType)
				.Str("item", item)
				.Str("holder", holder));
		}
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechUpgradeQueued(string item, int remainingCost)
		{
#if CAMEO_DEV_LOGGING
			if (remainingCost > 0)
				techPaidQueued ??= item;
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechUpgradeQueueBegin()
		{
#if CAMEO_DEV_LOGGING
			techHeldReason = techHeldItem = null;
			techHeldTier = techStarted = false;
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechUpgradeHeld(string reason, string item, bool tierUnlock)
		{
#if CAMEO_DEV_LOGGING
			if (techHeldReason != null && (techHeldTier || !tierUnlock))
				return;

			techHeldReason = reason == UpgradeGateCA.OneAtATime ? "paid_start_in_progress" : reason;
			techHeldItem = item;
			techHeldTier = tierUnlock;
#endif
		}

		// a queue with a bid has its start row from the start, or its hold row from the next visit; only a waiting tier item is written now
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechUpgradeBid()
		{
#if CAMEO_DEV_LOGGING
			techStarted = true;
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechUpgradeStarted(string queueKey, string queueType, string item, bool tierUnlock)
		{
#if CAMEO_DEV_LOGGING
			techStarted = true;
			TechUpgradeRow(queueKey, queueType, tierUnlock ? "tier_unlock" : "ordinary", item, null);
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechUpgradeQueueEnd(string queueKey, string queueType)
		{
#if CAMEO_DEV_LOGGING
			// a tier-unlocking item that waits is written even when the queue started something else
			if (techHeldReason == null || (techStarted && !techHeldTier))
				return;

			TechUpgradeRow(queueKey, queueType, techHeldReason, techHeldItem, techHeldReason == "paid_start_in_progress" ? TechPaidHolder : null);
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TechUpgradePaidSlot()
		{
#if CAMEO_DEV_LOGGING
			var item = TechPaidHolder;
			techPaidQueued = null;
			if (!DecisionLogOn || item == techPaidItem)
				return;

			var reason = item == null ? "paid_start_free" : "paid_start_in_progress";
			decisionHub.Decisions.Commit(techUpgradeLog.Note(world.WorldTick, ModuleId, DecisionSeat, reason, forceEmit: true)
				.Str("queue", "paid_slot")
				.Str("item", item)
				.Str("previous", techPaidItem)
				.Int("previous_ticks", techPaidItem == null ? 0 : world.WorldTick - techPaidSince));
			techPaidItem = item;
			techPaidSince = world.WorldTick;
#endif
		}
	}
}
