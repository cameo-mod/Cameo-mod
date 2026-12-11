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

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>One shore pair: a ground cell of a landmass and an adjacent (8 neighbours) cell of a naval region, where a landing craft and its passenger can meet.</summary>
	public readonly record struct BotShoreAccess(int GroundLandmassId, int NavalRegionId, CPos GroundCell, CPos NavalCell);

	/// <summary>
	/// BOT-WORLD-MODEL-01 step 3 (S3a, design 04 section 4.1): the static transport topology a transport planner needs, and nothing more. Ground landmass id and naval region id
	/// per cell, and the shore pairs between them. It is public map knowledge (terrain only, no actor, no enemy fact), so it is fog-honest by construction.
	/// A planner compares ids only for equality; the numbers of two providers need not match. Every route is still validated by the native pathfinder: a wrong answer here
	/// gives "no plan", never a bad order.
	/// </summary>
	public interface IBotTransportTopology
	{
		/// <summary>The topology is built. False = the reader treats it as absent.</summary>
		bool Ready { get; }

		/// <summary>Changes when any answer may have changed (a reader's cache key).</summary>
		int Generation { get; }

		bool TryGetGroundLandmassId(CPos cell, out int landmassId);
		bool TryGetNavalRegionId(CPos cell, out int navalRegionId);

		/// <summary>Every shore pair, ordered by landmass id, naval region id, naval cell (X, Y), ground cell (X, Y).</summary>
		IReadOnlyList<BotShoreAccess> ShoreAccess { get; }

		/// <summary>The shore pairs of one landmass, ordered by naval region id, naval cell (X, Y), ground cell (X, Y). Empty when the landmass has none.</summary>
		IReadOnlyList<BotShoreAccess> ShoreAccessOf(int groundLandmassId);

		/// <summary>Exact membership in the full pair set.</summary>
		bool IsShorePair(CPos groundCell, CPos navalCell);

		/// <summary>The naval cells of shore pairs within the annulus 1..radius of the cell. The order is the provider's own and fixed (a caller may sort without a tie-break).</summary>
		IEnumerable<CPos> HandoffNavalCellsNear(CPos cell, int radius);
	}
}
