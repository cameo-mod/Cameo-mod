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
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TEAM-CLUSTER-01 early slice tc_need_cap (pending/TEAM_CLUSTER_DESIGN_01.md section 6, note 03 B2 and B6; Orchestrator rulings 2026-11-28).
	// USER report (Hexodus): ten bots sent their whole free armies into one order. With the row on, an order that is too small to split into prongs commits
	// max(need, wave bar) x margin; the nearest seats fill it and the others keep their armies at home. A pincer order, an all-in and a rally are not capped.
	// The need is what the bot remembers of the enemy's defences around the target (fog memory only). The enemy army near the target is not known by position
	// today and is not counted (stated limit). The row is off in code and classic: with it off no line below changes the order stream.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateTcNeedCap;
		IBotRememberedDefenceProvider[] needCapDefences;
		IBotLearnedKnobs needCapKnobs;
		bool needCapKnobsRead;

		/// <summary>tc_need_cap: a team wave too small to split is capped by the need of its target.</summary>
		internal bool TcNeedCapOn => ArmyLaunchArbiterOn && WaveMinActive && Info.TcNeedCapEnabled && !ablateTcNeedCap.Off(Player, AblationIds.TcNeedCap);

		void NeedCapPublishHome(TeamLeadTeam team)
		{
			if (TcNeedCapOn)
				team.PublishHome(teamLeadKey, AggTeamHomePos());
		}

		// The remembered enemy defences that reach the surroundings of the target (their own range plus the squads' scan radius).
		long NeedCapNeed(WPos target)
		{
			needCapDefences ??= Player.PlayerActor.TraitsImplementing<IBotRememberedDefenceProvider>().ToArray();
			var cell = World.Map.CellContaining(target);
			long need = 0;
			foreach (var provider in needCapDefences)
				foreach (var d in provider.RememberedDefences())
					if (d.Enemy != null && !Player.IsAlliedWith(d.Enemy) && (d.Cell - cell).Length <= d.MaxRangeCells + Info.AttackScanRadius)
						need += d.Value;

			return need;
		}

		// Leader only, once per attack order. No allotment is written when nothing can be capped or the capped wave would miss the unit bar: the order then takes whole pools, as before.
		void NeedCapAllot(TeamLeadTeam team, TeamLeadOrder order, WPos target, int barUnits, long barValue, int now)
		{
			if (!TcNeedCapOn || order.HasProngs)
				return;

			if (!needCapKnobsRead)
			{
				needCapKnobsRead = true;
				needCapKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			var pools = team.FreshPools(now, Info.TeamLeadPoolMaxAgeTicks);
			var margin = RefineryLearn.Resolve(needCapKnobs, "team_cluster.need_margin", Info.TcNeedMarginPermille, WaveNeedCap.MinMarginPermille, WaveNeedCap.MaxMarginPermille);
			var need = NeedCapNeed(target);
			var cap = WaveNeedCap.Cap(need, margin, barValue);
			if (cap <= 0 || pools.Count == 0)
				return;

			var keys = new string[pools.Count];
			var members = new (string Key, long Pool, int TravelTicks)[pools.Count];
			for (var i = 0; i < pools.Count; i++)
			{
				keys[i] = pools[i].Key;
				members[i] = (pools[i].Key, pools[i].Value, (pools[i].Home - target).Length / 1024);
			}

			// The value cap must not push the wave under the unit bar: raise it once by the missing share; still short = not capped.
			long[] allot = null;
			var units = 0L;
			for (var pass = 0; pass < 2; pass++)
			{
				allot = WaveNeedCap.Allot(members, cap);
				units = NeedCapUnits(pools, allot);
				if (units >= barUnits)
					break;

				if (pass == 1 || units <= 0)
					return;

				cap = (cap * barUnits + units - 1) / units + 1;
			}

			order.SetAllotments(keys, allot);
			long pooled = 0, sent = 0;
			for (var i = 0; i < allot.Length; i++)
			{
				pooled += Math.Max(0, pools[i].Value);
				sent += allot[i];
			}

			DiagnosticTeamEvent("team_need_cap", "seq=" + order.Seq + " need=" + need + " bar=" + barUnits + "/" + barValue + " margin=" + margin + " cap=" + cap
				+ " pools=" + pooled + " sent=" + sent + " units=" + units + " seats=" + allot.Length);
		}

		/// <summary>The units a value allotment stands for, by the average unit value of each seat's pool (rounded down).</summary>
		internal static long NeedCapUnits(List<(string Key, int Units, long Value, WPos Home)> pools, long[] allot)
		{
			long units = 0;
			for (var i = 0; i < allot.Length; i++)
				if (pools[i].Value > 0)
					units += allot[i] * pools[i].Units / pools[i].Value;

			return units;
		}

		/// <summary>The value this seat may still send to the order: its allotment less what its own squads of the order hold now. long.MaxValue = not capped.</summary>
		long NeedCapRoom(TeamLeadOrder order)
		{
			if (order == null || teamLeadKey == null || !TcNeedCapOn)
				return long.MaxValue;

			var allot = order.AllotOf(teamLeadKey);
			if (allot < 0)
				return long.MaxValue;

			long committed = 0;
			foreach (var s in Squads)
				if (s.IsValid && (s.TeamPushSeq == order.Seq || (s.FuzzyStateMachine?.CurrentState is TeamLeadGatherStateCA g && ReferenceEquals(g.Order, order))))
					committed += SquadValueOf(s);

			return Math.Max(0, allot - committed);
		}

		/// <summary>A formed quiet squad may join the order whole: not capped, or its value less its largest unit is still under the seat's room.</summary>
		bool NeedCapSquadFits(SquadCA s, TeamLeadOrder order)
		{
			var room = NeedCapRoom(order);
			if (room == long.MaxValue)
				return true;

			long value = 0, largest = 0;
			foreach (var u in s.Units)
			{
				var unit = UnitValue(u.Actor);
				value += unit;
				largest = Math.Max(largest, unit);
			}

			return NeedCapFits(value, largest, room);
		}

		/// <summary>
		/// The one-unit bound for a whole group: there is room, and without its largest unit the group is under it. Every group the pool join forms
		/// (<see cref="NeedCapCut"/>) passes, so a squad formed for the order is never sent back.
		/// </summary>
		internal static bool NeedCapFits(long value, long largestUnit, long room) => room > 0 && value - largestUnit < room;

		/// <summary>
		/// Takes the pool units beyond <paramref name="room"/> out of the pool for one join (the first units stay until their value reaches the room, so the
		/// seat is over by at most one unit). Null = nothing held. <see cref="NeedCapGiveBack"/> puts them back right after the join.
		/// </summary>
		List<UnitWposWrapper> NeedCapHoldBack(long room)
		{
			if (room == long.MaxValue)
				return null;

			var cut = NeedCapCut(unitsHangingAroundTheBase.Count, i => UnitValue(unitsHangingAroundTheBase[i].Actor), room);
			if (cut >= unitsHangingAroundTheBase.Count)
				return null;

			var held = unitsHangingAroundTheBase.GetRange(cut, unitsHangingAroundTheBase.Count - cut);
			unitsHangingAroundTheBase.RemoveRange(cut, held.Count);
			return held;
		}

		void NeedCapGiveBack(List<UnitWposWrapper> held)
		{
			if (held != null)
				unitsHangingAroundTheBase.AddRange(held);
		}

		/// <summary>How many of the first units go: units are taken in pool order until their value reaches <paramref name="room"/>.</summary>
		internal static int NeedCapCut(int count, Func<int, long> valueOf, long room)
		{
			long kept = 0;
			for (var i = 0; i < count; i++)
			{
				if (kept >= room)
					return i;

				kept += valueOf(i);
			}

			return count;
		}
	}
}
