#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-BLOB-01 F1e E2 (row wave_bar_value_aware): the WAVE-MIN unit bar follows the value of the seat's eligible combat roster (see <see cref="WaveBarValueAware"/>), and one
	/// bar holds per wave generation (<see cref="WaveBarGeneration"/>). It is applied inside <see cref="WaveMinBars"/>, the one source of every WAVE-MIN reader (17 call sites:
	/// launch, publish, try-issue, push bar, bar-timeout push, keep-going, pincer, rejoin, stalemate gates, late push and the log rows), so no reader keeps the old 12 while another
	/// uses the dropped bar (Fable F1e C3).
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateWaveBarValueAware;
		readonly WaveBarGeneration waveBarGeneration = new();
		int waveBarFloor = -1;
		int waveBarLiveTick = -1;
		int waveBarLiveTier = -1;
		int waveBarLiveValueBar = -1;
		int waveBarLiveUnits;
		int waveBarLogTick = -1000;

		/// <summary>F1e E2: needs WAVE-MIN (it changes WAVE-MIN's unit bar and nothing else). Off = the tier unit bar as before.</summary>
		internal bool WaveBarValueAwareOn => Info.WaveBarValueAware && WaveMinActive && !ablateWaveBarValueAware.Off(Player, AblationIds.WaveBarValueAware);

		/// <summary>E2: the learned floor of the dropped bar, read once per game (registry wave.min_units_floor, rank 102; the Info value is the prior).</summary>
		int WaveBarFloor()
		{
			// ATTACK-BAR-LEARNED-01: in a 1v1 the start bar is the one learned value on the bar; the floor is fixed there, and its knob is neither read nor credited.
			if (WaveBarLearnedOn)
				return WaveStartBar.MinUnits;

			if (waveBarFloor >= 0)
				return waveBarFloor;

			return waveBarFloor = WaveBarValueAware.ClampFloor(TeamLeadRaiderKnob(WaveBarValueAware.FloorKnob, Info.WaveBarMinUnitsFloor,
				WaveBarValueAware.MinFloor, WaveBarValueAware.MaxFloor));
		}

		/// <summary>E2 / S13 T11: the wave generation is the team order from its issue until it is closed or cancelled; no team or no live order = no generation.</summary>
		int WaveBarOrderSeq()
		{
			var order = teamLeadTeam?.Order;
			return order != null && order.Phase != TeamLeadOrderPhase.Done ? order.Seq : WaveBarGeneration.NoOrder;
		}

		/// <summary>E2: the unit bar for <see cref="WaveMinBars"/>: frozen for the live order's generation, else the live value-aware bar. Never above the tier bar. A read never freezes.</summary>
		int WaveBarUnits(int tierUnits, int valueBar)
		{
			var seq = WaveBarOrderSeq();
			var live = waveBarGeneration.IsFrozen(seq) ? tierUnits : WaveBarLiveUnits(tierUnits, valueBar);
			return waveBarGeneration.Read(seq, live, tierUnits);
		}

		/// <summary>
		/// E2 / S13 T11, the ONLY writer of the generation bar (Fable E2 review F1/F2): called by the leader right after it issues the order (TeamLeadIssue) and by every member at
		/// the top of its join (TeamLeadJoin), both while the seat's launch roster is still in its pool. Write-once per order: the leader's join and every later join are no-ops.
		/// </summary>
		void WaveBarFreeze(TeamLeadOrder order)
		{
			if (order == null || !WaveBarValueAwareOn || waveBarGeneration.IsFrozen(order.Seq))
				return;

			var (tierUnits, valueBar) = WaveMinTierBars();
			if (waveBarGeneration.Freeze(order.Seq, WaveBarLiveUnits(tierUnits, valueBar)))
				WaveBarLog("frozen", order.Seq, tierUnits, valueBar, waveBarGeneration.Units, force: true);
#if CAMEO_DEV_LOGGING
			waveFrozenBinding = waveLiveBinding;
#endif
		}

		/// <summary>E2: the live value-aware bar, built at most once per tick per (tier bar, value bar).</summary>
		int WaveBarLiveUnits(int tierUnits, int valueBar)
		{
			var now = World.WorldTick;
			if (waveBarLiveTick == now && waveBarLiveTier == tierUnits && waveBarLiveValueBar == valueBar)
				return waveBarLiveUnits;

			var (units, value) = WaveBarEligibleRoster();
			waveBarLiveTick = now;
			waveBarLiveTier = tierUnits;
			waveBarLiveValueBar = valueBar;
			waveBarLiveUnits = WaveBarValueAware.UnitBar(tierUnits, valueBar, units, value, WaveBarFloor());
#if CAMEO_DEV_LOGGING
			var natural = WaveBarValueAware.UnitBar(tierUnits, valueBar, units, value, 1);
			waveLiveBinding = FloorDecides(waveBarFloor, tierUnits, natural, Info.TeamLeadJoinMinUnits, waveBarLiveUnits) ? waveBarFloor : 0;
#endif
			if (waveBarLiveUnits < tierUnits)
				WaveBarLog("live", WaveBarGeneration.NoOrder, tierUnits, valueBar, waveBarLiveUnits, force: false, units, value);

			return waveBarLiveUnits;
		}

		/// <summary>
		/// E2 (S12 delta): the eligible combat roster of this seat's idle army, the census the bar is built from: the pool plus (team leader on) the units of its quiet team-wave
		/// squads, counting only units that are combat-capable ground units (<see cref="WaveBarEligible"/>). A unit that fails the census does not lower the bar and does not help
		/// the combat units carry the value bar, so an expensive support unit never makes a wave ready.
		/// </summary>
		(int Units, long Value) WaveBarEligibleRoster()
		{
			var leases = BotUnitLeases.Of(Player);
			var units = 0;
			long value = 0;
			foreach (var u in unitsHangingAroundTheBase)
			{
				if (!WaveBarEligible(u.Actor, leases))
					continue;

				units++;
				value += UnitValue(u.Actor);
			}

			if (TeamLeadOn)
			{
				foreach (var s in Squads)
				{
					if (!TeamLeadWaveSquad(s))
						continue;

					foreach (var u in s.Units)
					{
						if (!WaveBarEligible(u.Actor, leases))
							continue;

						units++;
						value += UnitValue(u.Actor);
					}
				}
			}

			return (units, value);
		}

		/// <summary>
		/// E2 (S12 delta): combat-capable (armed), able to arrive with a ground wave (Mobile; never artillery or fire support, as <see cref="TeamLeadJoinable"/>), orderable and
		/// alive, not leased by another module (UBA), and healthy (at least WaveBarHealthyPct of its hit points). Reachability of the target stays with the order's own path check.
		/// </summary>
		bool WaveBarEligible(Actor a, IBotUnitLeases leases)
		{
			if (unitCannotBeOrdered(a) || !a.Info.HasTraitInfo<AttackBaseInfo>() || !a.Info.HasTraitInfo<MobileInfo>()
				|| Info.ArtilleryTypes.Contains(a.Info.Name) || Info.FireSupportTypes.Contains(a.Info.Name))
				return false;

			if (BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))
				return false;

			var health = a.TraitOrDefault<IHealth>();
			return health == null || health.MaxHP <= 0 || (long)health.HP * 100 >= (long)health.MaxHP * System.Math.Clamp(Info.WaveBarHealthyPct, 0, 100);
		}

		/// <summary>E2 decision row (topic wave_bar_value_aware): the bar dropped below the tier bar (live, at most once per 250 ticks) or was frozen for an order (once per order).</summary>
		void WaveBarLog(string reason, int seq, int tierUnits, int valueBar, int bar, bool force, int eligibleUnits = -1, long eligibleValue = -1)
		{
			var now = World.WorldTick;
			if (!DecisionLogOn || (!force && now - waveBarLogTick < 250))
				return;

			waveBarLogTick = now;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "wave_bar_value_aware")
				.Str("reason", reason)
				.Int("seq", seq)
				.Int("tier_units", tierUnits)
				.Int("value_bar", valueBar)
				.Int("bar", bar)
				.Int("floor", WaveBarFloor())
				.Int("eligible_units", eligibleUnits)
				.Long("eligible_value", eligibleValue));
		}

		/// <summary>
		/// S13 T8 (log row only, no behaviour change): the bar-timeout push is an explicit liveness override of the held push; record it with the arrived strength, the bars it
		/// passed and why.
		/// </summary>
		void TeamLeadBarTimeoutPushLog(TeamLeadOrder order, int now, int units, long value, int minUnits, int minValue)
		{
			if (!DecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tl_bar_timeout_push")
				.Str("reason", "liveness_override")
				.Int("seq", order.Seq)
				.Int("arrived_units", units)
				.Long("arrived_value", value)
				.Int("bar_units", minUnits)
				.Int("bar_value", minValue)
				.Int("committed_units", order.CommittedTotals().Units)
				.Int("held_ticks", order.PushBarSince >= 0 ? now - order.PushBarSince : -1));
		}
	}
}
