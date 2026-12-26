#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	// ATTACK-NET-PUBLISH-01 part A (USER 12-23; finding B4_USER_ATTACK_FABLE_01 eab15cd5; Orchestrator rulings 1-3, 6). Owner: Fable.
	// Build 4 published a team attack on the WAVE-MIN bars alone (G5 t5401: 11 units / 4,500 against an enemy nobody had compared) and let a second
	// group of 9 / 2,070 join the same order (t6301); with a strong army of fewer units than the bar it never attacked (G4 t9000).
	// The test is asked at the publish, at the promotion of a rally order and at the one join gate (ArmyMayJoin); a lifted order carries its lift to every WAVE-MIN reader.
	// Part B (guard draft, core building, released guard) is a separate patch.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("ATTACK-NET-PUBLISH-01 (release switch; the DEV row is attack_net_publish_01; needs WAVE-MIN and the enemy estimate). On: a team attack order " +
			"is published, promoted or joined a second time only after the net-fight test (blob value against the estimated enemy army times the learned " +
			"wave.net_margin_permille). A fresh sighting the blob beats drops the unit bar; the value bar stays. Off: the WAVE-MIN bars alone decide.")]
		public readonly bool AttackNetPublish = false;

		[Desc("ATTACK-NET-PUBLISH-01: the longest wait, in ticks, of a blob the bars would send while the enemy army is unknown and the estimate calls " +
			"the blob too small. Once per episode (an episode ends when an attack order is published). A budget, not a learned value.")]
		public readonly int AttackNetHoldTicks = 1500;
	}

	public static partial class AblationIds
	{
		public const string AttackNetPublish01 = "attack_net_publish_01";
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateAttackNet;

		// The last publish or promotion test said Lift; read by AttackNetPublished in the same pass.
		bool attackNetLift;

		// TEAM-ORDER-FIT-01: all enemy armies together as the last AttackNetEnemy read them (the lift keeps this number, the hold reads the seat).
		long attackNetAll;
#if CAMEO_DEV_LOGGING
		string attackNetRowLast;
		int attackNetRowTick = -600;
#endif

		/// <summary>The net-fight test acts: the switch, the one launcher (no order is issued outside the publish then), WAVE-MIN itself and the DEV row.</summary>
		internal bool AttackNetOn => Info.AttackNetPublish && ArmyLaunchArbiterOn && WaveMinActive && !ablateAttackNet.Off(Player, AblationIds.AttackNetPublish01);

		/// <summary>The open order was published on a lift and has not pushed yet: its unit bar is the join floor for the WAVE-MIN readers of that phase (join, arrival bar, timeout).</summary>
		internal bool AttackNetLifted => AttackNetOn && TeamLeadOpenOrder() is { } open && AttackNetCA.LiftApplies(open.NetLift, open.Pushed);

		/// <summary>
		/// The enemy army of the bot's own estimate (fog-honest: located, aged and assumed parts; never hidden state) and whether the main target's army
		/// was seen recently. False = no armed estimate, the caller keeps the ordinary bars. The window is the one the ahead ratio uses.
		/// </summary>
		bool AttackNetEnemy(int now, out long enemy, out long seen, out bool fresh, WPos? at = null, uint targetId = 0)
		{
			enemy = 0;
			seen = 0;
			fresh = false;
			if (enemyEstimates == null)
				return false;

			foreach (var estimate in enemyEstimates)
			{
				if (!estimate.Armed || estimate.Current == null)
					continue;

				enemy = estimate.EnemyArmyTotal;
				attackNetAll = enemy;
				// TEAM-ORDER-FIT-01 (row team_order_fit_01): the blob meets the army of the seat the team attacks and what its allies have at the target; the sum of all enemies is the 1v1 rule.
				var main = TeamOrderFitSeat(EffectiveMainTarget(), targetId);
				if (main != null)
				{
					if (TeamOrderFitOn)
						enemy = TeamOrderFitEnemy(estimate.EnemyArmy(main), main, at, enemy);

					seen = estimate.SeenNow(main);
					fresh = AttackNetCA.Fresh(estimate.AgeTicks(main), now - estimate.Tick, Math.Max(Info.TeamLeadPoolMaxAgeTicks, 4 * Info.ArmyAheadScanTicks));
				}

				return true;
			}

			return false;
		}

		/// <summary>
		/// The publish and the promotion: the ready answer of the bars, after the net-fight test. <paramref name="cadence"/> = an order could go out on this pass,
		/// so a hold costs a real chance. <paramref name="why"/> names a hold of a blob the bars would send. The hold clock is the team's, so a new leader inherits it.
		/// </summary>
		bool AttackNetReady(bool barsReady, int units, long value, long valueBar, bool allIn, bool cadence, int now, string site, out string why)
		{
			why = null;
			attackNetLift = false;
			AttackNetNotePass(site, now);
			var team = teamLeadTeam;
			if (!AttackNetOn || team == null)
				return barsReady;

			var estimate = AttackNetEnemy(now, out var enemy, out var seen, out var fresh);
			var margin = TeamLeadRaiderKnob(AttackNetCA.Knob, AttackNetCA.Prior, AttackNetCA.Min, AttackNetCA.Max);
			var beats = AttackNetCA.Known(fresh, enemy) && AttackNetCA.Beats(value, enemy, margin);
			var verdict = AttackNetCA.Judge(allIn, estimate, fresh, beats, barsReady && cadence, AttackNetCA.HoldOpen(now, team.NetHoldStart, Info.AttackNetHoldTicks));
			verdict = TeamOrderFitCA.LiftNeedsAll(verdict, AttackNetCA.Beats(value, attackNetAll, margin));
			if (verdict == AttackNetCA.Verdict.Hold)
			{
				if (team.NetHoldStart < 0)
					team.NetHoldStart = now;

				AttackNetAskScout(now);
			}

			var ready = AttackNetCA.Ready(verdict, barsReady, units, value, Info.TeamLeadJoinMinUnits, valueBar);
			attackNetLift = ready && !barsReady;
			if (barsReady && !ready)
				why = AttackNetCA.Why(verdict);

			AttackNetRow(site, verdict.ToString().ToLowerInvariant(), units, value, valueBar, enemy, seen, fresh, margin, now);
			return ready;
		}

		/// <summary>An attack order went out (published, or promoted from a rally order): the episode ends, and an order that left on a lift carries it. A rally order ends nothing.</summary>
		void AttackNetPublished(TeamLeadOrder order, bool attack)
		{
			if (!attack || order == null)
				return;

			order.NetLift = attackNetLift;
			attackNetLift = false;
			if (teamLeadTeam != null)
				teamLeadTeam.NetHoldStart = -1;
		}

		/// <summary>
		/// Asked by ArmyMayJoin, the one gate of every wave that forms for an open order. The leader's group is the team's idle blob as reported now: the blob the
		/// publish tested passes again on the same pass, a small group gathered later (a guard lend, new units) does not and stays in the pool. In a team game the value
		/// the followers have committed to this order counts too, and a held leader is released when the episode hold is spent. Followers follow the
		/// leader's order as before; a rally order and an all-in order are not asked. Merges into a gathering squad and the WAVE-MIN reinforcement of a pushed order
		/// do not come through here and keep their own rules.
		/// </summary>
		bool AttackNetJoin(TeamLeadOrder order, int now)
		{
			if (!AttackNetOn || order == null || order.GatherOnly || order.AllIn || !TeamLeadIsLeader || teamLeadTeam == null)
				return true;

			var teamGame = !WaveStartIsDuel();
			var value = teamLeadTeam.Pool(now, Info.TeamLeadPoolMaxAgeTicks).Value + (teamGame ? order.CommittedTotals().Value : 0);
			var estimate = AttackNetEnemy(now, out var enemy, out var seen, out var fresh, order.Target, order.TargetActorId);
			var margin = TeamLeadRaiderKnob(AttackNetCA.Knob, AttackNetCA.Prior, AttackNetCA.Min, AttackNetCA.Max);
			var valueBar = WaveMinBars().Value;
			var passes = AttackNetCA.JoinKnown(AttackNetCA.JoinPasses(false, estimate, fresh, AttackNetCA.Beats(value, enemy, margin), value, valueBar), teamGame, estimate, fresh, enemy);
			if (!passes && teamGame)
			{
				// Orchestrator 12-23: a held leader is released by the same episode clock as the unknown-enemy hold.
				if (teamLeadTeam.NetHoldStart < 0)
					teamLeadTeam.NetHoldStart = now;

				passes = AttackNetCA.JoinReleased(false, true, AttackNetCA.HoldOpen(now, teamLeadTeam.NetHoldStart, Info.AttackNetHoldTicks));
			}

			AttackNetRow("join", passes ? "pass" : "held", -1, value, valueBar, enemy, seen, fresh, margin, now);
			return passes;
		}

		/// <summary>
		/// The remnant rule after the push: a squad of the wave that left on a lift goes on with the join floor as its unit bar and the plain value bar.
		/// A group formed after the push (a reinforcement, a fire rejoin) is not such a squad and keeps the plain bars.
		/// </summary>
		bool AttackNetWaveCarries(SquadCA s, TeamLeadOrder order)
		{
			if (!AttackNetOn || order == null || !AttackNetCA.WaveSquad(order.NetLift, order.Pushed, s.FormedTick, order.PushTick))
				return false;

			var bars = WaveMinBars();
			return WaveMinCA.Passes(s.Units.Count, SquadValueOf(s), AttackNetCA.LiftedUnits(bars.Units, Info.TeamLeadJoinMinUnits, true), bars.Value);
		}

		// Unknown enemy: the scout module is asked to look at the last team target (a request through the existing raid seam, no vision granted). A live raid request is not replaced.
		void AttackNetAskScout(int now)
		{
			if (teamLeadTeam == null || teamLeadTeam.LastTargetTick < 0 || (raidScoutTick >= 0 && now - raidScoutTick <= RaidValue(RaidKey.LostRecon)))
				return;

			RaidAskScout(new List<CPos> { World.Map.CellContaining(teamLeadTeam.LastTarget) }, now);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void AttackNetRow(string site, string verdict, int units, long value, long valueBar, long enemy, long seen, bool fresh, int margin, int now)
		{
#if CAMEO_DEV_LOGGING
			var key = site + verdict;
			if (DiagnosticWriter == null || (key == attackNetRowLast && now - attackNetRowTick < 600))
				return;

			attackNetRowLast = key;
			attackNetRowTick = now;
			DiagnosticTeamEvent("attack_net", "site=" + site + " verdict=" + verdict + " blob=" + units + "/" + value + " value_bar=" + valueBar + " enemy=" + enemy
				+ " seen=" + seen + " fresh=" + (fresh ? 1 : 0) + " margin=" + margin + " hold_start=" + (teamLeadTeam?.NetHoldStart ?? -1));
#endif
		}
	}
}
