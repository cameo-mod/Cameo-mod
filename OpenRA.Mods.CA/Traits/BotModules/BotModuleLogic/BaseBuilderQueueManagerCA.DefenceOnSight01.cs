#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// DEFENCE-ON-SIGHT-01 (row defence_on_sight_01): the one hold, read by S4 (through EarlyDefenceWanted, so the anti-rush bias follows) and by S9 and S10 (StageAdmits).
	// Ground defences only: an anti-air type has its own seen-aircraft gate. S2 (the planner's front defence) is held only before the first enemy sight
	// (DEFENCE-ON-FIRST-SIGHT-01).
	partial class BaseBuilderQueueManagerCA
	{
		// The first test is one flag, so an open gate costs nothing.
		bool EarlyDefenceUnseen() => baseBuilder.DefenceSightClosed
			&& DefenceSightGate.Holds(true, Ref2Personality() == DefenceRatioPersonality.Turtle, EarlyDefenceHave());

		bool DefenceUnseen(BaseBuildCandidate candidate) =>
			// EARLY-DEF-SET-01: the early set (stage S4) is not held; every defence beyond it still is.
			!(candidate.Stage == BaseBuildStage.S4AntiRush && baseBuilder.EarlyDefenceSetArmed)
			&& (candidate.Stage is BaseBuildStage.S9ExtraDefence or BaseBuildStage.S10Fractions && baseBuilder.DefenceSightClosed || baseBuilder.DefenceAwaitsFirstSight)
			&& DefenceHeld(candidate.Name);

		// DEFENCE-ON-FIRST-SIGHT-01: before the first sight every stage asks, so only what a defence queue builds is held: a barracks or an airfield with a weapon is production.
		bool DefenceHeld(string name) => world.Map.Rules.Actors.TryGetValue(name, out var info) && IsArmedDefenceInfo(info) && IsGroundDefence(info)
			&& (!baseBuilder.DefenceAwaitsFirstSight || BuiltByDefenceQueue(info)) && EarlyDefenceUnseen();

		bool BuiltByDefenceQueue(ActorInfo info) =>
			info.TraitInfos<BuildableInfo>().Any(b => DefenceSightGate.InDefenceQueue(b.Queue, baseBuilder.Info.DefenseQueues));

		// The planner's front defence want keeps the opening order off. A want that is held before the first sight must not, or the opening waits for the sight.
		bool FrontDefenceWanted(IBotExpansionTargetProvider law) =>
			law?.WantedFrontDefence is string want && !(baseBuilder.DefenceAwaitsFirstSight && DefenceHeld(want));

		// DEV row only: one per started armed defence, whatever stage started it. The counts are read after the start was admitted. No decision reads it.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void DefenceStartObserved(ProductionQueue queue, ActorInfo item, BaseBuildStage stage, bool threatSeen)
		{
#if CAMEO_DEV_LOGGING
			if (!IsArmedDefenceInfo(item))
				return;

			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			var b = baseBuilder.Info;
			var permille = botLimits != null ? botLimits.Info.ArmyShareTargetPermille : -1;
			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Str("decision", "bb_defence_start")
				.Int("seat", System.Array.IndexOf(world.Players, player))
				.Str("queue", queue.Info.Type)
				.Str("item", item.Name)
				.Str("stage", stage.ToString())
				.Bool("ground", IsGroundDefence(item))
				.Int("permille", permille)
				.Int("prior_count", EarlyDefencePlan.Count(permille, b.AntiRushBaseMin, b.AntiRushBaseMax))
				.Int("learned_count", EarlyDefenceCount())
				.Int("have", EarlyDefenceHave())
				.Int("refineries", baseBuilder.RefineryCountWithQueued())
				.Bool("threat_seen", threatSeen)
				.Str("sight", baseBuilder.DefenceSightState)
				.Str("personality", Ref2Personality() ?? ""));
#endif
		}
	}
}
