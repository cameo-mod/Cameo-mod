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

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string HarvHitFarGuard01 = "harv_hit_far_guard_01";
	}

	// HARV-HIT-FAR-GUARD-01 part A (row harv_hit_far_guard_01). A flight ordered by a hit or a new danger mark takes the first goal that fits:
	//   1. a loaded truck: a refinery whose entrance is safe;
	//   2. the nearest cell covered by an own armed building or by the guard;
	//   3. a cell away from the seen attacker, then harvesting on a safe field.
	// Safe = outside the known firing envelopes and the seen attacker's reach, and no own harvester died there within the danger time. When nothing fits, the
	// old retreat goes ahead. No goal is held: one order per retreat cooldown. A flight also starts when a seen armed enemy that can hit a harvester
	// heads for its field (the field is stamped, so the usual danger window is its exit).
	public partial class HarvesterBotModuleCA
	{
		const string HarvFleeRouteCaller = "harv_flee";

		// A whole field may leave in one tick: from the third truck on there is no route that tick (why = "route") and it takes the old retreat.
		// That keeps the tick short; it is meant.
		const int HarvFleeRoutesPerTick = 2;
		const int HarvFleePenaltyCost = 400;

		// At most this many cover points are tested per flight, nearest first.
		const int HarvFleeCoverTries = 8;

		AblationLatch ablateHarvHitFar;

		// Where own harvesters died, and when.
		readonly List<(CPos Cell, int Tick)> harvLossCells = [];

		readonly HarvFleeSight harvFleeSight = new();
		readonly List<Actor> harvCoverBuildings = [];
		readonly List<Actor> harvGuardScratch = [];
		readonly List<Actor> harvSeenThreats = [];
		int harvCoverTick = int.MinValue / 2;
		int harvFleeNextLook;

		bool HarvHitFarOn => Info.HarvHitFarGuard01 && HarvSafeOn && !ablateHarvHitFar.Off(player, AblationIds.HarvHitFarGuard01);

		void HarvFleeNoteLoss(CPos cell, int now)
		{
			if (!HarvHitFarOn)
				return;

			var window = HarvDangerTicks();
			harvLossCells.RemoveAll(l => now - l.Tick >= window);
			harvLossCells.Add((cell, now));
		}

		// The longest reach (cells, rounded up) of the actor's weapons that can hit the target now.
		static int WeaponCells(Actor a, Actor target)
		{
			var best = 0;
			var t = Target.FromActor(target);
			foreach (var attack in a.TraitsImplementing<AttackBase>())
			{
				if (attack.IsTraitDisabled || attack.IsTraitPaused || !attack.HasAnyValidWeapons(t))
					continue;

				best = Math.Max(best, (attack.GetMaximumRangeVersusTarget(t).Length + 1023) / 1024);
			}

			return best;
		}

		// Cover against an attacker that is not seen: the longest reach of the weapons that hit a ground unit like the truck (an anti-air gun is no cover).
		static int GroundWeaponCells(Actor a, Actor truck)
		{
			var types = truck.GetEnabledTargetTypes();
			var best = 0;
			foreach (var attack in a.TraitsImplementing<AttackBase>())
			{
				if (attack.IsTraitDisabled || attack.IsTraitPaused)
					continue;

				foreach (var armament in attack.Armaments)
					if (!armament.IsTraitDisabled && !armament.IsTraitPaused && armament.Weapon.IsValidTarget(types))
						best = Math.Max(best, (armament.MaxRange().Length + 1023) / 1024);
			}

			return best;
		}

		// Orders a flight goal. False = the row is off or nothing fits: the old retreat goes ahead.
		bool HarvFlee(IBot bot, Actor self, DockClientManager dock, Actor attacker, int now)
		{
			if (!HarvHitFarOn)
				return false;

			// At its dock the patience rules decide, as before.
			var host = dock.ReservedHost;
			if (host != null && AtDock(self, host))
				return false;

			var mobile = self.TraitOrDefault<Mobile>();
			var harvester = self.TraitOrDefault<Harvester>();
			if (mobile == null || harvester == null)
				return false;

			// A hidden attacker's place and weapons are not read.
			var seen = attacker != null && !attacker.IsDead && attacker.IsInWorld && attacker.CanBeViewedByPlayer(player) ? attacker : null;
			CPos? threat = seen?.Location;
			var reach = seen != null ? WeaponCells(seen, self) : 0;

			var reader = player.PlayerActor.TraitsImplementing<IBotKnownLethalRoute>().FirstEnabledTraitOrDefault();
			if (reader == null)
				return HarvFleeOld(self, "no_reader", threat);

			// One envelope snapshot per flight for every cell near the truck (goals and route): building one per candidate cell would be too slow.
			var lethal = reader.KnownLethalRoute(self.Location, Info.HarvFleeSearchCells + Info.HarvFleeAwayCells);
			if (lethal == null)
				return HarvFleeOld(self, "no_reader", threat);

			var window = HarvDangerTicks();
			bool Clear(CPos cell)
			{
				if (!world.Map.Contains(cell) || HarvFleeCA.NearLoss(cell, harvLossCells, now, window, Info.HarvFleeLossCells))
					return false;

				return !threat.HasValue || (!HarvFleeCA.InReach(cell, threat.Value, reach) && !HarvFleeCA.Passes(self.Location, cell, threat.Value, reach));
			}

			// A refinery may lie far from the truck, so its entrance (at most two of them) is judged by its own snapshot.
			bool SafeEntrance(CPos cell)
			{
				if (!Clear(cell))
					return false;

				var there = reader.KnownLethalRoute(cell, 0);
				return there != null && !there(cell);
			}

			bool IsValidGoal(CPos loc) =>
				loc != self.Location
				&& (loc - self.Location).LengthSquared <= Info.HarvFleeSearchCells * Info.HarvFleeSearchCells
				&& Clear(loc)
				&& !lethal(loc)
				&& mobile.CanEnterCell(loc, check: BlockedByActor.Immovable)
				&& mobile.CanStayInCell(loc)
				&& mobile.PathFinder.PathMightExistForLocomotorBlockedByImmovable(mobile.Locomotor, self.Location, loc);

			CPos? StandAt(CPos point)
			{
				var loc = mobile.NearestCell(point, IsValidGoal, 0, 2);
				return IsValidGoal(loc) ? loc : (CPos?)null;
			}

			var picks = new List<TraitPair<IDockHost>>();
			var (choice, index, target) = HarvFleeCA.Choose(!harvester.IsEmpty, HarvFleeDocks(dock, picks), SafeEntrance,
				HarvFleeCoverPoints(self, seen, threat, now), HarvFleeCoverTries,
				threat.HasValue ? HarvFleeCA.AwayCells(self.Location, threat.Value, Info.HarvFleeAwayCells) : Array.Empty<CPos>(), StandAt);

			if (choice == HarvFleeGoal.Old)
				return HarvFleeOld(self, "no_goal", threat);

			if (choice == HarvFleeGoal.Dock)
			{
				if (!HarvestOrderMayIssue(self))
					return false;

				bot.QueueOrder(new Order("ForceDock", self, Target.FromActor(picks[index].Actor), false));
				HarvReturnDestination(self, picks[index].Trait.DockPosition, "flee_dock");
				return HarvFleeDone(self, choice, threat, target, now);
			}

			// One search on the shared safe route; over budget or no way = the old retreat (a flight never waits).
			var start = self.Location;
			int Cost(CPos cell) => HarvFleeCA.CellCost(cell, start, threat, reach, lethal, PathGraph.PathCostForInvalidPath, HarvFleePenaltyCost);
			List<CPos> Search(Func<CPos, int> cost) => mobile.PathFinder.FindPathToTargetCell(self, [start], target, BlockedByActor.None, cost);
			var result = SafeRouteCA.For(player).Find(new SafeRouteCA.Request(now, HarvFleeRouteCaller, 0, HarvFleeRoutesPerTick, Info.HarvFleeRouteCells,
				Cost, Search, NormalizeFrom: start, CountDistinct: true));
			if (result.Status != SafeRouteCA.Status.Found)
				return HarvFleeOld(self, "route", threat);

			if (!HarvestOrderMayIssue(self))
				return false;

			var queued = false;
			foreach (var cell in HarvFleeCA.Waypoints(result.Path, Info.HarvFleeWaypointCells))
			{
				bot.QueueOrder(new Order("Move", self, Target.FromCell(world, cell), queued));
				queued = true;
			}

			HarvReturnDestination(self, target, "flee");

			// An empty truck then harvests on a safe field, queued behind the flight; a loaded one is picked up by the idle scan.
			if (harvester.IsEmpty)
			{
				var wrapper = harvesters.TryGetValue(self, out var existing) ? existing : new HarvesterTraitWrapper(self);
				var next = FindNextResource(self, wrapper);
				if (next.Type != TargetType.Invalid && HarvReturnCellSafe(world.Map.CellContaining(next.CenterPosition)))
					bot.QueueOrder(new Order("Harvest", self, next, true));
			}

			return HarvFleeDone(self, choice, threat, target, now);
		}

		// The entrance of the closest refinery, then of the next one; picks[i] is the dock of the i-th cell.
		IEnumerable<CPos> HarvFleeDocks(DockClientManager dock, List<TraitPair<IDockHost>> picks)
		{
			var first = dock.ClosestDock(null, forceEnter: true, ignoreOccupancy: true);
			if (first == null)
				yield break;

			picks.Add(first.Value);
			yield return world.Map.CellContaining(first.Value.Trait.DockPosition);

			var second = dock.ClosestDock(first.Value.Trait, forceEnter: true, ignoreOccupancy: true);
			if (second == null)
				yield break;

			picks.Add(second.Value);
			yield return world.Map.CellContaining(second.Value.Trait.DockPosition);
		}

		// The cover points within the search radius, nearest first. Own armed buildings are listed once per look interval.
		IEnumerable<(CPos Point, bool Guard)> HarvFleeCoverPoints(Actor self, Actor seen, CPos? threat, int now)
		{
			if (now - harvCoverTick >= DefenceSightGate.LookTicks)
			{
				harvCoverTick = now;
				harvCoverBuildings.Clear();
				foreach (var a in world.ActorsHavingTrait<AttackBase>())
					if (a.Owner == player && !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>())
						harvCoverBuildings.Add(a);
			}

			harvGuardScratch.Clear();
			foreach (var provider in player.PlayerActor.TraitsImplementing<IBotGuardUnits>())
				provider.GuardUnits(harvGuardScratch);

			var points = new List<(CPos Point, bool Guard, int Distance, uint Id)>();
			void Add(Actor a, bool guard)
			{
				if (a.IsDead || !a.IsInWorld || a.Owner != player)
					return;

				// Far guns are skipped before their weapons are read.
				var limit = 2 * Info.HarvFleeSearchCells;
				if ((a.Location - self.Location).LengthSquared > limit * limit)
					return;

				var cells = seen != null ? WeaponCells(a, seen) : GroundWeaponCells(a, self);
				if (cells <= 0)
					return;

				var point = HarvFleeCA.CoverPoint(a.Location, self.Location, threat, cells);
				points.Add((point, guard, (point - self.Location).LengthSquared, a.ActorID));
			}

			foreach (var a in harvCoverBuildings)
				Add(a, false);

			foreach (var a in harvGuardScratch)
				Add(a, true);

			foreach (var p in points.OrderBy(o => o.Distance).ThenBy(o => o.Id))
				yield return (p.Point, p.Guard);
		}

		bool HarvFleeDone(Actor self, HarvFleeGoal goal, CPos? threat, CPos to, int now)
		{
			harvRetreatTick[self.ActorID] = now;
			if (harvRetreatTick.Count > 512)
				foreach (var id in harvRetreatTick.Where(kv => now - kv.Value >= HarvSafeCA.RetreatCooldownTicks).Select(kv => kv.Key).ToList())
					harvRetreatTick.Remove(id);

			HarvFleeRow(self, HarvFleeCA.GoalName(goal), "ordered", threat, to);
			return true;
		}

		bool HarvFleeOld(Actor self, string why, CPos? threat)
		{
			HarvFleeRow(self, HarvFleeCA.GoalName(HarvFleeGoal.Old), why, threat, self.Location);
			return false;
		}

		// The earlier start: a seen armed enemy that can hit a harvester heads for its field.
		void HarvFleeLook(IBot bot)
		{
			var now = world.WorldTick;
			if (now < harvFleeNextLook || !HarvHitFarOn)
				return;

			harvFleeNextLook = now + DefenceSightGate.LookTicks;

			// The fields with own harvesters on them, each with one of its trucks.
			var fields = new Dictionary<int2, (CPos Centre, Actor Truck)>();
			foreach (var a in harvestersIndex.Actors)
			{
				if (a.IsDead || !a.IsInWorld)
					continue;

				var indice = resourceMapModule.FindClosestIndiceFromCPos(a.Location);
				if (indice == null || fields.ContainsKey(indice.IndiceIndex))
					continue;

				FieldOre(indice, out var fieldCells, out var fieldCentre);
				fields.Add(indice.IndiceIndex, (fieldCells > 0 ? fieldCentre : indice.IndiceCenter, a));
			}

			var watch = DefenceSightGate.WatchCells(Info.HarvFleeNearCells);
			harvSeenThreats.Clear();
			if (fields.Count > 0)
			{
				bool Near(CPos cell) => fields.Values.Any(f => HarvFleeCA.InReach(cell, f.Centre, watch));
				foreach (var provider in player.PlayerActor.TraitsImplementing<IBotSeenThreatProvider>())
					provider.SeenArmedUnits(Near, harvSeenThreats);
			}

			harvFleeSight.StartLook();
			foreach (var (key, field) in fields)
			{
				var closing = 0;
				var value = 0;
				Actor nearest = null;
				var nearestCells = int.MaxValue;
				foreach (var enemy in harvSeenThreats)
				{
					var cells = (enemy.Location - field.Centre).Length;
					if (cells > watch || WeaponCells(enemy, field.Truck) <= 0 || !harvFleeSight.Heading(key, enemy.ActorID, cells, Info.HarvFleeNearCells))
						continue;

					closing++;
					value = Math.Max(value, enemy.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
					if (cells < nearestCells)
					{
						nearest = enemy;
						nearestCells = cells;
					}
				}

				if (!HarvFleeCA.CountsAsRaid(closing, value, field.Truck.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0, Info.HarvFleeLoneScoutPct))
					continue;

				// A new danger mark, as after a hit; a field already marked is left as it is.
				if (!HarvSafeCA.FreshStamp(harvDangerUntil.TryGetValue(key, out var danger), danger.Until, now))
					continue;

				harvDangerUntil[key] = (now, now + HarvDangerTicks());
				HarvReturnStamp(key);
				harvUnsafeCache.Remove(key);
				HarvSafeRow("field_threatened", key, 0, 0);
				HarvSafeRow("field_sighted", key, 0, HarvEvacuateField(bot, key, null, nearest, now));
			}

			harvFleeSight.EndLook();
		}

		// DEV row only: the goal of a flight, why, and the distance to the seen attacker (-1 = not seen).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvFleeRow(Actor self, string goal, string why, CPos? threat, CPos to)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "harv_flee")
				.Str("goal", goal)
				.Str("why", why)
				.Str("actor", self.Info.Name)
				.Long("actor_id", self.ActorID)
				.Int("attacker_cells", threat.HasValue ? (self.Location - threat.Value).Length : -1)
				.Int("x", to.X)
				.Int("y", to.Y));
#endif
		}
	}
}
