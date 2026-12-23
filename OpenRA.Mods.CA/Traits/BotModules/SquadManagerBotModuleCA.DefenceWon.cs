#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// SMART-B1-DEFENCE-WON-01 (USER 2026-12-22, SMART_BOT_PROGRAM_01 B1): after a won home or team defence the team order is all-in and goes after the beaten attackers.
	// One more ahead input behind the triggers: the same start tick, the same "not while behind", the same de-escalation. The wave minimum is unchanged, so the freed
	// defenders only count; nothing below the bars attacks. Observation only: what is counted and followed is what the bot sees near the defended base.
	public partial class SquadManagerBotModuleCA
	{
		// What was last seen of one enemy of the alarm in hand.
		sealed class DefenceWonSighting
		{
			public Actor Enemy;
			public IHealth Health;
			public int Value, Tick;
			public WPos Pos;
		}

		// A look is a circle query, so not every tick.
		const int DefenceWonLookTicks = 10;

		// The DEV row latch of this input: the number after the last AheadTrigger.
		const int DefenceWonFired = (int)AheadTrigger.Super + 1;

		AblationLatch ablateDefenceWon;
		readonly SortedDictionary<uint, DefenceWonSighting> defenceWonSeen = new();
		readonly DefenceWonLedger defenceWonKills = new();
		WPos defenceWonBase;
		bool defenceWonAlarm, defenceWonEnemySeen;
		int defenceWonAlarmTick = -1, defenceWonSeq = -1, defenceWonLookTick = -1;
		long defenceWonSent, defenceWonKills0, defenceWonLosses0;

		bool DefenceWonOn => ArmyAheadOn && Info.ArmyAheadDefenceWonEnabled && !ablateDefenceWon.Off(Player, AblationIds.SqAheadDefenceWon);

		int DefenceWonKillBar => TeamLeadRaiderKnob(AllInAhead.DefenceWonKillKnob, AllInAhead.DefenceWonKillPrior, AllInAhead.DefenceWonKillMin, AllInAhead.DefenceWonKillMax);

		int DefenceWonRatioBar => TeamLeadRaiderKnob(AllInAhead.DefenceWonRatioKnob, AllInAhead.DefenceWonRatioPrior, AllInAhead.DefenceWonRatioMin, AllInAhead.DefenceWonRatioMax);

		int DefenceWonWindow => TeamLeadRaiderKnob(AllInAhead.DefenceWonWindowKnob, AllInAhead.DefenceWonWindowPrior, AllInAhead.DefenceWonWindowMin, AllInAhead.DefenceWonWindowMax);

		// Leader only, on the assign pass: the alarm of the own home or of an ally, the enemies seen there and what of them is seen destroyed.
		void DefenceWonWatch()
		{
			if (!TeamLeadIsLeader || !DefenceWonOn)
				return;

			var now = World.WorldTick;
			var alarm = DefenceWonAlarm(now, out var centre);
			if (alarm)
			{
				// A new alarm starts with no enemy of the one before.
				if (!defenceWonAlarm)
				{
					defenceWonSeen.Clear();
					defenceWonLookTick = -1;
				}

				defenceWonBase = centre;
				defenceWonAlarmTick = now;
			}

			defenceWonAlarm = alarm;
			DefenceWonOrder(now);

			// Nothing to watch without an alarm inside the window.
			if (defenceWonAlarmTick < 0 || now - defenceWonAlarmTick > DefenceWonWindow)
			{
				defenceWonSeen.Clear();
				defenceWonEnemySeen = false;
				defenceWonLookTick = -1;
				return;
			}

			if (defenceWonLookTick >= 0 && now - defenceWonLookTick < DefenceWonLookTicks)
				return;

			DefenceWonLook(now);
		}

		bool DefenceWonHomeAlarm()
		{
			var urgency = StalemateUrgency;
			return urgency != null && (urgency.StalemateHomeThreat || urgency.StalemateHomeLatch);
		}

		// The alarm in force: the own home first, else the team alarm of a damaged ally.
		bool DefenceWonAlarm(int now, out WPos centre)
		{
			if (DefenceWonHomeAlarm())
			{
				centre = AggTeamHomePos();
				return true;
			}

			if (teamLeadTeam?.DefendAlarm is { } team && TeamDefendCA.Active(now, team.Tick, Info.TeamLeadDefendTeamAlarmTicks))
			{
				centre = team.VictimPos;
				return true;
			}

			centre = defenceWonBase;
			return false;
		}

		void DefenceWonLook(int now)
		{
			var radius = WDist.FromCells(Info.DefendAllyRadiusCells);
			// The look before this one; a watch that paused has none.
			var previous = now - defenceWonLookTick <= 2 * DefenceWonLookTicks ? defenceWonLookTick : -1;
			defenceWonLookTick = now;
			defenceWonEnemySeen = false;
			foreach (var a in VisibleEnemiesNear(defenceWonBase, radius))
			{
				if (a.Info.HasTraitInfo<AttackBaseInfo>())
					defenceWonEnemySeen = true;

				if (!defenceWonSeen.TryGetValue(a.ActorID, out var sighting))
					defenceWonSeen.Add(a.ActorID, sighting = new DefenceWonSighting { Enemy = a, Health = a.TraitOrDefault<IHealth>(), Value = UnitValue(a) });

				sighting.Pos = a.CenterPosition;
				sighting.Tick = now;
			}

			List<uint> gone = null;
			foreach (var (id, seen) in defenceWonSeen)
			{
				// Only an enemy seen at the look before is read at all. One seen now is up to date; one out of sight longer has left, at the place it was last seen.
				if (seen.Tick != previous)
					continue;

				var dead = seen.Health != null && seen.Health.IsDead;
				if (dead || seen.Enemy.Disposed)
				{
					// It ended out of sight: for the bot it left.
					if (!Player.Shroud.IsVisible(seen.Pos))
						continue;

					// Seen destroyed near the defended base. Gone without dying (it changed form) is no kill.
					if (dead && (seen.Pos - defenceWonBase).HorizontalLengthSquared <= radius.LengthSquared)
						defenceWonKills.Kill(now, seen.Value);

					(gone ??= new List<uint>()).Add(id);
				}
				else if (seen.Enemy.IsInWorld && IsNotHiddenUnit(seen.Enemy))
				{
					// Out of the circle and still in sight: followed for the chase.
					seen.Pos = seen.Enemy.CenterPosition;
					seen.Tick = now;
				}
			}

			if (gone != null)
				foreach (var id in gone)
					defenceWonSeen.Remove(id);
		}

		// The counter-attack of this rule while its order is open: a new home alarm ends the all-in, and its end writes the outcome.
		void DefenceWonOrder(int now)
		{
			var open = TeamLeadOpenOrder();
			var counter = open != null && open.AllInWhy == AllInAhead.WhyDefenceWon ? open : null;
			if (defenceWonSeq >= 0 && (counter == null || counter.Seq != defenceWonSeq))
			{
				DefenceWonResult(now);
				defenceWonSeq = -1;
			}

			if (counter == null)
				return;

			if (defenceWonSeq < 0)
			{
				// The kills that started it are used up: one won defence, one counter-attack.
				defenceWonKills.Clear();
				defenceWonSeq = counter.Seq;
				AheadScan(now);
				defenceWonKills0 = aheadView.Kills;
				defenceWonLosses0 = aheadView.Losses;
			}

			if (DefenceWonHomeAlarm())
			{
				AheadRecord("all_in_ahead_end", counter.AllInWhy, AheadObservedRatio(aheadView), now);
				counter.ClearAllIn();
				aheadLastFired = -1;
			}
		}

		// DEV row (the writer is null in a release build): the team's kills and losses over the counter-attack against the value sent.
		void DefenceWonResult(int now)
		{
			if (DiagnosticWriter == null)
				return;

			AheadScan(now);
			DiagnosticTeamEvent("defence_won_result", "seq=" + defenceWonSeq + " sent=" + defenceWonSent + " killed=" + (aheadView.Kills - defenceWonKills0)
				+ " lost=" + (aheadView.Losses - defenceWonLosses0) + " tick=" + now + " seat=" + teamLeadKey);
		}

		// From AheadWhy when no trigger fired (so: past the start tick and not behind): the reason of a counter-attack after a won defence, or null.
		string DefenceWonWhy(int now)
		{
			if (!DefenceWonOn || defenceWonSeq >= 0 || teamLeadTeam == null)
				return null;

			var own = teamLeadTeam.Pool(now, Info.TeamLeadPoolMaxAgeTicks).Value;
			var leaving = 0L;
			foreach (var seen in defenceWonSeen.Values)
				leaving += seen.Value;

			var destroyed = defenceWonKills.Destroyed(now, DefenceWonWindow);
			if (!AllInAhead.DefenceWon(defenceWonAlarm, defenceWonEnemySeen, destroyed, DefenceWonKillBar, own, leaving, DefenceWonRatioBar))
				return null;

			if (aheadLastFired != DefenceWonFired)
			{
				aheadLastFired = DefenceWonFired;
				AheadRecord("all_in_ahead", AllInAhead.WhyDefenceWon, AllInAhead.RatioPct(own, leaving), now);
			}

			defenceWonSent = own;
			return AllInAhead.WhyDefenceWon;
		}

		// Where the beaten attackers were last seen: of those not seen destroyed, the latest sighting, then the most valuable.
		bool DefenceWonChase(out WPos target)
		{
			DefenceWonSighting best = null;
			foreach (var seen in defenceWonSeen.Values)
				if (best == null || seen.Tick > best.Tick || (seen.Tick == best.Tick && seen.Value > best.Value))
					best = seen;

			target = best?.Pos ?? WPos.Zero;
			return best != null;
		}

		// A new attack order of this rule: the chase place instead of the normal pick; nothing seen leaving = the normal pick stands.
		void DefenceWonAim(string allIn, ref bool picked, ref WPos target, ref uint targetId)
		{
			if (allIn != AllInAhead.WhyDefenceWon || !DefenceWonChase(out var chase))
				return;

			picked = true;
			target = chase;
			targetId = 0;
		}

		// The same for an order that was already open when the rule marked it.
		void DefenceWonAim(TeamLeadOrder order)
		{
			if (order.AllInWhy == AllInAhead.WhyDefenceWon && DefenceWonChase(out var chase))
				order.Retarget(chase, 0);
		}
	}
}
