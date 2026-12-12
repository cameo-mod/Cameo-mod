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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 2 (row bwm_team_regions): the roll-up of an enemy's remembered records into per-region values, lifted out of MasterAiBotModule.BuildRegions so the
	/// per-bot path and the team board run the SAME code (the only input that differs is who sees a region centre now: the bot, or any living team member). Pure: no world, no player.
	/// </summary>
	internal static class RegionRollup
	{
		/// <summary>One region array for <paramref name="observed"/> (taken in actor-id order). A region with no record whose centre is visible is still an observation (EverSeen, LastSeenTick = tick).</summary>
		public static RegionMemory.Region[] Build(RegionMemory regions, IEnumerable<ObservedActor> observed, Func<CPos, bool> centreVisible, int tick)
		{
			var cells = new RegionMemory.Region[regions.CellCount];
			foreach (var actor in observed.OrderBy(a => a.ActorID))
			{
				var index = regions.IndexOf(actor.Location);
				if (index < 0 || index >= cells.Length)
					continue;   // zone-backed: a sighting beyond every zone (deep water, off-map) has no memory

				var region = cells[index] ??= new RegionMemory.Region();
				if (actor.Combat)
					region.ArmyValue += actor.Value;
				if (actor.Defence)
					region.DefenceValue += actor.Value;
				if (actor.AntiAir)
					region.AntiAirValue += actor.Value;
				if (actor.Harvester || actor.Refinery)
					region.EconomyValue += actor.Value;
				if (actor.Production || actor.Tech)
					region.ProductionTechValue += actor.Value;
				region.EverSeen = true;
				if (actor.LastSeenTick > region.LastSeenTick)
					region.LastSeenTick = actor.LastSeenTick;
			}

			for (var i = 0; i < cells.Length; i++)
			{
				if (cells[i] == null)
				{
					// A visible region with no observed actors is still an observation: stamp it so scout staleness ordering doesn't treat it as never-seen.
					if (centreVisible(regions.CenterOf(i)))
						cells[i] = new RegionMemory.Region { EverSeen = true, LastSeenTick = tick };
				}
				else if (!cells[i].EverSeen && centreVisible(regions.CenterOf(i)))
					cells[i].EverSeen = true;
			}

			return cells;
		}

		/// <summary>A copy of one region (the bot stamps its own failed-siege counts on a copy, never on the team's shared one).</summary>
		public static RegionMemory.Region Clone(RegionMemory.Region r) => r == null ? null : new RegionMemory.Region
		{
			ArmyValue = r.ArmyValue,
			DefenceValue = r.DefenceValue,
			AntiAirValue = r.AntiAirValue,
			EconomyValue = r.EconomyValue,
			ProductionTechValue = r.ProductionTechValue,
			LastSeenTick = r.LastSeenTick,
			EverSeen = r.EverSeen,
			FailedSiegeCount = r.FailedSiegeCount,
			LastFailedSiegeTick = r.LastFailedSiegeTick,
		};

		/// <summary>The number of regions whose remembered values (not the failed-siege stamps) differ between two arrays of one index space.</summary>
		public static int Differences(RegionMemory.Region[] a, RegionMemory.Region[] b)
		{
			var diff = 0;
			var n = Math.Max(a.Length, b.Length);
			for (var i = 0; i < n; i++)
			{
				var x = i < a.Length ? a[i] : null;
				var y = i < b.Length ? b[i] : null;
				if (x == null && y == null)
					continue;

				if (x == null || y == null || x.ArmyValue != y.ArmyValue || x.DefenceValue != y.DefenceValue || x.AntiAirValue != y.AntiAirValue
					|| x.EconomyValue != y.EconomyValue || x.ProductionTechValue != y.ProductionTechValue || x.LastSeenTick != y.LastSeenTick || x.EverSeen != y.EverSeen)
					diff++;
			}

			return diff;
		}
	}

	/// <summary>
	/// F1 (Fable review of 13757d86): the cache of one enemy's shared roll-up. It is valid for one pass generation AND one index space: the grid or the very topology OBJECT the memory runs on (by reference,
	/// since each bot holds its own topology with its own counters), that topology's generation, the cell count and the cell size. Pure.
	/// </summary>
	internal sealed class RegionRollupCache
	{
		int generation = -1;
		object zoneSource;
		int zoneGeneration;
		int cellCount;
		int cellSize;
		RegionMemory.Region[] regions;

		/// <summary>Roll-ups built (a miss) and served from the cache (a hit), for the DEV totals line.</summary>
		public int Built { get; private set; }
		public int Shared { get; private set; }

		public RegionMemory.Region[] Get(int passGeneration, RegionMemory space, Func<RegionMemory.Region[]> build)
		{
			var source = space.ZoneSource;
			var zoneGen = space.Generation;
			if (regions != null && generation == passGeneration && ReferenceEquals(zoneSource, source) && zoneGeneration == zoneGen
				&& cellCount == space.CellCount && cellSize == space.CellSize)
			{
				Shared++;
				return regions;
			}

			regions = build();
			generation = passGeneration;
			zoneSource = source;
			zoneGeneration = zoneGen;
			cellCount = space.CellCount;
			cellSize = space.CellSize;
			Built++;
			return regions;
		}
	}
}
