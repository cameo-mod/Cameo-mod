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
				upgradeGateReserve = RefineryLearn.Resolve(upgradeGateKnobs, "ub.upg_cash_reserve", Info.UpgradeGateCashReserve, 0, UpgradeGateReserveMax);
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

			// PROD-FIX-02 D (row upg_army_floor_exit_01): the hold timer and the learned limit (UnitBuilderBotModuleCA.UpgradeArmyFloorExit.cs).
			UpgradeArmyFloorExitBegin(upgradeGateKnobsTick == now);
		}

		/// <summary>True when the item may be offered to the chooser. A held paid item is remembered (first one per visit) for the decision log.</summary>
		bool UpgradeGateAdmits(string name, int cost)
		{
			var verdict = UpgradeGateCA.Verdict(cost, upgradeGatePaidInFlight, upgradeGateArmyApplies, upgradeGateArmyMeasured, upgradeGateArmyValue,
				upgradeGateArmyFloor, upgradeGateAffordable);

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
		}
	}
}
