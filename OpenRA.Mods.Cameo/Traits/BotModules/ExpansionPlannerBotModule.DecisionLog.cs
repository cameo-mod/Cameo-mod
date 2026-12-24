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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// BOT-DECISION-LOG-01 WP3: MCV expansion and refinery decision log. Observation only: every method here reads state
	// and writes a line through the sink, and only when the sink is enabled. Nothing here affects orders or sync.
	public partial class ExpansionPlannerBotModule
	{
		CameoLogHub decisionHub;
		bool? decisionLoggedRefineryWant;
		int decisionSeat = -2; // resolved on first use: the player's index in world.Players, the index the header seat record writes

		public string ModuleId => "mcv_expansion";

		// Every record carries the seat, so a multi-bot game can be split per bot.
		int Seat
		{
			get
			{
				if (decisionSeat == -2)
					decisionSeat = Array.IndexOf(world.Players, player);

				return decisionSeat;
			}
		}

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			WriteSwitch(sink, tick, "DriveMcvSite", Info.DriveMcvSite);
			WriteSwitch(sink, tick, "DriveMcvRequests", Info.DriveMcvRequests);
			WriteSwitch(sink, tick, "McvDeployFailPark", Info.McvDeployFailPark);
			WriteSwitch(sink, tick, "McvLeaseStallRelease", Info.McvLeaseStallRelease);
			WriteSwitch(sink, tick, "PerfFieldProximity", Info.PerfFieldProximity);
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", Seat)
				.Str("wanted_prerequisite", wantedMcvPrerequisite)
				.Bool("deploy_fail_park_on", McvDeployFailParkOn)
				.Bool("lease_stall_on", McvLeaseStallOn)
				.Int("anchors", anchors.Count)
#if CAMEO_DEV_LOGGING
				.Str("last_plan_kind", devPlanKind)
				.Str("last_plan_outcome", devPlanOutcome)
				.Str("last_plan_action", devPlanAction)
#endif
				.Bool("refinery_wanted", wantsRefinery));
		}

		// Called on every MCV site candidate that passes the safe-route check, before its handout is tracked.
		void RecordMcvSiteCandidate(Actor mcv, FieldScore s, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "site_candidate_route_ok")
				.Long("mcv_id", mcv.ActorID)
				.Int("field", s.Index)
				.Int("value", s.Value)
				.Int("cx", s.Center.X)
				.Int("cy", s.Center.Y));
		}

		// Called when the MCV safety guard aborts a trip (MS-3), before the abort cooldown starts.
		void RecordMcvSafetyAbort(Actor mcv, int field, int threat, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "safety_abort")
				.Str("reason", "zone_or_threat")
				.Long("mcv_id", mcv.ActorID)
				.Int("field", field)
				.Int("threat", threat)
#if CAMEO_DEV_LOGGING
				.Bool("claim_released", DescribeClaimDrop(mcv.ActorID))
#endif
				.Int("cx", mcv.Location.X)
				.Int("cy", mcv.Location.Y));
		}

		// Called when a field is rejected for having no deployable cell for the MCV (BZ annulus check), once per field.
		void RecordFieldRejected(Actor mcv, FieldScore f, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "field_rejected")
				.Str("reason", "no_deployable_cell")
				.Long("mcv_id", mcv.ActorID)
				.Int("field", f.Index)
				.Int("cx", f.Center.X)
				.Int("cy", f.Center.Y));
		}

		// Called when a refinery claim is parked because refineries were built without claiming the field (EX-2).
		void RecordClaimParked(FieldScore want, int attempts, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "claim_parked")
				.Str("reason", "refinery_built_without_claim")
				.Int("field", want.Index)
				.Int("attempts", attempts)
				.Int("cx", want.Center.X)
				.Int("cy", want.Center.Y));
		}

		// Called from the anchor law sweep; records only the changes of the refinery want, not every sweep.
		void RecordRefineryWant(int claimable, int queued, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			if (decisionLoggedRefineryWant == wantsRefinery)
				return;

			decisionLoggedRefineryWant = wantsRefinery;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "refinery_want")
				.Str("reason", wantsRefinery ? "claimable_above_queued" : "no_claimable_above_queued")
				.Bool("wanted", wantsRefinery)
				.Int("claimable", claimable)
				.Int("queued", queued));
		}

		// EXPAND-FIX-01 F7 (TEXP-STOP-01): the crawl ended its link toward a field already in reach, so it redirects to the next field.
		// G_REF_2_PARK_ORPHAN_RCA_01 F1: the in-reach Placeable park passes detail "in_reach_placeable" (the row then carries a detail field); the F7 stop passes none (row unchanged).
		void RecordCrawlLinkStop(int field, int tick, string detail = null)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var line = BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_stop")
				.Str("reason", "refinery_reachable")
				.Int("field", field);
			if (detail != null)
				line = line.Str("detail", detail);

			decisionHub.Decisions.Commit(line);
#if CAMEO_DEV_LOGGING
			// CRAWL-FIX-E X5: the field is followed until its refinery stands or it leaves the plan (crawl_refinery_follow).
			StartCrawlRefineryFollow(field, tick);
#endif
		}

		// EXPAND-FIX-01 F1-F4 (observation only): each record is written on its decision path, and only when the decision log is enabled.
		int loggedAllyAnchorSerial = -1;
		readonly Dictionary<CPos, int> loggedAllyExcludedSerial = new();

		// F1: the crawl anchors include the visible allied yards. Written once per snapshot, not per tick.
		void RecordAllyAnchorsOnce(int yards)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			if (loggedAllyAnchorSerial == snapshotSerial)
				return;

			loggedAllyAnchorSerial = snapshotSerial;
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "anchor_ally_yard")
				.Str("reason", "crawl_anchor_includes_ally_yard")
				.Int("yards", yards));
		}

		// F2: a field is refused because a visible allied yard or refinery covers it. Written once per field and snapshot. Returns true, so it can sit in the refusal condition.
		bool RecordFieldAllyExcluded(CPos center)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return true;

			if (!loggedAllyExcludedSerial.TryGetValue(center, out var serial) || serial != snapshotSerial)
			{
				loggedAllyExcludedSerial[center] = snapshotSerial;
				if (decisionHub?.Decisions.Enabled == true)
					decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
						.Int("seat", Seat)
						.Str("decision", "field_rejected")
						.Str("reason", "allied_yard_or_refinery")
						.Int("cx", center.X)
						.Int("cy", center.Y));
			}

			return true;
		}

		// F3: an own MCV's lease is published to the team board (the claim the allies read).
		void RecordLeasePublished(Actor mcv, CPos site, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "lease_published")
				.Str("reason", "own_mcv_lease")
				.Long("mcv_id", mcv.ActorID)
				.Int("cx", site.X)
				.Int("cy", site.Y));
		}

		// F4: the safe-path base fallback is allowed (no construction yard) or refused (an own yard stands).
		void RecordFallbackGuard(Actor mcv, bool allowed, int ownYards, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", allowed ? "fallback_allowed" : "fallback_refused")
				.Str("reason", allowed ? "no_construction_yard" : "own_construction_yard_present")
				.Long("mcv_id", mcv.ActorID)
				.Int("own_yards", ownYards));
		}

		// MCV-DEPLOY-FAIL-01 rows (mcv topic). Observation only: each method returns at once unless the decision log is on (the existing switch, off by default).
		public const int McvSampleIntervalTicks = 300;

		// Called when the planner hands an MCV a site (a field or the base). Change-only: a re-issue of the same site returns before this row.
		void RecordMcvHandout(Actor mcv, McvHandoutKind kind, int field, CPos center, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "mcv_handout")
				.Str("reason", kind == McvHandoutKind.Base ? "base_try" : "field")
				.Long("mcv_id", mcv.ActorID)
				.Int("field", field)
				.Int("cx", center.X)
				.Int("cy", center.Y)
				.Int("mx", mcv.Location.X)
				.Int("my", mcv.Location.Y));
		}

		// Called once per own transform MCV, at its first guard pass (a new track). The tick is that pass, not the production tick: up to one guard interval later.
		// The start MCV is pre-placed, not produced: it gets this row too, and the analyzer excludes it as the baseline. The analyzer dedups by mcv_id, because mcvTracks can reset.
		void RecordMcvProduced(Actor mcv, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "mcv_produced")
				.Str("reason", "first_seen")
				.Long("mcv_id", mcv.ActorID)
				.Int("cx", mcv.Location.X)
				.Int("cy", mcv.Location.Y)
				.Bool("idle", mcv.IsIdle));
		}

		// Called when an MCV starts its queued safe route (McvSafeIssue): the waypoint count and the last cell. A field of -1 is the base route.
		void RecordMcvRouteStart(Actor mcv, int field, int waypoints, CPos last, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "mcv_route_start")
				.Str("reason", field < 0 ? "base_route" : "safe_route")
				.Long("mcv_id", mcv.ActorID)
				.Int("field", field)
				.Int("waypoints", waypoints)
				.Int("cx", last.X)
				.Int("cy", last.Y));
		}

		// Called when an idle MCV that was handed a site is past the grace (McvDeployFailed): one failed hand-out, with its age and the failure count.
		void RecordMcvDeployFailed(Actor mcv, McvPendingHandout pending, McvDeployFailState state, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "mcv_deploy_fail")
				.Str("reason", "idle_past_grace")
				.Str("kind", pending.Kind == McvHandoutKind.Base ? "base" : "field")
				.Long("mcv_id", mcv.ActorID)
				.Int("field", pending.Field)
				.Int("cx", pending.Center.X)
				.Int("cy", pending.Center.Y)
				.Int("mx", mcv.Location.X)
				.Int("my", mcv.Location.Y)
				.Int("age", tick - pending.IssueTick)
				.Int("failures", state.Failures));
		}

		// Called after a failure: the breaker has reached its limit, so the next request for this MCV gets one base try.
		void RecordMcvBreaker(Actor mcv, McvDeployFailState state, int maxFailed, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true || McvDeployFailure.Decide(state, maxFailed) != McvDeployPhase.Base)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "mcv_breaker")
				.Str("reason", "base_try_next")
				.Long("mcv_id", mcv.ActorID)
				.Int("failures", state.Failures)
				.Int("max", maxFailed));
		}

		// Sampled from the guard pass for every MCV that is alive and still carries its transform (not yet deployed): one row per McvSampleIntervalTicks.
		void RecordMcvPositionSample(Actor mcv, McvTrack track, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true || tick - track.SampleTick < McvSampleIntervalTicks)
				return;

			track.SampleTick = tick;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "mcv_sample")
				.Str("reason", "interval")
				.Long("mcv_id", mcv.ActorID)
				.Int("field", track.Field)
				.Int("cx", mcv.Location.X)
				.Int("cy", mcv.Location.Y)
				.Bool("idle", mcv.IsIdle));
		}

		void WriteSwitch(IBotDecisionSink sink, int tick, string name, bool value)
		{
			sink.Commit(BotDecisionLine.Begin("switch", tick, ModuleId)
				.Int("seat", Seat)
				.Str("name", name)
				.Str("value", value ? "on" : "off"));
		}
	}
}
