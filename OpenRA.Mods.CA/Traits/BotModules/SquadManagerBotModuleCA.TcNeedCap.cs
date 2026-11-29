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
	// TEAM-CLUSTER-01 early slice tc_need_cap (pending/TEAM_CLUSTER_DESIGN_01.md section 6, note 03 B2 and B6; Orchestrator rulings 2026-11-28 and 2026-11-29).
	// USER report (Hexodus): ten bots sent their whole free armies into one order. With the row on, an order that is too small to split into prongs commits
	// max(need, wave bar) x margin; the nearest seats fill it and the others keep their armies at home. A pincer order, an all-in and a rally are not capped.
	// The wave must still pass BOTH bars: a seat with an allotment keeps sending while its committed value is under its allotment OR the order holds fewer
	// units than the unit bar. Both are counted on the actual units, never on averages.
	// The need is what the bot remembers of the enemy's defences around the target (fog memory only). The enemy army near the target is not known by position
	// today and is not counted (stated limit, follow-up TC-NEED-02). The row is off in code and classic: with it off no line below changes the order stream.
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

		// Leader only, once per attack order. No allotment is written when nothing can be capped: the order then takes whole pools, as before.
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
			var units = new int[pools.Count];
			var members = new (string Key, long Pool, int TravelTicks)[pools.Count];
			for (var i = 0; i < pools.Count; i++)
			{
				keys[i] = pools[i].Key;
				units[i] = pools[i].Units;
				members[i] = (pools[i].Key, pools[i].Value, (pools[i].Home - target).Length / 1024);
			}

			// The value allotment, then the next-nearest seats are opened until the opened seats hold the unit bar between them (published unit counts).
			var allot = WaveNeedCap.Allot(members, cap);
			WaveNeedCap.OpenForUnits(members, units, allot, barUnits);
			order.SetAllotments(keys, allot, barUnits);
			long pooled = 0, sent = 0;
			var open = 0;
			for (var i = 0; i < allot.Length; i++)
			{
				pooled += Math.Max(0, pools[i].Value);
				sent += allot[i];
				if (allot[i] > 0)
					open++;
			}

			DiagnosticTeamEvent("team_need_cap", "seq=" + order.Seq + " need=" + need + " bar=" + barUnits + "/" + barValue + " margin=" + margin + " cap=" + cap
				+ " pools=" + pooled + " allotted=" + sent + " open=" + open + " seats=" + allot.Length);
		}

		/// <summary>
		/// What this seat may still send to the order (false = not capped). The value room is its allotment less what its own squads of the order hold now;
		/// the unit room is what the order still misses of the unit bar. A seat without an allotment has neither.
		/// </summary>
		bool NeedCapRoom(TeamLeadOrder order, out long valueRoom, out int unitRoom)
		{
			valueRoom = 0;
			unitRoom = 0;
			if (order == null || teamLeadKey == null || !TcNeedCapOn)
				return false;

			var allot = order.AllotOf(teamLeadKey);
			if (allot < 0)
				return false;

			long ownValue = 0;
			var ownUnits = 0;
			foreach (var s in Squads)
				if (s.IsValid && (s.TeamPushSeq == order.Seq || (s.FuzzyStateMachine?.CurrentState is TeamLeadGatherStateCA g && ReferenceEquals(g.Order, order))))
				{
					ownValue += SquadValueOf(s);
					ownUnits += s.Units.Count;
				}

			NeedCapOpen(allot, ownValue, order.AllotBarUnits, order.CommittedTotals().Units, ownUnits, out valueRoom, out unitRoom);
			return true;
		}

		/// <summary>
		/// Both limits of a seat (Orchestrator ruling 2026-11-29): room stays open while its committed value is under its allotment OR the order holds fewer
		/// units than the unit bar. The order's units are its squads' reports, never less than the seat's own. No allotment: no room at all.
		/// </summary>
		internal static void NeedCapOpen(long allot, long ownValue, int barUnits, int orderUnits, int ownUnits, out long valueRoom, out int unitRoom)
		{
			valueRoom = 0;
			unitRoom = 0;
			if (allot <= 0)
				return;

			valueRoom = Math.Max(0, allot - ownValue);
			unitRoom = Math.Max(0, barUnits - Math.Max(orderUnits, ownUnits));
		}

		/// <summary>How many of the first units go: units are taken in order while their value is under <paramref name="valueRoom"/> OR their count is under <paramref name="unitRoom"/>.</summary>
		internal static int NeedCapCut(int count, Func<int, long> valueOf, long valueRoom, int unitRoom)
		{
			long kept = 0;
			for (var i = 0; i < count; i++)
			{
				if (kept >= valueRoom && i >= unitRoom)
					return i;

				kept += valueOf(i);
			}

			return count;
		}

		/// <summary>
		/// Takes the pool units beyond the room out of the pool for one join. Null = nothing held. <see cref="NeedCapGiveBack"/> puts them back right after.
		/// Bounds, stated: with the unit room at 0 the seat is over its value allotment by at most one unit. While the unit room is open the value can go
		/// further over (several costly units may be needed for the unit bar), and several open seats can each send up to the unit bar before the squads
		/// report (at most open seats x unit bar units). The cap limits the blob; it is not an exact quota.
		/// </summary>
		List<UnitWposWrapper> NeedCapHoldBack(bool capped, long valueRoom, int unitRoom)
		{
			if (!capped)
				return null;

			var cut = NeedCapCut(unitsHangingAroundTheBase.Count, i => UnitValue(unitsHangingAroundTheBase[i].Actor), valueRoom, unitRoom);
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

		/// <summary>
		/// A formed quiet squad before it joins the order (Orchestrator ruling 2026-11-29: never admitted whole). Its members nearest to the target stay until
		/// the room is used (the same bound as the pool join); the rest goes back to the pool. False = no room at all: the caller sends the whole squad home.
		/// </summary>
		bool NeedCapTrim(SquadCA s, TeamLeadOrder order)
		{
			if (!NeedCapRoom(order, out var valueRoom, out var unitRoom))
				return true;

			if (valueRoom <= 0 && unitRoom <= 0)
				return false;

			var target = order.Target;
			var byDistance = new int[s.Units.Count];
			var distance = new long[s.Units.Count];
			for (var i = 0; i < byDistance.Length; i++)
			{
				byDistance[i] = i;
				var a = s.Units[i].Actor;
				distance[i] = a == null || a.IsDead || !a.IsInWorld ? long.MaxValue : (a.CenterPosition - target).HorizontalLengthSquared;
			}

			Array.Sort(byDistance, (x, y) =>
			{
				var d = distance[x].CompareTo(distance[y]);
				return d != 0 ? d : x.CompareTo(y);
			});

			var cut = NeedCapCut(byDistance.Length, i => UnitValue(s.Units[byDistance[i]].Actor), valueRoom, unitRoom);
			if (cut >= byDistance.Length)
				return true;

			var back = new List<UnitWposWrapper>(byDistance.Length - cut);
			for (var i = cut; i < byDistance.Length; i++)
				back.Add(s.Units[byDistance[i]]);

			var leases = BotUnitLeases.Of(Player);
			foreach (var u in back)
			{
				s.Units.Remove(u);
				if (leases != null && u.Actor != null && claimedBySquads.Remove(u.Actor))
					leases.Release(u.Actor, LeaseOwner);
			}

			unitsHangingAroundTheBase.AddRange(back);
			LedgerToPool(nameof(NeedCapTrim), "need_cap_split", back);
			DiagnosticSquadEvent(s, "team_split", "need_cap kept=" + cut + " back=" + back.Count);
			return true;
		}
	}
}
