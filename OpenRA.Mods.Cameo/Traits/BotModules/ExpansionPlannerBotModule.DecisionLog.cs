#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// BOT-DECISION-LOG-01 WP3: MCV expansion decision log. Observation only: every method here reads state
	// and writes a line through the sink, and only when the sink is enabled. Nothing here affects orders or sync.
	public partial class ExpansionPlannerBotModule
	{
		CameoLogHub decisionHub;

		public string ModuleId => "mcv_expansion";

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			WriteSwitch(sink, tick, "DriveMcvSite", Info.DriveMcvSite);
			WriteSwitch(sink, tick, "DriveMcvRequests", Info.DriveMcvRequests);
			WriteSwitch(sink, tick, "McvDeployFailPark", Info.McvDeployFailPark);
			WriteSwitch(sink, tick, "McvLeaseStallRelease", Info.McvLeaseStallRelease);
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("active_mcv_reservations", ActiveMcvReservationCenters().Length)
				.Str("wanted_prerequisite", wantedMcvPrerequisite)
				.Bool("deploy_fail_park_on", McvDeployFailParkOn)
				.Bool("lease_stall_on", McvLeaseStallOn));
		}

		// Called on every MCV site candidate that passes the safe-route check, before its handout is tracked.
		void RecordMcvSiteCandidate(Actor mcv, FieldScore s, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Str("decision", "site_candidate_route_ok")
				.Long("mcv_id", mcv.ActorID)
				.Int("field", s.Index)
				.Int("value", s.Value)
				.Int("cx", s.Center.X)
				.Int("cy", s.Center.Y));
		}

		static void WriteSwitch(IBotDecisionSink sink, int tick, string name, bool value)
		{
			sink.Commit(BotDecisionLine.Begin("switch", tick, "mcv_expansion")
				.Str("name", name)
				.Str("value", value ? "on" : "off"));
		}
	}
}
