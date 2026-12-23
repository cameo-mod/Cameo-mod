#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ATTACK-BAR-LEARNED-01 (row wave_bar_learned): the learned start bar of a 1v1 (see <see cref="WaveStartBar"/>). It is applied inside <see cref="WaveMinTierBars"/>, so every
	/// WAVE-MIN reader follows it and there is no second path. Team games keep the difficulty line's bars. The engage check (tl_engage_line) does not read the bars and still
	/// decides last.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateWaveBarLearned;

		// 0 = not counted yet, 1 = a 1v1, -1 = not a 1v1. A team game stays a team game when players are defeated.
		int waveStartDuel;

		// The factor in use; 0 = not read yet.
		int waveStartPermille;

		/// <summary>The learned start bar acts: the switch, WAVE-MIN itself, the DEV row, and a match of one against one.</summary>
		internal bool WaveBarLearnedOn => Info.WaveBarLearned && WaveMinActive && !ablateWaveBarLearned.Off(Player, AblationIds.WaveBarLearned) && WaveStartIsDuel();

		bool WaveStartIsDuel()
		{
			if (waveStartDuel != 0)
				return waveStartDuel > 0;

			var enemies = 0;
			var allies = 0;
			foreach (var p in World.Players)
			{
				if (p == Player || p.NonCombatant)
					continue;

				if (Player.IsAlliedWith(p))
					allies++;
				else
					enemies++;
			}

			waveStartDuel = WaveStartBar.IsDuel(enemies, allies) ? 1 : -1;
			return waveStartDuel > 0;
		}

		/// <summary>The permille of the tier bars in use. The first reader reads it; afterwards only <see cref="WaveStartRefresh"/> changes it.</summary>
		int WaveStartPermille()
		{
			if (!WaveBarLearnedOn)
				return WaveStartBar.Plain;

			if (waveStartPermille == 0)
				WaveStartRefresh();

			return waveStartPermille;
		}

		/// <summary>
		/// Reads the factor again. Called by the leader's publish pass while no order is open, so the bars of an open order never move under it and the observed enemy style can
		/// still come in during the game.
		/// </summary>
		void WaveStartRefresh()
		{
			if (WaveBarLearnedOn)
				waveStartPermille = TeamLeadRaiderKnob(WaveStartBar.Knob, Info.WaveStartBarPermille, WaveStartBar.Min, WaveStartBar.Max);
		}

		/// <summary>The bars that decide about a pincer: with the learned start bar on, the unscaled ones, so a low bar never sends two small prongs.</summary>
		(int Units, int Value) WavePincerBars() => WaveBarLearnedOn ? WaveMinScaledBars(WaveStartBar.Plain) : WaveMinBars();

		/// <summary>
		/// Decision row (topic attack_bar): one per launched wave, at the push decision, in every game mode. The wave as it stands at the rally, the bars it passed, the difficulty
		/// line's own bars (the start value) and the factor between them (1000 = the learned bar is off here).
		/// </summary>
		void AttackBarRow(TeamLeadOrder order, int now)
		{
			if (!DecisionLogOn)
				return;

			var active = WaveMinActive;
			var (units, value) = order.ArrivedTotals();
			var (barUnits, barValue) = active ? WaveMinBars() : (0, 0);
			var (tierUnits, tierValue) = active ? WaveMinScaledBars(WaveStartBar.Plain) : (0, 0);
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "attack_bar")
				.Str("reason", order.AllIn ? "all_in" : WaveBarLearnedOn ? "learned" : "tier")
				.Int("seq", order.Seq)
				.Int("wave_units", units)
				.Long("wave_value", value)
				.Int("bar_units", barUnits)
				.Int("bar_value", barValue)
				.Int("tier_units", tierUnits)
				.Int("tier_value", tierValue)
				.Int("permille", WaveStartPermille())
				.Int("start_permille", Info.WaveStartBarPermille));
		}

#if CAMEO_DEV_LOGGING
		// The last publish pass whose blob was below the bars, and the order the bar decided (-1 = none).
		int waveStartBelowTick = -1;
		int waveStartSeq = -1;

		/// <summary>
		/// DEV credit: the bar decided a launch only when the publish pass right before this one was still below the bars. A blob that was ready earlier and waited for the cadence,
		/// a target or an open order says nothing about the bar.
		/// </summary>
		bool WaveStartDecides(bool ready, int now)
		{
			var below = waveStartBelowTick;
			waveStartBelowTick = ready ? -1 : now;
			return ready && below >= 0 && now - below <= 2 * Info.TeamLeadCheckTicks && WaveBarLearnedOn && WaveMinTierBars().Value > 0;
		}
#endif
	}
}
