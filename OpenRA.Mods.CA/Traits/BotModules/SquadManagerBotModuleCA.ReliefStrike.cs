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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string ReliefStrike = "tl_relief_strike";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Allow one free wave-size squad to strike the observed attacker's base instead.")]
		public readonly bool ReliefStrikeEnabled = false;
	}

	public static class ReliefStrikeCA
	{
		public enum Exit { Keep, Closed, Rescue, Home }

		public static Exit Decide(bool home, bool active, bool falling, string victim, string liveVictim,
			uint enemy, uint liveEnemy)
		{
			if (home)
				return Exit.Home;
			if (!active || victim != liveVictim || enemy == 0 || liveEnemy == 0)
				return Exit.Closed;

			return falling ? Exit.Rescue : Exit.Keep;
		}

		public static int Eta(int length, int speed) =>
			length < 0 || speed <= 0 ? -1 : (int)(((long)length + speed - 1) / speed);

		public static bool Faster(int ally, int strike, int bar, int left) =>
			strike > 0 && strike <= left && (ally > left || 100L * ally >= (long)Math.Clamp(bar, 100, 400) * strike);

		public static bool Eligible(int units, long value, int minUnits, int minValue, long defence, int strength) =>
			units > 0 && value > 0 && units >= minUnits && value >= minValue &&
			defence >= 0 && 100L * value >= defence * Math.Clamp(strength, 100, 400);
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateReliefStrike;
		bool ReliefStrikeOn => Info.ReliefStrikeEnabled && !ablateReliefStrike.Off(Player, AblationIds.ReliefStrike);
		SquadCA strikeSquad;
		GroundUnitsAttackMoveStateCA strikeState;
		WPos strikePoint;
		TeamDefendCA.Alarm strikeAlarm;
		uint strikeEnemy;
#if CAMEO_DEV_LOGGING
		string strikeRefusal;
#endif

		readonly record struct StrikeChoice(SquadCA Squad, int Value, uint Id, WPos Point, int Ally, int Travel, int Bar);

		// Cache only observed positions and identifiers for the team.
		void RememberStrikeSites(TeamLeadTeam team, Dictionary<Player, List<(uint Id, WPos Pos)>> known, int now)
		{
			team.StrikeSites ??= new Dictionary<uint, List<(uint Id, WPos Pos)>>();
			team.StrikeSites.Clear();
			foreach (var pair in known)
				team.StrikeSites[pair.Key.PlayerActor.ActorID] = pair.Value;

			team.StrikeSeenAt = now;
		}

		bool StrikeHomeAlarm()
		{
			var guard = GetSquadOfType(SquadCAType.Protection);
			return CoreUnderAttackNow || StalemateUrgency?.StalemateHomeThreat != false ||
				(guard is { IsValid: true, IsTargetValid: true } && !defendTwoHome &&
				(World.Map.CellContaining(guard.Target.CenterPosition) - initialBaseCenter).LengthSquared <= (long)Info.MaxBaseRadius * Info.MaxBaseRadius);
		}

		bool ChooseStrike(SquadCA squad, TeamDefendCA.Alarm alarm, Actor seen, int left, out StrikeChoice choice)
		{
			choice = default;
			var team = teamLeadTeam;
			var now = World.WorldTick;
			if (seen?.Owner == null || !WaveMinActive || strikeSquad != null ||
				squad.Type != SquadCAType.Rush || !DefendAllyFreeSquad(squad) || FireSquadHeld(squad, ArmyDuty.AllyDefend) ||
				DisguiseFools(seen, Player.PlayerActor) ||
				StrikeHomeAlarm() || !TeamLeadFocusEnemy(seen.Owner))
			{
#if CAMEO_DEV_LOGGING
				strikeRefusal = "ineligible_or_home";
#endif
				return false;
			}

			var seat = seen.Owner.PlayerActor.ActorID;
			if (seat != team.StrikeEnemy || AheadProvider?.AheadEnemies is not { } facts)
			{
#if CAMEO_DEV_LOGGING
				strikeRefusal = "no_facts";
#endif
				return false;
			}

			var value = SquadValueOf(squad);
			var defence = -1;
			for (var i = 0; i < facts.Count; i++)
				if (facts[i].Seat == (int)seat && facts[i].Buildings > 0)
					defence = facts[i].DefenceValue;

			var (units, cost) = WaveMinBars();
			if (!ReliefStrikeCA.Eligible(squad.Units.Count, value, units, cost, defence, Info.ArmyAheadCounterPercent))
			{
#if CAMEO_DEV_LOGGING
				strikeRefusal = defence < 0 ? "unknown_defence" : "wave_or_strength";
#endif
				return false;
			}

			if (team.StrikeSites == null || now - team.StrikeSeenAt >= Math.Max(1, Info.TeamLeadCheckTicks))
			{
#if CAMEO_DEV_LOGGING
				var started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
				RememberStrikeSites(team, TeamLeadFocusKnown(), now);
#if CAMEO_DEV_LOGGING
				var micros = System.Diagnostics.Stopwatch.GetElapsedTime(started).Ticks / 10;
				if (DecisionLogOn && decisionHub?.Decisions.Enabled == true)
					decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
						.Int("seat", DecisionSeat).Str("topic", "tl_defend_team").Str("mode", "strike")
						.Str("phase", "sites").Long("site_scan_us", micros).Long("enemy_seat", seat));
#endif
			}

			if (!team.StrikeSites.TryGetValue(seat, out var sites) || sites.Count == 0)
			{
#if CAMEO_DEV_LOGGING
				strikeRefusal = "no_site";
#endif
				return false;
			}

			var from = squad.CenterPosition;
			var best = sites[0];
			foreach (var site in sites)
			{
				var d = (site.Pos - from).HorizontalLengthSquared;
				var prior = (best.Pos - from).HorizontalLengthSquared;
				if (d < prior || (d == prior && site.Id < best.Id))
					best = site;
			}

			// Arrival of the last member, as in T2's optimistic travel check. No path search per destination.
			var ally = 0;
			var strike = 0;
			foreach (var member in squad.Units)
			{
				var a = member.Actor;
				if (a == null || !a.IsInWorld || a.IsDead || a.Owner != Player || unitCannotBeOrdered(a))
				{
#if CAMEO_DEV_LOGGING
					strikeRefusal = "member";
#endif
					return false;
				}

				var speed = a.Info.TraitInfoOrDefault<MobileInfo>()?.Speed ?? 0;
				if (speed <= 0)
				{
#if CAMEO_DEV_LOGGING
					strikeRefusal = "speed";
#endif
					return false;
				}

				ally = Math.Max(ally, ReliefStrikeCA.Eta((a.CenterPosition - alarm.VictimPos).HorizontalLength, speed));
				strike = Math.Max(strike, ReliefStrikeCA.Eta((a.CenterPosition - best.Pos).HorizontalLength, speed));
			}

			var bar = RefineryLearn.Resolve(reliefKnobs, "relief.travel_ratio_pct", 150, 100, 400);
			if (!ReliefStrikeCA.Faster(ally, strike, bar, left) || !RallyReachable(squad.Units[0].Actor, World.Map.CellContaining(best.Pos)))
			{
#if CAMEO_DEV_LOGGING
				strikeRefusal = "eta_or_path";
#endif
				return false;
			}

			choice = new StrikeChoice(squad, value, best.Id, best.Pos, ally, strike, bar);
			return true;
		}

		void StartStrike(StrikeChoice choice, TeamDefendCA.Alarm alarm)
		{
			strikeEnemy = teamLeadTeam.StrikeEnemy;
			teamLeadTeam.StrikeUsed = true;
			strikeAlarm = alarm;
			strikePoint = choice.Point;
			strikeSquad = choice.Squad;
			strikeSquad.Target = Target.FromPos(strikePoint);
			strikeState = new GroundUnitsAttackMoveStateCA();
			strikeSquad.FuzzyStateMachine.ChangeState(strikeSquad, strikeState, false);
#if CAMEO_DEV_LOGGING
			StrikeRow("choice", choice.Id, choice.Ally, choice.Travel, choice.Bar);
			StrikeRow("start");
#endif
		}

		// Only the state instance we installed still belongs to this response. Never interrupt a later order or a flee.
		void MaintainReliefStrike()
		{
			var s = strikeSquad;
			var current = teamLeadTeam?.DefendAlarm;
			var next = current.GetValueOrDefault();
			var owns = s.IsValid && ReferenceEquals(s.FuzzyStateMachine?.CurrentState, strikeState) &&
				s.Target.Type == TargetType.Terrain && s.Target.CenterPosition == strikePoint;
			var home = StrikeHomeAlarm() || current?.VictimKey == teamLeadKey;
			var active = current is { } a && a.VictimKey == strikeAlarm.VictimKey &&
				TeamDefendCA.Active(World.WorldTick, a.Tick, Info.TeamLeadDefendTeamAlarmTicks);
			var rescue = active && (DefendArbiterOn
				? DefendArbiterCA.Ally(next.AttackValue, next.DefenceValue) == DefendPriority.P2AllyFalls
				: TeamDefendCA.WouldDie(next.AttackValue, next.DefenceValue, Info.TeamLeadDefendTeamDiePercent));
			var end = ReliefStrikeCA.Decide(home, active, rescue, strikeAlarm.VictimKey, next.VictimKey,
				strikeEnemy, teamLeadTeam?.StrikeEnemy ?? 0);
			if (owns && end == ReliefStrikeCA.Exit.Keep)
				return;

			if (owns && end == ReliefStrikeCA.Exit.Rescue)
			{
				DefendTwoPoint(s, DefendTwoSeenAttacker(next), next);
				s.FuzzyStateMachine.ChangeState(s, new GroundUnitsAttackMoveStateCA(), false);
			}
			else
			{
				defendTwoSquads.Remove(s);
				if (owns && home)
					s.FuzzyStateMachine.ChangeState(s, new GroundUnitsFleeStateCA(baseOnly: true), false);
				else if (owns)
				{
					s.Target = Target.Invalid;
					s.FuzzyStateMachine.ChangeState(s, new GroundUnitsIdleStateCA(), false);
				}
			}

#if CAMEO_DEV_LOGGING
			var contact = s.FuzzyStateMachine?.CurrentState is GroundUnitsAttackState;
			StrikeRow(!s.IsValid ? "lost" : !owns ? (contact ? "contact" : "handoff") :
				home ? "home" : end == ReliefStrikeCA.Exit.Rescue ? "rescue" : "closed");
#endif
			strikeSquad = null;
			strikeState = null;
		}

#if CAMEO_DEV_LOGGING
		void StrikeRow(string phase, uint site = 0, int ally = 0, int strike = 0, int bar = 0)
		{
			if (DecisionLogOn && decisionHub?.Decisions.Enabled == true)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
					.Int("seat", DecisionSeat).Str("topic", "tl_defend_team").Str("mode", "strike").Str("phase", phase)
					.Int("alarm_tick", strikeAlarm.Tick).Long("enemy_seat", strikeEnemy).Long("attacker", strikeAlarm.AttackerId).Long("site", site)
					.Int("ally_eta", ally).Int("strike_eta", strike).Int("bar", bar).Int("units", strikeSquad.Units.Count));
		}
#endif
	}
}
