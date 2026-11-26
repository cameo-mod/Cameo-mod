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

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// RM-06 PowerShed (Opus, user rule, 11-26). Row power_shed (AblationIds.PowerShed), code default off, @generic sets it on.
	// Sheds the minimum set of toggleable buildings while the player's power is negative, class by class in ClassOrder
	// (data in YAML), highest drain first inside a class. Restores in reverse as soon as there is surplus.
	// Never sheds power plants (gain <= 0), yards, refineries or silos: those are not in any class list.
	[TraitLocation(SystemActors.Player)]
	[Desc("RM-06 PowerShed: while power is negative, toggles off the minimum set of buildings in ClassOrder order, and re-enables in reverse as soon as there is surplus.",
		"genericbot only. The engine PowerDownBotModule stays for classicbot.")]
	public class PowerShedBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Code default off. @generic sets it on. Off = no shedding (ablation row power_shed).")]
		public readonly bool Enabled = false;

		[Desc("Ticks between evaluations.")]
		public readonly int Interval = 25;

		[Desc("Minimum ticks between two toggles of the same building.")]
		public readonly int ToggleHysteresisTicks = 75;

		[Desc("Maximum toggle orders issued per evaluation.")]
		public readonly int MaxOrdersPerEvaluation = 4;

		[Desc("Class production_busy_lowcash only sheds while cash is below this.")]
		public readonly int BusyProductionCashCeiling = 1000;

		[Desc("Cells beyond weapon range that still count as engaged for a defence (idle test).")]
		public readonly int DefenceRangeMarginCells = 4;

		[Desc("Ticks after the last observed damage during which a defence stays engaged.")]
		public readonly int DefenceDamageWindowTicks = 150;

		[Desc("Radius in cells in which a damaged own unit keeps a repair pad or service depot busy.")]
		public readonly int RepairReachCells = 2;

		[Desc("Cells within which a visible enemy stealth unit keeps a detector or generator busy.")]
		public readonly int StealthWatchCells = 12;

		[Desc("Shed classes, first to last. Keys: support_idle, defence_idle, production_idle, production_busy_lowcash,",
			"superweapon, defence_armed, passive_income, tech_idle, tech_busy. Unknown keys are ignored.")]
		public readonly string[] ClassOrder = [];

		[Desc("Passive income buildings (CashTrickler: derricks, purifiers, sifters and similar) (class passive_income). Shed late: an unpowered derrick pays nothing.")]
		public readonly FrozenSet<string> PassiveTypes = [];

		[Desc("Repair pads and service depots (class support_idle).")]
		public readonly FrozenSet<string> SupportTypes = [];

		[Desc("Shootable defences (classes defence_idle and defence_armed).")]
		public readonly FrozenSet<string> DefenceTypes = [];

		[Desc("Gap, stealth and detector buildings (class defence_idle).")]
		public readonly FrozenSet<string> UtilityTypes = [];

		[Desc("Production buildings with a unit queue (classes production_idle and production_busy_lowcash).")]
		public readonly FrozenSet<string> ProductionTypes = [];

		[Desc("Superweapon and support-power buildings (class superweapon).")]
		public readonly FrozenSet<string> SuperweaponTypes = [];

		[Desc("Buildings with a research, upgrade or add-on queue (classes tech_idle and tech_busy).")]
		public readonly FrozenSet<string> TechTypes = [];

		[Desc("Order used by ToggleConditionOnOrder.")]
		public readonly string PowerDownOrder = "PowerDown";

		public override object Create(ActorInitializer init) { return new PowerShedBotModule(init.Self, this); }
	}

	public class PowerShedBotModule : ConditionalTrait<PowerShedBotModuleInfo>, IBotTick, INotifyActorDisposing
	{
		enum ShedClass { SupportIdle, DefenceIdle, ProductionIdle, ProductionBusyLowCash, Superweapon, DefenceArmed, PassiveIncome, TechIdle, TechBusy }

		readonly World world;
		readonly OpenRA.Player player;
		readonly ActorIndex.OwnerAndNamesAndTrait<ToggleConditionOnOrderInfo> togglable;
		readonly ShedClass[] order;
		AblationLatch ablation;

		// Buildings this module has toggled off, in shed order (restore runs in reverse).
		readonly List<Actor> shed = [];

		// Power freed at shed time. Gain() flips sign once the building is shed (PowerMultiplier enabled), so restore must use this.
		readonly Dictionary<Actor, int> shedGain = [];
		readonly Dictionary<Actor, int> lastToggleTick = [];
		readonly Dictionary<Actor, int> lastHp = [];
		readonly Dictionary<Actor, int> lastDamageTick = [];

		PowerManager playerPower;
		PlayerResources resources;
		int nextEvaluationTick;

		public PowerShedBotModule(Actor self, PowerShedBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;

			var names = info.SupportTypes.Union(info.DefenceTypes).Union(info.UtilityTypes)
				.Union(info.ProductionTypes).Union(info.SuperweaponTypes).Union(info.PassiveTypes)
				.Union(info.TechTypes).ToFrozenSet();
			togglable = new ActorIndex.OwnerAndNamesAndTrait<ToggleConditionOnOrderInfo>(world, names, player);

			order = info.ClassOrder.Select(ParseClass).Where(c => c != null).Select(c => c.Value).ToArray();
		}

		static ShedClass? ParseClass(string key)
		{
			switch (key.Trim())
			{
				case "support_idle": return ShedClass.SupportIdle;
				case "defence_idle": return ShedClass.DefenceIdle;
				case "production_idle": return ShedClass.ProductionIdle;
				case "production_busy_lowcash": return ShedClass.ProductionBusyLowCash;
				case "superweapon": return ShedClass.Superweapon;
				case "defence_armed": return ShedClass.DefenceArmed;
				case "passive_income": return ShedClass.PassiveIncome;
				case "tech_idle": return ShedClass.TechIdle;
				case "tech_busy": return ShedClass.TechBusy;
				default: return null;
			}
		}

		protected override void Created(Actor self)
		{
			playerPower = self.Owner.PlayerActor.TraitOrDefault<PowerManager>();
			resources = self.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (IsTraitDisabled || !Info.Enabled || playerPower == null || order.Length == 0)
				return;

			if (ablation.Off(player, AblationIds.PowerShed))
				return;

			var tick = world.WorldTick;
			if (tick < nextEvaluationTick)
				return;

			nextEvaluationTick = tick + Math.Max(1, Info.Interval);

			shed.RemoveAll(a => !IsValid(a));
			foreach (var dead in shedGain.Keys.Where(a => !IsValid(a)).ToList())
				shedGain.Remove(dead);

			var candidates = togglable.Actors.Where(IsValid).ToList();
			foreach (var a in candidates)
				SampleDamage(a, tick);

			var toggles = new List<Actor>();
			var excess = playerPower.ExcessPower;
			var cash = resources != null ? resources.Cash : 0;

			// 1. Immediate re-enable of shed defences: a visible enemy inside range + margin, or recent damage.
			for (var i = shed.Count - 1; i >= 0; i--)
			{
				var a = shed[i];
				if (!IsDefence(a) || !CanToggle(a, tick))
					continue;

				if (EnemyVisibleWithin(a, RangeOf(a) + WDist.FromCells(Info.DefenceRangeMarginCells)) || RecentlyDamaged(a, tick))
					Restore(a, tick, toggles, ref excess, i);
			}

			// 2. Surplus: re-enable in reverse shed order while the surplus covers the gain.
			for (var i = shed.Count - 1; i >= 0 && excess > 0 && toggles.Count < Info.MaxOrdersPerEvaluation; i--)
			{
				var a = shed[i];
				if (!CanToggle(a, tick))
					continue;

				if (excess >= shedGain.GetValueOrDefault(a))
					Restore(a, tick, toggles, ref excess, i);
			}

			// 3. Deficit: shed the minimum set, class by class, highest drain first inside a class.
			if (excess < 0)
			{
				foreach (var cls in order)
				{
					if (excess >= 0 || toggles.Count >= Info.MaxOrdersPerEvaluation)
						break;

					var batch = candidates
						.Where(a => !shed.Contains(a) && CanToggle(a, tick) && Member(cls, a) && Eligible(cls, a, cash, tick))
						.Select(a => (Actor: a, Gain: Gain(a)))
						.Where(x => x.Gain > 0)
						.OrderByDescending(x => x.Gain)
						.ToList();

					foreach (var x in batch)
					{
						if (excess >= 0 || toggles.Count >= Info.MaxOrdersPerEvaluation)
							break;

						shed.Add(x.Actor);
						shedGain[x.Actor] = x.Gain;
						lastToggleTick[x.Actor] = tick;
						toggles.Add(x.Actor);
						excess += x.Gain;
					}
				}
			}

			if (toggles.Count > 0)
				bot.QueueOrder(new Order(Info.PowerDownOrder, null, false, groupedActors: toggles.ToArray()));
		}

		void Restore(Actor a, int tick, List<Actor> toggles, ref int excess, int index)
		{
			var freed = shedGain.GetValueOrDefault(a);
			shed.RemoveAt(index);
			shedGain.Remove(a);
			lastToggleTick[a] = tick;
			toggles.Add(a);
			excess -= freed;
		}

		bool CanToggle(Actor a, int tick)
		{
			return !lastToggleTick.TryGetValue(a, out var last) || tick - last >= Info.ToggleHysteresisTicks;
		}

		bool IsValid(Actor a)
		{
			return a != null && !a.IsDead && a.IsInWorld && a.Owner == player;
		}

		// Power a toggle-off frees. Positive = consumer; plants and anything with no consumption give 0 or less and are never shed.
		// Same formula as the engine PowerDownBotModule.GetTogglePowerChanging.
		static int Gain(Actor a)
		{
			var power = a.TraitsImplementing<Power>().Where(t => !t.IsTraitDisabled).Sum(t => t.Info.Amount);
			if (power == 0)
				return 0;

			var mul = a.TraitsImplementing<PowerMultiplier>().ToArray();
			var change = power * (mul.Sum(p => p.Info.Modifier) - 100) / 100;
			if (Array.Exists(mul, t => !t.IsTraitDisabled))
				change = -change;

			return change;
		}

		bool IsDefence(Actor a)
		{
			return Info.DefenceTypes.Contains(a.Info.Name) || Info.UtilityTypes.Contains(a.Info.Name);
		}

		bool Member(ShedClass cls, Actor a)
		{
			var name = a.Info.Name;
			switch (cls)
			{
				case ShedClass.SupportIdle: return Info.SupportTypes.Contains(name);
				case ShedClass.DefenceIdle: return Info.DefenceTypes.Contains(name) || Info.UtilityTypes.Contains(name);
				case ShedClass.DefenceArmed: return Info.DefenceTypes.Contains(name);
				case ShedClass.ProductionIdle:
				case ShedClass.ProductionBusyLowCash: return Info.ProductionTypes.Contains(name);
				case ShedClass.Superweapon: return Info.SuperweaponTypes.Contains(name);
				case ShedClass.PassiveIncome: return Info.PassiveTypes.Contains(name);
				case ShedClass.TechIdle:
				case ShedClass.TechBusy: return Info.TechTypes.Contains(name);
				default: return false;
			}
		}

		bool Eligible(ShedClass cls, Actor a, int cash, int tick)
		{
			switch (cls)
			{
				case ShedClass.SupportIdle:
					return !RepairBusy(a);
				case ShedClass.DefenceIdle:
					if (Info.UtilityTypes.Contains(a.Info.Name))
						return !StealthBusy(a);

					return !EnemyVisibleWithin(a, RangeOf(a) + WDist.FromCells(Info.DefenceRangeMarginCells)) && !RecentlyDamaged(a, tick);
				case ShedClass.ProductionIdle:
				case ShedClass.TechIdle:
					return QueueIdle(a);
				case ShedClass.ProductionBusyLowCash:
					return !QueueIdle(a) && cash < Info.BusyProductionCashCeiling;
				case ShedClass.Superweapon:
				case ShedClass.PassiveIncome:
					return true;
				case ShedClass.DefenceArmed:
					return EnemyVisibleWithin(a, RangeOf(a));
				case ShedClass.TechBusy:
					return !QueueIdle(a);
				default:
					return false;
			}
		}

		static bool QueueIdle(Actor a)
		{
			return a.TraitsImplementing<ProductionQueue>().All(q => q.CurrentItem() == null);
		}

		// A pad or depot is busy while an own damaged unit (not a building) is within reach.
		bool RepairBusy(Actor a)
		{
			var reach = WDist.FromCells(Info.RepairReachCells);
			return world.FindActorsInCircle(a.CenterPosition, reach).Any(u =>
				u != a && u.Owner == player && !u.Info.HasTraitInfo<BuildingInfo>() &&
				u.TraitOrDefault<Health>() is { } h && h.HP < h.MaxHP);
		}

		// A detector or generator stays on while a visible enemy stealth unit is within the watch radius.
		bool StealthBusy(Actor a)
		{
			var watch = WDist.FromCells(Info.StealthWatchCells);
			return world.FindActorsInCircle(a.CenterPosition, watch).Any(e =>
				IsEnemy(e) && e.CanBeViewedByPlayer(player) && e.TraitOrDefault<Cloak>() != null);
		}

		bool EnemyVisibleWithin(Actor a, WDist radius)
		{
			return world.FindActorsInCircle(a.CenterPosition, radius).Any(e => IsEnemy(e) && e.CanBeViewedByPlayer(player));
		}

		bool IsEnemy(Actor e)
		{
			return e.Owner != null && e.Owner != player && player.RelationshipWith(e.Owner) == PlayerRelationship.Enemy;
		}

		static WDist RangeOf(Actor a)
		{
			var max = 0;
			foreach (var arm in a.TraitsImplementing<Armament>())
				max = Math.Max(max, arm.MaxRange().Length);

			return new WDist(max);
		}

		// Samples HP; a drop since the last evaluation counts as damage at this tick (sampling granularity = Interval).
		void SampleDamage(Actor a, int tick)
		{
			if (!IsDefence(a))
				return;

			var h = a.TraitOrDefault<Health>();
			if (h == null)
				return;

			if (lastHp.TryGetValue(a, out var prev) && h.HP < prev)
				lastDamageTick[a] = tick;

			lastHp[a] = h.HP;
		}

		bool RecentlyDamaged(Actor a, int tick)
		{
			return lastDamageTick.TryGetValue(a, out var t) && tick - t < Info.DefenceDamageWindowTicks;
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			togglable.Dispose();
		}
	}
}
