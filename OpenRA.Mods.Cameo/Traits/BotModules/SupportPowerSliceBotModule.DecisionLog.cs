#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Text;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// BDL-COMPLETE-01 commit 2: support-power choices of the genericbot slice module, per power: "fired" (target cell, best score, candidates),
	/// "no_target" (best score vs the minimum), "no_cash". The state lists each power's readiness. Observation only.
	/// </summary>
	public partial class SupportPowerSliceBotModule : IBotDecisionSource
	{
		CameoLogHub decisionHub;
		readonly Dictionary<string, BotDecisionReasonTracker> byPower = new();

		public string ModuleId => "support_power";

		int DecisionSeat => Array.IndexOf(world.Players, player);

		void RegisterDecisionLog()
		{
			decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			decisionHub?.RegisterDecisionSource(this, player);
		}

		void NoteSupportPower(SupportPowerInstance sp, string reason, Running run, SupportPowerDecisionAS decision) =>
			NoteSupportPower(sp, reason, run != null, run?.Scan.Count ?? 0, run?.Scan.HasBest ?? false, run?.Scan.BestScore ?? 0, run?.Scan.StartTick ?? 0,
				run == null ? WPos.Zero : run.BestPos, decision);

		// PERF-PLAYTEST-01: the scan as plain values, so the metered scan (Quota.cs) writes the same line.
		void NoteSupportPower(SupportPowerInstance sp, string reason, bool hasScan, int candidates, bool hasBest, int bestScore, int startTick, WPos bestPos,
			SupportPowerDecisionAS decision)
		{
			if (decisionHub?.Decisions.Enabled != true || IsTraitDisabled)
				return;

			var name = sp.Info.OrderName;
			if (!byPower.TryGetValue(name, out var tracker))
				byPower[name] = tracker = new BotDecisionReasonTracker("power");

			// "fired" is always written: each order is one line.
			var line = reason == "fired"
				? BotDecisionLine.Begin("decision", world.WorldTick, ModuleId).Int("seat", DecisionSeat).Str("topic", "power").Str("reason", reason)
				: tracker.Note(world.WorldTick, ModuleId, DecisionSeat, reason);
			if (reason == "fired")
				tracker.Note(world.WorldTick, ModuleId, DecisionSeat, reason);

			if (line == null)
				return;

			line.Str("power", name)
				.Int("cost", sp.Info.Cost)
				.Int("bank", playerResource == null ? 0 : playerResource.Cash + playerResource.Resources)
				.Int("minimum", decision.MinimumAttractiveness);
			if (hasScan)
			{
				line.Int("candidates", candidates).Int("best_score", hasBest ? bestScore : 0)
					.Int("scan_ticks", world.WorldTick - startTick);
				if (reason == "fired")
				{
					var cell = world.Map.CellContaining(bestPos);
					line.Int("x", cell.X).Int("y", cell.Y);
				}
			}

			decisionHub.Decisions.Commit(line);
		}

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			sink.Commit(BotDecisionLine.Begin("switch", tick, ModuleId)
				.Int("seat", DecisionSeat).Str("name", AblationIds.SupportPowerSlice).Str("value", !IsTraitDisabled && Info.SliceEnabled ? "on" : "off"));
			sink.Commit(BotDecisionLine.Begin("switch", tick, ModuleId)
				.Int("seat", DecisionSeat).Str("name", AblationIds.SupportPowerQuota).Str("value", !IsTraitDisabled && Info.SliceEnabled && Info.WorkQuota ? "on" : "off"));
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (IsTraitDisabled || supportPowerManager == null)
				return;

			var powers = new StringBuilder();
			foreach (var sp in supportPowerManager.Powers.Values)
			{
				if (powers.Length > 0)
					powers.Append(' ');
				var wait = nextScanTick.TryGetValue(sp, out var at) ? Math.Max(0, at - tick) : 0;
				powers.Append(sp.Info.OrderName).Append(':')
					.Append(sp.Disabled ? "disabled" : sp.Ready ? "ready" : "charging")
					.Append(decisions.ContainsKey(sp.Info.OrderName) ? "" : "/no_decision")
					.Append("/wait=").Append(wait);
			}

			sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", DecisionSeat)
				.Bool("active", activeToken != Actor.InvalidConditionToken)
				.Str("powers", powers.ToString()));

			foreach (var pair in byPower)
				sink.Commit(pair.Value.Describe(BotDecisionLine.Begin("state", tick, ModuleId)
					.Int("seat", DecisionSeat)
					.Str("power", pair.Key)));
		}
	}
}
