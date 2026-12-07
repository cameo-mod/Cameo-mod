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

			raiderPickTick = now;
			raiderPick = Player.PlayerActor.TraitsImplementing<ProductionQueue>()
				.SelectMany(q => q.BuildableItems())
				.Where(ai => ai.HasTraitInfo<MobileInfo>() && !ai.HasTraitInfo<BuildingInfo>() && Info.GuerrillaTypes.Contains(ai.Name))
				.OrderBy(ai => ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? int.MaxValue)
				.FirstOrDefault();
			return raiderPick;
		}

		/// <summary>
		/// The value cap of HarassCapAllowsByValue on the real package. True = the candidate may join a raid squad. An admitted candidate of a raid that
		/// is still below its minimum asks the unit builder for the missing raiders (never stacked: the requests already queued count).
		/// </summary>
		bool RaidPackageAdmits(IBot bot, long raidValue, int raiders, long totalValue, int candidateValue)
		{
			var pick = PickRaiderUnit();
			var cheapest = pick?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var minRaid = HarassMinOn ? Info.HarassMinUnits : 0;
			var allowed = RaidPackage.Allows(raidValue, raiders, totalValue, candidateValue, Info.HarassCapPercent, minRaid, cheapest, out var package, out var cap);
			if (!allowed)
			{
				if (DecisionLogOn)
					NoteRaidRefusal("cap_value_package", (int)Math.Min(int.MaxValue, package), raiders, (int)Math.Min(int.MaxValue, cap));

				return false;
			}

			var requester = bot != null ? unitRequesters?.FirstOrDefault() : null;
			if (requester == null || pick == null)
				return true;

			var demand = RaidPackage.Demand(raiders, minRaid, requester.RequestedProductionCount(bot, pick.Name));
			for (var i = 0; i < demand; i++)
				requester.RequestUnitProduction(bot, pick.Name);

			if (demand > 0 && DecisionLogOn)
				NoteRaidRefusal("raid_demand", demand, raiders, (int)Math.Min(int.MaxValue, package));

			return true;
		}
	}
}
