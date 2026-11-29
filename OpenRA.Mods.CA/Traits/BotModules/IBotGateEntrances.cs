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
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TEAM-CLUSTER-01 slice team_pincer: the seam between the squad manager and the gate tables (DEF-LANES P3b: LaneGraph, LaneReach, LaneRoutes).
	/// The squad manager must not know who keeps the tables; the module that owns them implements this on the player actor. Everything comes from
	/// the public map topology and the bot's own fog memory. PROVISIONAL until the wiring commit: the P3b tables are on another branch today.
	/// </summary>
	public interface IBotGateEntrances
	{
		/// <summary>False while the tables of the present topology generation are still being built: the caller keeps the old behaviour.</summary>
		bool GatesReady { get; }

		/// <summary>The middle cells of the gates into the zone set that holds <paramref name="target"/>, in gate key order. Empty = none known.</summary>
		IReadOnlyList<CPos> EntrancesOf(CPos target);

		/// <summary>Travel in cells on the zone graph from a cell to an entrance of that target; int.MaxValue = unreachable.</summary>
		int TravelCells(CPos from, CPos entrance);

		/// <summary>
		/// A staging cell for the entrance: <paramref name="hops"/> zones before it on the route from <paramref name="from"/>, outside the reach and
		/// sight of every remembered enemy defence. <paramref name="accept"/> (may be null) is the caller's own test of a cell and runs INSIDE the
		/// bounded search: a hidden cell the caller cannot use does not end it. Null = no cell passes (note 03 D3 decides what the prong does then).
		/// </summary>
		CPos? StagingCell(CPos from, CPos entrance, int hops, Func<CPos, bool> accept);
	}
}
