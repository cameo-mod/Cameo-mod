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

using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	// RAID-LOG-01: BDL decision rows for the guerrilla/harass raiders and the RAID-HARV launches. Logging only: no behaviour change,
	// no new world scans. The rows use the decision sink (CameoLogHub.Decisions, off by default), not the DEV raid sink.
	public partial class SquadManagerBotModuleCA
	{
		readonly BotDecisionReasonTracker raidDecision = new("raid_harass");

		/// <summary>
		/// A refusal or hold: counted, and written when its reason changes or every 300 ticks (BotDecisionReasonTracker). A value of -1 = not measured.
		/// Callers test <see cref="DecisionLogOn"/> first.
		/// </summary>
		void NoteRaidRefusal(string reason, int units, int raiders, int total)
		{
			if (!DecisionLogOn)
				return;

			var line = raidDecision.Note(World.WorldTick, ModuleId, DecisionSeat, reason);
			if (line == null)
				return;

			decisionHub.Decisions.Commit(line
				.Int("units", units)
				.Int("raiders", raiders)
				.Int("total", total)
				.Int("cap_percent", Info.HarassCapPercent)
				.Int("min_units", Info.HarassMinUnits));
		}

		/// <summary>A launch, a merge-back or an abort: every one is written (not deduplicated).</summary>
		void NoteRaidEvent(string reason, SquadCA squad, string detail)
		{
			if (!DecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "raid_harass")
				.Str("reason", reason)
				.Int("units", squad.Units.Count)
				.Str("detail", detail));
		}
	}
}
