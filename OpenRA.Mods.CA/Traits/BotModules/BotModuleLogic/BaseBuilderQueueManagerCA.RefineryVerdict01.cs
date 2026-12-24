#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
#endif
using System.Diagnostics;

namespace OpenRA.Mods.CA.Traits
{
	// REFINERY-GAP-01 (b), DEV only: one row for each CHANGE of the refinery pick verdict of a producer (topic refinery_pick_verdict): what let the refinery through or
	// held it, with the clocks of the interval and of the bounded first-copy yield. Nothing reads it back.
	partial class BaseBuilderQueueManagerCA
	{
#if CAMEO_DEV_LOGGING
		readonly Dictionary<uint, (RefineryGate Gate, RefineryFieldGateCA.EconomyVerdict Economy, bool Picked, bool PlantFirst)> refineryVerdicts = new();
		uint refineryVerdictProducer;
		bool refineryVerdictPlantFirst;
		RefineryFieldGateCA.EconomyVerdict? refineryVerdictTier;
#endif

		/// <summary>The producer whose pick is judged now.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void RefineryVerdictFor(Actor producer)
		{
#if CAMEO_DEV_LOGGING
			refineryVerdictProducer = producer?.ActorID ?? 0;
			refineryVerdictPlantFirst = false;
			refineryVerdictTier = null;
#endif
		}

		/// <summary>Every gate passed; a power plant goes first when <paramref name="plantFirst"/>.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void RefineryVerdictPick(bool plantFirst)
		{
#if CAMEO_DEV_LOGGING
			refineryVerdictPlantFirst = plantFirst;
#endif
		}

		/// <summary>The economy verdict with the interval outranked by the refinery tier: lastRefineryEconomyVerdict still says WaitInterval then.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void RefineryVerdictTier(RefineryFieldGateCA.EconomyVerdict verdict)
		{
#if CAMEO_DEV_LOGGING
			refineryVerdictTier = verdict;
#endif
		}

#if CAMEO_DEV_LOGGING
		void RefineryVerdictRow(RefineryGate gate, bool picked)
		{
			var economy = gate == RefineryGate.Economy ? refineryVerdictTier ?? lastRefineryEconomyVerdict : RefineryFieldGateCA.EconomyVerdict.Allow;
			var verdict = (gate, economy, picked, refineryVerdictPlantFirst);
			if (refineryVerdicts.TryGetValue(refineryVerdictProducer, out var last) && last == verdict)
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			refineryVerdicts[refineryVerdictProducer] = verdict;
			var now = world.WorldTick;
			var row = BotDecisionLine.Begin("decision", now, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "refinery_pick_verdict")
				.Str("reason", RefineryVerdictReason(gate, economy, picked, refineryVerdictPlantFirst))
				.Str("queue", Category).Long("producer", refineryVerdictProducer)
				.Int("refineries", baseBuilder.RefineryCountWithQueued()).Int("rise_tick", baseBuilder.RefineryGateLastRiseTick)
				.Int("yield_since", baseBuilder.RefineryGateYieldSince).Str("econ_state", baseBuilder.EconMachine.Current.State.ToString());
			if (economy == RefineryFieldGateCA.EconomyVerdict.WaitInterval)
				row.Int("interval_left", Math.Max(0, baseBuilder.RefineryGateLastRiseTick + baseBuilder.RefineryMinIntervalEffective - now));

			sink.Commit(row);
		}

		internal static string RefineryVerdictReason(RefineryGate gate, RefineryFieldGateCA.EconomyVerdict economy, bool picked, bool plantFirst) =>
			gate == RefineryGate.Economy ? "economy_" + economy : gate != RefineryGate.None ? "gate_" + gate :
			plantFirst ? "power_first" : picked ? "picked" : "no_pick";
#endif
	}
}
