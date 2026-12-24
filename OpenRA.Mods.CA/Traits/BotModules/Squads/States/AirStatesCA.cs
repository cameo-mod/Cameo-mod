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
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	abstract class AirStateBaseCA : StateBaseCA
	{
		static readonly BitSet<TargetableType> AirTargetTypes = new BitSet<TargetableType>("Air");

		protected const int StaticAntiAirMultiplier = 3;

#if CAMEO_DEV_LOGGING
		protected static IAirSortieObserver SortieHost(SquadCA owner)
		{
			if (!owner.IsValid || owner.World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions.Enabled != true)
				return null;

			IAirSortieObserver result = null;
			owner.AirObservers ??= owner.Bot.Player.PlayerActor.TraitsImplementing<IAirSortieObserver>().ToArray();
			foreach (var host in owner.AirObservers)
				if (host.Observing)
				{
					if (result != null)
						return null;
					result = host;
				}

			return result;
		}

		protected static void Returning(SquadCA owner)
		{
			var host = SortieHost(owner);
			if (host != null)
				foreach (var unit in owner.Units)
					host.Return(unit.Actor);
		}
#endif

		// AIR-IDLE-01 step 1 (DEV only): one row per air exit, so a DEV playtest shows where a squad leaves the air states.
		// Behaviour-neutral: compiled out of an official build, and it reads no simulation state.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		protected static void AirExitLog(SquadCA owner, string site, string detail)
		{
#if CAMEO_DEV_LOGGING
			var sink = owner.World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", owner.World.WorldTick, "squad_air")
				.Int("seat", System.Array.IndexOf(owner.World.Players, owner.Bot.Player)).Long("decision_seq", owner.AirDecision.For(owner.TargetActor?.ActorID)).Str("topic", "air_exit").Str("site", site).Str("squad", owner.Type.ToString())
				.Int("units", owner.Units.Count).Str("detail", detail));
#endif
		}

		// TACTICS-01 T5 (F3): the update source for tac.air_edge_bonus_permille. Behaviour-neutral: compiled out of an official build, and it reads no simulation state.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		protected static void AirEdgeLog(SquadCA owner, AirEdgeChoice choice, double routeMs)
		{
#if CAMEO_DEV_LOGGING
			var sink = owner.World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", owner.World.WorldTick, "squad_air")
				.Int("seat", System.Array.IndexOf(owner.World.Players, owner.Bot.Player)).Long("decision_seq", owner.AirDecision.For(owner.TargetActor?.ActorID)).Str("topic", "air_edge").Str("squad", owner.Type.ToString())
				.Int("threat_cost", (int)choice.ThreatCost).Int("edge_cost", (int)choice.EdgeCost)
				.Int("forward_cost", (int)choice.ForwardCost).Int("backward_cost", (int)choice.BackwardCost)
				.Int("discount", (int)choice.Discount).Int("arc_len", choice.ArcLength).Int("route_us", (int)(routeMs * 1000)).Int("lookups", choice.Lookups)
				.Str("choice", choice.Edge ? "edge" : "threat"));
#endif
		}

		// AIR-GARRISON-AA-01: an enemy-owned Garrisonable building is assumed anti-air. Only the owner is read (public, and an
		// empty garrison stays neutral); the occupants are never read, so the rule is fog-honest.
		static bool IsGarrisonedEnemyBuilding(Actor unit, SquadCA owner) =>
			unit.Info.HasTraitInfo<GarrisonableInfo>() && owner.SquadManager.Player.RelationshipWith(unit.Owner) == PlayerRelationship.Enemy;

		// Counts are permille of one visible AA unit: a plain AA unit 1000, a static AA type 3000, a garrison the learned weight.
		protected static int CountAntiAirUnits(IEnumerable<Actor> units, SquadCA owner)
		{
			if (!units.Any())
				return 0;

			var missileUnitsCount = 0;
			foreach (var unit in units)
			{
				if (unit == null || unit.IsDead)
					continue;

				if (owner.SquadManager.Info.StaticAntiAirTypes.Contains(unit.Info.Name))
				{
					missileUnitsCount += StaticAntiAirMultiplier * 1000;
					continue;
				}

				if (owner.SquadManager.GarrisonAaOn && IsGarrisonedEnemyBuilding(unit, owner))
				{
					owner.SquadManager.CanaryObserved(unit, "aa-gate");
					missileUnitsCount += owner.SquadManager.GarrisonAssumedAaPermille;
					continue;
				}

				foreach (var ab in unit.TraitsImplementing<AttackBase>())
				{
					if (ab.IsTraitDisabled || ab.IsTraitPaused)
						continue;

					foreach (var a in ab.Armaments)
					{
						if (a.Weapon.IsValidTarget(AirTargetTypes))
						{
							missileUnitsCount += 1000;
							break;
						}
					}
				}
			}

			return missileUnitsCount / (StaticAntiAirMultiplier * 1000);
		}

		// CA-5: the farthest this unit's air-valid weapons reach. Zero = not AA.
		protected static WDist AntiAirRange(Actor unit)
		{
			var range = WDist.Zero;
			foreach (var ab in unit.TraitsImplementing<AttackBase>())
			{
				if (ab.IsTraitDisabled || ab.IsTraitPaused)
					continue;

				foreach (var a in ab.Armaments)
					if (a.Weapon.IsValidTarget(AirTargetTypes) && a.Weapon.Range > range)
						range = a.Weapon.Range;
			}

			return range;
		}

		// CA-5: same weighting as CountAntiAirUnits, but an enemy only counts when
		// its air weapons actually reach `loc` - a SAM site beyond its range is
		// scenery, and a long-range one outside DangerScanRadius still threatens.
		protected static int CountAntiAirUnitsInRange(IEnumerable<Actor> units, WPos loc, SquadCA owner)
		{
			if (!units.Any())
				return 0;

			var missileUnitsCount = 0;
			foreach (var unit in units)
			{
				if (unit == null || unit.IsDead)
					continue;

				// AIR-GARRISON-AA-01 (Fable 386db810 F2): the garrison is judged before its weapons, so occupants never set its range.
				// Static AA types keep their own weight.
				if (owner.SquadManager.GarrisonAaOn && !owner.SquadManager.Info.StaticAntiAirTypes.Contains(unit.Info.Name) && IsGarrisonedEnemyBuilding(unit, owner))
				{
					if ((unit.CenterPosition - loc).HorizontalLength <= WDist.FromCells(owner.SquadManager.Info.DangerScanRadius).Length)
					{
						owner.SquadManager.CanaryObserved(unit, "aa-gate");
						missileUnitsCount += owner.SquadManager.GarrisonAssumedAaPermille;
					}

					continue;
				}

				var range = AntiAirRange(unit);
				if (range == WDist.Zero || (unit.CenterPosition - loc).HorizontalLength > range.Length)
					continue;

				// LC6: a unit counted toward the gate IS consumed by the decision -
				// an unseen AA must never move this count.
				owner.SquadManager.CanaryObserved(unit, "aa-gate");

				missileUnitsCount += owner.SquadManager.Info.StaticAntiAirTypes.Contains(unit.Info.Name)
					? StaticAntiAirMultiplier * 1000
					: 1000;
			}

			return missileUnitsCount / (StaticAntiAirMultiplier * 1000);
		}

		// CA-5: NearToPosSafely with per-unit AA ranges for the doctrine states.
		// One wider sweep covers long-range AA; targets are still judged inside
		// DangerScanRadius so target selection matches the generic air wing.
		protected static bool NearToPosSafelyAircraft(SquadCA owner, WPos loc)
		{
			return NearToPosSafelyAircraft(owner, loc, out _);
		}

		protected static bool NearToPosSafelyAircraft(SquadCA owner, WPos loc, out Actor detectedEnemyTarget)
		{
			detectedEnemyTarget = null;
			var dangerRadius = owner.SquadManager.Info.DangerScanRadius;

			var nearby = owner.World.FindActorsInCircle(loc, WDist.FromCells(dangerRadius * 2))
				.Where(a => owner.SquadManager.IsPreferredObservedEnemyUnit(a))
				.ToList();

			if (nearby.Count == 0)
				return true;

			if (CountAntiAirUnitsInRange(nearby, loc, owner) >= owner.Units.Count)
				return false;

			var dangerRadiusLength = WDist.FromCells(dangerRadius).Length;
			var possibleTargets = nearby
				.Where(a => (a.CenterPosition - loc).HorizontalLength <= dangerRadiusLength
					&& owner.SquadManager.IsAirSquadTargetType(a, owner))
				.ToList();

			if (possibleTargets.Count > 0)
			{
				possibleTargets = owner.SquadManager.PreferSquadTargets(possibleTargets, owner, owner.SquadManager.TagsOf);
				detectedEnemyTarget = possibleTargets.Random(owner.Random);
			}

			return true;
		}

		protected static bool IsPathSafe(SquadCA owner, WPos start, WPos end)
		{
			var map = owner.World.Map;
			var stepSize = owner.SquadManager.Info.DangerScanRadius;
			var direction = new WVec((end - start).X, (end - start).Y, 0);
			var distance = direction.Length;

			if (distance == 0)
				return NearToPosSafely(owner, start);

			var normalizedDirection = new WVec(
				direction.X * 1024 / distance,
				direction.Y * 1024 / distance,
				direction.Z * 1024 / distance
			);
			// Evaluate each grid cell along the path
			for (var d = 0; d <= distance; d += stepSize * 2048) // cpos to wpos
			{
				var currentPos = start + normalizedDirection * d / 1024;
				var cell = map.CellContaining(currentPos);

				// Check if the current grid cell is safe
				if (!NearToPosSafely(owner, map.CenterOfCell(cell)))
					return false;
			}

			return true;
		}

		protected static Actor FindAirTarget(SquadCA owner)
		{
			Actor target = null;
			var groundTargetPriority = BotRng.For(owner.Bot, nameof(AirStateBaseCA)).Next(0, 100);

			if (groundTargetPriority > owner.SquadManager.Info.AirToAirPriority)
				return target;

			var leader = owner.Units.FirstOrDefault().Actor;
			if (leader == null)
				return target;

			var canAttackAir = false;
			foreach (var ab in leader.TraitsImplementing<AttackBase>())
			{
				foreach (var a in ab.Armaments)
				{
					if (a.Weapon.IsValidTarget(AirTargetTypes))
					{
						canAttackAir = true;
						break;
					}
				}
			}

			if (canAttackAir)
			{
				var pos = leader.CenterPosition;

				if (owner.SquadManager.Info.BigAirThreats.Count > 0)
				{
					var regularTargetPriority = BotRng.For(owner.Bot, nameof(AirStateBaseCA)).Next(0, 100);

					if (owner.SquadManager.Info.AirToAirPriority > regularTargetPriority)
						target = FindClosestAirTarget(owner, leader, pos, bigThreatsOnly: true);
				}

				if (target != null)
					return target;

				target = FindClosestAirTarget(owner, leader, pos, bigThreatsOnly: false);
			}

			return target;
		}

		// Both passes consume the engine's actor enumeration in order and use the
		// same nearest-target selector. The tag predicate remains last, as it was
		// in the big-threat-first branch.
		static Actor FindClosestAirTarget(SquadCA owner, Actor leader, WPos pos, bool bigThreatsOnly)
		{
			return owner.SquadManager.AirTargetPool(false).Where(a => owner.SquadManager.IsPreferredEnemyAircraft(a) &&
				owner.SquadManager.IsNotHiddenUnit(a) &&
				a.IsTargetableBy(leader) &&
				(!bigThreatsOnly || owner.SquadManager.Info.BigAirThreats.Contains(a.Info.Name)))
				.ClosestToIgnoringPath(pos);
		}

		protected static Actor FindDefenselessTarget(SquadCA owner)
		{
			var target = FindAirTarget(owner);
			if (target != null)
			{
				owner.SquadManager.CanaryObserved(target, "air-target");
				return target;
			}

			FindSafePlace(owner, out target, true);
			if (target != null)
				owner.SquadManager.CanaryObserved(target, "air-safescan");

			return target;
		}

		protected static CPos? FindSafePlace(SquadCA owner, out Actor detectedEnemyTarget, bool needTarget)
		{
			var leader = owner.Units.FirstOrDefault().Actor;
			var map = owner.World.Map;
			detectedEnemyTarget = null;

			foreach (var pos in owner.SquadManager.airStrikeGrid.Shuffle(BotRng.For(owner.Bot, nameof(AirStateBaseCA))).ToArray()) //.OrderBy(a => (a - leader.Location).LengthSquared))
			{
				if (NearToPosSafely(owner, map.CenterOfCell(pos), out detectedEnemyTarget))
				{
					if (needTarget && detectedEnemyTarget == null)
						continue;

					if (!IsPathSafe(owner, leader.CenterPosition, map.CenterOfCell(pos)))
						continue;

					return pos;
				}
			}

			return null;
		}

		protected static bool NearToPosSafely(SquadCA owner, WPos loc)
		{
			return NearToPosSafely(owner, loc, out _);
		}

		protected static bool NearToPosSafely(SquadCA owner, WPos loc, out Actor detectedEnemyTarget)
		{
			detectedEnemyTarget = null;
			var dangerRadius = owner.SquadManager.Info.DangerScanRadius;
			var unitsAroundPos = owner.World.FindActorsInCircle(loc, WDist.FromCells(dangerRadius))
				.Where(a => owner.SquadManager.IsPreferredObservedEnemyUnit(a));

			if (!unitsAroundPos.Any())
				return true;

			var possibleTargets = unitsAroundPos.Where(a => owner.SquadManager.IsAirSquadTargetType(a, owner)).ToList();
			var possibleAntiAir = unitsAroundPos.ToList();

			if (CountAntiAirUnits(possibleAntiAir, owner) < owner.Units.Count)
			{
				if (possibleTargets.Count > 0)
				{
					possibleTargets = owner.SquadManager.PreferSquadTargets(possibleTargets, owner, owner.SquadManager.TagsOf);
					detectedEnemyTarget = possibleTargets.Random(owner.Random);
				}

				return true;
			}

			return false;
		}

		// Checks the number of anti air enemies around units
		protected virtual bool ShouldFlee(SquadCA owner)
		{
			return ShouldFlee(owner, enemies => CountAntiAirUnits(enemies, owner) > owner.Units.Count);
		}

		// CA-5 (12.8): the idle state an air-family squad returns to after fleeing.
		// Doctrine squads keep their role behaviour; generic Air squads keep theirs.
		protected static IState IdleStateFor(SquadCA owner) => owner.Type switch
		{
			SquadCAType.Fighter => new FighterIdleStateCA(),
			SquadCAType.Gunship => new GunshipCASStateCA(),
			SquadCAType.Bomber => new BomberIdleStateCA(),
			_ => new AirIdleStateCA(),
		};
	}

	class AirIdleStateCA : AirStateBaseCA, IState
	{
		// AIR-IDLE-01 step 1: the no-target exit is logged once per idle episode, not once per tick.
		bool loggedNoTarget;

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

			var e = FindDefenselessTarget(owner);
			if (e == null)
			{
				if (!loggedNoTarget)
				{
					loggedNoTarget = true;
					AirExitLog(owner, "idle_no_target", "");
				}

				return;
			}

			AirExitLog(owner, "idle_to_attack", "");
			owner.TargetActor = e;
			owner.FuzzyStateMachine.ChangeState(owner, new AirAttackStateCA(), true);
		}

		public void Deactivate(SquadCA owner) { }
	}

	class AirAttackStateCA : AirStateBaseCA, IState
	{
		// Set after the strike route is attempted for the current target —
		// the state may be entered with a valid target (AirIdle already
		// picked one), where newTarget never fires but routing still applies.
		// AIR-IDLE-01 step 1: the route outcome replaces the old routed bool. NotRouted = no route attempt yet for the current
		// target; Routed = the strike route has waypoints; Direct = the attack goes straight in (no route, or no leader).
		enum RouteOutcome { NotRouted, Routed, Direct }

		RouteOutcome routeOutcome = RouteOutcome.NotRouted;

		// AIR-TACTICAL-JUMP-01 fix-forward: a jump owes the route again. JumpHoldTicks is an order debounce (a perf budget, not a
		// behaviour value): while the teleport is in flight nobody is ordered; then every member is re-routed from the new position.
		const int JumpHoldTicks = 25;
		int jumpUntilTick;

		// AIR-TACTICAL-JUMP-01 (switch row tactical_jump): the squad's chrono jump on a far target. Every member whose chrono can teleport jumps to the
		// same landing in the same tick; nobody jumps below the learned share of the squad's value (rank 376). The
		// landing is a point along the leader-to-target line, at the shortest jumper MaxDistance. Gates: the target is far (learned rank 375), the
		// landing is on the map, threat-free and near-safe, and the jumped group passes the engage line (army.engage_line_permille) against the
		// enemy observed at the target. Returns the jumping members when the orders were queued, else null.
		HashSet<Actor> TryJump(SquadCA owner, Actor target, out CPos? leaderLanding)
		{
			leaderLanding = null;
			if (target == null || owner.Units.Count == 0)
				return null;

			var map = owner.World.Map;
			var leader = owner.Units.FirstOrDefault().Actor;
			var leaderCell = map.CellContaining(leader.CenterPosition);
			var targetCell = map.CellContaining(target.CenterPosition);
			var dx = targetCell.X - leaderCell.X;
			var dy = targetCell.Y - leaderCell.Y;
			var distance = System.Math.Sqrt((double)dx * dx + (double)dy * dy);
			if (distance < owner.SquadManager.TacticalJumpDistanceCells)
				return null;

			var members = owner.Units.Select(u => u.Actor).ToList();
			var jumpers = members
				.Select(a => (Actor: a, Chrono: a.TraitOrDefault<PortableChronoCA>()))
				.Where(j => j.Chrono != null && j.Chrono.CanTeleport)
				.ToList();
			if (jumpers.Count == 0)
				return null;

			long total = 0;
			foreach (var a in members)
				total += owner.SquadManager.JumpUnitValue(a);

			long ready = 0;
			foreach (var j in jumpers)
				ready += owner.SquadManager.JumpUnitValue(j.Actor);

			if (total <= 0 || ready * 1000L < total * owner.SquadManager.TacticalJumpSharePermille)
				return null;

			var step = jumpers.Min(j => j.Chrono.MaxDistance);
			if (step <= 0 || step >= distance)
				return null;

			var landing = new CPos(
				leaderCell.X + (int)System.Math.Round(dx * step / distance),
				leaderCell.Y + (int)System.Math.Round(dy * step / distance));
			if (!map.Contains(landing) || owner.SquadManager.JumpLandingThreatAt(landing) != 0
				|| !NearToPosSafely(owner, map.CenterOfCell(landing)))
				return null;

			var line = owner.SquadManager.JumpEngageLinePermille();
			if (line <= 0)
				return null;

			var reach = EngageQuote.Reach(members
				.Select(a => (Value: (long)owner.SquadManager.JumpUnitValue(a), CanReach: jumpers.Any(j => j.Actor == a)))
				.ToList());
			var enemy = owner.SquadManager.JumpObservedEnemyAt(target.CenterPosition);
			if (!EngageQuote.Engage(reach, enemy, line))
				return null;

			var jumped = new HashSet<Actor>();
			foreach (var j in jumpers)
			{
				SquadOrderDoor.Issue(owner.Bot, new Order("PortableChronoTeleport", j.Actor, Target.FromCell(owner.World, landing), false));
				jumped.Add(j.Actor);
			}

			if (jumped.Contains(leader))
				leaderLanding = landing;

			return jumped;
		}

		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner)
		{
			var newTarget = false;
#if CAMEO_DEV_LOGGING
			var observer = SortieHost(owner);
			var routeKind = "direct";
#endif

			if (!owner.IsValid)
				return;

			// AIR-TACTICAL-JUMP-01 fix-forward: while the teleport is in flight nobody gets a route or attack order.
			if (owner.World.WorldTick < jumpUntilTick)
				return;

			var rerouteAfterJump = jumpUntilTick != 0;
			jumpUntilTick = 0;

			// The target may have disappeared during the jump hold. Reacquire before routing if needed.
			if (!owner.IsTargetValid || (rerouteAfterJump && !owner.IsTargetVisible))
			{
				var closestEnemy = FindAirTarget(owner);
				if (closestEnemy == null)
				{
					var a = owner.Units.Random(owner.Random).Actor;

					// copied from FindClosestEnemy() so that non-air squads don't check IsAirSquadTargetType unnecessarily
					var units = owner.SquadManager.PreferSquadTargets(
						owner.SquadManager.AirTargetPool(true).Where(t => owner.SquadManager.IsPreferredObservedEnemyUnit(t) && owner.SquadManager.IsAirSquadTargetType(t, owner)).ToList(),
						owner, owner.SquadManager.TagsOf);
					closestEnemy = units.Where(owner.SquadManager.IsNotHiddenUnit).ClosestToIgnoringPath(a.CenterPosition) ?? units.ClosestToIgnoringPath(a.CenterPosition);
					AirExitLog(owner, "attack_random_fallback", closestEnemy == null ? "none" : "picked");
				}

				if (closestEnemy != null)
				{
					owner.TargetActor = closestEnemy;
					newTarget = true;
				}
				else
				{
					AirExitLog(owner, "attack_no_target_flee", "");
					owner.FuzzyStateMachine.ChangeState(owner, new AirFleeStateCA(), true);
					return;
				}
			}

			if (!NearToPosSafely(owner, owner.TargetActor.CenterPosition))
			{
				AirExitLog(owner, "attack_unsafe_flee", "");
				owner.FuzzyStateMachine.ChangeState(owner, new AirFleeStateCA(), true);
				return;
			}

			var leader = owner.Units.FirstOrDefault().Actor;
			var buildableInfo = leader.Info.TraitInfoOrDefault<BuildableInfo>();
			var limitOne = buildableInfo != null && buildableInfo.BuildLimit == 1;

			// CA-5 (AI_ARCHITECTURE §12.8): on a fresh target, transit through
			// waypoints that skirt remembered anti-air coverage instead of
			// beelining. The router picks the threat read by leader domain —
			// aircraft pay remembered AntiAir, ground pays Army+Defence.
			var needRoute = newTarget || routeOutcome == RouteOutcome.NotRouted;
			CPos? leaderLanding = null;
			var jumped = needRoute && !rerouteAfterJump && owner.SquadManager.TacticalJumpOn ? TryJump(owner, owner.TargetActor, out leaderLanding) : null;
			if (jumped != null)
				jumpUntilTick = owner.World.WorldTick + JumpHoldTicks;
			var strikeRoute = needRoute && leader != null
				? owner.SquadManager.RouteAroundThreat(leader, owner.World.Map.CellContaining(owner.TargetActor.CenterPosition), from: leaderLanding)
				: null;

			// TACTICS-01 T5 (tac_air_edge): an edge arc round the map competes with the threat route; the cheaper whole-path anti-air cost wins.
			if (needRoute && leader != null && strikeRoute != null && strikeRoute.Count > 0 && owner.SquadManager.AirEdgeOn)
			{
#if CAMEO_DEV_LOGGING
				var clock = System.Diagnostics.Stopwatch.StartNew();
#endif
				var choice = owner.SquadManager.PreferAirEdge(owner.World.Map.CellContaining(leader.CenterPosition), owner.World.Map.CellContaining(owner.TargetActor.CenterPosition), strikeRoute);
				strikeRoute = choice.Route;
#if CAMEO_DEV_LOGGING
				routeKind = choice.Edge ? "edge" : "threat";
				AirEdgeLog(owner, choice, clock.Elapsed.TotalMilliseconds);
#endif
			}

			if (needRoute)
			{
				routeOutcome = strikeRoute != null && strikeRoute.Count > 0 ? RouteOutcome.Routed : RouteOutcome.Direct;
				AirExitLog(owner, "attack_route", routeOutcome.ToString());
			}

			// A jump does not count as routed: the first pass after the hold re-routes everyone from the new position.
			if (jumped != null)
				routeOutcome = RouteOutcome.NotRouted;

			// CA F2p2 (71754fc06): evaluated lazily - the limit check is only needed when the squad would otherwise keep waiting.
			System.Func<bool> canBuildMoreOfAircraft = () => leader != null && !limitOne && owner.SquadManager.CanBuildMoreOfAircraft(leader.Info);
			// M2E-ORDER-SITE-01: a unit that has left the squad (repair, a transfer) leaves its waiting, rearming and new lists too, or it still gets the attack order below.
			AirSquadSets.KeepMembers(owner.Units.Select(u => u.Actor), owner.NewUnits, owner.WaitingUnits, owner.RearmingUnits);
			var waitingCount = owner.WaitingUnits.Count();

			var waitingPatience = 99;
			if (waitingCount > 7)
				waitingPatience = 65;
			else if (waitingCount > 3)
				waitingPatience = 85;
			else if (waitingCount > 1)
				waitingPatience = 95;

			var impatience = BotRng.For(owner.Bot, nameof(AirAttackStateCA)).Next(100);
			var noPatience = impatience > waitingPatience;

			foreach (var a in owner.Units)
			{
				// a jumper's teleport order stands; the other members get their route below
				if (jumped != null && jumped.Contains(a.Actor))
					continue;

				var currentActivity = a.Actor.CurrentActivity;
				if (currentActivity == null) continue;
				var activityType = currentActivity.GetType();
				var nextActivity = currentActivity.NextActivity;

				var ammoPools = a.Actor.TraitsImplementing<AmmoPool>().ToArray();
				if (!ReloadsAutomatically(ammoPools, a.Actor.TraitOrDefault<Rearmable>()))
				{
					if (!HasAmmo(ammoPools) && !owner.RearmingUnits.Contains(a.Actor))
					{
						owner.RearmingUnits.Add(a.Actor);
						owner.WaitingUnits.Remove(a.Actor);
						owner.NewUnits.Remove(a.Actor);
#if CAMEO_DEV_LOGGING
						observer?.Return(a.Actor);
#endif
						SquadOrderDoor.Issue(owner.Bot, new Order("ReturnToBase", a.Actor, false));
						continue;
					}

					if (owner.NewUnits.Contains(a.Actor))
					{
						owner.WaitingUnits.Add(a.Actor);
						owner.NewUnits.Remove(a.Actor);
						SquadOrderDoor.Issue(owner.Bot, new Order("Move", a.Actor, Target.FromCell(owner.World, RandomBuildingLocation(owner)), false));
					}

					if (owner.WaitingUnits.Contains(a.Actor))
						continue;

					if (owner.RearmingUnits.Contains(a.Actor))
					{
						if (FullAmmo(ammoPools))
						{
							owner.RearmingUnits.Remove(a.Actor);
							owner.WaitingUnits.Add(a.Actor);
							SquadOrderDoor.Issue(owner.Bot, new Order("Move", a.Actor, Target.FromCell(owner.World, RandomBuildingLocation(owner)), false));
						}
						else
						{
#if CAMEO_DEV_LOGGING
							observer?.Return(a.Actor);
#endif
							SquadOrderDoor.Issue(owner.Bot, new Order("ReturnToBase", a.Actor, false));
						}

						continue;
					}

					// target switched or not attacking, attack the target. A unit
					// mid-Fly is transiting the strike route's waypoints — its
					// queued Attack takes over on arrival, so leave it alone.
					if ((newTarget || rerouteAfterJump || jumped != null || (activityType != typeof(FlyAttack) && activityType != typeof(Fly))) && CanAttackTarget(a.Actor, owner.TargetActor))
					{
#if CAMEO_DEV_LOGGING
						if (a.Actor.IsInWorld && !a.Actor.IsDead && a.Actor.Owner == owner.Bot.Player && owner.TargetActor != null)
							observer?.Strike(a.Actor, owner.TargetActor, owner.AirDecision.Strike(observer, owner.TargetActor.ActorID),
								strikeRoute?.Count > 0 && routeKind == "direct" ? "routed" : routeKind, owner.Type.ToString(), HasAmmo(ammoPools), false);
#endif
						if (strikeRoute != null && strikeRoute.Count > 0)
						{
							for (var i = 0; i < strikeRoute.Count; i++)
								SquadOrderDoor.Issue(owner.Bot, new Order("Move", a.Actor, Target.FromCell(owner.World, strikeRoute[i]), i != 0));

							SquadOrderDoor.Issue(owner.Bot, new Order("Attack", a.Actor, Target.FromActor(owner.TargetActor), true));
						}
						else
							SquadOrderDoor.Issue(owner.Bot, new Order("Attack", a.Actor, Target.FromActor(owner.TargetActor), false));

						continue;
					}
					else if (activityType == typeof(FlyIdle))
					{
						owner.RearmingUnits.Add(a.Actor);
#if CAMEO_DEV_LOGGING
						observer?.Return(a.Actor);
#endif
						SquadOrderDoor.Issue(owner.Bot, new Order("ReturnToBase", a.Actor, false));
					}
				}
				else
					owner.WaitingUnits.Add(a.Actor);
			}

			if (owner.WaitingUnits.Count > 0 && owner.WaitingUnits.Count >= owner.RearmingUnits.Count && (noPatience || !canBuildMoreOfAircraft()))
			{
				foreach (var a in owner.WaitingUnits.OrderBy(a => a.ActorID))
					if ((jumped == null || !jumped.Contains(a)) && CanAttackTarget(a, owner.TargetActor))
					{
#if CAMEO_DEV_LOGGING
						if (a.IsInWorld && !a.IsDead && a.Owner == owner.Bot.Player && owner.TargetActor != null)
							observer?.Strike(a, owner.TargetActor, owner.AirDecision.Strike(observer, owner.TargetActor.ActorID), "waiting", owner.Type.ToString(), HasAmmo(a.TraitsImplementing<AmmoPool>()),
								ReloadsAutomatically(a.TraitsImplementing<AmmoPool>(), a.TraitOrDefault<Rearmable>()));
#endif
						SquadOrderDoor.Issue(owner.Bot, new Order("Attack", a, Target.FromActor(owner.TargetActor), false));
					}

				if (jumped == null)
					owner.WaitingUnits.Clear();
				else
					owner.WaitingUnits.IntersectWith(jumped);
			}
		}

		public void Deactivate(SquadCA owner)
		{
#if CAMEO_DEV_LOGGING
			owner.AirDecision.Clear();
#endif
		}
	}

	class AirFleeStateCA : AirStateBaseCA, IState
	{
		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

#if CAMEO_DEV_LOGGING
			Returning(owner);
#endif
			Retreat(owner, flee: false, rearm: true, repair: true);

			AirExitLog(owner, "flee_to_idle", "");
			owner.FuzzyStateMachine.ChangeState(owner, IdleStateFor(owner), true);
		}

		public void Deactivate(SquadCA owner) { }
	}
}
