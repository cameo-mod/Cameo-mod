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
using System.Diagnostics;
using System.Text;

namespace OpenRA.Mods.CA.Traits
{
	// INF-STARVE-01 (PT1217_USER_VS_BOT_01 section 7; Orchestrator 12-18), DEV row ub_category_skip: why a production category was or was not served on a unit-builder pass.
	// PT1217 (c03a278f, GDI seat 3): six barracks made 24 infantry and infantry_reject.csv held 0 rejects, so nothing REJECTED infantry; the category was not reached. The row is a
	// cumulative counter per category (reason = visited | visited_round1 | no_queue | upgrade_service | sweep_stop | queue_covered | no_free_slot | first_round_deferred | capped_out |
	// budget_stopped | budget_ok | roll_empty | roll_none_affordable | ordered | no_order) plus the pass cadence (passes, the largest and the summed gap between passes), written
	// as a state row at each state dump: no per-event write, no cost on the pass. no_queue = the category has no production queue (ServeCategories), so a missing row means "not reached".
	// Only the fair-service path (FairProducerService, armed on generic) records the per-queue reasons; the legacy BuildUnit path records visited only.
	// Observation only: nothing here is read by a decision. Every body exists only with
	// CAMEO_DEV_LOGGING; the calls are [Conditional], so a release build drops them and their arguments.
	public partial class UnitBuilderBotModuleCA
	{
#if CAMEO_DEV_LOGGING
		readonly Dictionary<string, Dictionary<string, int>> catSkipCounts = new(StringComparer.Ordinal);
		int catPasses;
		int catGapMax;
		long catGapSum;
#endif

		[Conditional("CAMEO_DEV_LOGGING")]
		void CatSkip(string category, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (!catSkipCounts.TryGetValue(category, out var reasons))
				catSkipCounts[category] = reasons = new Dictionary<string, int>(StringComparer.Ordinal);

			reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
#endif
		}

		[Conditional("CAMEO_DEV_LOGGING")]
		void CatPass(int gapTicks)
		{
#if CAMEO_DEV_LOGGING
			catPasses++;
			catGapMax = Math.Max(catGapMax, gapTicks);
			catGapSum += gapTicks;
#endif
		}

		[Conditional("CAMEO_DEV_LOGGING")]
		void CatSkipDescribeState(IBotDecisionSink sink, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (catSkipCounts.Count == 0)
				return;

			var categories = new List<string>(catSkipCounts.Keys);
			categories.Sort(StringComparer.Ordinal);
			foreach (var category in categories)
			{
				var reasons = catSkipCounts[category];
				var names = new List<string>(reasons.Keys);
				names.Sort(StringComparer.Ordinal);
				var text = new StringBuilder();
				foreach (var name in names)
				{
					if (text.Length > 0)
						text.Append(' ');

					text.Append(name).Append('=').Append(reasons[name]);
				}

				sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
					.Int("seat", DecisionSeat)
					.Str("name", "ub_category_skip")
					.Str("category", category)
					.Str("reasons", text.ToString())
					.Int("passes", catPasses)
					.Int("gap_max", catGapMax)
					.Long("gap_sum", catGapSum));
			}
#endif
		}
	}
}
