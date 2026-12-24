#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// Merged from OpenRA BuildingRepairBotModule (engine d5d8b2a685) and CA BuildingRepairBotModuleCA
	// (CAmod f31049d2d) under DESIGN §19.3 (one module per decision). AI_MASTER_PLAN RV1.
	//   from CA:     repair on the hit that leaves a building Light or worse (the engine waited for Medium);
	//                a null attacker is ignored instead of crashing.
	//   from OpenRA: the periodic sweep that repairs every damaged building nobody is repairing (it now runs
	//                on the bot tick, so it also reaches buildings that are not under fire, e.g. captured ones).
	//   new:         never a second RepairBuilding for the same building (it is a toggle, see below).
	[TraitLocation(SystemActors.Player)]
	[Desc("The ONE owner of the bot's building-repair decision (DESIGN §19.3): replaces BuildingRepairBotModule +",
		"BuildingRepairBotModuleCA, which classic still runs side by side. RepairBuilding is a TOGGLE, so the module",
		"never orders a building the bot already repairs or has an order in flight for: it reads",
		"RepairableBuilding.Repairers, not RepairActive, which stays false until a queued order resolves and while",
		"the bot cannot pay.")]
	public class BaseRepairBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Repair a building once it is at this damage state or worse.")]
		public readonly DamageState MinimumDamageState = DamageState.Light;

		[Desc("Ticks between sweeps that repair every damaged own building nobody is repairing. -1 disables the sweep.")]
		public readonly int RepairAllInterval = 107;

		[Desc("Ticks a queued repair order counts as in flight. Covers the order latency; after it the order is",
			"assumed dropped (e.g. the repairer limit was full) and the building may be ordered again. Err long:",
			"expiring before the order resolves re-creates the toggle-off this module exists to prevent.")]
		public readonly int PendingOrderTicks = 100;

		[Desc("ARMY-FIRST-02 (USER rule 11-23): building repair is always on unless the bot's cash + resources are below this.",
			"Below it, every repair the bot runs is switched off once (one toggle) and no new repair starts; at or above it the",
			"sweep and the hit trigger resume as usual. A toggle is sent only on a state change, never twice for one building",
			"while an order is in flight. 0 = no floor (the behaviour before). Ablation row af2_repair_cash.")]
		public readonly int RepairMinCash = 0;

		public override object Create(ActorInitializer init) { return new BaseRepairBotModule(init.Self, this); }
	}

	public enum BaseRepairDecision { Ignore, Order, AlreadyRepairing, OrderInFlight, RepairerLimit }

	public class BaseRepairBotModule : ConditionalTrait<BaseRepairBotModuleInfo>, IBotTick, IBotRespondToAttack, IBotDecisionSource
	{
		readonly World world;
		readonly OpenRA.Player player;
		readonly Dictionary<Actor, int> pendingSince = [];
		readonly CameoLogHub decisionHub; // BOT-DECISION-LOG-01: observation only; null sink in release.
		PlayerResources resources;
		AblationLatch ablateRepairCash; // ARMY-FIRST-02 row af2_repair_cash (DEV provider only; release = on)
		BotPeriod sweep; // STAGGER-06 TIMER A: E019 F1 K=RepairAllInterval x0=K

		// Telemetry (situation log `own.repair_*`, cumulative). TogglesAvoided counts the hits where master's
		// CA module (damage state rose, `!RepairActive`) would have sent a second order and switched the repair OFF.
		public int RepairOrders { get; private set; }
		public int SweepOrders { get; private set; }
		public int TogglesAvoided { get; private set; }

		// ARMY-FIRST-02: repairs switched off below the cash floor, and new repairs not started because of it.
		public int CashSuspends { get; private set; }
		public int CashHolds { get; private set; }
		bool cashHoldLogged; // BOT-DECISION-LOG-01: the cash hold is logged once per episode, not on every hit.

		public BaseRepairBotModule(Actor self, BaseRepairBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			decisionHub?.RegisterDecisionSource(this, player);
		}

		protected override void TraitEnabled(Actor self)
		{
			resources ??= player.PlayerActor.TraitOrDefault<PlayerResources>();
			sweep = BotPeriod.F1(world.WorldTick, Info.RepairAllInterval, Info.RepairAllInterval);
		}

		/// <summary>ARMY-FIRST-02 cash floor: below the floor (floor &gt; 0) repair is off. Pure, for the tests.</summary>
		public static bool BelowRepairFloor(int floor, int cashAndResources) => floor > 0 && cashAndResources < floor;

		/// <summary>
		/// ARMY-FIRST-02: below the floor a running repair (the bot is a repairer) with no order in flight gets exactly one
		/// switch-off toggle; anything else sends nothing.
		/// </summary>
		public static bool SuspendRepair(bool belowFloor, bool alreadyRepairer, bool orderInFlight) =>
			belowFloor && alreadyRepairer && !orderInFlight;

		/// <summary>The whole policy, free of world state so it can be tested.</summary>
		public static BaseRepairDecision Decide(DamageState state, DamageState minimum, bool isHeal,
			bool alreadyRepairer, bool orderInFlight, int repairers, int maxRepairers)
		{
			if (isHeal || state < minimum || state == DamageState.Dead)
				return BaseRepairDecision.Ignore;

			// A second order would REMOVE the bot from Repairers.
			if (alreadyRepairer)
				return BaseRepairDecision.AlreadyRepairing;

			if (orderInFlight)
				return BaseRepairDecision.OrderInFlight;

			// RepairableBuilding drops the order silently when allies already fill every slot.
			if (repairers >= maxRepairers)
				return BaseRepairDecision.RepairerLimit;

			return BaseRepairDecision.Order;
		}

		public string ModuleId => "base_repair";

		// Every record carries the seat: the player's index in world.Players, the index the header seat record writes.
		int Seat => System.Array.IndexOf(world.Players, player);

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			WriteSwitch(sink, tick, "MinimumDamageState", Info.MinimumDamageState.ToString());
			WriteSwitch(sink, tick, "RepairAllInterval", Info.RepairAllInterval.ToString(CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "PendingOrderTicks", Info.PendingOrderTicks.ToString(CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "RepairMinCash", Info.RepairMinCash.ToString(CultureInfo.InvariantCulture));
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", Seat)
				.Int("pending_orders", pendingSince.Count)
				.Int("repair_orders", RepairOrders)
				.Int("sweep_orders", SweepOrders)
				.Int("toggles_avoided", TogglesAvoided)
				.Int("cash_suspends", CashSuspends)
				.Int("cash_holds", CashHolds));
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (Info.RepairAllInterval < 0 || !sweep.TryFire(BotVisitClock.Of(bot)))
				return;

			var tick = world.WorldTick;
			var belowFloor = BelowFloor();
			if (!belowFloor)
				cashHoldLogged = false;

			// Own buildings only: the bot's knowledge of its own base, no fog involved.
			foreach (var tp in world.ActorsWithTrait<RepairableBuilding>())
			{
				var a = tp.Actor;
				if (a.Owner != player || a.IsDead || !a.IsInWorld || tp.Trait.IsTraitDisabled)
					continue;

				var health = a.TraitOrDefault<IHealth>();
				if (health == null)
					continue;

				if (belowFloor)
				{
					Suspend(bot, a, tp.Trait, tick);
					continue;
				}

				if (Consider(bot, a, tp.Trait, health.DamageState, false, tick, "sweep") == BaseRepairDecision.Order)
					SweepOrders++;
			}
		}

		void IBotRespondToAttack.RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			if (self.IsDead || self.Owner != player)
				return;

			// D2k: buildings placed off concrete take neutral terrain damage; repairing it is waste
			// (the hack both parents carry). No attacker: nothing to attribute, as in Cameo's CA copy.
			if (e.Attacker == null || player.RelationshipWith(e.Attacker.Owner) == PlayerRelationship.Neutral)
				return;

			var rb = self.TraitOrDefault<RepairableBuilding>();
			if (rb == null || rb.IsTraitDisabled)
				return;

			// ARMY-FIRST-02: below the cash floor no repair starts on a hit (the sweep switches running ones off).
			if (BelowFloor())
			{
				if (!rb.Repairers.Contains(player) && e.Damage.Value > 0)
				{
					CashHolds++;
					RecordCashHold(self, e.DamageState, world.WorldTick);
				}

				return;
			}

			cashHoldLogged = false;
			var decision = Consider(bot, self, rb, e.DamageState, e.Damage.Value <= 0, world.WorldTick, "hit");
			if (decision == BaseRepairDecision.Order)
			{
				RepairOrders++;
				OpenRA.Mods.CA.AIUtils.BotDebug($"{player} noticed damage {self} {e.PreviousDamageState}->{e.DamageState}, repairing.");
			}
			else if ((decision == BaseRepairDecision.AlreadyRepairing || decision == BaseRepairDecision.OrderInFlight)
				&& !rb.RepairActive && e.PreviousDamageState < e.DamageState)
				TogglesAvoided++;
		}

		BaseRepairDecision Consider(IBot bot, Actor building, RepairableBuilding rb, DamageState state, bool isHeal, int tick, string source)
		{
			var inFlight = pendingSince.TryGetValue(building, out var since) && tick - since < Info.PendingOrderTicks;
			var decision = Decide(state, Info.MinimumDamageState, isHeal, rb.Repairers.Contains(player), inFlight,
				rb.Repairers.Count, rb.Info.RepairBonuses.Length - 1);

			if (decision == BaseRepairDecision.Order)
			{
				PruneExpired(tick);
				pendingSince[building] = tick;
				bot.QueueOrder(new Order("RepairBuilding", player.PlayerActor, Target.FromActor(building), false));
				RecordDecision("repair_order", "policy_order", building, state, tick, source);

				// Plan step 4 telemetry: a batch shows every repair decision (BotDebug alone only reaches chat).
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): RV1 repair {building.Info.Name} {building.ActorID} at {state} ({source}) tick {tick}");
#endif
			}

			return decision;
		}

		bool BelowFloor() => Info.RepairMinCash > 0 && resources != null
			&& !ablateRepairCash.Off(player, AblationIds.Af2RepairCash)
			&& BelowRepairFloor(Info.RepairMinCash, CashLedger.Bank(resources));

		// One switch-off toggle for a repair the bot runs, recorded in flight like an order, so the next sweep cannot send a
		// second toggle (which would switch it back on) before the first one resolved.
		void Suspend(IBot bot, Actor building, RepairableBuilding rb, int tick)
		{
			var inFlight = pendingSince.TryGetValue(building, out var since) && tick - since < Info.PendingOrderTicks;
			if (!SuspendRepair(true, rb.Repairers.Contains(player), inFlight))
				return;

			PruneExpired(tick);
			pendingSince[building] = tick;
			bot.QueueOrder(new Order("RepairBuilding", player.PlayerActor, Target.FromActor(building), false));
			CashSuspends++;
			RecordDecision("repair_suspend", "below_cash_floor", building, null, tick, "sweep");
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): AF2 repair_off {building.Info.Name} {building.ActorID} cash={CashLedger.Bank(resources)} floor={Info.RepairMinCash} tick {tick}");
#endif
		}

		void PruneExpired(int tick)
		{
			if (pendingSince.Count == 0)
				return;

			foreach (var a in pendingSince.Where(kv => kv.Key.IsDead || tick - kv.Value >= Info.PendingOrderTicks)
				.Select(kv => kv.Key).ToList())
				pendingSince.Remove(a);
		}

		// BOT-DECISION-LOG-01: the cash hold is logged once when it starts, not on every hit that meets it.
		void RecordCashHold(Actor self, DamageState state, int tick)
		{
			if (cashHoldLogged)
				return;

			cashHoldLogged = true;
			RecordDecision("repair_hold", "below_cash_floor", self, state, tick, "hit");
		}

		// BOT-DECISION-LOG-01: one decision record per repair order, suspend or hold. Observation only; no-op when the sink is off.
		void RecordDecision(string decision, string reason, Actor building, DamageState? state, int tick, string source)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", decision)
				.Str("reason", reason)
				.Str("source", source)
				.Long("building_id", building.ActorID)
				.Str("building", building.Info.Name)
				.Str("damage_state", state?.ToString()));
		}

		void WriteSwitch(IBotDecisionSink sink, int tick, string name, string value)
		{
			sink.Commit(BotDecisionLine.Begin("switch", tick, "base_repair")
				.Int("seat", Seat)
				.Str("name", name)
				.Str("value", value));
		}
	}
}
