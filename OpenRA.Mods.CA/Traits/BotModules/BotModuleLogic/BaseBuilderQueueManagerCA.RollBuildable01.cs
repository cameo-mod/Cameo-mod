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

using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// ROLL-BUILDABLE-01 (row roll_buildable_01): BuildingFractions lists the buildings of every faction, and a queue can build a few of them. The S5 and S10 rolls weighed and drew
	// all of them and refused the rest one by one after the draw. Armed, the snapshot carries the queue's buildable names (PipelineFeasibility.Begin) and both rolls leave the
	// rest out first (BaseBuildPlanCA.RollKeeps). The set holds synced state only, so every client draws the same.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateRollBuildable;

		bool RollBuildableOn => baseBuilder.RollBuildableArmed && !ablateRollBuildable.Off(player, AblationIds.RollBuildable01);

#if CAMEO_DEV_LOGGING
		const int RollRowTicks = 750;
		int rollVisits;
		int rollTestCapStops;
		int rollRowAt = -RollRowTicks;
#endif

		// DEV only, after the walk: the tier evidence row for the types the S5 roll left out (StageAdmits writes it for the types it still sees), and one roll_buildable row per
		// queue and 750 ticks: the visits that ran the walk and how many of them ended without a pick at the limit of MaxFeasibilityTests, both since the game started.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RollObserved(ProductionQueue queue, BaseBuildSnapshot s, BaseBuildPick pick)
		{
#if CAMEO_DEV_LOGGING
			using var bbPlace = BbPlaceScope.Open(baseBuilder.BbSpikeActive, BbPlacePart.ObserverRoll);
			if (s.CoreOnceWalked && baseBuilder.Info.BuildingFractions is { } listed)
				foreach (var name in baseBuilder.TierRearProducerNames)
					if (listed.TryGetValue(name, out var fraction) && BaseBuildPlanCA.LeftOutOfFirstCopies(s, name, fraction))
						baseBuilder.BuildableFilterRow(queue, false, name);

			rollVisits++;
			if (pick.IsNone && pick.Tests >= BaseBuildPlanCA.MaxFeasibilityTests)
				rollTestCapStops++;

			var now = world.WorldTick;
			if (now - rollRowAt < RollRowTicks)
				return;

			rollRowAt = now;
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", now, "base_builder")
				.Int("seat", System.Array.IndexOf(world.Players, player)).Str("topic", "roll_buildable").Str("queue", Category)
				.Bool("filter_on", s.RollBuildable != null).Int("visits", rollVisits).Int("test_cap_stops", rollTestCapStops));
#endif
		}
	}
}
