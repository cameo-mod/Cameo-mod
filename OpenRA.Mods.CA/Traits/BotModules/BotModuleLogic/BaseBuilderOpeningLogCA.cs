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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// W2 (Leader GO, log-only): the opening barracks policy in BaseBuilderQueueManagerCA.ChooseBuildingToBuild decides the first
	// production building. The USER 1v1 log (27f36931) showed the refinery taking the Building queue at t319 and the barracks only at
	// t1105, with no record of which branch let the refinery through. These lines name the branch and its power, cash and buildable
	// flags. Observation only: no pick, hold, cost or order changes. The flags are read from values the policy already computed
	// (the power-sufficiency check is never called again: it records to the power observers).
	public static class BaseBuilderOpeningLogCA
	{
		public const string Topic = "opening";

		// The power plant is not built yet: the power pick, or why it was not made.
		public static string PowerStepReason(bool powerQueued, bool powerBuildable, bool powerAffordable) =>
			powerQueued ? "power_queued" : !powerBuildable ? "power_unbuildable" : !powerAffordable ? "power_cash" : "power_pick";

		// The power plant stands: the barracks pick, the low-power power pick, or the first reason neither was made.
		// powerChecked = false means the barracks power check was never reached (the barracks was not buildable or not affordable).
		public static string BarracksStepReason(bool barracksBuildable, bool barracksAffordable, bool powerChecked, bool powerOk,
			bool powerBuildable, bool powerAffordable) =>
			!barracksBuildable ? "barracks_unbuildable"
			: !barracksAffordable ? "barracks_cash"
			: powerChecked && powerOk ? "barracks_pick"
			: !powerBuildable ? "barracks_low_power_no_power"
			: !powerAffordable ? "barracks_low_power_cash"
			: "low_power_pick";

		public static string PowerCheckFlag(bool powerChecked, bool powerOk) => !powerChecked ? "not_checked" : powerOk ? "ok" : "low";
	}

	public partial class BaseBuilderQueueManagerCA
	{
		string lastOpeningKey;

		// Armed only when the decision log is on (dev host opt-in); a release never reads the hub.
		bool OpeningLogOn => world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions.Enabled == true;

		// One record per change of branch, reason or pick (the policy is asked once per queue visit; the same answer is not repeated).
		void NoteOpening(ProductionQueue queue, string branch, string reason, string item, int cash, ActorInfo power, ActorInfo barracks,
			string powerCheck, bool powerPlantDone)
		{
			var key = branch + "|" + reason + "|" + item;
			if (key == lastOpeningKey)
				return;

			lastOpeningKey = key;
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", BaseBuilderOpeningLogCA.Topic)
				.Str("queue", queue.Info.Type)
				.Str("branch", branch)
				.Str("reason", reason)
				.Str("item", item)
				.Int("cash", cash)
				.Int("excess", playerPower?.ExcessPower ?? 0)
				.Bool("power_plant_done", powerPlantDone)
				.Str("power", power?.Name ?? "")
				.Bool("power_buildable", power != null)
				.Str("barracks", barracks?.Name ?? "")
				.Bool("barracks_buildable", barracks != null)
				.Str("barracks_power", powerCheck));
		}
	}
}
