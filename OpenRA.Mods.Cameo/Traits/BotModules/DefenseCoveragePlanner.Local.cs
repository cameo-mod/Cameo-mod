#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class DefenseCoveragePlanner : IBotSiteDefenseAdvisor
	{
		const int EdgeSectors = 8;
		const int LocalRadius = 12;
		const int WideRadius = 20;
		const int FootprintLimit = 512;
		AblationLatch ablateLocal;

		CPos? IBotSiteDefenseAdvisor.ChooseReleasedDefense(ActorInfo defense, bool antiAir, CPos anchor, Func<CPos, bool> canPlace)
		{
			// Widening releases the cell restriction, never the request to another player's lane.
			var previous = skipAllyLane;
			skipAllyLane = true;
			try
			{
				return ChooseWithBudget(defense, antiAir, anchor, canPlace, true,
					Math.Max(1, Info.MaxCandidates - 2 * (Info.MaxCandidates / 5)));
			}
			finally
			{
				skipAllyLane = previous;
			}
		}

		int entryWeight;
		int secondSide;
		int expansionUrgency;
		Locomotor[] entryMovers;
		readonly Dictionary<CPos, CPos?[]> edgeCache = new();
		readonly Queue<(CPos Victim, CPos Source, int Tick)> sightings = new();
#if CAMEO_DEV_LOGGING
		int localReleases;
		int edgeRebuilds;
#endif

		public static bool LocalEnabled(bool enabled, bool replay, string botType) =>
			enabled && !replay && !string.Equals(botType, "classic", StringComparison.OrdinalIgnoreCase);

		bool LocalSites => Info.LocalDefenseSites && LocalEnabled(LanesArmed && !ablateLocal.Off(player, AblationIds.DefLaneLocal01),
			world.IsReplay, player.BotType);

		bool IBotSiteDefenseAdvisor.UseLocalSites => LocalSites;

		public static bool UseObservation(bool seen, bool shadow) => seen && !shadow;

		void ObserveLocal(CPos victim, CPos source, int tick)
		{
			if (sightings.Count == 32)
				sightings.Dequeue();
			sightings.Enqueue((victim, source, tick));
		}

		static int Sector(CPos center, CPos cell)
		{
			var delta = cell - center;
			return DefenseLanes.Bucket(delta.X, delta.Y, EdgeSectors);
		}

		public static bool InSite(CPos cell, CPos anchor, IReadOnlyList<CPos> yards, int radius)
		{
			var distance = (cell - anchor).LengthSquared;
			if (distance > radius * radius)
				return false;

			for (var i = 0; i < yards.Count; i++)
			{
				// Yard locations and deployment targets can differ by a footprint offset.
				if ((yards[i] - anchor).LengthSquared > 4 && (cell - yards[i]).LengthSquared < distance)
					return false;
			}

			return true;
		}

		CPos[] YardCells(BaseBuilderBotModuleCA builder) =>
			buildings.Where(b => b.Owner == player && b.IsInWorld && !b.IsDead
				&& builder.Info.ConstructionYardTypes.Contains(b.Info.Name)).Select(b => b.Location).ToArray();

		// Only the queried front is rebuilt. The cell bound also limits very long crawl chains.
		CPos?[] Boundary(CPos anchor, CPos[] yards)
		{
			if (edgeCache.TryGetValue(anchor, out var cached))
				return cached;

			var result = new CPos?[EdgeSectors];
			var distances = new int[EdgeSectors];
			var left = FootprintLimit;
			foreach (var b in buildings.OrderBy(a => a.ActorID))
			{
				if (left <= 0)
					break;
				if (b.Owner != player || !b.IsInWorld || b.IsDead || !InSite(b.Location, anchor, yards, LocalRadius))
					continue;

				foreach (var cell in b.Info.TraitInfo<BuildingInfo>().Tiles(b.Location))
				{
					if (--left < 0)
						break;

					var sector = Sector(anchor, cell);
					distances[sector] = Math.Max(distances[sector], (cell - anchor).LengthSquared);
				}
			}

			entryMovers ??= world.WorldActor.TraitsImplementing<Locomotor>().ToArray();
			for (var i = 0; i < EdgeSectors; i++)
			{
				var radius = Math.Max(3, (int)Math.Ceiling(Math.Sqrt(distances[i])) + 2);
				var (dx, dy) = DefenseLanes.Direction(i, EdgeSectors, radius);
				var entry = anchor + new CVec(dx, dy);
				if (world.Map.Contains(entry) && InSite(entry, anchor, yards, WideRadius)
					&& entryMovers.Any(m => m.MovementCostForCell(entry) != PathGraph.MovementCostForUnreachableCell))
					result[i] = entry;
			}

			if (edgeCache.Count >= 32)
				edgeCache.Clear();
#if CAMEO_DEV_LOGGING
			edgeRebuilds++;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"DEF-LOCAL edge {anchor} rebuild={edgeRebuilds} cells={FootprintLimit - Math.Max(0, left)}");
#endif
			return edgeCache[anchor] = result;
		}

		readonly record struct Entry(CPos Cell, int Weight);

		Entry[] Entries(CPos anchor, CPos[] yards, IReadOnlyCollection<string> roles,
			Dictionary<string, List<(CPos Center, int Range)>> byRole, bool expansion)
		{
			var edges = Boundary(anchor, yards);
			var pressure = new int[EdgeSectors];
			foreach (var hit in sightings)
			{
				var age = world.WorldTick - hit.Tick;
				if (age >= 1500 || !InSite(hit.Victim, anchor, yards, WideRadius))
					continue;

				pressure[Sector(anchor, hit.Source)] += 1 + (1500 - age) / 250;
			}

			// EARLY-DEF-SET-01: before any hit on the main base, the ground way from the nearest possible enemy start weighs like seen pressure.
			if (!expansion && pressure.All(p => p == 0) && EarlyWayCell() is CPos way)
				pressure[Sector(anchor, way)] = EarlyWayPressure;

			var peak = pressure.Max();
			var entries = new List<Entry>();
			for (var i = 0; i < edges.Length; i++)
			{
				if (edges[i] is not CPos cell || roles.All(role => byRole.TryGetValue(role, out var defenses) && Covered(cell, defenses)))
					continue;

				var weight = entryWeight * (1 + pressure[i]);
				if (pressure[i] < peak)
					weight = weight * secondSide / 100;
				if (expansion)
					weight = weight * expansionUrgency / 100;
				entries.Add(new Entry(cell, weight));
			}

			return entries.ToArray();
		}

		public static int EntryValue(int intercept, int edge) =>
			(intercept > 0 ? 1000 : 0) + intercept + edge;

		static int EntryScore(CPos cell, int range, Entry[] entries)
		{
			var score = 0;
			foreach (var entry in entries)
				if ((entry.Cell - cell).LengthSquared <= range * range)
					score += entry.Weight;
			return score;
		}

		CPos? IBotSiteDefenseAdvisor.ChooseSiteDefense(ActorInfo defense, bool antiAir, DefenseSiteKind kind,
			CPos anchor, Func<CPos, bool> canPlace, int cursor)
		{
			proposal = null;
			baseBuilders ??= player.PlayerActor.TraitsImplementing<BaseBuilderBotModuleCA>().ToArray();
			var builder = baseBuilders.FirstOrDefault(b => b.IsTraitEnabled());
			var range = MaxRangeCells(defense);
			if (builder != null && range > 0)
			{
				DrainLaneFeed();
				RefreshLaneKnobs();
				specialties ??= BotUnitRoles.BuildDefenceSpecialties(world.Map.Rules);
				var roles = RolesOf(specialties, defense.Name, antiAir);
				var existing = new Dictionary<string, List<(CPos Center, int Range)>>();
				foreach (var b in buildings)
				{
					if (b.Owner != player || !b.IsInWorld || b.IsDead || !b.Info.HasTraitInfo<AttackBaseInfo>())
						continue;

					foreach (var role in RolesOf(specialties, b.Info.Name, builder.Info.AntiAirTypes.Contains(b.Info.Name)))
					{
						if (!existing.TryGetValue(role, out var list))
							existing[role] = list = new List<(CPos, int)>();
						list.Add((b.Location, MaxRangeCells(b.Info)));
					}
				}

				var yards = YardCells(builder);
				var entries = Entries(anchor, yards, roles, existing, kind == DefenseSiteKind.DeployedYard);
				// Spend at most two fifths here. The released advisor keeps the rest.
				var budget = Math.Max(0, Info.MaxCandidates) / 5;
				for (var step = 0; step < 2; step++)
				{
					var radius = step == 0 ? LocalRadius : WideRadius;
					var cells = world.Map.FindTilesInAnnulus(anchor, step == 0 ? 1 : LocalRadius, radius).ToArray();
					CPos? best = null;
					var bestScore = int.MinValue;
					var remaining = budget;
					void Consider(CPos cell)
					{
						if (remaining <= 0 || !InSite(cell, anchor, yards, radius) || !world.Map.Contains(cell))
							return;
						remaining--;
						if (!canPlace(cell))
							return;

						var intercept = EntryScore(cell, range, entries);
						var score = EntryValue(intercept, Edgeness(cell, anchor, radius));
						if (score > bestScore)
						{
							bestScore = score;
							best = cell;
						}
					}

					for (var index = 0; index < entries.Length; index++)
						Consider(entries[(cursor % entries.Length + index) % entries.Length].Cell);
					var stride = Math.Max(1, cells.Length / Math.Max(1, remaining));
					for (var i = 0; i < cells.Length && remaining > 0; i += stride)
						Consider(cells[(cursor % cells.Length + i) % cells.Length]);

					if (best.HasValue)
					{
						if (lanes != null)
						{
							lanes.Decay(world.WorldTick, laneDecay, Info.LaneDecayIntervalTicks);
							var target = lanes.Heaviest();
							if (target >= 0)
								Propose(defense, best.Value, anchor, entries, target, null);
						}

						return best;
					}
				}
			}

#if CAMEO_DEV_LOGGING
			localReleases++;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"DEF-LOCAL release={localReleases} kind={kind} site={anchor} reason=no_legal_sample tick={world.WorldTick}");
#endif
			return null;
		}
	}
}
