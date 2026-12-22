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
	// W2 (Leader GO, log-only): the opening barracks policy in BaseBuilderQueueManagerCA.ChooseBuildingToBuildCore decides the first
	// production building. The USER 1v1 log (27f36931) showed the refinery taking the Building queue at t319 and the barracks only at
	// t1105, with no record of which branch let the refinery through. These rows name the branch, its power, cash and buildable flags,
	// and the later chooser that returned the pick. Observation only: no pick, hold, cost or order changes. The power-sufficiency check
	// is never called again here (it records to the power observers).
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

		// Which chooser returned the pick: a named later chooser, the policy (its own pick reasons end in "pick"), another later chooser, or none.
		public static string ChooserName(string namedChooser, string reason, bool hasPick) =>
			namedChooser != "" ? namedChooser
			: !hasPick ? "none"
			: reason.EndsWith("pick", StringComparison.Ordinal) ? "policy"
			: "other";
	}

	public partial class BaseBuilderQueueManagerCA
	{
		// Per-visit scratch, written only while the decision log is armed. The policy steps (SetOpeningStep) and the named later
		// choosers (visitChooser) fill it; ChooseBuildingToBuild writes one row from it after the pick is known.
		string visitBranch = "none";
		string visitReason = "";
		string visitItem = "";
		string visitPower = "";
		bool visitPowerBuildable;
		string visitBarracks = "";
		bool visitBarracksBuildable;
		string visitPowerCheck = "not_checked";
		string visitChooser = "";
		string lastOpeningKey;

		// Armed only when the decision log is on (dev host opt-in); a release never reads the hub.
		bool OpeningLogOn => world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions.Enabled == true;

		// The policy step the core just decided (or where it stopped). Stores only; the row is written after the pick is known.
		void SetOpeningStep(string branch, string reason, string item, ActorInfo power, ActorInfo barracks, string powerCheck)
		{
			visitBranch = branch;
			visitReason = reason;
			visitItem = item;
			visitPower = power?.Name ?? "";
			visitPowerBuildable = power != null;
			visitBarracks = barracks?.Name ?? "";
			visitBarracksBuildable = barracks != null;
			visitPowerCheck = powerCheck;
		}

		// W2 (log only): the entry point of the opening policy. With the log off this is the core call, unchanged.
		ActorInfo ChooseBuildingToBuild(ProductionQueue queue)
		{
#if CAMEO_DEV_LOGGING
			using var bbStep = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.Choice);
#endif
			if (!OpeningLogOn)
				return ChooseBuildingToBuildCore(queue);

			visitBranch = "none";
			visitReason = "";
			visitItem = "";
			visitPower = "";
			visitPowerBuildable = false;
			visitBarracks = "";
			visitBarracksBuildable = false;
			visitPowerCheck = "not_checked";
			visitChooser = "";

			var pick = ChooseBuildingToBuildCore(queue);
			NoteOpeningVisit(queue, pick);
			return pick;
		}

		// One change-only row per opening visit. Written on every armed visit, including the ones the policy is inactive
		// (policy_active=false), so "policy off" and "log off" no longer look alike.
		void NoteOpeningVisit(ProductionQueue queue, ActorInfo pick)
		{
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			var limitsPresent = botLimits != null;
			var prioritize = limitsPresent && botLimits.Info.PrioritizeBarracksBeforeRefinery;
			var factionListed = baseBuilder.Info.BarracksBeforeRefineryFactions.Contains(player.Faction.InternalName);
			var completed = baseBuilder.OpeningBarracksPriorityCompleted;
			var policyActive = BaseBuilderQueueEvalCA.OpeningBarracksPolicy(limitsPresent, prioritize, factionListed, completed);
			var builtOrQueued = baseBuilder.HasBuiltOrQueuedBarracks();
			var chooser = BaseBuilderOpeningLogCA.ChooserName(visitChooser, visitReason, pick != null);
			var powerPlantDone = baseBuilder.HasCompletedPowerPlant();
			var cash = CashLedger.Bank(playerResources);
			var excess = playerPower?.ExcessPower ?? 0;
			var pickName = pick?.Name ?? "";

			var key = string.Join("|", policyActive, limitsPresent, prioritize, factionListed, completed, builtOrQueued, visitBranch,
				visitReason, visitItem, chooser, pickName, visitPower, visitBarracks, visitPowerCheck, powerPlantDone);
			if (key == lastOpeningKey)
				return;

			lastOpeningKey = key;
			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", BaseBuilderOpeningLogCA.Topic)
				.Str("queue", queue.Info.Type)
				.Bool("policy_active", policyActive)
				.Bool("limits_present", limitsPresent)
				.Bool("prioritize", prioritize)
				.Bool("faction_listed", factionListed)
				.Bool("completed", completed)
				.Bool("built_or_queued_barracks", builtOrQueued)
				.Str("branch", visitBranch)
				.Str("reason", visitReason)
				.Str("item", visitItem)
				.Str("chooser", chooser)
				.Str("pick", pickName)
				.Int("cash", cash)
				.Int("excess", excess)
				.Bool("power_plant_done", powerPlantDone)
				.Str("power", visitPower)
				.Bool("power_buildable", visitPowerBuildable)
				.Str("barracks", visitBarracks)
				.Bool("barracks_buildable", visitBarracksBuildable)
				.Str("barracks_power", visitPowerCheck));
		}
	}
}
