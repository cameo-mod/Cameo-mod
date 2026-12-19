#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("BOT-WORLD-MODEL-01 step 3 (S3a, layer L0): the static transport topology of the map, built once while the map loads: ground landmass and naval region",
		"per cell, and every shore pair between them. Terrain only (public map knowledge), so it is fog honest. A transport planner without its own map reads it",
		"through IBotTransportTopology. Built only when the switch is on and at least one bot plays.")]
	public class BotTransportTopologyInfo : TraitInfo
	{
		[Desc("BOT-WORLD-MODEL-01 step 3 switch (row transport_topology): off = nothing is built and Ready stays false.")]
		public readonly bool TransportTopology01 = false;

		[ActorReference]
		[Desc("An actor whose Mobile locomotor defines ground passability (a terrain type the locomotor has a speed for is ground). Keep equal to the Frans strategic map's probe.")]
		public readonly string GroundProbeActorType = null;

		[ActorReference]
		[Desc("An actor whose Mobile locomotor defines naval passability. Keep equal to the Frans strategic map's probe.")]
		public readonly string NavalProbeActorType = null;

		public override object Create(ActorInitializer init) { return new BotTransportTopology(this); }
	}

	public sealed class BotTransportTopology : IBotTransportTopology, IWorldLoaded
	{
		readonly BotTransportTopologyInfo info;
		World world;
		TransportTopologyCore core;

		public BotTransportTopology(BotTransportTopologyInfo info)
		{
			this.info = info;
		}

		public bool Ready => core != null;

		// Static terrain: built once, never rebuilt in S3a (a terrain-change rebuild is S3b).
		public int Generation => core != null ? 1 : 0;

		/// <summary>Build time of the one load-time pass, for the DEV log and the benchmark line. 0 when nothing was built.</summary>
		public double BuildMilliseconds { get; private set; }

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			world = w;
			if (!info.TransportTopology01 || !w.Players.Any(p => p.IsBot))
				return;

			var ground = ProbeLocomotor(w, info.GroundProbeActorType);
			var naval = ProbeLocomotor(w, info.NavalProbeActorType);
			if (ground == null || naval == null)
				return;

			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			var map = w.Map;
			var groundCells = new List<CPos>();
			var navalCells = new List<CPos>();
			foreach (var cell in map.AllCells)
			{
				if (!map.Contains(cell))
					continue;

				var terrainType = map.GetTerrainInfo(cell).Type;
				if (ground.TerrainSpeeds.ContainsKey(terrainType))
					groundCells.Add(cell);

				if (naval.TerrainSpeeds.ContainsKey(terrainType))
					navalCells.Add(cell);
			}

			Func<CPos, int> heightOf = map.Grid.MaximumTerrainHeight > 0 ? c => map.Height[c] : null;
			core = TransportTopologyCore.Build(groundCells, navalCells, heightOf);
			BuildMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(w))
				Log.Write("debug", $"TRANSPORT-TOPOLOGY built at load: ms={BuildMilliseconds:F1} landmasses={core.LandmassCount} naval_regions={core.NavalRegionCount} shore_pairs={core.ShoreAccess.Count}");
#endif
		}

		static LocomotorInfo ProbeLocomotor(World w, string actorType)
		{
			if (string.IsNullOrWhiteSpace(actorType) || !w.Map.Rules.Actors.TryGetValue(actorType, out var actorInfo))
				return null;

			return actorInfo.TraitInfoOrDefault<MobileInfo>()?.LocomotorInfo;
		}

		public bool TryGetGroundLandmassId(CPos cell, out int landmassId)
		{
			landmassId = 0;
			return core != null && core.TryGetGroundLandmassId(cell, out landmassId);
		}

		public bool TryGetNavalRegionId(CPos cell, out int navalRegionId)
		{
			navalRegionId = 0;
			return core != null && core.TryGetNavalRegionId(cell, out navalRegionId);
		}

		public IReadOnlyList<BotShoreAccess> ShoreAccess => core != null ? core.ShoreAccess : Array.Empty<BotShoreAccess>();

		public IReadOnlyList<BotShoreAccess> ShoreAccessOf(int groundLandmassId) => core != null ? core.ShoreAccessOf(groundLandmassId) : Array.Empty<BotShoreAccess>();

		public bool IsShorePair(CPos groundCell, CPos navalCell) => core != null && core.IsShorePair(groundCell, navalCell);

		// Hash-set membership over the annulus cells, in (X, Y) order (fixed, so a caller's distance sort needs no tie-break).
		public IEnumerable<CPos> HandoffNavalCellsNear(CPos cell, int radius)
		{
			if (core == null || radius <= 0)
				return Enumerable.Empty<CPos>();

			return core.HandoffNavalCellsAmong(world.Map.FindTilesInAnnulus(cell, 1, radius));
		}
	}
}
