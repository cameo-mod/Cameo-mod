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

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PRESSURE-C4 P3 (PRESSURE_C4_DESIGN_01 / _02): decision rows for the early-pressure plays and the raid package probe, so the absence of a play is
	/// diagnosable (playtest C: no PressureDirector, TankSneak or InfantryRush row existed, and the raid refusals did not say why the cheapest raider was unknown).
	/// LOG ONLY: every helper returns at once unless the decision log is on, nothing here reads or changes an order, a queue, a grant or any state a decision uses.
	/// Rows are written when a reason is first seen and then at most every 300 ticks (the existing BotDecisionReasonTracker); phase changes are always written.
	/// Owner: Sonnet.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		// One tracker per (topic, subject, reason): a reason writes its first row and then at most one per 300 ticks, whatever else was written in between.
		// A tuple key of constant strings: no allocation per call.
		readonly Dictionary<(string Topic, string Subject, string Reason), BotDecisionReasonTracker> pressureRowTrackers = new();

		/// <summary>A started decision line for the row, or null when the log is off or the row is not due. The caller adds its fields and commits it.</summary>
		internal BotDecisionLine PressureLine(string topic, string reason, string subject = null, bool force = false)
		{
			if (!DecisionLogOn)
				return null;

			var key = (topic, subject, reason);
			if (!pressureRowTrackers.TryGetValue(key, out var tracker))
				pressureRowTrackers.Add(key, tracker = new BotDecisionReasonTracker(topic));

			return tracker.Note(World.WorldTick, ModuleId, DecisionSeat, reason, force);
		}

		internal void CommitPressure(BotDecisionLine line)
		{
			if (line != null)
				decisionHub.Decisions.Commit(line);
		}

		/// <summary>The director's per-play outcome of one scan: ticking, idle (neither ticks nor asks), no_budget (wanted and granted say which), start_attempt (always written) and try_start_refused (always written).</summary>
		void PressurePlayRow(IPressurePlay play, string outcome, int wanted, int granted, bool force = false)
		{
			var line = PressureLine("pd_play", outcome, play.Id, force);
			if (line == null)
				return;

			CommitPressure(line.Str("play", play.Id).Str("phase", play.Phase.ToString()).Int("wanted", wanted).Int("granted", granted));
		}

		/// <summary>The director's scan: the army value, the three shares of the split, the credits and the free budget.</summary>
		void PressureScanRow(long army, in MilitaryAllocation.Split split, int credits, int free, int plays)
		{
			var line = PressureLine("pd_scan", "scan");
			if (line == null)
				return;

			CommitPressure(line.Long("army", army).Long("protection", split.Protection).Long("main", split.Main).Int("pressure", split.Pressure)
				.Long("wave_main", split.WaveMain).Int("credits", credits).Int("free", free).Int("plays", plays));
		}

		/// <summary>A TankSneak phase change (form, travel, hunt, end): always written; the end row carries the end reason.</summary>
		internal void TankSneakRow(string phase, int units, long value, CPos cell, string detail)
		{
			var line = PressureLine("ts", phase, null, true);
			if (line == null)
				return;

			CommitPressure(line.Int("units", units).Long("value", value).Int("x", cell.X).Int("y", cell.Y).Str("detail", detail ?? string.Empty));
		}

		/// <summary>An InfantryRush step (squad_formed, launched): always written.</summary>
		void InfantryRushRow(string step, int present)
		{
			var line = PressureLine("ir", step, null, true);
			if (line == null)
				return;

			CommitPressure(line.Int("present", present).Long("package", InfantryRushPackage()));
		}

		/// <summary>
		/// The raid package probe: the cheapest raider the seat could pick (or none), the raider cost ceiling (-1 = none), how many buildable mobile items there are and how
		/// many of them are derived raiders, the minimum raid and the cap floor that results. Written when the pick changes and then every 300 ticks, so a clean game
		/// settles why the pick was empty in playtest C.
		/// </summary>
		void RaiderPickRow(ActorInfo pick, ProductionCensusState state)
		{
			var line = PressureLine("raid_pick", pick?.Name ?? "none");
			if (line == null)
				return;

			// T7: the counts come from the census candidates; a figure of 0 is written only with a Complete census (otherwise -1 = unknown), and the row carries the state.
			var buildable = 0;
			var matches = 0;
			censusScratch.Clear();
			Census?.TryCandidates(ai => ai.HasTraitInfo<MobileInfo>() && !ai.HasTraitInfo<BuildingInfo>(), censusScratch);

			foreach (var candidate in censusScratch)
			{
				buildable++;
				if (IsGuerrillaRaider(candidate.Item))
					matches++;
			}

			var cc = Census?.Counters ?? default;
			buildable = ProductionCensusPick.ReportedCount(state, buildable);
			matches = ProductionCensusPick.ReportedCount(state, matches);

			var cheapest = pick?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var minRaid = HarassMinOn ? Info.HarassMinUnits : 0;
			var ceiling = RaiderCostCeiling();
			CommitPressure(line.Str("pick", pick?.Name ?? "none").Int("cost", cheapest).Int("raider_ceiling", ceiling == int.MaxValue ? -1 : ceiling)
				.Str("state", state.ToString()).Int("census_gen", Census?.Generation ?? 0).Int("census_oldest_age", Census?.OldestRowAge ?? 0).Int("census_ticks_complete", cc.CompleteTicks).Int("census_ticks_incomplete", cc.IncompleteTicks).Int("census_ticks_unavailable", cc.UnavailableTicks).Int("census_longest_incomplete", cc.LongestIncompleteRun).Int("census_max_visit_gap", cc.MaxVisitGap).Int("buildable", buildable).Int("matches", matches).Int("min_raid", minRaid).Long("floor", RaidCapFloorValue(minRaid, cheapest)));
		}
	}
}
