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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Fransbot.Traits
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 3 (S3a, design 04 section 4.3): the live Frans strategic map seen through the narrow transport contract. Every answer is the
	/// Frans map's own answer, in the Frans map's own order, so a bot that runs the Frans map (fransbot) plans exactly as it did when the transport commander
	/// read the service directly. The converted lists are cached per TerrainKnowledgeVersion; the radius query keeps the old walk and its order.
	/// </summary>
	public sealed class FransTransportTopologyAdapter : IBotTransportTopology
	{
		readonly World world;
		readonly IFransStrategicMapService map;
		readonly Dictionary<int, BotShoreAccess[]> byLandmass = [];
		BotShoreAccess[] all;
		int cachedVersion = int.MinValue;
		IReadOnlyList<FransGroundShoreAccess> cachedSource;
		int generation;

		public FransTransportTopologyAdapter(World world, IFransStrategicMapService map)
		{
			this.world = world;
			this.map = map;
		}

		/// <summary>The service this adapter reads (the transport commander keeps one adapter per mounted service).</summary>
		public IFransStrategicMapService Source => map;

		public bool Ready => true;

		/// <summary>The adapter's own counter: it grows whenever the Frans version OR the handoff array changed, so it never repeats for different lists.
		/// It changes at least as often as TerrainKnowledgeVersion did, so a reader's cache is cleared at every point it was cleared before, and also after a full reset.</summary>
		public int Generation
		{
			get
			{
				DropStaleCache();
				return generation;
			}
		}


		public bool TryGetGroundLandmassId(CPos cell, out int landmassId) => map.TryGetGroundLandmassId(cell, out landmassId);
		public bool TryGetNavalRegionId(CPos cell, out int navalRegionId) => map.TryGetNavalRegionId(cell, out navalRegionId);
		public bool IsShorePair(CPos groundCell, CPos navalCell) => map.IsAmphibiousHandoff(groundCell, navalCell);

		static BotShoreAccess[] Convert(IReadOnlyList<FransGroundShoreAccess> source)
		{
			var result = new BotShoreAccess[source.Count];
			for (var i = 0; i < result.Length; i++)
				result[i] = new BotShoreAccess(source[i].GroundLandmassId, source[i].NavalRegionId, source[i].GroundCell, source[i].NavalCell);

			return result;
		}

		// The Frans version is not monotonic: a full terrain reset sets it to 0 and the next rebuild makes it 1 again, so the version alone can repeat with
		// different lists (Sonnet review e8bf21ca S1). Every rebuild assigns a new handoff array, so the array reference is the second key.
		void DropStaleCache()
		{
			var version = map.TerrainKnowledgeVersion;
			var source = map.AmphibiousHandoffs;
			if (version == cachedVersion && ReferenceEquals(source, cachedSource))
				return;

			cachedVersion = version;
			cachedSource = source;
			generation++;
			all = null;
			byLandmass.Clear();
		}

		public IReadOnlyList<BotShoreAccess> ShoreAccess
		{
			get
			{
				DropStaleCache();
				return all ??= Convert(map.AmphibiousHandoffs);
			}
		}

		public IReadOnlyList<BotShoreAccess> ShoreAccessOf(int groundLandmassId)
		{
			DropStaleCache();
			if (!byLandmass.TryGetValue(groundLandmassId, out var access))
				byLandmass[groundLandmassId] = access = Convert(map.GetGroundShoreAccess(groundLandmassId));

			return access;
		}

		// The walk the transport commander did itself before S3a (AmphibiousHandoffCellsNear): same source list, same Distinct, same filter, same order.
		public IEnumerable<CPos> HandoffNavalCellsNear(CPos cell, int radius)
		{
			if (radius <= 0)
				return Enumerable.Empty<CPos>();

			var nearby = world.Map.FindTilesInAnnulus(cell, 1, radius).ToHashSet();
			return map.AmphibiousHandoffs
				.Select(handoff => handoff.NavalCell)
				.Distinct()
				.Where(nearby.Contains);
		}
	}
}
