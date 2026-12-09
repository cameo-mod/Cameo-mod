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
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// GARRISON-ALL slice 3 (row gc_demand_01): production. The infantry request is sized by the houses that are open (the first MaxClaims() of the ranked list, each with the walkers its claim
	// takes), not by the best house alone, and capped by the learned ga.request_cap so the main army is never starved beyond it. Still posted only after a candidate exists, still the
	// cheapest garrison-capable infantry (PickGarrisonInfantry), still reduced by units already idle, requested or in production. Owner: Sonnet.
	public partial class GarrisonContestBotModuleInfo
	{
		[Desc("GARRISON-ALL slice 3 (release switch; the DEV row is gc_demand_01): the garrison infantry request is sized by all open houses (at most the claim cap), capped by GarrisonAllRequestCap.")]
		public readonly bool GarrisonAllDemand = false;

		[Desc("GARRISON-ALL slice 3 prior, learned (ga.request_cap): most garrison infantry asked of the unit builder at once while the row is on (replaces GarrisonDemandCap). 0 = none. Range 0-8.")]
		public readonly int GarrisonAllRequestCap = 4;
	}

	public partial class GarrisonContestBotModule
	{
		const string AllRequestCapKnob = "ga.request_cap";

		AblationLatch ablateAllDemand; // GARRISON-ALL row gc_demand_01 (DEV provider only; release = on)

		bool AllDemandOn => Info.GarrisonAllDemand && !ablateAllDemand.Off(player, AblationIds.GarrisonDemand);

		// The walkers one claim on this house takes: the learned few for a flank house, else the occupancy the old contest aims for.
		int HouseWalkers(ContestCandidate c, bool flankActive) =>
			flankActive && c.FlankScore > 0
				? Math.Min(c.MaxWeight, FlankWalkers())
				: GarrisonContestRules.DesiredWalkers(c.MaxWeight, Info.DesiredOccupancyWeight);

		// Row off: the best house alone (as before). Row on: the first MaxClaims() houses a claim could take, flank houses only up to the flank house count (the contest skips the rest).
		int DemandWalkers(List<ContestCandidate> candidates, bool flankActive)
		{
			if (!AllDemandOn)
				return HouseWalkers(candidates[0], flankActive);

			var open = Math.Max(0, MaxClaims() - claimWalkers.Count); // N1: houses already claimed are not asked for again
			var flankMax = flankActive ? FlankMaxHouses() : 0;
			var flankHouses = 0;
			var taken = 0;
			var total = 0;
			foreach (var c in candidates)
			{
				if (taken >= open)
					break;

				if (flankActive && c.FlankScore > 0)
				{
					if (flankHouses >= flankMax)
						continue;

					flankHouses++;
				}

				total += HouseWalkers(c, flankActive);
				taken++;
			}

			return total;
		}

		int DemandCap() => AllDemandOn ? AllKnob(AllRequestCapKnob, Info.GarrisonAllRequestCap, 0, 8) : Info.GarrisonDemandCap;
	}
}
