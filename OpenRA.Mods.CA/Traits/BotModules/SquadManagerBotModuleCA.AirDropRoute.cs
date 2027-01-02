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
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class DropLegCA
	{
		public static bool WaitLoaded(int aborts, bool alarm) => aborts > 0 && aborts < 3 && !alarm;

		// Check both sides of each half-cell crossing. A waypoint pair never licenses an unchecked diagonal.
		public static bool Clear(CPos from, CPos to, Func<CPos, int> cost, bool escaping = false)
		{
			var dx = to.X - from.X;
			var dy = to.Y - from.Y;
			var count = Math.Max(Math.Abs(dx), Math.Abs(dy));
			if (!escaping && cost(from) != 0)
				return false;
			var clear = !escaping || cost(from) == 0;
			int Floor(int v) => v >= 0 ? v / count : -((-v + count - 1) / count);
			for (var i = 1; i <= count; i++)
			{
				var x = from.X * count + dx * i;
				var y = from.Y * count + dy * i;
				var low = new CPos(Floor(x), Floor(y));
				var high = new CPos(-Floor(-x), -Floor(-y));
				var blocked = cost(low) != 0 || (low != high && cost(high) != 0);
				if (blocked && clear)
					return false;
				clear |= !blocked;
			}

			return clear;
		}
	}

	public partial class SquadManagerBotModuleCA
	{
		const string DropCaller = "air_drop_raid_01";
		static readonly CVec[] DropOffsets =
		[
			new(1, 0), new(1, 1), new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1), new(0, -1), new(1, -1)
		];

		readonly Dictionary<CPos, int> dropCosts = [];
		readonly List<(CPos Cell, int Range)> dropAA = [];
		IBotRegionThreatProvider dropRegions;
		Func<CPos, bool> dropLethal;
		Locomotor dropScale;

		bool DropIntel()
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("drop_intel");
#endif
			dropCosts.Clear();
			dropAA.Clear();
			dropRegions = threatProviders.FirstOrDefault(p => p.IsTraitEnabled() && p.RememberedAntiAir(initialBaseCenter) >= 0);
			if (dropRegions == null)
				return false;

			dropLethal = Player.PlayerActor.TraitsImplementing<IBotKnownLethalRoute>().FirstEnabledTraitOrDefault()?.KnownLethalRoute(null, 0);
			foreach (var provider in defenceProviders)
				if (provider.IsTraitEnabled())
					foreach (var defence in provider.RememberedDefences())
						if (defence.Observed != null && BotUnitProfiles.Get(World.Map.Rules, defence.Observed).Weapons.Any(w => w.CanTarget(AirTargetTypes)))
							dropAA.Add((defence.Cell, defence.MaxRangeCells + 1));

			var obs = ArmedTeamObservation(Info.UseTeamVisibleEnemyScan, false);
			if (obs != null)
				foreach (var unit in obs.VisibleEnemies)
				{
					if (!obs.IsVisibleTo(unit, Player) || !unit.IsInWorld || unit.IsDead || Player.RelationshipWith(unit.Owner) != PlayerRelationship.Enemy)
						continue;

					if (DisguiseFools(unit, Player.PlayerActor))
						continue;
					var profile = BotUnitProfiles.Get(World.Map.Rules, unit.Info);
					if (profile.Weapons.Any(w => w.CanTarget(AirTargetTypes)))
						dropAA.Add((unit.Location, 1 + (profile.MaxRange.Length + 1023) / 1024));
				}

			dropAir.Prepare(dropAA, World.Map.MapSize.Width + World.Map.MapSize.Height + 2);
			return true;
		}

		int DropCost(CPos cell)
		{
			if (dropCosts.TryGetValue(cell, out var saved))
				return saved;

			var value = World.Map.Contains(cell) ? dropRegions.RememberedAntiAir(cell) : -1;
			if (value == 0 && dropAir.Threat(cell))
				value = 1;

			dropCosts[cell] = value;
			return value;
		}

		IReadOnlyList<CPos> DropFlight(CPos start, CPos goal, bool escape)
		{
			// PathSearch uses the minimum terrain price for its heuristic only. The sparse graph
			// has no terrain, passability, height, bridge or ground-threat filter.
			dropScale ??= World.WorldActor.TraitsImplementing<Locomotor>().FirstOrDefault(l => l.Info.TerrainSpeeds.Count != 0);
			if (dropScale == null || DropCost(goal) != 0)
				return null;
			var unit = Math.Max(1, (int)dropScale.Info.TerrainSpeeds.Values.Min(v => v.Cost));
			List<CPos> Search(Func<CPos, int> cost)
			{
				List<GraphConnection> Edges(CPos p)
				{
					var result = new List<GraphConnection>(9);
					void Offer(CPos q)
					{
						if (!World.Map.Contains(q) || !DropLegCA.Clear(p, q, cost, escape && p == start))
							return;
						var x = Math.Abs(q.X - p.X);
						var y = Math.Abs(q.Y - p.Y);
						result.Add(new GraphConnection(q, unit * (10 * Math.Max(x, y) + 4 * Math.Min(x, y)) / 10));
					}

					if ((p - goal).LengthSquared <= 128)
						Offer(goal);
					foreach (var d in DropOffsets)
					{
						var q = p + d * 8;
						if (q != goal)
							Offer(q);
					}

					return result;
				}

				using var search = PathSearch.ToTargetCellOverGraph(Edges, dropScale, start, goal, 128);
				return search.FindPath();
			}

			var result = SafeRouteCA.For(Player).Find(new SafeRouteCA.Request(World.WorldTick, DropCaller, 0, 1, 2000,
				DropCost, Search, NormalizeFrom: start, CountDistinct: true));
			return result.Status == SafeRouteCA.Status.Found && result.Path[^1] == goal ? result.Path : null;
		}

		bool Landing(ActorInfo type, CPos cell, CPos target)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("drop_landing");
#endif
			if (dropLethal == null || !World.Map.Contains(cell) || !Player.Shroud.IsExplored(cell) ||
				DropCost(cell) != 0 || dropLethal(cell) ||
				!type.TraitInfo<AircraftInfo>().LandableTerrainTypes.Contains(World.Map.GetTerrainInfo(cell).Type))
				return false;


			if (landingType != type || landingCell != cell || landingTarget != target)
			{
				ForgetLanding();
				landingType = type;
				landingCell = cell;
				landingTarget = target;
			}

			return CheckLandingPaths(type, cell, target);
		}

		bool CheckLandingPaths(ActorInfo type, CPos cell, CPos target)
		{
#if CAMEO_DEV_LOGGING
			using var measured = SmartCost.Span("landing");
#endif
			landingLastTick = World.WorldTick;
			landingPending = false;
			var finder = World.WorldActor.Trait<IPathFinder>();
			var movers = new HashSet<string>(StringComparer.Ordinal);
			foreach (var passenger in type.TraitInfos<CargoInfo>().SelectMany(c => c.InitialUnits))
			{
				if (!World.Map.Rules.Actors.TryGetValue(passenger.ToLowerInvariant(), out var actor) ||
					actor.TraitInfoOrDefault<MobileInfo>()?.Locomotor is not string name)
					return false;
				if (!movers.Add(name))
					continue;

				var loco = World.WorldActor.TraitsImplementing<Locomotor>().FirstOrDefault(l => l.Info.Name == name);
				bool Stand(CPos p) => World.Map.Contains(p) && Player.Shroud.IsExplored(p) &&
					loco.MovementCostForCell(p) != PathGraph.MovementCostForUnreachableCell && !dropLethal(p);
				bool Reaches(CPos center, int step)
				{
					foreach (var offset in DropOffsets)
					{
						var end = center + offset * step;
						if (Stand(end) && LandingProbe(finder, loco, end))
							return true;
						if (landingPending)
							return false;
					}

					return false;
				}

				if (loco == null || !Stand(cell) || !Reaches(cell, 1) || !Reaches(target, 2))
					return false;
			}

			return movers.Count > 0;
		}
	}
}
