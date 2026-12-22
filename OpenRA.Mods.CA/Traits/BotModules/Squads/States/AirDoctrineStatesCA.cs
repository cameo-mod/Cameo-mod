#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	// CA-5 (AI_ARCHITECTURE.md 12.8): role-specific idle states for the doctrine
	// squads. They pick targets per role; AirAttackStateCA still flies the strike
	// (threat routing, rearm cycle) and AirFleeStateCA returns here via
	// IdleStateFor.
	//
	// Survival rule for all three: a target is only accepted inside AA cover the
	// squad can take - per-unit weapon range decides, not a fixed circle
	// (NearToPosSafelyAircraft). Route legs are plotted around remembered AA by
	// the 6e router in AirAttackStateCA / RouteAroundThreat.

	class FighterIdleStateCA : AirStateBaseCA, IState
	{
		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			if (ShouldFlee(owner))
			{
				owner.FuzzyStateMachine.ChangeState(owner, new AirFleeStateCA(), true);
				return;
			}

			var e = FindFighterTarget(owner);
			if (e == null)
				return;

			owner.TargetActor = e;
			owner.FuzzyStateMachine.ChangeState(owner, new AirAttackStateCA(), true);
		}

		// Air superiority first: hunt visible enemy aircraft, preferring the
		// configured big threats; otherwise pick off an enemy unit isolated from
		// its army - few armed allies nearby and no AA reaching it that the squad
		// cannot take.
		static Actor FindFighterTarget(SquadCA owner)
		{
			var squadManager = owner.SquadManager;
			var leader = owner.Units[0].Actor;
			var pos = leader.CenterPosition;

			var aircraft = owner.World.Actors
				.Where(a => squadManager.IsPreferredEnemyAircraft(a) && squadManager.IsNotHiddenUnit(a) && a.IsTargetableBy(leader))
				.ToList();

			// Big threats first, then nearest; skip targets sitting under AA the
			// squad cannot outgun - diving covered airspace is suicide.
			var ordered = aircraft
				.OrderByDescending(a => squadManager.Info.BigAirThreats.Contains(a.Info.Name))
				.ThenBy(a => (a.CenterPosition - pos).LengthSquared);
			foreach (var c in ordered)
				if (NearToPosSafelyAircraft(owner, c.CenterPosition))
				{
					owner.SquadManager.CanaryObserved(c, "fighter-air-target");
					return c;
				}

			var candidates = owner.World.Actors
				.Where(a => squadManager.IsPreferredObservedEnemyUnit(a) && squadManager.IsNotHiddenUnit(a)
					&& squadManager.IsAirSquadTargetType(a, owner) && a.IsTargetableBy(leader))
				.ToList();

			foreach (var c in squadManager.PreferSquadTargets(candidates, owner, squadManager.TagsOf)
				.OrderBy(c => (c.CenterPosition - pos).LengthSquared))
			{
				if (IsIsolated(owner, c) && NearToPosSafelyAircraft(owner, c.CenterPosition))
				{
					owner.SquadManager.CanaryObserved(c, "fighter-pickoff");
					return c;
				}
			}

			return null;
		}

		static bool IsIsolated(SquadCA owner, Actor target)
		{
			var squadManager = owner.SquadManager;
			var near = owner.World.FindActorsInCircle(target.CenterPosition, WDist.FromCells(squadManager.Info.DangerScanRadius))
				.Where(a => squadManager.IsPreferredObservedEnemyUnit(a))
				.ToList();

			// LC6: each counted escort is consumed by the isolation decision -
			// an unseen escort must never change it.
			var escorts = near.Where(a => a.Info.HasTraitInfo<AttackBaseInfo>()).ToList();
			foreach (var e in escorts)
				squadManager.CanaryObserved(e, "fighter-isolation");

			return escorts.Count <= squadManager.Info.FighterPickoffMaxEscorts;
		}

		public void Deactivate(SquadCA owner) { }
	}

	class GunshipCASStateCA : AirStateBaseCA, IState
	{
		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			if (ShouldFlee(owner))
			{
				owner.FuzzyStateMachine.ChangeState(owner, new AirFleeStateCA(), true);
				return;
			}

			// 12.8 CAS: attach to the main assault and engage what the frontline
			// engages. The largest ground-combat squad (artillery included, so the
			// wing rides shotgun over the siege line) stands in for the frontline.
			var anchor = owner.SquadManager.Squads
				.Where(s => s.IsValid && s != owner &&
					(s.Type == SquadCAType.Rush || s.Type == SquadCAType.Protection ||
					 s.Type == SquadCAType.FireSupport || s.Type == SquadCAType.Guerrilla ||
					 s.Type == SquadCAType.Artillery))
				.MaxByOrDefault(s => s.Units.Count);

			var leader = owner.Units[0].Actor;

			if (anchor == null)
			{
				// No frontline yet: hunt like the generic air wing.
				var fallback = FindDefenselessTarget(owner);
				if (fallback == null)
				{
					// AIR-SCOUT-01 (switch row air_scout): no frontline and no target - the helicopters scout the enemy base instead of idling.
					// Off = the squad idles as before.
					if (owner.SquadManager.AirScoutOn)
						owner.FuzzyStateMachine.ChangeState(owner, new AirScoutStateCA(), true);

					return;
				}

				owner.TargetActor = fallback;
				owner.FuzzyStateMachine.ChangeState(owner, new AirAttackStateCA(), true);
				return;
			}

			var anchorPos = anchor.CenterPosition;
			var anchorTarget = anchor.TargetActor;
			var target = anchor.IsTargetValid && anchorTarget != null && NearToPosSafelyAircraft(owner, anchorTarget.CenterPosition)
				? anchorTarget
				: FindCasTarget(owner, anchorPos);

			if (target != null)
				owner.SquadManager.CanaryObserved(target, "gunship-cas-target");

			if (target != null)
			{
				owner.TargetActor = target;
				owner.FuzzyStateMachine.ChangeState(owner, new AirAttackStateCA(), true);
				return;
			}

			// Nothing to engage: hover over the frontline - but never cross AA
			// cover to get there. Remembered-threat routing first, the direct
			// line only if it is clean; otherwise hold position.
			var casRadius = WDist.FromCells(owner.SquadManager.Info.GunshipCASRadiusCells).Length;
			if ((leader.CenterPosition - anchorPos).HorizontalLength <= casRadius)
				return;

			var anchorCell = owner.World.Map.CellContaining(anchorPos);
			var route = owner.SquadManager.RouteAroundThreat(leader, anchorCell);
			List<CPos> waypoints;
			if (route != null && route.Count > 0)
				waypoints = route;
			else if (IsPathSafe(owner, leader.CenterPosition, anchorPos))
				waypoints = [anchorCell];
			else
				return;

			foreach (var u in owner.Units)
			{
				var current = u.Actor.CurrentActivity;
				if (current == null || current is FlyIdle)
				{
					for (var i = 0; i < waypoints.Count; i++)
						SquadOrderDoor.Issue(owner.Bot, new Order("Move", u.Actor, Target.FromCell(owner.World, waypoints[i]), i != 0));
				}
			}
		}

		static Actor FindCasTarget(SquadCA owner, WPos anchorPos)
		{
			var squadManager = owner.SquadManager;
			var leader = owner.Units[0].Actor;
			var radius = WDist.FromCells(squadManager.Info.GunshipCASRadiusCells);

			var candidates = owner.World.FindActorsInCircle(anchorPos, radius)
				.Where(a => squadManager.IsPreferredObservedEnemyUnit(a) && squadManager.IsNotHiddenUnit(a)
					&& squadManager.IsAirSquadTargetType(a, owner) && a.IsTargetableBy(leader))
				.ToList();

			if (candidates.Count == 0)
				return null;

			return squadManager.PreferSquadTargets(candidates, owner, squadManager.TagsOf)
				.Where(a => NearToPosSafelyAircraft(owner, a.CenterPosition))
				.ClosestToIgnoringPath(anchorPos);
		}

		public void Deactivate(SquadCA owner) { }
	}

	class BomberIdleStateCA : AirStateBaseCA, IState
	{
		// AIR-ROLES-01: the team returns to base once per no-target episode, not every tick.
		bool returnedToPool;

		// AIR-BOMBER-DAMAGE-01 (Fable F2): the damage pick is re-made at most every BomberRepickTicks ticks, or when the cached target is gone.
		// BomberRepickTicks is a perf budget (allowed). No scale constant: the AA risk is divided by the group's own value.
		const int BomberRepickTicks = 25;
		int nextRepickTick;
		Actor pickedTarget;

		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			if (ShouldFlee(owner))
			{
				owner.FuzzyStateMachine.ChangeState(owner, new AirFleeStateCA(), true);
				return;
			}

			// 12.8: strike teams gather before flying - a short-staffed team holds.
			if (owner.Units.Count < owner.SquadManager.Info.BomberSquadMinSize)
				return;

			// AIR-BOMBER-DAMAGE-01 (switch row bomber_damage_targets): the damage-profile pick when the row is on; the tag-priority pick when off.
			// Fable F2: the pick is re-made at most every BomberRepickTicks ticks, or when the cached target dies. Fable F4: a null damage pick falls back to the tag pick.
			Actor target;
			if (owner.SquadManager.BomberDamageTargetsOn)
			{
				var now = owner.World.WorldTick;
				if (now >= nextRepickTick || (pickedTarget != null && (pickedTarget.IsDead || !pickedTarget.IsInWorld)))
				{
					pickedTarget = FindBomberTargetByDamage(owner) ?? FindBomberTarget(owner);
					nextRepickTick = now + BomberRepickTicks;
				}

				target = pickedTarget;
			}
			else
				target = FindBomberTarget(owner);

			// AIR-ROLES-01 (switch row bomber_no_opportunity, Fable F1): with the row on, bombers take no opportunity target (the generic
			// fallback is gone), and with no strategic target the team returns to base once; it never hovers on the front or sits idle on
			// a stale target. Row off = the old generic opportunity fallback, unchanged.
			var noOpportunity = owner.SquadManager.BomberNoOpportunityOn;
			if (!noOpportunity && target == null && owner.Units.Count >= owner.SquadManager.Info.BomberSquadMaxSize)
				target = FindDefenselessTarget(owner);

			if (target == null)
			{
				if (noOpportunity && !returnedToPool)
				{
					returnedToPool = true;
#if CAMEO_DEV_LOGGING
					Returning(owner);
#endif
					Retreat(owner, flee: false, rearm: true, repair: true);
				}

				return;
			}

			returnedToPool = false;
			owner.TargetActor = target;
			owner.FuzzyStateMachine.ChangeState(owner, new AirAttackStateCA(), true);
		}

		// AIR-BOMBER-DAMAGE-01: the strike target the bomber's weapons hurt most. Score = the damage the bomber does to the target
		// (DamagePerTickAgainst, the call TargetPrio uses) x the target's value^w352 / (1 + w353 x threat share). w352 is the learned value
		// exponent, a real value-vs-damage trade-off that can change the winner. The threat share is the remembered threat on the target
		// cell, divided by the bomber group's own value (threat-map value units, no fixed scale), so the learned w353 scales that share. The cheap terms run for every
		// candidate; the AA veto (NearToPosSafelyAircraft) runs only in descending score order until one target passes. Returns null when
		// none passes (the caller falls back to the tag pick). Ties keep the nearer target.
		static Actor FindBomberTargetByDamage(SquadCA owner)
		{
			var squadManager = owner.SquadManager;
			var leader = owner.Units[0].Actor;
			var pos = leader.CenterPosition;
			var ruleset = owner.World.Map.Rules;
			var bomber = BotUnitProfiles.Get(ruleset, leader.Info, true);
			var valueExponent = squadManager.BomberValueWeightPermille / 1000.0;
			var riskWeight = squadManager.BomberAaRiskWeightPermille / 1000.0;
			var groupValue = System.Math.Max(1, owner.Units.Sum(u => squadManager.BomberTargetValue(u.Actor)));

			var scored = new List<(Actor Target, double Score, long Distance)>();
			foreach (var c in owner.World.Actors)
			{
				if (!squadManager.IsPreferredObservedEnemyUnit(c) || !squadManager.IsNotHiddenUnit(c)
					|| !squadManager.IsAirSquadTargetType(c, owner) || !c.IsTargetableBy(leader))
					continue;

				var damage = bomber.DamagePerTickAgainst(BotUnitProfiles.Get(ruleset, c.Info, true), true);
				if (damage <= 0)
					continue;

				var value = System.Math.Max(1, squadManager.BomberTargetValue(c));
				var threat = System.Math.Max(0, squadManager.BomberRouteThreatAt(owner.World.Map.CellContaining(c.CenterPosition)));
				var threatShare = threat / (double)groupValue;
				var score = damage * System.Math.Pow(value, valueExponent) / (1.0 + riskWeight * threatShare);
				scored.Add((c, score, (c.CenterPosition - pos).LengthSquared));
			}

			scored.Sort((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Distance.CompareTo(b.Distance));
			foreach (var s in scored)
			{
				if (!NearToPosSafelyAircraft(owner, s.Target.CenterPosition))
					continue;

				squadManager.CanaryObserved(s.Target, "bomber-target-damage");
				return s.Target;
			}

			return null;
		}

		// Tag-priority targets (12.8's strike list: superweapon, conyard,
		// production, refinery, power, harvester, artillery) the team can hit and
		// whose position is not covered by AA it cannot take. The strike itself
		// routes over the remembered air-threat layer in AirAttackStateCA.
		static Actor FindBomberTarget(SquadCA owner)
		{
			var squadManager = owner.SquadManager;
			var leader = owner.Units[0].Actor;
			var pos = leader.CenterPosition;

			var candidates = owner.World.Actors
				.Where(a => squadManager.IsPreferredObservedEnemyUnit(a) && squadManager.IsNotHiddenUnit(a)
					&& squadManager.IsAirSquadTargetType(a, owner) && a.IsTargetableBy(leader)
					&& squadManager.TagsOf(a) is { } tags && tags.Overlaps(owner.PriorityTags))
				.OrderBy(a => (a.CenterPosition - pos).LengthSquared);

			foreach (var c in candidates)
				if (NearToPosSafelyAircraft(owner, c.CenterPosition))
				{
					owner.SquadManager.CanaryObserved(c, "bomber-target");
					return c;
				}

			return null;
		}

		public void Deactivate(SquadCA owner) { }
	}
}
