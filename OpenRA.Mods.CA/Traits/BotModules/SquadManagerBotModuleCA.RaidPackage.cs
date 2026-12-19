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
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PRESSURE-01 slice 1 (USER playtest 12-07): the raid is admitted on its real package value and the missing raiders are asked of the unit builder.
	// The pure rules are RaidPackage; this file measures the seat and acts on the answers. Owner: Sonnet.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablatePressureRaidPackage;

		// The cheapest raider the seat can build (guerrilla or harasser type), looked up at most once per RaiderPickIntervalTicks.
		const int RaiderPickIntervalTicks = 250;
		ActorInfo raiderPick;
		int raiderPickTick = -RaiderPickIntervalTicks;

		/// <summary>The raid package rule is in force: the Info switch, the row, and the pipeline's value cap it replaces.</summary>
		internal bool PressureRaidPackageOn => Info.PressureRaidPackage && !ablatePressureRaidPackage.Off(Player, AblationIds.PressureRaidPackage);

		ActorInfo PickRaiderUnit()
		{
			var now = World.WorldTick;
			if (now - raiderPickTick < RaiderPickIntervalTicks)
				return raiderPick;

			// T7: the census candidates (the units of the building-hosted queues in a hybrid game), cheapest then ordinal name. The cache is stamped for a non-null pick in any state
			// (a positive from partial data is valid; the request path still admits it) and for a null only on a Complete census (Resume / Defer write no refusal anywhere).
			// RAIDER-ELIG-01: a raider is derived (IsGuerrillaRaider) and under the cost ceiling. The ceiling is read here, before the census filter runs.
			var ceiling = RaiderCostCeiling();
			var result = CensusCheapest(ai => ai.HasTraitInfo<MobileInfo>() && !ai.HasTraitInfo<BuildingInfo>() && IsGuerrillaRaider(ai) && CostWithin(ai, ceiling),
				ai => ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? int.MaxValue);
			raiderPick = result.Item;
			if (ProductionCensusPick.ShouldCache(result))
				raiderPickTick = now;

			if (DecisionLogOn)
				RaiderPickRow(raiderPick, result.State);

			return raiderPick;
		}

		// Raiders of this type already in production (the seat's player queues): a request that was taken up leaves the builder's intent list, so it is counted here.
		// Idle raiders that were built and refused are NOT counted: they are in no raid squad, so they cover nothing of the package (counting them stalls the raid
		// until unrelated army value grows), and the candidate itself may stand in the pool already (Missing has subtracted it).
		int RaidersInProduction(string item) =>
			CensusInFlight(item);

		/// <summary>
		/// The value cap of HarassCapAllowsByValue on the real package. True = the candidate may join a raid squad. The missing raiders of a forming raid are asked of
		/// the unit builder BEFORE the cap decides (a refusal on a small army would otherwise never grow the army: the circular admission). Only units that exist
		/// (<paramref name="raiders"/>: the raid's squads, plus the candidate) count as present; the units requested or in production only reduce the new ask,
		/// so the ask is never stacked. The cap itself is unchanged.
		/// </summary>
		bool RaidPackageAdmits(IBot bot, long raidValue, int raiders, long totalValue, int candidateValue)
		{
			var pick = PickRaiderUnit();
			var cheapest = pick?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var minRaid = HarassMinOn ? Info.HarassMinUnits : 0;

			var requester = bot != null ? UnitBuilderPick.First(unitRequesters, pick) : null;
			var demand = 0;
			if (requester != null && pick != null)
			{
				demand = RaidPackage.Demand(raiders, minRaid, requester.RequestedProductionCount(bot, pick.Name) + RaidersInProduction(pick.Name));
				for (var i = 0; i < demand; i++)
					requester.RequestUnitProduction(bot, pick.Name);
			}

			var allowed = RaidPackage.Allows(raidValue, raiders, totalValue, candidateValue, Info.HarassCapPercent, minRaid, cheapest, out var package, out var cap, RaidCapFloorValue(minRaid, cheapest));
			if (DecisionLogOn)
			{
				if (demand > 0)
					NoteRaidRefusal("raid_demand", demand, raiders, (int)Math.Min(int.MaxValue, package));

				NoteRaidRefusal(allowed ? "admit_package" : "cap_value_package", (int)Math.Min(int.MaxValue, package), raiders, (int)Math.Min(int.MaxValue, cap));
			}

			return allowed;
		}
	}
}
