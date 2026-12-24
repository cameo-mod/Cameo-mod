#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// HARV-VALUE-TARGET-01 (row harv_value_target_01, owned by the harvester module): the unit builder's side of the demanded harvester value. The live value is
	// read at each refresh of the counts; a start adds its own price to the queued value at once, as harvestersQueued does.
	public partial class UnitBuilderBotModuleCA
	{
		HarvesterBotModuleCA.ValueDemand harvesterValue;
		bool harvesterByValue;
		long harvesterQueuedValue;

		bool IBotHarvesterCounts.TryGetQueuedValue(out long queuedValue)
		{
			queuedValue = 0;
			if (IsTraitDisabled || !ModuleCountsQueuedOn || !RefreshHarvesterCounts())
				return false;

			queuedValue = harvesterQueuedValue;
			return true;
		}

		bool HarvesterValueMet() => !HarvesterValueDemandCA.Due(harvesterValue.Live, harvesterQueuedValue, harvesterValue.Demand);

#if CAMEO_DEV_LOGGING
		const int HarvValueRowTicks = 750;
		int harvValueRowTick = -HarvValueRowTicks;
		(long Demand, long Live, long Queued, string Blocker) harvValueRowLast;
#endif

		// DEV only: demanded, live and queued value, the price of the harvester started and what stops the next one. On a change, else every 750 ticks.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvValueRow(string blocker, string item)
		{
#if CAMEO_DEV_LOGGING
			if (!harvesterByValue || decisionHub?.Decisions.Enabled != true)
				return;

			var now = (harvesterValue.Demand, harvesterValue.Live, harvesterQueuedValue, blocker);
			if (now == harvValueRowLast && world.WorldTick - harvValueRowTick < HarvValueRowTicks)
				return;

			harvValueRowLast = now;
			harvValueRowTick = world.WorldTick;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", System.Array.IndexOf(world.Players, player))
				.Str("decision", "harv_value_target")
				.Str("blocker", blocker)
				.Long("demand", harvesterValue.Demand)
				.Long("norm", harvesterValue.Norm)
				.Long("live_value", harvesterValue.Live)
				.Long("queued_value", harvesterQueuedValue)
				.Int("live", harvestersLive)
				.Int("queued", harvestersQueued)
				.Str("item", item ?? "none")
				.Int("cost", item == null ? 0 : harvesterModule.HarvesterValueOf(item)));
#endif
		}
	}
}
