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
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// T7 (PLAYTEST_D_PICK_HELPERS_FIX_DESIGN_03_DELTA): the pick paths read the shared production census, never the player's own ProductionQueue list
	/// (in a hybrid game that list holds the building queues and answered "nothing buildable" for every unit). A missing census is Unavailable (fail closed,
	/// no legacy read). A pick cache is stamped for a non-null pick in any state and for a null only on a Complete census (a null from partial data is recomputed on the next call).
	/// Owner: Sonnet.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		IBotProductionCensus census;
		bool censusResolved;
		readonly List<CensusCandidate> censusScratch = new();

		IBotProductionCensus Census
		{
			get
			{
				if (!censusResolved)
				{
					censusResolved = true;
					census = Player.PlayerActor.TraitOrDefault<IBotProductionCensus>();
				}

				return census;
			}
		}

		/// <summary>The cheapest census candidate passing <paramref name="filter"/> (ties by ordinal name), and what the caller may conclude from an empty result.</summary>
		CensusPickResult CensusCheapest(Func<ActorInfo, bool> filter, Func<ActorInfo, int> cost) =>
			ProductionCensusPick.Cheapest(Census, filter, cost, censusScratch);

		/// <summary>
		/// This item queued or delivered across the seat's own queues (live), plus orders emitted and not yet visible. 0 with no census: harmless only because a missing census
		/// gives no pick and so no request is made (unknown is not read as zero by any caller that asks).
		/// </summary>
		int CensusInFlight(string name) => Census?.InFlight(name) ?? 0;
	}
}
