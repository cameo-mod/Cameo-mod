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
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("HARV-HIT-FAR-GUARD-01 part B: when an own harvester or refinery is hit by a seen attacker and the pool and quiet squads do not cover the need,",
			"a guard farther away than its scan radius sends the missing part as a detachment. Acts only under the defend arbiter.")]
		public readonly bool FarGuardAnswer = false;

		[Desc("FarGuardAnswer sends a guard unit only when its straight-line travel time to the hit asset is at most this many ticks.")]
		public readonly int FarGuardMaxArrivalTicks = 750;
	}

	public static partial class AblationIds
	{
		public const string FarGuardAnswer01 = "far_guard_answer_01";
	}

	public partial class SquadManagerBotModuleCA
	{
		// The detachment is a Protection squad that runs no squad states and is not "the guard" (GetSquadOfType skips it). It is not saved: after a load it is an ordinary protection squad.
		SquadCA farGuardSquad;
		Actor farGuardAsset;
		Actor farGuardAttacker;
		CPos farGuardCell;
		CPos farGuardOrdered;
		bool farGuardOtherAsset;
		int farGuardContactTick;
		int farGuardDeadline;
		int farGuardNextCheck;
		AblationLatch ablateFarGuardAnswer;
#if CAMEO_DEV_LOGGING
		int farGuardRowTick = -100;
		int farGuardRows;
#endif

		bool FarGuardAnswerOn => Info.FarGuardAnswer && !ablateFarGuardAnswer.Off(Player, AblationIds.FarGuardAnswer01);

		/// <summary>Read the guard's task before this hit can rebind it: a cell or an ally call is free, another standing asset is not.</summary>
		void FarGuardNoteTask(SquadCA guard, Actor victim)
		{
			if (DefendIdleArmyOn)
				IdleGuardSaveTask(guard);

			farGuardOtherAsset = allyDefendOpen == null && allyAssistOpen == null && HasGuardReleaseScope(guard)
				&& releaseScopeVictim is { IsInWorld: true, IsDead: false } && !ReferenceEquals(releaseScopeVictim, victim);

			if (farGuardSquad != null && ReferenceEquals(victim, farGuardAsset))
				farGuardContactTick = World.WorldTick;
		}

		/// <summary>The missing part of an own harvester or refinery answer goes from the far guard, nearest first. <paramref name="before"/> is the guard as it stood before this answer's picks.</summary>
		void FarGuardSend(SquadCA guard, Actor attacker, Actor victim, HashSet<UnitWposWrapper> before, long missing, int fromPool)
		{
			// DEFEND-IDLE-ARMY-01: every own building may call the detachment, under the stricter tests of IdleGuardAnswer01.cs.
			var building = IdleGuardAsset(victim);
			if (before == null || victim == null || victim.IsDead || !victim.IsInWorld || victim.Owner != Player
				|| !(victim.Info.HasTraitInfo<HarvesterInfo>() || victim.Info.HasTraitInfo<RefineryInfo>()) && !building)
				return;

			var radius = (long)WDist.FromCells(Info.ProtectionScanRadius).Length;
			bool Far(Actor a) => (a.CenterPosition - victim.CenterPosition).HorizontalLengthSquared > radius * radius;

			var seen = attacker != null && !attacker.IsDead && attacker.IsInWorld && attacker.CanBeViewedByPlayer(Player);
			var why = FarGuardCA.Blocker(seen, missing, building ? IdleGuardOtherCore(victim) : CoreUnderAttackNow, farGuardSquad != null && farGuardSquad.IsValid, farGuardOtherAsset && !building,
				guard.IsValid && before.Contains(guard.Units[0]) && Far(guard.Units[0].Actor));
			if (why == FarGuardCA.GuardNear && before.Count == 0)
				why = FarGuardCA.NoGuard;

			List<Actor> fought = null;
			if (building && why == null)
			{
				if (World.WorldTick < idleGuardNextLook)
					return;

				idleGuardNextLook = World.WorldTick + IdleGuardLookTicks;
				why = IdleGuardBlocker(guard, victim, out fought);
			}

			if (why != null)
			{
				// A building that is covered is the normal case: no row.
				if (!building || why != FarGuardCA.Covered)
					FarGuardRow(why, victim, missing, fromPool, 0, 0, -1, guard);

				return;
			}

			var types = attacker.GetEnabledTargetTypes();
			var candidates = new List<(UnitWposWrapper Unit, int Ticks)>();
			foreach (var u in guard.Units)
			{
				if (!before.Contains(u) || unitCannotBeOrdered(u.Actor) || !Far(u.Actor)
					|| !u.Actor.TraitsImplementing<Armament>().Any(a => !a.IsTraitDisabled && a.Weapon.IsValidTarget(types)))
					continue;

				var speed = u.Actor.Info.TraitInfoOrDefault<MobileInfo>()?.Speed ?? u.Actor.Info.TraitInfoOrDefault<AircraftInfo>()?.Speed ?? 0;
				var ticks = FarGuardCA.ArrivalTicks((victim.CenterPosition - u.Actor.CenterPosition).HorizontalLength, speed);
				if (ticks <= Info.FarGuardMaxArrivalTicks && (fought == null || !IdleGuardFights(u.Actor, fought)))
					candidates.Add((u, ticks));
			}

			var pick = DefendArbiterCA.PickNearest(candidates.Select((c, i) =>
				new DefendCandidate(i, UnitValue(c.Unit.Actor), (c.Unit.Actor.CenterPosition - victim.CenterPosition).HorizontalLengthSquared)), missing);
			if (pick.Count == 0)
			{
				FarGuardRow(fought != null ? FarGuardCA.NoneFree : FarGuardCA.NoneInTime, victim, missing, fromPool, 0, 0, -1, guard);
				return;
			}

			if (building)
			{
				why = IdleGuardPickBlocker(guard, pick.Select(i => candidates[i].Unit.Actor).ToHashSet(), missing, fought);
				if (why != null)
				{
					FarGuardRow(why, victim, missing, fromPool, 0, 0, -1, guard);
					return;
				}
			}

			// A detachment whose units are all gone may still be named: drop it before the new one.
			FarGuardClear();
			farGuardSquad = RegisterNewSquad(bot, SquadCAType.Protection, attacker, false);
			var sent = new List<UnitWposWrapper>();
			long value = 0;
			var arrival = 0;
			foreach (var i in pick)
			{
				var (unit, ticks) = candidates[i];
				using (SquadLeaseDoor<Actor>.Move(squadLeaseDoor))
				{
					guard.Units.Remove(unit);
					farGuardSquad.Units.Add(unit);
				}

				sent.Add(unit);
				value += UnitValue(unit.Actor);
				arrival = Math.Max(arrival, ticks);
			}

			LedgerClaim(ArmyDuty.OwnBaseDefend, nameof(FarGuardSend), "far_guard_detach", sent);
			DutyMapClaim(ArmyDuty.OwnBaseDefend, DutyHold.NoSeq, false, sent);

			farGuardAsset = victim;
			idleGuardBuilding = building;
			farGuardAttacker = attacker;
			farGuardCell = victim.Location;
			farGuardContactTick = World.WorldTick;
			farGuardDeadline = World.WorldTick + 2 * Info.FarGuardMaxArrivalTicks;
			farGuardNextCheck = World.WorldTick + Math.Max(1, Info.ProtectInterval);
			FarGuardOrder();
			FarGuardRow(fought != null ? "sent_from_fight" : "sent", victim, missing, fromPool, sent.Count, value, arrival);
		}

		void FarGuardOrder()
		{
			farGuardOrdered = farGuardCell;
			foreach (var u in farGuardSquad.Units)
				if (!unitCannotBeOrdered(u.Actor))
					SquadOrderDoor.Issue(bot, new Order("AttackMove", u.Actor, Target.FromCell(World, farGuardCell), false));
		}

		/// <summary>The exit of the detachment: quiet around the asset, the deadline, a core attack, or no unit left.</summary>
		void FarGuardTick()
		{
			IdleGuardNoteTarget();
			if (farGuardSquad == null || World.WorldTick < farGuardNextCheck)
				return;

			farGuardNextCheck = World.WorldTick + Math.Max(1, Info.ProtectInterval);
			if (!farGuardSquad.IsValid)
			{
				FarGuardClear();
				return;
			}

			if (farGuardAsset is { IsInWorld: true, IsDead: false } && farGuardAsset.Owner == Player)
				farGuardCell = farGuardAsset.Location;

			var attackerSeen = farGuardAttacker is { IsInWorld: true, IsDead: false } && farGuardAttacker.CanBeViewedByPlayer(Player);
			bool? enemyNear = null;
			bool EnemyNear() => enemyNear ??= FindClosestEnemy(farGuardSquad.Units[0].Actor, WDist.FromCells(Info.ProtectionScanRadius)) != null;
			if (attackerSeen || EnemyNear())
				farGuardContactTick = World.WorldTick;

			var lost = idleGuardBuilding && !(farGuardAsset is { IsInWorld: true, IsDead: false } && farGuardAsset.Owner == Player)
				&& !EnemyNear();
			var why = lost ? FarGuardCA.AssetLost : FarGuardCA.EndReason(idleGuardBuilding ? IdleGuardOtherCore(farGuardAsset) : CoreUnderAttackNow, World.WorldTick, farGuardContactTick,
				Math.Max(Info.ProtectInterval, Info.ProtectionIdleDissolveTicks), farGuardDeadline);
			if (why != null)
			{
				FarGuardEnd(why);
				return;
			}

			var step = Info.ProtectionScanRadius / 2;
			if ((farGuardCell - farGuardOrdered).LengthSquared > step * step)
				FarGuardOrder();
		}

		void FarGuardEnd(string why)
		{
			var squad = farGuardSquad;
			var homePos = AggTeamHomePos();
			var homeRadius = (long)AggS(nameof(SquadManagerBotModuleCAInfo.AggTeamDefenceHomeRadiusCells)) * AggTeamPolicyCA.CellUnits;
			var farFromHome = squad.Units.Where(u => (u.Actor.CenterPosition - homePos).HorizontalLengthSquared > homeRadius * homeRadius).ToList();
			FarGuardRow("end_" + why, farGuardAsset, 0, 0, squad.Units.Count, 0, -1);

			// Dismissed while still named, so no ally call of the guard is closed with it.
			DismissSquad(squad);
			FarGuardClear();

			if (farFromHome.Count > 0)
				AggTeamSendHome(bot, farFromHome, World.Map.CellContaining(homePos));
		}

		void FarGuardClear()
		{
			Squads.Remove(farGuardSquad);
			farGuardSquad = null;
			farGuardAsset = null;
			farGuardAttacker = null;
		}

		void FarGuardRow(string why, Actor victim, long missing, int fromPool, int fromGuard, long value, int arrival, SquadCA guard = null)
		{
#if CAMEO_DEV_LOGGING
			var now = World.WorldTick;
			if (!DecisionLogOn || farGuardRows >= (fromGuard == 0 ? 400 : 800) || fromGuard == 0 && now - farGuardRowTick < 100)
				return;

			farGuardRowTick = now;
			farGuardRows++;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "far_guard")
				.Str("why", why)
				.Str("asset", victim?.Info.Name ?? "")
				.Long("asset_id", victim?.ActorID ?? 0)
				.Long("missing", missing)
				.Int("from_pool", fromPool)
				.Int("from_guard", fromGuard)
				.Long("guard_value", value)
				.Long("guard_total", guard == null ? -1 : SquadValueOf(guard))
				.Int("arrival_ticks", arrival));
#endif
		}
	}
}
