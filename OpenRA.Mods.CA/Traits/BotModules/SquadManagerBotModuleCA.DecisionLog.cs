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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BDL-COMPLETE-01 commit 2: why the squad manager does or does not send an attack wave, and where its units are (idle pool, squads,
	/// their states). Observation only: it reads fields the module already keeps and changes nothing.
	/// </summary>
	public partial class SquadManagerBotModuleCA : IBotDecisionSource
	{
		CameoLogHub decisionHub;
		readonly BotDecisionReasonTracker attackDecision = new("attack");

		// The last measured launch inputs, kept for the decision and state records (plain copies, no effect on play).
		int bdlPool;
		int bdlPoolValue;
		int bdlRequiredValue;
		int bdlRequiredSize;
		int bdlMaxIdle;

		// ChatGPT RECOVERY_04 (launch inputs): true once this CreateAttackForce call has measured the inputs above. A hold decided before
		// that (team_lead_hold, blob_leader_hold) leaves them out of its row instead of showing the previous evaluation's numbers.
		bool bdlLaunchInputsCurrent;
		int bdlLaunchInputsTick = -1;

		public string ModuleId => "squad_manager";

		bool DecisionLogOn => decisionHub?.Decisions.Enabled == true && !IsTraitDisabled;

		int DecisionSeat => Array.IndexOf(World.Players, Player);

		void RegisterDecisionLog()
		{
			decisionHub = World.WorldActor.TraitOrDefault<CameoLogHub>();
			decisionHub?.RegisterDecisionSource(this, Player);
		}

		/// <summary>Records the outcome of one attack-force evaluation: "launch" or the hold reason, with the launch inputs when this evaluation measured them.</summary>
		void NoteAttack(string reason)
		{
			if (!DecisionLogOn)
				return;

			var line = attackDecision.Note(World.WorldTick, ModuleId, DecisionSeat, reason);
			if (line == null)
				return;

			if (reason == "team_lead_hold")
				line.Str("why", TeamHoldWhy()); // W1-LOG-01: which branch of the hold

			line.Bool("launch_inputs_current_evaluation", bdlLaunchInputsCurrent);
			if (bdlLaunchInputsCurrent)
				line.Int("pool", bdlPool)
					.Int("pool_value", bdlPoolValue)
					.Int("required_value", bdlRequiredValue)
					.Int("required_size", bdlRequiredSize)
					.Int("max_idle", bdlMaxIdle);

			decisionHub.Decisions.Commit(line.Int("squads", Squads.Count));
		}

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (IsTraitDisabled)
				return;

			var seat = DecisionSeat;
			void Switch(string name, bool on) => sink.Commit(BotDecisionLine.Begin("switch", tick, ModuleId)
				.Int("seat", seat).Str("name", name).Str("value", on ? "on" : "off"));

			Switch("value_only_attack_launch", Info.ValueOnlyAttackLaunch);
			Switch("cycling_counter", Info.CyclingCounter);
			Switch("use_missions", Info.UseMissions);
			Switch("stalemate_breaker", Info.StalemateBreakerEnabled);
			Switch("attack_liveness", Info.AttackLivenessEnabled);
			Switch("agg_team", Info.AggTeamEnabled);
			Switch("team_sync_attacks", Info.UseTeamSyncAttacks);
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (IsTraitDisabled)
				return;

			// Squads by type and state, for example "Rush/GroundUnitsAttackState:12;Protection/UnitsForProtectionIdleState:3".
			var groups = new SortedDictionary<string, int>(StringComparer.Ordinal);
			var inSquads = 0;
			foreach (var squad in Squads)
			{
				var state = squad.FuzzyStateMachine?.CurrentState?.GetType().Name ?? "none";
				var key = squad.Type + "/" + state;
				groups.TryGetValue(key, out var n);
				groups[key] = n + squad.Units.Count;
				inSquads += squad.Units.Count;
			}

			var text = new StringBuilder();
			foreach (var g in groups)
			{
				if (text.Length > 0)
					text.Append(';');
				text.Append(g.Key).Append(':').Append(g.Value);
			}

			sink.Commit(attackDecision.Describe(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", DecisionSeat)
				.Int("idle_pool", unitsHangingAroundTheBase.Count)
				.Int("units_in_squads", inSquads)
				.Int("squads", Squads.Count)
				.Str("squad_states", text.ToString())
				.Int("attack_delay_left", minAttackForceDelayTicks)
				.Int("desired_size", desiredAttackForceSize)
				.Int("desired_value", desiredAttackForceValue)
				.Int("launch_inputs_sample_tick", bdlLaunchInputsTick)
				.Int("pool", bdlPool)
				.Int("pool_value", bdlPoolValue)
				.Int("required_value", bdlRequiredValue)
				.Int("required_size", bdlRequiredSize)
				.Int("max_idle", bdlMaxIdle)));

			DescribeWaveMinState(sink, tick); // W1-LOG-01
			DescribeHarvRaidGate(sink, tick); // RAID-GATE-COUNT-01
		}
	}
}
