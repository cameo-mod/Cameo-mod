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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// W1-LOG-01: why a solo or team bot does not attack. The team order lifecycle (publish, push, cancel, done, handover, engaged) and the WAVE-MIN state
	/// (idle pool, joinable units, the bars, the open order's age) as decision-log rows. Observation only: enqueue through the existing sink, no scan beyond
	/// the idle pool, nothing written when the decision log is off.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		// A game cannot flood the file: team events are a few per minute, the cap is a backstop.
		const int TeamDecisionRowCap = 2000;
		int teamDecisionRows;

		static bool TeamDecisionEvent(string evt) =>
			evt is "team_order" or "team_push" or "team_cancel" or "team_done" or "team_handover" or "team_engaged" or "team_retarget" or "team_stall" or "army_reinforce" or "team_refit" or "team_shrink";

		/// <summary>One team lifecycle event as a decision row. Called from DiagnosticTeamEvent; `detail` is the event's own text (seq, why, age, blob, target).</summary>
		void TeamDecisionNote(string evt, string detail)
		{
			if (!DecisionLogOn || !TeamDecisionEvent(evt) || teamDecisionRows >= TeamDecisionRowCap)
				return;

			teamDecisionRows++;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "team")
				.Str("decision", evt)
				.Str("detail", detail ?? ""));
		}

		/// <summary>
		/// W1-LOG-01: which branch of TeamLeadHoldsLaunch holds the wave, for the team_lead_hold row. Read-only mirror of that method's branches (it does not call it or
		/// ArmyMayJoin, so nothing is pruned or cached); asked only when the decision log is on.
		/// </summary>
		string TeamHoldWhy()
		{
			var order = TeamLeadOpenOrder();
			if (ArmyLaunchArbiterOn)
			{
				if (!TeamLeadOn)
					return "arbiter_no_team_lead";

				if (order == null)
					return "arbiter_no_open_order";

				if (World.WorldTick < initialAttackDelay)
					return "arbiter_initial_delay";

				return order.Pushed ? "arbiter_pushed_below_wave_min" : "arbiter_below_join_floor";
			}

			if (teamLeadIsLeader)
				return "leader_below_min_units";

			return order == null ? "follower_no_order" : "follower_below_join_min";
		}

		/// <summary>The WAVE-MIN state row: what the launch gate sees right now. Read-only (no prune, no cache write).</summary>
		void DescribeWaveMinState(IBotDecisionSink sink, int tick)
		{
			var joinable = 0;
			foreach (var u in unitsHangingAroundTheBase)
				if (TeamLeadJoinableRead(u))
					joinable++;

			var (minUnits, minValue) = WaveMinActive ? WaveMinBars() : (0, 0);
			var order = teamLeadTeam?.Order;
			var open = TeamLeadOpenOrder() != null;

			sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "wave_min")
				.Bool("team_engaged", teamLeadEngaged)
				.Bool("is_leader", teamLeadIsLeader)
				.Bool("arbiter", ArmyLaunchArbiterOn)
				.Int("idle_pool", unitsHangingAroundTheBase.Count)
				.Int("joinable", joinable)
				.Long("pool_value", TeamLeadPoolValue())
				.Int("min_units", minUnits)
				.Int("min_value", minValue)
				.Bool("order_open", open)
				.Int("order_seq", order?.Seq ?? -1)
				.Str("order_phase", order == null ? "none" : order.Phase.ToString())
				.Str("order_cancel", order?.CancelReason ?? "")
				.Int("order_age", order == null ? -1 : tick - order.IssueTick)
				.Int("order_push_age", order == null || !order.Pushed ? -1 : tick - order.PushTick)
				.Int("initial_delay_left", System.Math.Max(0, initialAttackDelay - tick)));

			GatherHoldSnapshot(sink, tick, open ? order : null);
		}
	}
}
