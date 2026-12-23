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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA
{
	public enum BuildingType { Building, Defense, Refinery, Fragile, BaseCrawl }

	public enum WaterCheck { NotChecked, EnoughWater, NotEnoughWater, DontCheck }

	public static class AIUtils
	{
		public static bool IsAreaAvailable<T>(World world, Player player, Map map, int radius, FrozenSet<string> terrainTypes)
		{
			if (terrainTypes.Count == 0)
				return false;

			bool IsSuitable(CPos candidate) => map.Contains(candidate) && terrainTypes.Contains(map.GetTerrainInfo(candidate).Type);

			Func<CPos, bool> suitable = IsSuitable;
			Func<CPos, bool> fits = cell => IsSuitable(cell)
				&& Util.AdjacentCells(world, Target.FromCell(world, cell)).All(suitable);

			// TODO: Properly check building foundation rather than 3x3 area.
			foreach (var actor in world.ActorsHavingTrait<T>())
				if (actor.Owner == player && HasTerrainPatch(map.FindTilesInCircle(actor.Location, radius), fits))
					return true;

			return false;
		}

		// This is an existence check. A successful patch ends the current provider's tile scan.
		internal static bool HasTerrainPatch(IEnumerable<CPos> cells, Func<CPos, bool> fits)
		{
			foreach (var cell in cells)
				if (fits(cell))
					return true;

			return false;
		}

		/// <summary>
		/// The owner's cells of T in the order IsAreaAvailable reads them: the key of AreaAvailabilityMemo (PERF-BB-01 lane D, #9).
		/// Kept beside IsAreaAvailable so the two always walk the same actors.
		/// </summary>
		public static List<(uint Id, CPos Cell)> OwnedAreaCells<T>(World world, Player player)
		{
			var cells = new List<(uint Id, CPos Cell)>();
			foreach (var a in world.ActorsHavingTrait<T>())
				if (a.Owner == player)
					cells.Add((a.ActorID, a.Location));

			return cells;
		}

		// PERF: FindQueues was doing a whole-world player.World.ActorsWithTrait<ProductionQueue>()
		// scan (every player's queues) on every call — ~tens of times per tick across all bots, each
		// allocating a LINQ chain. Cache the global production-queue list once per WorldTick (the
		// actor set is stable within a tick, and identical on every client, so this is deterministic
		// and behaviour-preserving) and just filter the cached array per call.
		internal sealed class QueueSnapshotCache<TKey, TQueue>(Func<TKey, TQueue[]> scan) where TKey : class
		{
			sealed class Snapshot
			{
				public int Tick;
				public TQueue[] Queues;
			}

			// The queue actors reference their world. The weak key lets that world and its snapshot be collected together.
			readonly ConditionalWeakTable<TKey, Snapshot> snapshots = new();

			public TQueue[] Get(TKey key, int tick)
			{
				var snapshot = snapshots.GetValue(key, static _ => new Snapshot());
				if (snapshot.Queues == null || snapshot.Tick != tick)
				{
					snapshot.Queues = scan(key);
					snapshot.Tick = tick;
				}

				return snapshot.Queues;
			}
		}

		static readonly QueueSnapshotCache<World, TraitPair<ProductionQueue>> QueueSnapshots =
			new(static world => world.ActorsWithTrait<ProductionQueue>().ToArray());

		/// <summary>The shared per-tick array of every player's queues (the T7 census reads it: no second whole-world scan). Callers filter by owner and must not modify it.</summary>
		public static TraitPair<ProductionQueue>[] SharedQueues(World world) => QueueSnapshots.Get(world, world.WorldTick);

		// PERF-UB-SHARED-LISTS-01: the same array, chained by owner and by owner and type once per tick for all bots (SharedQueueIndex).
		static readonly ConditionalWeakTable<World, SharedQueueIndex<Player, TraitPair<ProductionQueue>>> QueueIndexes = new();

		static SharedQueueIndex<Player, TraitPair<ProductionQueue>> QueueIndexOf(World world) =>
			QueueIndexes.GetValue(world, static _ => new SharedQueueIndex<Player, TraitPair<ProductionQueue>>(static q => q.Actor.Owner, static q => q.Trait.Info.Type));

		// The chain only narrows the walk: the owner and Enabled are read live per queue, when the caller reaches it.
		public static IEnumerable<ProductionQueue> FindQueues(Player player, string category)
		{
			var world = player.World;
#if CAMEO_DEV_LOGGING
			QueueIndexParity(player, category);
#endif
			foreach (var a in QueueIndexOf(world).OfType(SharedQueues(world), WorldActorStamp.Of(world), player, category))
				if (a.Actor.Owner == player && a.Trait.Enabled)
					yield return a.Trait;
		}

		/// <summary>The player's enabled queues of every type, in the order of the shared array.</summary>
		public static IEnumerable<ProductionQueue> FindEnabledQueues(Player player)
		{
			var world = player.World;
			foreach (var a in QueueIndexOf(world).OfOwner(SharedQueues(world), WorldActorStamp.Of(world), player))
				if (a.Actor.Owner == player && a.Trait.Enabled)
					yield return a.Trait;
		}

#if CAMEO_DEV_LOGGING
		static int queueIndexUses;

		// DEV proof: on every 8th use the chain must give the queues of the full walk it replaces, in the same order. The first check writes one row, a difference always does.
		static void QueueIndexParity(Player player, string category)
		{
			if (queueIndexUses++ % 8 != 0)
				return;

			// The shared list is built before the clock stops: building it is work the release build does too.
			var world = player.World;
			var chain = QueueIndexOf(world).OfType(SharedQueues(world), WorldActorStamp.Of(world), player, category);
			using var check = DevCheckClock.Check();
			var kept = new List<ProductionQueue>();
			foreach (var a in chain)
				if (a.Actor.Owner == player && a.Trait.Enabled)
					kept.Add(a.Trait);

			var full = new List<ProductionQueue>();
			foreach (var a in SharedQueues(world))
				if (a.Actor.Owner == player && a.Trait.Info.Type == category && a.Trait.Enabled)
					full.Add(a.Trait);

			var same = kept.SequenceEqual(full);
			if (!same || queueIndexUses == 1)
				Log.Write("debug", $"UB-SHARED-LISTS-01 {(same ? "ok" : "MISMATCH")} list=queues player={player.InternalName} type={category} kept={kept.Count} fresh={full.Count} tick={world.WorldTick}");
		}
#endif

		// Includes disabled queues because they can still contain previously queued work.
		public static IEnumerable<ProductionQueue> FindAllQueuesIncludingDisabled(Player player)
		{
			foreach (var a in SharedQueues(player.World))
				if (a.Actor.Owner == player)
					yield return a.Trait;
		}

		public static IEnumerable<Actor> GetActorsWithTrait<T>(World world)
		{
			return world.ActorsHavingTrait<T>();
		}

		public static int CountActorsWithNameAndTrait<T>(string actorName, Player owner)
		{
			return owner.World.ActorsHavingTrait<T>().Count(a => a.Owner == owner && a.Info.Name == actorName);
		}

		public static int CountActorByCommonName<TTraitInfo>(ActorIndex.OwnerAndNamesAndTrait<TTraitInfo> actorIndex) where TTraitInfo : ITraitInfoInterface
		{
			return actorIndex.Actors.Count(a => !a.IsDead);
		}

		public static int CountBuildingByCommonName(HashSet<string> buildings, Player owner)
		{
			return GetActorsWithTrait<Building>(owner.World)
				.Count(a => a.Owner == owner && buildings.Contains(a.Info.Name));
		}

		public static List<Actor> FindEnemiesByCommonName(HashSet<string> commonNames, Player player)
		{
			return player.World.Actors.Where(a => !a.IsDead && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy &&
				commonNames.Contains(a.Info.Name)).ToList();
		}

		public static ActorInfo GetInfoByCommonName(HashSet<string> names, Player owner)
		{
			var matches = owner.World.Map.Rules.Actors.Where(k => names.Contains(k.Key)).ToList();
			return matches.Count > 0 ? matches.Random(BotRng.For(owner, nameof(AIUtils))).Value : null;
		}

		// Common-name sets (e.g. HarvesterTypes) are shared across every faction in the mod, so a
		// plain random pick from `names` is overwhelmingly likely to select a type the owner can't
		// currently produce (wrong faction), silently failing the production request. Restrict the
		// pick to types that are actually buildable by one of the owner's current production queues.
		public static ActorInfo GetBuildableInfoByCommonName(HashSet<string> names, Player owner)
		{
			var buildable = owner.World.ActorsWithTrait<ProductionQueue>()
				.Where(a => a.Actor.Owner == owner && a.Trait.Enabled)
				.SelectMany(a => a.Trait.BuildableItems())
				.Where(a => names.Contains(a.Name))
				.Distinct()
				.ToList();

			if (buildable.Count > 0)
				return buildable.Random(BotRng.For(owner, nameof(AIUtils)));

			return GetInfoByCommonName(names, owner);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		public static void BotDebug(string s, params object[] args)
		{
			if (Game.Settings.Debug.BotDebug)
				TextNotificationsManager.Debug(s, args);
		}

		public static bool PathExist(Actor unit, CPos destination, Actor ignoreActor, BlockedByActor blockedByActor = BlockedByActor.Immovable)
		{
			var mobile = unit.TraitOrDefault<Mobile>();
			if (mobile == null)
			{
				// We consider other IMove ignore all blockers
				if (unit.TraitsImplementing<IMove>().Any())
					return true;
				else
					return false;
			}

			if (mobile.PathFinder.FindPathToTargetCell(unit, new List<CPos> { unit.Location }, destination, blockedByActor, ignoreActor: ignoreActor, laneBias: false).Count > 0)
				return true;
			else
				return false;
		}

		// Finds multiple distinct routes between source and target for a given locomotor.
		public static List<List<CPos>> FindDistinctRoutes(
			World world,
			Locomotor locomotor,
			CPos source,
			CPos target,
			int maxRoutes = 3,
			BlockedByActor check = BlockedByActor.None)
		{
			var routes = new List<List<CPos>>();

			var pathFinder = world.WorldActor.TraitOrDefault<PathFinder>();
			if (pathFinder == null)
				return routes;

			var (abstractGraph, abstractDomains) = pathFinder.GetOverlayDataForLocomotor(locomotor, check);
			if (abstractGraph == null || abstractDomains == null)
				return routes;

			var sourceAbstract = FindAbstractNodeForCell(source, abstractGraph, abstractDomains);
			var targetAbstract = FindAbstractNodeForCell(target, abstractGraph, abstractDomains);

			if (sourceAbstract == null || targetAbstract == null)
				return routes;

			if (!abstractDomains.TryGetValue(sourceAbstract.Value, out var sourceDomain) ||
				!abstractDomains.TryGetValue(targetAbstract.Value, out var targetDomain) ||
				sourceDomain != targetDomain)
				return routes;

			var excludedNodes = new HashSet<CPos>();

			for (var i = 0; i < maxRoutes; i++)
			{
				var route = FindAbstractPath(sourceAbstract.Value, targetAbstract.Value, abstractGraph, excludedNodes);
				if (route == null || route.Count == 0)
					break;

				routes.Add(route);

				foreach (var node in route)
				{
					if (node != sourceAbstract.Value
						&& node != targetAbstract.Value
						&& node != route.ElementAtOrDefault(1)
						&& node != route.ElementAtOrDefault(2)
						&& node != route.ElementAtOrDefault(route.Count - 2))
						excludedNodes.Add(node);
				}
			}

			return routes;
		}

		/// <summary>
		/// HARASS-LANES S1 (row raid_lanes_pick): the wide-exclusion variant of <see cref="FindDistinctRoutes"/> for the raid lane set. After each route,
		/// every one of its abstract nodes is excluded from the later searches except those within <paramref name="endRadius"/> abstract steps of either
		/// end (FindDistinctRoutes keeps the first two and the next-to-last node, so its routes leave and arrive the same way). Terrain only by default
		/// (BlockedByActor.None). Stops early when a route excludes nothing new (the next search would only repeat it). FindDistinctRoutes is unchanged.
		/// </summary>
		public static List<List<CPos>> FindDistinctRoutesWide(
			World world,
			Locomotor locomotor,
			CPos source,
			CPos target,
			int maxRoutes,
			int endRadius,
			BlockedByActor check = BlockedByActor.None)
		{
			var routes = new List<List<CPos>>();

			var pathFinder = world.WorldActor.TraitOrDefault<PathFinder>();
			if (pathFinder == null || locomotor == null)
				return routes;

			var (abstractGraph, abstractDomains) = pathFinder.GetOverlayDataForLocomotor(locomotor, check);
			if (abstractGraph == null || abstractDomains == null)
				return routes;

			var sourceAbstract = FindAbstractNodeForCell(source, abstractGraph, abstractDomains);
			var targetAbstract = FindAbstractNodeForCell(target, abstractGraph, abstractDomains);

			if (sourceAbstract == null || targetAbstract == null)
				return routes;

			if (!abstractDomains.TryGetValue(sourceAbstract.Value, out var sourceDomain) ||
				!abstractDomains.TryGetValue(targetAbstract.Value, out var targetDomain) ||
				sourceDomain != targetDomain)
				return routes;

			var radius = Math.Max(0, endRadius);
			var excludedNodes = new HashSet<CPos>();

			for (var i = 0; i < maxRoutes; i++)
			{
				var route = FindAbstractPath(sourceAbstract.Value, targetAbstract.Value, abstractGraph, excludedNodes);
				if (route == null || route.Count == 0)
					break;

				routes.Add(route);

				var added = 0;
				for (var n = 0; n < route.Count; n++)
				{
					if (n <= radius || n >= route.Count - 1 - radius)
						continue;

					if (excludedNodes.Add(route[n]))
						added++;
				}

				if (added == 0)
					break;
			}

			return routes;
		}

		static CPos? FindAbstractNodeForCell(
			CPos cell,
			IReadOnlyDictionary<CPos, List<GraphConnection>> abstractGraph,
			IReadOnlyDictionary<CPos, uint> abstractDomains)
		{
			if (abstractDomains.ContainsKey(cell))
				return cell;

			CPos? nearestNode = null;
			var minDistSq = int.MaxValue;

			foreach (var abstractNode in abstractDomains.Keys)
			{
				var distSq = (abstractNode - cell).LengthSquared;
				if (distSq < minDistSq)
				{
					minDistSq = distSq;
					nearestNode = abstractNode;
				}
			}

			return nearestNode;
		}

		static List<CPos> FindAbstractPath(
			CPos source,
			CPos target,
			IReadOnlyDictionary<CPos, List<GraphConnection>> abstractGraph,
			HashSet<CPos> excludedNodes)
		{
			var openSet = new Dictionary<CPos, PathNode>();
			var closedSet = new HashSet<CPos>();

			var startNode = new PathNode
			{
				Position = source,
				CostFromStart = 0,
				EstimatedTotalCost = Heuristic(source, target),
				Parent = null
			};

			openSet[source] = startNode;

			while (openSet.Count > 0)
			{
				var current = openSet.Values.MinBy(n => n.EstimatedTotalCost);
				if (current == null)
					break;

				if (current.Position == target)
					return ReconstructPath(current);

				openSet.Remove(current.Position);
				closedSet.Add(current.Position);

				if (!abstractGraph.TryGetValue(current.Position, out var connections))
					continue;

				foreach (var connection in connections)
				{
					var neighbor = connection.Destination;

					if (closedSet.Contains(neighbor) || (excludedNodes.Contains(neighbor) && neighbor != target))
						continue;

					var newCost = current.CostFromStart + connection.Cost;

					if (!openSet.TryGetValue(neighbor, out var neighborNode))
					{
						neighborNode = new PathNode
						{
							Position = neighbor,
							CostFromStart = newCost,
							EstimatedTotalCost = newCost + Heuristic(neighbor, target),
							Parent = current
						};
						openSet[neighbor] = neighborNode;
					}
					else if (newCost < neighborNode.CostFromStart)
					{
						neighborNode.CostFromStart = newCost;
						neighborNode.EstimatedTotalCost = newCost + Heuristic(neighbor, target);
						neighborNode.Parent = current;
					}
				}
			}

			return null;
		}

		static List<CPos> ReconstructPath(PathNode targetNode)
		{
			var path = new List<CPos>();
			var current = targetNode;

			while (current != null)
			{
				path.Add(current.Position);
				current = current.Parent;
			}

			path.Reverse();
			return path;
		}

		static int Heuristic(CPos from, CPos to)
		{
			var delta = from - to;
			return Math.Abs(delta.X) + Math.Abs(delta.Y);
		}

		class PathNode
		{
			public CPos Position;
			public int CostFromStart;
			public int EstimatedTotalCost;
			public PathNode Parent;
		}
	}
}
