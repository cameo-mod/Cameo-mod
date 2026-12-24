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
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Keep a ground squad on its march corridor instead of pursuing fleeing bait.")]
		public readonly bool NoBaitChase = false;
	}

	public partial class SquadManagerBotModuleCA
	{
		const string NoBaitChaseRow = "no_bait_chase_01";
		AblationLatch ablateNoBaitChase;

		bool BaitApplies(SquadCA squad) => Info.NoBaitChase && squad.Type is not (SquadCAType.Protection or SquadCAType.Guerrilla)
			&& !ablateNoBaitChase.Off(Player, NoBaitChaseRow);

		int BaitLeash() => RefineryLearn.Resolve(pressureKnobs, "bait.leash_cells", 15, 6, 40);

		void BindBaitKnobs()
		{
			if (pressureKnobsSearched)
				return;

			pressureKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			pressureKnobsSearched = true;
		}

		static int BaitSpeed(Actor actor) => actor.Info.TraitInfoOrDefault<MobileInfo>()?.Speed ?? 0;

		static int BaitSlowest(SquadCA squad)
		{
			var slowest = int.MaxValue;
			foreach (var unit in squad.Units)
				if (unit.Actor is { IsInWorld: true, IsDead: false } actor)
					slowest = Math.Min(slowest, BaitSpeed(actor));

			return slowest;
		}

		// Alive and on the map. A destroyed actor has no traits left to read (TraitDictionary throws).
		internal static bool BaitContactAlive(Actor actor) => actor is { IsInWorld: true, IsDead: false };

		internal static bool BaitForgetGoneContact(BaitChase02 chase)
		{
			if (chase.Rejected == null || BaitContactAlive(chase.Rejected))
				return false;

			chase.Rejected = null;
			return true;
		}

		internal Actor BaitRejectedContact(SquadCA squad)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("bait_reject");
#endif
			if (!BaitApplies(squad) || squad.BaitChase is not { Rejected: { } rejected } chase
				|| !chase.Objective.Equals(squad.Target))
				return null;

			// The stored contact can die or leave the world after it was rejected; the view test does not prove it is alive.
			if (BaitForgetGoneContact(chase) || !rejected.CanBeViewedByPlayer(Player))
				return null;

			// A target in firing range must stay available, even if it is the rejected contact.
			if (BaitInRange(rejected, squad))
				return null;

			BindBaitKnobs();
			if (BaitSpeed(rejected) <= BaitSlowest(squad) && !chase.OutsideLeash(rejected.Location, BaitLeash()))
			{
				chase.Rejected = null;
				return null;
			}

			return rejected;
		}

		// Record the actual target before the encounter replaces it. The first corridor origin persists for this objective.
		internal void BaitBeginContact(SquadCA squad, Actor leader, Actor contact)
		{
			if (!BaitApplies(squad) || !squad.IsTargetValid || !contact.CanBeViewedByPlayer(Player))
				return;

			var target = squad.Target;
			if (target.Type == TargetType.Actor && (target.Actor == null || target.Actor == contact
				|| (!target.Actor.CanBeViewedByPlayer(Player) && (target.Actor.Info.HasTraitInfo<MobileInfo>()
					|| target.Actor.Info.HasTraitInfo<AircraftInfo>()))))
			{
				squad.BaitChase = null;
				return;
			}

			if (squad.BaitChase is { } recorded && recorded.Objective.Equals(target))
			{
				recorded.SetContact(contact.ActorID);
				recorded.Armed = true;
				return;
			}

			var goal = World.Map.CellContaining(target.CenterPosition);
			if (World.Map.Contains(goal))
				squad.BaitChase = new BaitChase02(leader.Location, goal, target, contact.ActorID) { Armed = true };
		}

		// Conservatively protect every visible enemy capable of firing from its present range.
		// No use of the enemy's private activity or attack target is required.
		internal static bool BaitInRange(Actor enemy, SquadCA squad)
		{
			if (!BaitContactAlive(enemy))
				return false;

			foreach (var arm in enemy.TraitsImplementing<AttackBase>())
			{
				if (arm.IsTraitDisabled || arm.IsTraitPaused)
					continue;

				foreach (var unit in squad.Units)
				{
					var actor = unit.Actor;
					if (actor == null || !actor.IsInWorld || actor.IsDead)
						continue;

					var victim = Target.FromActor(actor);
					var range = arm.GetMaximumRangeVersusTarget(victim);
					if (range > WDist.Zero && victim.IsInRange(enemy.CenterPosition, range))
						return true;
				}
			}

			return false;
		}

		internal bool BaitReturnIfNeeded(SquadCA squad, Actor leader)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("bait_check");
#endif
			var chase = squad.BaitChase;
			if (!BaitApplies(squad) || chase?.Armed != true)
				return false;

			var target = squad.TargetActor;
			if (!BaitContactAlive(target) || !target.CanBeViewedByPlayer(Player))
			{
				chase.ResetGap();
				return false;
			}

			chase.SetContact(target.ActorID);

			if (BaitInRange(target, squad))
			{
				chase.ResetGap();
				return false;
			}

			BindBaitKnobs();
			var slowest = BaitSlowest(squad);
			var targetSpeed = BaitSpeed(target);
			var gap = (target.CenterPosition - leader.CenterPosition).HorizontalLength;
			var checks = RefineryLearn.Resolve(pressureKnobs, "bait.gap_checks", 3, 2, 8);
			var leash = BaitLeash();
			var widening = chase.Widening(gap, targetSpeed, slowest, checks);
			if (!widening && !chase.OutsideLeash(leader.Location, leash))
				return false;

#if CAMEO_DEV_LOGGING
			if (DecisionLogOn)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
					.Str("topic", "chase_stop").Int("seat", DecisionSeat).Str("squad", squad.Type.ToString())
					.Str("reason", widening ? "widening_gap" : "leash").Str("seen_danger", "unknown")
					.Int("distance", gap).Int("target_speed", targetSpeed).Int("own_speed", slowest));
#endif
			squad.OrderMemory.Clear();
			if (chase.Objective.IsValidFor(leader))
			{
				chase.Rejected = target;
				chase.ResetGap();
				squad.Target = chase.Objective;
				var members = squad.Units.Where(u => u.Actor is { IsInWorld: true, IsDead: false }).Select(u => u.Actor).ToArray();
				var goal = Target.FromCell(World, chase.Goal);
				SquadOrderDoor.Issue(squad.Bot, new Order("AttackMove", null, goal, false, groupedActors: members));
			}
			else
			{
				squad.BaitChase = null;
				squad.Target = Target.Invalid;
			}

			squad.FuzzyStateMachine.ChangeState(squad, new GroundUnitsAttackMoveStateCA(), false);
			return true;
		}
	}
}

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	internal sealed class BaitChase02
	{
		internal readonly CPos Origin;
		internal readonly CPos Goal;
		internal readonly Target Objective;
		internal Actor Rejected;
		internal bool Armed;
		uint actorId;
		int lastGap = -1;
		int growth;

		internal BaitChase02(CPos origin, CPos goal, Target objective, uint actorId)
		{
			Origin = origin;
			Goal = goal;
			Objective = objective;
			this.actorId = actorId;
		}

		internal void SetContact(uint id)
		{
			if (id == actorId)
				return;

			actorId = id;
			ResetGap();
		}

		internal void ResetGap()
		{
			lastGap = -1;
			growth = 0;
		}

		internal bool Widening(int gap, int targetSpeed, int slowest, int requiredChecks)
		{
			growth = lastGap >= 0 && gap > lastGap && targetSpeed > slowest ? growth + 1 : 0;
			lastGap = gap;
			return growth >= requiredChecks;
		}

		internal bool OutsideLeash(CPos current, int leash)
		{
			long x = Goal.X - Origin.X, y = Goal.Y - Origin.Y;
			long px = current.X - Origin.X, py = current.Y - Origin.Y;
			var segment = x * x + y * y;
			var projection = px * x + py * y;
			var radius = (long)leash * leash;
			if (projection <= 0)
				return px * px + py * py > radius;

			if (projection >= segment)
			{
				px -= x;
				py -= y;
				return px * px + py * py > radius;
			}

			var cross = px * y - py * x;
			return cross * cross > radius * segment;
		}
	}
}
