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
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("DEFEND-IDLE-ARMY-01: the far guard's detachment (FarGuardAnswer) also answers a hit on any own building, walls excepted, when the guard sees no enemy",
			"and the detachment covers the whole missing part. Needs FarGuardAnswer.")]
		public readonly bool DefendIdleArmy = false;

		[Desc("DEFEND-IDLE-ARMY-01: a guard in a fight may send the detachment too, from units that are not in the fight, when the rest still beats what the guard sees.",
			"Needs DefendIdleArmy.")]
		public readonly bool GuardFightSplit = false;
	}

	public static partial class AblationIds
	{
		public const string DefendIdleArmy01 = "defend_idle_army_01";
		public const string GuardFightSplit01 = "guard_fight_split_01";
	}

	// DEFEND-IDLE-ARMY-01 (12-bot game of build 5: 1,316 answers sent nobody to a building that was losing; in 518 of them the home guard was worth enough and stood elsewhere).
	// The detachment, its order, its travel limit and its exits are those of HARV-HIT-FAR-GUARD-01 part B; this part only decides when a building may call it.
	public partial class SquadManagerBotModuleCA
	{
		// At most one look per bot in this many ticks: a look scans the guard's surroundings.
		const int IdleGuardLookTicks = 100;

		// A unit that was hit this recently is in a fight.
		internal const int IdleGuardRestTicks = 125;

		AblationLatch ablateDefendIdleArmy;
		AblationLatch ablateGuardFightSplit;
		int idleGuardNextLook;
		int idleGuardMargin = -1;

		// The detachment that is out was sent for a building.
		bool idleGuardBuilding;

		// The buildings of the last core attacks (NoteCoreAttack).
		readonly CoreAttackVictims coreAttackVictims = new();

		// Where the guard's target was last seen.
		uint idleSeenTarget;
		WPos idleSeenPos;
		int idleSeenNextLook;

		// The guard's own task as it stood before this hit was bound to it.
		CPos? idleTaskAnchor;
		bool idleTaskField;
		SquadCA idleTaskGuard;
		CPos idleTaskCell;
		Actor idleTaskVictim;
		BotProtectionRequest? idleTaskRequest;
		int idleTaskQuietSince;
		int idleTaskNextCheck;

		bool DefendIdleArmyOn => Info.DefendIdleArmy && !ablateDefendIdleArmy.Off(Player, AblationIds.DefendIdleArmy01);

		bool GuardFightSplitOn => Info.GuardFightSplit && !ablateGuardFightSplit.Off(Player, AblationIds.GuardFightSplit01);

		bool IdleGuardAsset(Actor victim) => DefendIdleArmyOn && victim != null && victim.Info.HasTraitInfo<BuildingInfo>()
			&& !victim.Info.HasTraitInfo<LineBuildInfo>() && !victim.Info.HasTraitInfo<LineBuildNodeInfo>();

		/// <summary>A core attack on another building than this one: then no detachment leaves for it, and one that is out comes back. The hit on the building itself holds nothing back.</summary>
		bool IdleGuardOtherCore(Actor victim) => GuardFloor.CoreAttackRecent(World.WorldTick, coreAttackVictims.OtherTick(victim.ActorID));

		/// <summary>The value still missing at the hit asset. The net-fight test sets the pool's need to 0 when defence and pool lose there; a building then still asks the guard for the whole need.</summary>
		long FarGuardMissing(Actor victim, long attack, long defence, int margin, long need, long got)
		{
			idleGuardMargin = margin;
			return margin >= 0 && IdleGuardAsset(victim) ? Math.Max(need, DefendArbiterCA.Need(attack, defence, margin)) - got : need - got;
		}

		void IdleGuardSaveTask(SquadCA guard)
		{
			idleTaskAnchor = guard.ProtectAnchor;
			idleTaskField = guard.ProtectAnchorIsField;
			idleTaskGuard = releaseScopeGuard;
			idleTaskCell = releaseScopeCell;
			idleTaskVictim = releaseScopeVictim;
			idleTaskRequest = releaseScopeRequest;
			idleTaskQuietSince = protectionQuietSinceTick;
			idleTaskNextCheck = releaseScopeNextCheck;
		}

		/// <summary>A hit at the place the detachment answers is the detachment's: the rest of the guard, while it has a target, keeps the task it had, so the leash does not pull it off.</summary>
		void IdleGuardKeepTask(SquadCA guard, Actor victim)
		{
			if (!idleGuardBuilding || farGuardSquad is not { IsValid: true } || !guard.IsTargetValid || victim?.OccupiesSpace == null
				|| (victim.Location - farGuardCell).LengthSquared > Info.DefendAllyAttackerScanCells * Info.DefendAllyAttackerScanCells)
				return;

			// All of it, also "no leash" and "no scope": ProtectOwn has just set both to this hit.
			guard.ProtectAnchor = idleTaskAnchor;
			guard.ProtectAnchorIsField = idleTaskField;
			releaseScopeGuard = idleTaskGuard;
			releaseScopeCell = idleTaskCell;
			releaseScopeVictim = idleTaskVictim;
			releaseScopeRequest = idleTaskRequest;
			protectionQuietSinceTick = idleTaskQuietSince;
			releaseScopeNextCheck = idleTaskNextCheck;
		}

		/// <summary>Why the guard sends nobody to this building; null = its free units are asked. <paramref name="seen"/> = the enemies it sees while it is in a fight, else null.</summary>
		string IdleGuardBlocker(SquadCA guard, Actor victim, out List<Actor> seen)
		{
			seen = null;
			if (guard.M13Response || GuardScopedEscortLive)
				return FarGuardCA.GuardEscort;

			if (!attackNetGatherOver && ReferenceEquals(attackNetGatherGuard, guard))
				return FarGuardCA.GuardGathers;

			// Without a target the whole guard takes this one (ProtectOwn); with a target near this building it is coming already.
			var scan = WDist.FromCells(Info.DefendAllyAttackerScanCells).LengthSquared;
			if (!guard.IsTargetValid || IdleGuardTargetPlace(guard) is { } place && (place - victim.CenterPosition).HorizontalLengthSquared <= scan)
				return FarGuardCA.GuardComes;

			var enemies = VisibleEnemiesNear(guard.Units[0].Actor.CenterPosition, WDist.FromCells(Info.ProtectionScanRadius));
			if (enemies.Count > 0)
			{
				// The hits on own units are recorded only with the attack-net row on: without them nobody can tell who is in the fight.
				if (!GuardFightSplitOn || !AttackNetOn)
					return FarGuardCA.GuardFights;

				seen = enemies;
				return null;
			}

			// On its way to an attacker it sees elsewhere: the place with the higher own value has the first claim.
			return guard.IsTargetVisible && !FarGuardCA.WorthMore(IdleGuardPlaceValue(victim.CenterPosition), IdleGuardPlaceValue(guard.Target.CenterPosition))
				? FarGuardCA.LowerValue : null;
		}

		/// <summary>Keeps the place where the guard sees its target.</summary>
		void IdleGuardNoteTarget()
		{
			if (!DefendIdleArmyOn || World.WorldTick < idleSeenNextLook)
				return;

			idleSeenNextLook = World.WorldTick + 10;
			var guard = GetSquadOfType(SquadCAType.Protection);
			if (guard is not { IsTargetValid: true } || guard.TargetActor == null || !guard.IsTargetVisible)
				return;

			idleSeenTarget = guard.TargetActor.ActorID;
			idleSeenPos = guard.Target.CenterPosition;
		}

		/// <summary>Where the guard is going: its target while it sees it, else the place where it last saw it. Null = never seen. The place of a hidden target is not read.</summary>
		WPos? IdleGuardTargetPlace(SquadCA guard)
		{
			if (guard.IsTargetVisible)
				return guard.Target.CenterPosition;

			return idleSeenTarget == guard.TargetActor.ActorID ? idleSeenPos : null;
		}

		long IdleGuardPlaceValue(WPos at)
		{
			long value = 0;
			foreach (var a in World.FindActorsInCircle(at, WDist.FromCells(Info.DefendAllyAttackerScanCells)))
				if (a.Owner == Player && !a.IsDead && (a.Info.HasTraitInfo<BuildingInfo>() || a.Info.HasTraitInfo<HarvesterInfo>()))
					value += UnitValue(a);

			return value;
		}

		/// <summary>In the fight: hit a moment ago, aiming, reloading, or with a seen enemy within three cells of its reach.</summary>
		bool IdleGuardFights(Actor unit, List<Actor> seen)
		{
			var hit = attackNetHitTicks.TryGetValue(unit.ActorID, out var recorded) ? recorded : -1;
			var reach = 0;
			foreach (var attack in unit.TraitsImplementing<AttackBase>())
			{
				if (attack.IsTraitDisabled)
					continue;

				if (AttackNetGatherCA.Fights(attack.IsAiming, World.WorldTick, hit, IdleGuardRestTicks))
					return true;

				reach = Math.Max(reach, attack.GetMaximumRange().Length);
			}

			foreach (var armament in unit.TraitsImplementing<Armament>())
				if (!armament.IsTraitDisabled && armament.FireDelay > 0)
					return true;

			var near = reach + (long)WDist.FromCells(3).Length;
			foreach (var e in seen)
				if ((e.CenterPosition - unit.CenterPosition).HorizontalLengthSquared <= near * near)
					return true;

			return false;
		}

		/// <summary>Why the picked units do not go after all: they do not cover the missing part, or the units that stay at the guard's fight no longer beat what it sees by the margin of this answer.</summary>
		string IdleGuardPickBlocker(SquadCA guard, HashSet<Actor> picked, long missing, List<Actor> seen)
		{
			long going = 0;
			foreach (var a in picked)
				going += UnitValue(a);

			if (seen == null)
				return FarGuardCA.PickBlocker(going, missing, false, 0, 0, idleGuardMargin);

			var at = guard.Units[0].Actor.CenterPosition;
			var radius = WDist.FromCells(Info.ProtectionScanRadius).LengthSquared;
			long rest = 0;
			foreach (var u in guard.Units)
				if (!picked.Contains(u.Actor) && (u.Actor.CenterPosition - at).HorizontalLengthSquared <= radius)
					rest += UnitValue(u.Actor);

			long attack = 0;
			foreach (var e in seen)
				if (e.Info.HasTraitInfo<AttackBaseInfo>())
					attack += UnitValue(e);

			return FarGuardCA.PickBlocker(going, missing, true, rest, attack, idleGuardMargin);
		}
	}
}
