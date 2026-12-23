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
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string HitAndRun02 = "hit_and_run_02";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Use the shared disengage, wait and return decision for fast raid squads.")]
		public readonly bool HitAndRun02 = false;
	}

	public partial class SquadManagerBotModuleCA
	{
		const int HitAndRun02SampleTicks = 25;
		AblationLatch ablateHitAndRun02;
		readonly List<Actor> hitAndRun02Members = new();
		int hitGrowthTick = -1;
		long hitGrowthCap;
		long hitGrowthRaiding;

		internal bool HitAndRun02On => Info.HitAndRun02 && !ablateHitAndRun02.Off(Player, AblationIds.HitAndRun02);

		internal bool HitAndRun02Squad(SquadCA squad)
		{
			if (!HitAndRun02On || IsInfantryRushSquad(squad))
				return false;

			if (squad.Type == SquadCAType.Harass)
				return true;

			if (squad.Type != SquadCAType.Guerrilla)
				return false;

			foreach (var member in squad.Units)
				if (member.Actor is { IsInWorld: true, IsDead: false } actor
					&& (!actor.Info.HasTraitInfo<MobileInfo>() || IsRushInfantryInfo(actor.Info)))
					return false;

			return true;
		}

		long HitRaidCap(out long raiding)
		{
			var army = WholeRaidArmy(null, out raiding);
			var cheapest = PickRaiderUnit()?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			return Math.Max(ArmyPlanCA.HarassCap(army, Math.Clamp(Info.HarassCapPercent, 1, 25)), RaidCapFloorValue(cheapest));
		}

		// Prefer a squad still below the wanted value. Keep the original eligible squad when no such squad is available.
		SquadCA HitRaidFill(IEnumerable<SquadCA> eligible, SquadCA original)
		{
			if (!HitAndRun02On || original == null)
				return original;

			var tick = World.WorldTick;
			foreach (var squad in eligible.OrderByDescending(SquadValueOf))
			{
				if (!HitAndRun02Squad(squad))
					continue;

				// This sample changes only fill preference. The existing per-candidate admission checks the actual cap.
				if (hitGrowthTick != tick)
				{
					hitGrowthTick = tick;
					hitGrowthCap = HitRaidCap(out hitGrowthRaiding);
				}

				var value = SquadValueOf(squad);
				var wanted = RaidSizeAt(tick, Info.TankSneakBudget, Info.HarassMinUnits, hitGrowthCap - hitGrowthRaiding + value).Capped;
				if (value < wanted)
					return squad;
			}

			return original;
		}

		void HitRaidGrowPackage(List<(SquadCA Squad, RaidRoutePlan Plan, int Value)> plans,
			List<(SquadCA Squad, RaidRoutePlan Plan, int Value)> selected, long required, int now)
		{
			var cap = HitRaidCap(out var raiding);
			long available = cap - raiding;
			// Route-ready squads are already counted in the seat's raid value.
			foreach (var plan in plans)
				available += plan.Value;

			var value = selected.Sum(member => (long)member.Value);
			var wanted = RaidSizeAt(now, (int)Math.Min(int.MaxValue, required), Info.HarassMinUnits, available).Capped;
			if (value >= wanted)
				return;

			// Keep the legacy minimum intact. Append only after each extra squad passes the larger package's route gate.
			foreach (var plan in plans.OrderBy(p => p.Plan.EtaTicks))
			{
				if (selected.Contains(plan) || !HitAndRun02Squad(plan.Squad) || value + plan.Value > available || plan.Value <= 0)
					continue;

				var next = (int)Math.Min(int.MaxValue, value + plan.Value);
				if (RaidRoute.FirstFailing(plan.Plan.GateCells, c => PassesRiskGate(c, next)) >= 0
					|| selected.Any(member => RaidRoute.FirstFailing(member.Plan.GateCells, c => PassesRiskGate(c, next)) >= 0))
					continue;

				selected.Add(plan);
				value += plan.Value;
				if (value >= wanted)
					break;
			}
		}

		// The loss baseline excludes living units handed over to repair or another owner of their orders.
		int HitForgetHandedOver(SquadCA squad)
		{
			var memory = squad.HitAndRun02Memory ??= new HitRaidMemory02();
			var handedOver = 0;
			foreach (var member in memory.Members)
				if (member.Key is { IsDead: false, IsInWorld: true } actor && actor.Owner == Player
					&& !squad.Units.Any(u => u.Actor == actor))
					handedOver += member.Value;

			memory.Members.Clear();
			foreach (var member in squad.Units)
				if (member.Actor is { IsDead: false, IsInWorld: true } actor && actor.Owner == Player)
					memory.Members.TryAdd(actor, UnitValue(actor));

			return handedOver;
		}

		internal HitAndRun.Action HitAndRun02Observe(SquadCA squad, bool loss, bool waiting, CPos? fixedObjective = null,
			IReadOnlyList<Actor> members = null, Actor visibleTarget = null, bool force = false)
		{
			var memory = squad.HitAndRun02Memory ??= new HitRaidMemory02();
			var now = World.WorldTick;
			if (!loss && !force && now < memory.NextSample)
				return HitAndRun.Action.Stay;

			if (members == null)
			{
				hitAndRun02Members.Clear();
				foreach (var unit in squad.Units)
					if (unit.Actor is { IsInWorld: true, IsDead: false } actor && actor.Owner == Player)
						hitAndRun02Members.Add(actor);

				members = hitAndRun02Members;
			}

			if (members.Count == 0)
				return HitAndRun.Action.Home;

			var leader = members[0];
			var target = visibleTarget ?? squad.TargetActor;
			if (target == null || !target.IsInWorld || target.IsDead || !target.CanBeViewedByPlayer(Player))
				target = null;

			var objective = target != null ? target.Location : fixedObjective;
			if (!objective.HasValue && squad.Target.Type is TargetType.FrozenActor or TargetType.Terrain)
				objective = World.Map.CellContaining(squad.Target.CenterPosition);
			if (objective.HasValue)
				memory.Objective = objective;

			var rules = HitRules();
			var sample = ObserveHit(members, leader, memory.Objective ?? leader.Location, target, loss, memory.Strikes,
				waiting ? now - memory.WaitSince : -1, memory.VolleyUsed, rules);
			memory.Centre = sample.Centre;
			memory.CanRelease = sample.Here.Age >= 0 && sample.Here.Age <= rules.Age
				&& sample.Here.Value == 0 && sample.Incoming == 0;
			memory.NextSample = now + HitAndRun02SampleTicks;
			if (sample.Answer == HitAndRun.Action.FinishVolley)
			{
				memory.VolleyUsed = true;
				memory.NextSample = now + 1;
			}

#if CAMEO_DEV_LOGGING
			if (!memory.Logged || sample.Answer != memory.Last)
			{
				HitRow("hit_and_run_02/" + squad.Type, sample, memory.Anchor,
					World.Map.Contains(memory.Anchor) ? TankSneakExposure(memory.Anchor) : 0);
				memory.Logged = true;
				memory.Last = sample.Answer;
			}
#endif
			return sample.Answer;
		}

		internal bool HitStartWithdrawal(SquadCA squad, Actor leader, HitRaidMemory02 memory, bool terminal, int now)
		{
			if (memory.Withdrawing && now >= memory.EndAt)
				return false;

			var avoid = memory.Centre ?? memory.Objective;
			if (avoid == leader.Location)
				avoid = null;
			var skip = memory.Withdrawing ? memory.Anchor : leader.Location;
			var bar = RefineryLearn.Resolve(pressureKnobs, "raid.target_threat_bar", 1000, 0, 4000);
			var threat = 0;
			if (!QuietRaidAnchor(leader, avoid, skip, bar, null, ref threat, out var anchor))
				return false;

			if (!memory.Withdrawing)
				memory.EndAt = now + HitRules().Wait + 1500;

			memory.Withdrawing = true;
			memory.Terminal = terminal;
			memory.Anchor = anchor;
			memory.LegUntil = Math.Min(memory.EndAt, now + 900);
			memory.WaitSince = -1;
			memory.VolleyUsed = false;
			RaidIssueMoves(squad, new[] { anchor }, false);
			return true;
		}
	}
}

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	internal sealed class HitRaidMemory02
	{
		internal readonly Dictionary<Actor, int> Members = new();
		internal CPos? Objective;
		internal CPos? Centre;
		internal CPos Anchor;
		internal int Strikes = 1;
		internal int NextSample;
		internal int WaitSince = -1;
		internal int LegUntil;
		internal int EndAt;
		internal bool VolleyUsed;
		internal bool Withdrawing;
		internal bool Terminal;
		internal bool CanRelease;
#if CAMEO_DEV_LOGGING
		internal bool Logged;
		internal HitAndRun.Action Last;
#endif

		internal bool Arrived(CPos cell, int now)
		{
			if ((cell - Anchor).LengthSquared > 9)
				return false;

			if (WaitSince < 0)
			{
				WaitSince = now;
				NextSample = 0;
			}

			return true;
		}

		internal bool Expired(int now) => now >= EndAt || (WaitSince < 0 && now >= LegUntil);

		internal void Returned()
		{
			Strikes++;
			WaitSince = -1;
			VolleyUsed = false;
			Withdrawing = false;
			NextSample = 0;
		}
	}

	internal sealed class HitAndRunWithdrawState02 : GroundStateBaseCA, IState
	{
		internal static bool Handle(SquadCA owner, HitAndRun.Action action)
		{
			if (action is not (HitAndRun.Action.Leave or HitAndRun.Action.Home))
				return false;

			var memory = owner.HitAndRun02Memory;
			if (memory == null || !owner.SquadManager.HitStartWithdrawal(owner, owner.Units[0].Actor, memory,
				action == HitAndRun.Action.Home, owner.World.WorldTick))
			{
				Flee(owner);
				return true;
			}

			owner.FuzzyStateMachine.ChangeState(owner, new HitAndRunWithdrawState02(), false);
			return true;
		}

		// Last resort without a checked anchor: the existing flight (friendly army first, else home), which gives the units back to the pool.
		static void Flee(SquadCA owner)
		{
			owner.HitAndRun02Memory = null;
			owner.FuzzyStateMachine.ChangeState(owner, new GroundUnitsFleeStateCA(), true);
		}

		public void Activate(SquadCA owner) { }

		static void Resume(SquadCA owner, HitRaidMemory02 memory)
		{
			memory.Returned();
			if (memory.Objective is CPos goal && owner.World.Map.Contains(goal))
				owner.Target = Target.FromCell(owner.World, goal);

			// The way back needs a safe lane too. An unsafe one gives the units back to the pool (Guerrilla only, as at the first launch).
			if (owner.SquadManager.RaidLaunchGateHolds(owner, owner.Units[0].Actor))
				return;

			owner.FuzzyStateMachine.ChangeState(owner, new GroundUnitsAttackMoveStateCA(), false);
		}

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			var manager = owner.SquadManager;
			var memory = owner.HitAndRun02Memory;
			var now = owner.World.WorldTick;
			var recall = manager.TeamLeadRaiderRecallOn || manager.TeamLeadAllInOrderOpen || !manager.HitAndRun02On;
			var leader = owner.Units[0].Actor;
			var arrived = memory.Arrived(leader.Location, now);
			var expired = memory.Expired(now);
			if (!arrived && !expired && !recall && owner.Units.Count >= 3)
				return;

			var terminal = expired || recall || owner.Units.Count < 3 || (arrived && (memory.Terminal || !memory.Objective.HasValue));
			var action = manager.HitAndRun02Observe(owner, false, arrived, memory.Objective, force: terminal);
			if (terminal || action == HitAndRun.Action.Home)
			{
				if (recall || (arrived && memory.CanRelease))
					manager.DismissSquad(owner);
				else
					Flee(owner);

				return;
			}

			if (action == HitAndRun.Action.Leave && !manager.HitStartWithdrawal(owner, leader, memory, false, now))
				Flee(owner);
			else if (action == HitAndRun.Action.Return)
				Resume(owner, memory);
		}

		public void Deactivate(SquadCA owner) { }
	}
}
