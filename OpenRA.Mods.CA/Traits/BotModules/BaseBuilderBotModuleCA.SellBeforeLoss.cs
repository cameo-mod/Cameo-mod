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
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string SellBeforeLoss01 = "sell_before_loss_01";
	}

	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateSellBeforeLoss;
		bool SellBeforeLossOn => Info.SellBeforeLoss && switchesActive && !ablateSellBeforeLoss.Off(player, AblationIds.SellBeforeLoss01);
		readonly Dictionary<uint, SellLossWindow> sellLossWindows = new();
		readonly Queue<uint> sellLossWindowOrder = new();
		readonly SellLossBudget sellLossBudget = new();
		IBotLearnedKnobs sellLossKnobs;
		bool sellLossKnobsLooked;
		Actor sellPending;
		int sellLossDecisionTick = -1;
		long sellLossEta;
#if CAMEO_DEV_LOGGING
		readonly Dictionary<uint, string> sellLossReasons = new();
		bool sellLossLogOverflow;
		int sellLossLoggedRows;
#endif

		static int SellLossCost(Actor actor) => actor?.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
		bool SellLossHighValue(Actor actor) => SellLossCost(actor) >= SellLossPolicy.HighValueCost || Info.TechChainTypes.Contains(actor.Info.Name);

		int SellRatio()
		{
			if (!sellLossKnobsLooked)
			{
				sellLossKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				sellLossKnobsLooked = true;
			}

			return RefineryLearn.Resolve(sellLossKnobs, "sell.loss_force_ratio_pct", SellLossPolicy.RatioPrior,
				SellLossPolicy.RatioPrior, SellLossPolicy.RatioMaximum);
		}

		// Damage path only. A capturer or unseen attacker cannot trigger the sale policy.
		bool SellLossPrecheck(Actor building, AttackInfo hit)
		{
			sellLossEta = -1;
			if (building == null || building.Owner != player || player.WinState != WinState.Undefined ||
				building.IsDead || !building.IsInWorld || hit.Damage == null || hit.Damage.Value <= 0 ||
				hit.Attacker == null || !hit.Attacker.CanBeViewedByPlayer(player) || hit.Attacker.Info.HasTraitInfo<CapturesInfo>())
				return SellLossRefuse(building, "no_observed_damage");
			if (!building.Info.HasTraitInfo<SellableInfo>())
				return SellLossRefuse(building, "not_sellable");
			if (SellLossPolicy.DamageProtected(Info.ConstructionYardTypes.Contains(building.Info.Name),
				Info.RefineryTypes.Contains(building.Info.Name) || building.Info.HasTraitInfo<RefineryInfo>(),
				building.Info.HasTraitInfo<ProductionInfo>(), building.Info.HasTraitInfo<LineBuildNodeInfo>(),
				Info.DefenseTypes.Contains(building.Info.Name)))
				return SellLossRefuse(building, "protected");
			var health = building.TraitOrDefault<IHealth>();
			if (health == null || health.HP <= 0 || health.MaxHP <= 0)
				return SellLossRefuse(building, "health_unknown");
			if (!sellLossWindows.TryGetValue(building.ActorID, out var window))
			{
				if (sellLossWindows.Count >= 128)
					sellLossWindows.Remove(sellLossWindowOrder.Dequeue());
				sellLossWindows.Add(building.ActorID, window = new SellLossWindow());
				sellLossWindowOrder.Enqueue(building.ActorID);
			}

			window.Observe(world.WorldTick, health.HP, hit.Damage.Value);
			if (!window.TryEstimate(world.WorldTick, health.HP, out sellLossEta))
				return SellLossRefuse(building, "loss_unknown");
			var price = SellLossCost(building);
			if (price <= 0 || !SellLossPolicy.LossEligible(health.HP, health.MaxHP, sellLossEta, SellLossHighValue(building)))
				return SellLossRefuse(building, "loss_window");
			if (sellLossDecisionTick == world.WorldTick)
				return SellLossRefuse(building, "tick_budget");
			sellLossDecisionTick = world.WorldTick;
			return true;
		}

		// Uses the two circle-query results already gathered by ShouldSell; no second search for this policy.
		bool SellLossForces(Actor building, List<Actor> enemies, List<Actor> allies)
		{
			long enemy = 0, friendly = 0;
			foreach (var a in enemies)
				if (a.CanBeViewedByPlayer(player) && a.Info.HasTraitInfo<AttackBaseInfo>() && !a.Info.HasTraitInfo<CapturesInfo>())
					enemy += Math.Max(0, SellLossCost(a));
			foreach (var a in allies)
			{
				if (!SellLossPolicy.TryFriendlyValue(a.Info.HasTraitInfo<AttackBaseInfo>(), a.Info.HasTraitInfo<CarrierSlaveInfo>(), SellLossCost(a), out var value))
					return SellLossRefuse(building, "friendly_value_unknown");
				friendly += value;
			}

			if (!SellLossPolicy.EnemyDominates(enemy, friendly, SellRatio(), SellLossHighValue(building)))
				return SellLossRefuse(building, "forces");
			return true;
		}

		// Called before the three CA Sell orders only when the feature is on.
		bool SellLossReserve(Actor building, bool refineryCleanup)
		{
			if (refineryCleanup)
				sellLossEta = -1;
			if (building == null || building.Owner != player || player.WinState != WinState.Undefined || building.IsDead || !building.IsInWorld ||
				Info.ConstructionYardTypes.Contains(building.Info.Name) || building.Info.HasTraitInfo<LineBuildNodeInfo>() ||
				building.Info.HasTraitInfo<ProductionInfo>())
				return SellLossRefuse(building, "gate_protected");
			var sellable = building.TraitOrDefault<Sellable>();
			if (sellable == null || sellable.IsTraitDisabled)
				return SellLossRefuse(building, "not_sellable");
			if (refineryCleanup)
			{
				var otherRefinery = RefineryBuildings.Actors.Any(a => a != building && !a.IsDead && a.IsInWorld && !Info.ConstructionYardTypes.Contains(a.Info.Name));
				if (!otherRefinery)
					return SellLossRefuse(building, "last_refinery");
			}

			SellLossPulse(false);
			if (!sellLossBudget.TryReserve(world.WorldTick, SellLossCost(building)))
				return SellLossRefuse(building, "budget");
			sellPending = building;
			return true;
		}

		// The fixed FIFO timeout is checked on bot visits and before new admissions.
		void SellLossPulse(bool activeBotTick)
		{
			if (sellPending == null)
				return;
			if (sellPending.IsDead || !sellPending.IsInWorld || sellPending.Owner != player)
			{
				sellPending = null;
				sellLossBudget.FinishPending();
			}
			else if (activeBotTick && sellLossBudget.AdvancePending())
			{
#if CAMEO_DEV_LOGGING
				SellLossRecord(sellPending, "sale_unresolved", false, true);
#endif
				sellPending = null;
				sellLossBudget.FinishPending();
			}
		}

		void SellLossAfterLoad()
		{
			sellLossWindows.Clear();
			sellLossWindowOrder.Clear();
			sellLossDecisionTick = -1;
			sellPending = null;
#if CAMEO_DEV_LOGGING
			sellLossReasons.Clear();
			sellLossLogOverflow = false;
			sellLossLoggedRows = 0;
#endif
			sellLossBudget.AfterLoad(world.WorldTick);
		}

		bool SellLossRefuse(Actor building, string reason)
		{
#if CAMEO_DEV_LOGGING
			SellLossRecord(building, reason, false);
#endif
			return false;
		}

#if CAMEO_DEV_LOGGING
		void SellLossOrderEmitted(Actor building, bool refineryCleanup) =>
			SellLossRecord(building, refineryCleanup ? "refinery_order" : "damage_order", true);

		void SellLossRecord(Actor building, string reason, bool ordered, bool forceUnknownEta = false)
		{
			if (building == null)
				return;
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;
			var essential = ordered || reason == "sale_unresolved";
			if (!essential && sellLossLoggedRows >= 400)
				return;
			if (!essential && sellLossReasons.TryGetValue(building.ActorID, out var previous) && previous == reason)
				return;
			if (!essential && !sellLossReasons.ContainsKey(building.ActorID) && sellLossReasons.Count >= 128)
			{
				if (!sellLossLogOverflow)
				{
					sellLossLogOverflow = true;
					sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
						.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "sell_before_loss")
						.Str("reason", "log_state_full").Bool("incomplete", true));
					sellLossLoggedRows++;
				}

				return;
			}

			if (sellLossReasons.ContainsKey(building.ActorID) || sellLossReasons.Count < 128)
				sellLossReasons[building.ActorID] = reason;
			var health = building.TraitOrDefault<IHealth>();
			var sellable = building.Info.TraitInfoOrDefault<SellableInfo>();
			var price = Math.Max(0, SellLossCost(building));
			var refund = -1;
			if (health != null && health.MaxHP > 0 && sellable != null)
			{
				var estimate = (decimal)building.GetSellValue() * sellable.RefundPercent * health.HP / (100m * health.MaxHP);
				refund = (int)Math.Clamp(estimate, 0m, int.MaxValue);
			}

			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "sell_before_loss")
				.Str("reason", reason).Bool("order_emitted", ordered).Long("actor", building.ActorID)
				.Int("health", health?.HP ?? -1).Int("max_health", health?.MaxHP ?? -1)
				.Long("loss_ticks_estimate", forceUnknownEta ? -1 : sellLossEta).Int("price", price).Int("refund_estimate", refund));
			if (!essential)
				sellLossLoggedRows++;
		}
#endif
	}
}
