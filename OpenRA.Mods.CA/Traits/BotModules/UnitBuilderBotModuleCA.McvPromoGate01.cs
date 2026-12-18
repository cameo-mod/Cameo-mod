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

using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// MCV-PROMO-GATE-01 (row mcv_promo_gate_01): the glue of McvPromoGateCA. The MCV half sits in the one MCV admission (McvPaygoAdmitsNow), which both
	// the paygo request step and BuildUnit's MCV deferral read, so every expansion-MCV start path obeys it. The no-yard rebuild is never held (USER rule).
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateMcvPromoGate;
		bool McvPromoGateOn => switchesActive && Info.McvPromoGate && !ablateMcvPromoGate.Off(player, AblationIds.McvPromoGate01);

		IBotLearnedKnobs mcvGateKnobs;
		IBotMobileStaticValues mcvGateArmy;
		bool mcvGateResolved;
		int mcvGateHeldSince = -1;
#if CAMEO_DEV_LOGGING
		(McvPromoGateCA.Verdict Verdict, bool Army, bool Surplus, int Producers) mcvGateLast = (McvPromoGateCA.Verdict.Open, true, true, -1);
#endif

		/// <summary>
		/// The expansion-MCV leg of the admission (row on, a construction yard stands): the army is at the learned floor and a factory is spare, or the hold has
		/// lasted the learned max hold (one MCV may start). True = admitted.
		/// </summary>
		bool McvGateAdmits(string name)
		{
			if (!mcvGateResolved)
			{
				mcvGateResolved = true;
				mcvGateKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				mcvGateArmy = player.PlayerActor.TraitsImplementing<IBotMobileStaticValues>().FirstOrDefault();
			}

			var now = world.WorldTick;

			// The army leg: the mobile army value against the upgrade gate's learned floor (Orchestrator Q2: the same knob, no new one).
			var applies = mcvGateArmy != null && mcvGateArmy.IsTraitEnabled();
			var measured = applies && MobileStaticRatioCA.MeasureUsable(mcvGateArmy.HasSnapshot, mcvGateArmy.SnapshotTick, now);
			var floor = RefineryLearn.Resolve(mcvGateKnobs, "ub.upg_army_floor", Info.UpgradeGateArmyFloor, 0, UpgradeGateArmyFloorMax);
			var army = McvPromoGateCA.ArmyAtFloor(applies, measured, measured ? mcvGateArmy.MobileValue : 0, floor);

			// The factory leg: the own enabled queues that can build this MCV now; one producer counts as spare only with nothing queued.
			var producers = 0;
			var onlyIdle = false;
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				var queue = pair.Trait;
				if (pair.Actor.Owner != player || !queue.Enabled || !queue.BuildableItems().Any(b => b.Name == name))
					continue;

				producers++;
				onlyIdle = !queue.AllQueued().Any();
			}

			var surplus = McvPromoGateCA.SurplusFactory(producers, onlyIdle);
			var maxHold = RefineryLearn.Resolve(mcvGateKnobs, McvPromoGateCA.MaxHoldKnob, Info.McvGateMaxHoldTicks, McvPromoGateCA.MinMaxHold, McvPromoGateCA.MaxMaxHold);

			// The hold clock ends once an MCV started after it began; it counts only held time.
			mcvGateHeldSince = McvPromoGateCA.HeldSince(mcvGateHeldSince, mcvStartTick, now, false);
			var verdict = McvPromoGateCA.Admit(army, surplus, mcvGateHeldSince, now, maxHold);
			if (verdict == McvPromoGateCA.Verdict.Open)
				mcvGateHeldSince = -1;
			else if (verdict == McvPromoGateCA.Verdict.Held && mcvGateHeldSince < 0)
				mcvGateHeldSince = now;

			McvGateRow(verdict, army, surplus, producers, floor, measured ? mcvGateArmy.MobileValue : -1, maxHold);
			return verdict != McvPromoGateCA.Verdict.Held;
		}

		// DEV only: one decision line per change of the verdict or its legs.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void McvGateRow(McvPromoGateCA.Verdict verdict, bool army, bool surplus, int producers, int floor, long armyValue, int maxHold)
		{
#if CAMEO_DEV_LOGGING
			var now = (verdict, army, surplus, producers);
			if (now == mcvGateLast || decisionHub?.Decisions.Enabled != true)
				return;

			mcvGateLast = now;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", System.Array.IndexOf(world.Players, player))
				.Str("decision", "mcv_gate")
				.Str("verdict", verdict == McvPromoGateCA.Verdict.Open ? "open" : verdict == McvPromoGateCA.Verdict.Exit ? "exit" : "held")
				.Bool("army_at_floor", army)
				.Long("army_value", armyValue)
				.Int("army_floor", floor)
				.Bool("surplus_factory", surplus)
				.Int("producers", producers)
				.Int("held_since", mcvGateHeldSince)
				.Int("max_hold", maxHold));
#endif
		}
	}
}
