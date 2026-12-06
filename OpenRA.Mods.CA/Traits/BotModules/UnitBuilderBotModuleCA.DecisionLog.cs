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
using System.Text;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BDL-COMPLETE-01 commit 2: why unit production runs or stalls. "production_gate" = the visit-level gate (paused by another module, by the
	/// base builder, under the cash floor, or open); "pick" per queue = what the pick did (queued, refused with the reason, no candidate, empty).
	/// Observation only.
	/// </summary>
	public partial class UnitBuilderBotModuleCA : IBotDecisionSource
	{
		CameoLogHub decisionHub;
		readonly BotDecisionReasonTracker productionGate = new("production_gate");
		readonly Dictionary<string, BotDecisionReasonTracker> pickByQueue = new();

		public string ModuleId => "unit_builder";

		bool DecisionLogOn => decisionHub?.Decisions.Enabled == true && !IsTraitDisabled;

		int DecisionSeat => Array.IndexOf(world.Players, player);

		int DecisionBank => playerResources == null ? 0 : playerResources.Cash + playerResources.Resources;

		void RegisterDecisionLog()
		{
			decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			decisionHub?.RegisterDecisionSource(this);
		}

		/// <summary>The visit-level gate. "held" names the modules whose pause vote stopped production.</summary>
		void NoteProductionGate(string reason, int floor = 0)
		{
			if (!DecisionLogOn)
				return;

			var line = productionGate.Note(world.WorldTick, ModuleId, DecisionSeat, reason);
			if (line == null)
				return;

			line.Int("bank", DecisionBank).Int("cash_floor", floor);
			if (reason == "held" && requestPause != null)
			{
				var voters = new StringBuilder();
				foreach (var rp in requestPause)
				{
					if (!rp.PauseUnitProduction)
						continue;

					if (voters.Length > 0)
						voters.Append('|');
					voters.Append(rp.GetType().Name);
				}

				line.Str("paused_by", voters.ToString());
			}

			decisionHub.Decisions.Commit(line);
		}

		// Fable F1 (R_BDL_SINK_02): the PickTrace* methods are [Conditional("CAMEO_DEV_LOGGING")], so a call to them (and anything inside them) is
		// compiled out of a normal build. The pick sites call these plain wrappers instead: the decision record is written in every build,
		// the DEV CSV trace only where it is compiled in.
		void PickNone(ProductionQueue queue, int refused, int held, ProducerServiceBatch batch)
		{
			NotePick(queue, "no_candidate", null, 0, refused, false);
			PickTraceNone(queue, refused, held, batch);
		}

		void PickRefuse(ProductionQueue queue, int refused, string why, string name, int held, int gateCost, int fullCost, ProducerServiceBatch batch)
		{
			NotePick(queue, "refused_", name, fullCost, refused, true, why);
			PickTraceRefuse(queue, refused, why, name, held, gateCost, fullCost, batch);
		}

		void PickAccept(ProductionQueue queue, int refused, string name, int held, int gateCost, int fullCost, bool paygo, bool leaned, ProducerServiceBatch batch)
		{
			NotePick(queue, "queued", name, fullCost, refused, true);
			PickTraceAccept(queue, refused, name, held, gateCost, fullCost, paygo, leaned, batch);
		}

		void PickEmpty(ProductionQueue queue, int refused, HashSet<string> queueRoles)
		{
			NotePick(queue, "empty", null, 0, refused, false);
			PickTraceEmpty(queue, refused, queueRoles);
		}

		/// <summary>
		/// One pick outcome for a queue: "queued", "refused_&lt;why&gt;", "no_candidate" or "empty". BDL-ALL-01: a pick of a unit (queued or
		/// refused) is written every time; "no_candidate" and "empty" (no unit was picked) stay change-only. The refusal reason is joined
		/// here, after the log check, so a normal game with the log off builds no string (Fable R_BDL_SINK_02 note).
		/// </summary>
		void NotePick(ProductionQueue queue, string reason, string unit, int cost, int refused, bool everyPick, string why = null)
		{
			if (!DecisionLogOn || queue == null)
				return;

			if (why != null)
				reason += why;

			var type = queue.Info.Type;
			if (!pickByQueue.TryGetValue(type, out var tracker))
				pickByQueue[type] = tracker = new BotDecisionReasonTracker("pick");

			var line = tracker.Note(world.WorldTick, ModuleId, DecisionSeat, reason, everyPick);
			if (line == null)
				return;

			decisionHub.Decisions.Commit(line
				.Str("queue", type)
				.Str("unit", unit)
				.Int("cost", cost)
				.Int("refused_before", refused)
				.Int("bank", DecisionBank));
		}

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (IsTraitDisabled)
				return;

			var seat = DecisionSeat;
			void Switch(string name, bool on) => sink.Commit(BotDecisionLine.Begin("switch", tick, ModuleId)
				.Int("seat", seat).Str("name", name).Str("value", on ? "on" : "off"));

			// The yaml flags and the switch gate, not the latched properties: reading a latch from the log would resolve it (observation only).
			Switch("switches_active", switchesActive);
			Switch("fair_producer_service", Info.FairProducerService);
			Switch("no_unit_floor", Info.NoUnitFloor);
			Switch("unit_first_item_round", Info.UnitFirstItemRound);
			Switch("unit_mix_category_floor", Info.UnitMixCategoryFloor);
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (IsTraitDisabled)
				return;

			var line = productionGate.Describe(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", DecisionSeat)
				.Int("bank", DecisionBank)
				.Int("cash_floor", Info.ProductionMinCashRequirement)
				.Int("idle_units", idleUnitCount));

			var keys = new List<string>(pickByQueue.Keys);
			keys.Sort(StringComparer.Ordinal);
			var picks = new StringBuilder();
			foreach (var k in keys)
			{
				var tracker = pickByQueue[k];
				var last = tracker.LastReason;
				if (picks.Length > 0)
					picks.Append(' ');
				picks.Append(k).Append(':').Append(last ?? "-");
			}

			line.Str("pick_last_by_queue", picks.ToString());
			sink.Commit(line);

			foreach (var k in keys)
				sink.Commit(pickByQueue[k].Describe(BotDecisionLine.Begin("state", tick, ModuleId)
					.Int("seat", DecisionSeat)
					.Str("queue", k)));
		}
	}
}
