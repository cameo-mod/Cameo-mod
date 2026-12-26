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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// RAID-LOG-01 dedupe: one BotDecisionReasonTracker per reason, so a reason writes its first row and then at most one row per 300 ticks,
	/// whatever other reasons wrote in between (a shared tracker would write a row on every alternation).
	/// </summary>
	public sealed class RaidReasonLog
	{
		readonly Dictionary<string, BotDecisionReasonTracker> trackers = new();

		public BotDecisionLine Note(int tick, string module, int seat, string reason)
		{
			if (!trackers.TryGetValue(reason, out var tracker))
				trackers.Add(reason, tracker = new BotDecisionReasonTracker("raid_harass"));

			return tracker.Note(tick, module, seat, reason);
		}
	}

	/// <summary>The RAID-HARV package refusal, named from the totals of the offers. Null = the package is ready (value and units both reached).</summary>
	public static class RaidPackageReason
	{
		public const string ValueBelowReq = "package_value_below_req";
		public const string UnitsBelowMin = "package_units_below_min";

		public static string Of(long value, long required, long units, long minUnits)
		{
			if (value < required)
				return ValueBelowReq;

			return units < minUnits ? UnitsBelowMin : null;
		}
	}

	// RAID-LOG-01: BDL decision rows for the guerrilla/harass raiders and the RAID-HARV launches. Logging only: no behaviour change,
	// no new world scans. The rows use the decision sink (CameoLogHub.Decisions, off by default), not the DEV raid sink.
	public partial class SquadManagerBotModuleCA
	{
		readonly RaidReasonLog raidReasons = new();

		/// <summary>
		/// A refusal or hold: counted, and written when its reason is first seen or every 300 ticks (RaidReasonLog). A value of -1 = not measured.
		/// Callers test <see cref="DecisionLogOn"/> first.
		/// </summary>
		internal void NoteRaidRefusal(string reason, int units, int raiders, int total)
		{
			if (!DecisionLogOn)
				return;

			var line = raidReasons.Note(World.WorldTick, ModuleId, DecisionSeat, reason);
			if (line == null)
				return;

			decisionHub.Decisions.Commit(line
				.Int("units", units)
				.Int("raiders", raiders)
				.Int("total", total)
				.Int("cap_percent", Info.HarassCapPercent)
				.Int("min_units", Info.HarassMinUnits));
		}

		/// <summary>
		/// A launch, a merge-back or an abort: every one is written (not deduplicated).
		/// MATCH_LOG_ROWS_01 (R67b): a launch may give the highest remembered threat on its route (route_threat_value; -1 = the route
		/// was planned without the threat memory). Only the waypoints are read, not the cells between them. A release row carries its own tick as leave_tick.
		/// </summary>
		void NoteRaidEvent(string reason, SquadCA squad, string detail, int routeThreat = int.MinValue)
		{
			if (!DecisionLogOn)
				return;

			var line = BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "raid_harass")
				.Str("reason", reason)
				.Int("units", squad.Units.Count)
				.Str("detail", detail);
			if (routeThreat != int.MinValue)
				line = line.Int("route_threat_value", routeThreat);
			if (reason == "raid_release")
				line = line.Int("leave_tick", World.WorldTick);

			decisionHub.Decisions.Commit(line);
		}
	}
}
