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

using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// MAIN-BUILDING-REFINERY-01 (Orchestrator 12-23; row main_building_drop_off_01). The main buildings of the StarCraft and Warcraft 2 factions also have the Refinery trait,
	/// so the planner counted a new expansion yard as the refinery of its own field: the field read as served, no real refinery was asked for, and none brought its harvesters
	/// (games e3547735 and 5656b5b8: Zerg hatcheries at 71,51 and 71,52). With the row on such a building stays a drop-off point and serves no field.
	/// By trait: Refinery together with BaseBuilding. The same question for our own and for allied buildings; a real allied refinery still counts.
	/// </summary>
	public static class MainBuildingRefinery
	{
		public static bool IsMainBuilding(ActorInfo info) => info.HasTraitInfo<RefineryInfo>() && info.HasTraitInfo<BaseBuildingInfo>();

		public static bool CountsAsFieldRefinery(ActorInfo info, bool dropOffOnly) =>
			info.HasTraitInfo<RefineryInfo>() && !(dropOffOnly && info.HasTraitInfo<BaseBuildingInfo>());

		/// <summary>Only the main building takes resources and no real refinery has stood yet: the opening order decides about the first refinery, as for every other faction.</summary>
		public static bool Opening(bool dropOffMainBuildingStood, bool fieldRefineryStood) => dropOffMainBuildingStood && !fieldRefineryStood;
	}

	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateMainBuildingDropOff;
		bool dropOffMainBuildingStood;
		bool fieldRefineryStood;

		bool MainBuildingDropOffOn => Info.MainBuildingDropOffOnly && !ablateMainBuildingDropOff.Off(player, AblationIds.MainBuildingDropOff01);

		/// <summary>The one question every field-refinery count of the planner asks, for own and allied buildings.</summary>
		bool CountsAsFieldRefinery(ActorInfo info) => MainBuildingRefinery.CountsAsFieldRefinery(info, MainBuildingDropOffOn);

		// From the replan census, for every own standing actor with the Refinery trait.
		void NoteFieldRefinery(bool servesField)
		{
			if (servesField)
				fieldRefineryStood = true;
			else
				dropOffMainBuildingStood = true;
		}

		// REFINERY-FIRST-01 leaves the first refinery to the opening order. The base builder counts the main building as a refinery, so the planner says when it is still the first one.
		bool MainBuildingOpening => MainBuildingRefinery.Opening(dropOffMainBuildingStood, fieldRefineryStood);
	}
}
