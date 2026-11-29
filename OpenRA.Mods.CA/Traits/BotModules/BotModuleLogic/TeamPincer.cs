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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TEAM-CLUSTER-01 slice team_pincer, the pure core (design notes 03 section D and 05, Sol PASS 0011fdac). A committed team force that is large
	/// enough is split into prongs, one per entrance gate of the target; the prongs gather out of sight, leave at different times and strike on one
	/// shared go. Integer math only, no world access: the wiring feeds it travel times, values and reports. Unreachable = int.MaxValue.
	/// </summary>
	public static class TeamPincer
	{
		public const int Unreachable = int.MaxValue;

		/// <summary>The staging attempts on one target per game; after that it is attacked without staging (note 03 D7).</summary>
		public const int MaxStagingFailures = 3;

		/// <summary>
		/// Note 03 D1: prongs = min(usable entrances, committed value / learned minimum prong value), shifted by the learned bias, at least 1.
		/// </summary>
		public static int ProngCount(int usableEntrances, long committedValue, long minProngValue, int biasPermille)
		{
			if (usableEntrances <= 1 || minProngValue <= 0 || committedValue <= 0)
				return 1;

			var byValue = committedValue / minProngValue;
			byValue = (byValue * Math.Max(0, biasPermille) + 500) / 1000;
			return (int)Math.Clamp(byValue, 1, usableEntrances);
		}

		/// <summary>The value of the rear raid (note 03 D2): the learned share of the committed value.</summary>
		public static long RaidValue(long committedValue, int raiderSharePermille) =>
			Math.Max(0, committedValue) * Math.Clamp(raiderSharePermille, 0, 1000) / 1000;

		/// <summary>
		/// Note 03 D2, main prongs: the gate of every seat (-1 = the seat reaches no gate). Every seat first takes its nearest gate. While fewer gates
		/// are in use than <paramref name="prongs"/>, the seat that loses least (travel to the new gate relative to its present one) opens an unused
		/// gate, if that travel is within <paramref name="slackPermille"/> of its present one and its present gate keeps another seat. Then a prong
		/// under <paramref name="minProngValue"/>, or one prong too many, merges into the nearest neighbour gate all its seats can reach (none: it
		/// stays). Ties: seat key, then gate index.
		/// <paramref name="gateEta"/>[a][b] = travel between two gates.
		/// </summary>
		public static int[] AssignGates(IReadOnlyList<(string Key, long Value, int[] Eta)> seats, int gateCount, int prongs, int slackPermille,
			long minProngValue, int[][] gateEta)
		{
			var gate = new int[seats.Count];
			var byKey = new int[seats.Count];
			for (var i = 0; i < byKey.Length; i++)
				byKey[i] = i;

			Array.Sort(byKey, (a, b) => string.CompareOrdinal(seats[a].Key, seats[b].Key));
			var count = new int[gateCount];
			foreach (var s in byKey)
			{
				gate[s] = -1;
				for (var g = 0; g < gateCount; g++)
					if (seats[s].Eta[g] != Unreachable && (gate[s] < 0 || seats[s].Eta[g] < seats[s].Eta[gate[s]]))
						gate[s] = g;

				if (gate[s] >= 0)
					count[gate[s]]++;
			}

			// Open further gates.
			var slack = 1000 + Math.Max(0, slackPermille);
			while (Used(count) < prongs)
			{
				int bestSeat = -1, bestGate = -1;
				foreach (var s in byKey)
				{
					if (gate[s] < 0 || count[gate[s]] < 2)
						continue;

					var present = (long)seats[s].Eta[gate[s]];
					for (var g = 0; g < gateCount; g++)
					{
						var other = (long)seats[s].Eta[g];
						if (count[g] > 0 || other == Unreachable || other * 1000 > present * slack)
							continue;

						// other / present below the best ratio so far, by cross multiplication.
						if (bestSeat < 0 || other * seats[bestSeat].Eta[gate[bestSeat]] < (long)seats[bestSeat].Eta[bestGate] * present)
						{
							bestSeat = s;
							bestGate = g;
						}
					}
				}

				if (bestSeat < 0)
					break;

				count[gate[bestSeat]]--;
				gate[bestSeat] = bestGate;
				count[bestGate]++;
			}

			// Merge what is too small, or too many.
			var value = new long[gateCount];
			for (var s = 0; s < gate.Length; s++)
				if (gate[s] >= 0)
					value[gate[s]] += Math.Max(0, seats[s].Value);

			// A prong whose seats cannot all reach another gate in use stays where it is.
			var stays = new bool[gateCount];
			while (Used(count) > 1)
			{
				var tooMany = Used(count) > Math.Max(1, prongs);
				var from = -1;
				for (var g = 0; g < gateCount; g++)
					if (count[g] > 0 && !stays[g] && (tooMany || value[g] < minProngValue) && (from < 0 || value[g] < value[from]))
						from = g;

				if (from < 0)
					break;

				var into = -1;
				for (var g = 0; g < gateCount; g++)
				{
					if (g == from || count[g] == 0 || (into >= 0 && gateEta[from][g] >= gateEta[from][into]))
						continue;

					var reachable = true;
					for (var s = 0; s < gate.Length; s++)
						reachable &= gate[s] != from || seats[s].Eta[g] != Unreachable;

					if (reachable)
						into = g;
				}

				if (into < 0)
				{
					stays[from] = true;
					continue;
				}

				for (var s = 0; s < gate.Length; s++)
					if (gate[s] == from)
						gate[s] = into;

				count[into] += count[from];
				value[into] += value[from];
				count[from] = 0;
				value[from] = 0;
			}

			return gate;
		}

		static int Used(int[] count)
		{
			var used = 0;
			foreach (var c in count)
				if (c > 0)
					used++;

			return used;
		}

		public enum StageKind
		{
			/// <summary>The prong has its own hidden staging point.</summary>
			Own,

			/// <summary>It joins the prong <c>Into</c>, which has one.</summary>
			Merge,

			/// <summary>It gathers in its own base zone and leaves later, timed by its travel.</summary>
			Home,

			/// <summary>No prong has a hidden point: one route, the army gathers at home, no pincer.</summary>
			OneRoute,
		}

		/// <summary>
		/// Note 03 D3: what a prong without a legal hidden staging point does. <paramref name="etaVia"/>[p][q] = the travel of prong p through the
		/// gate of prong q (etaVia[p][p] = its own). A merge needs that travel within <paramref name="slackPermille"/> of its own.
		/// </summary>
		public static (StageKind Kind, int Into)[] StageFallback(bool[] hasHidden, int[][] etaVia, int slackPermille)
		{
			var result = new (StageKind, int)[hasHidden.Length];
			var any = false;
			foreach (var h in hasHidden)
				any |= h;

			var slack = 1000 + Math.Max(0, slackPermille);
			for (var p = 0; p < hasHidden.Length; p++)
			{
				if (!any)
				{
					result[p] = (StageKind.OneRoute, -1);
					continue;
				}

				if (hasHidden[p])
				{
					result[p] = (StageKind.Own, p);
					continue;
				}

				var into = -1;
				for (var q = 0; q < hasHidden.Length; q++)
					if (q != p && hasHidden[q] && etaVia[p][q] != Unreachable && (long)etaVia[p][q] * 1000 <= (long)etaVia[p][p] * slack
						&& (into < 0 || etaVia[p][q] < etaVia[p][into]))
						into = q;

				result[p] = into >= 0 ? (StageKind.Merge, into) : (StageKind.Home, -1);
			}

			return result;
		}

		/// <summary>
		/// Note 03 D4: all prongs reach their staging points together. T_stage = now + the longest travel x (1 + slack); prong i leaves at
		/// T_stage - its travel.
		/// </summary>
		public static (int StageTick, int[] Depart) Stagger(int now, IReadOnlyList<int> etaToStage, int slackPermille)
		{
			long longest = 0;
			foreach (var eta in etaToStage)
				longest = Math.Max(longest, eta);

			var stage = now + (int)((longest * (1000 + Math.Max(0, slackPermille)) + 999) / 1000);
			var depart = new int[etaToStage.Count];
			for (var i = 0; i < depart.Length; i++)
				depart[i] = stage - etaToStage[i];

			return (stage, depart);
		}

		/// <summary>A prong's staged report (note 03 D5): the LIVE value and units inside its staging radius, with the generations of its order.</summary>
		public readonly struct StagedReport
		{
			public readonly int LeaderGen;
			public readonly int OrderGen;
			public readonly int Tick;
			public readonly long Value;
			public readonly int Units;

			public StagedReport(int leaderGen, int orderGen, int tick, long value, int units)
			{
				LeaderGen = leaderGen;
				OrderGen = orderGen;
				Tick = tick;
				Value = value;
				Units = units;
			}
		}

		/// <summary>The bars of the order (note 03 B2): effective value against the need, raw value against max(need, bar) x margin, and the unit bar.</summary>
		public readonly struct Bars
		{
			public readonly long NeedEffective;
			public readonly long RawValue;
			public readonly int Units;

			public Bars(long needEffective, long rawValue, int units)
			{
				NeedEffective = needEffective;
				RawValue = rawValue;
				Units = units;
			}
		}

		public enum GoCall { Wait, Go, Withdraw }

		/// <summary>A report counts only with the order's generations and when it is not older than <paramref name="maxAge"/>; else the prong holds nothing.</summary>
		public static bool Fresh(in StagedReport report, int leaderGen, int orderGen, int now, int maxAge) =>
			report.LeaderGen == leaderGen && report.OrderGen == orderGen && now - report.Tick <= maxAge && now >= report.Tick;

		/// <summary>Note 03 B2 on live values: do the prongs marked in <paramref name="counted"/> still pass all three bars?</summary>
		public static bool HoldsBars(IReadOnlyList<long> value, IReadOnlyList<int> units, IReadOnlyList<int> etaFactorPermille, bool[] counted, in Bars bars)
		{
			long raw = 0, effective = 0, count = 0;
			for (var p = 0; p < value.Count; p++)
			{
				if (!counted[p])
					continue;

				raw += value[p];
				effective += value[p] * Math.Clamp(etaFactorPermille[p], 0, 1000) / 1000;
				count += units[p];
			}

			return effective >= bars.NeedEffective && raw >= bars.RawValue && count >= bars.Units;
		}

		/// <summary>
		/// Note 03 D5, the shared go. No go is ever given without the three bars holding on the LIVE staged values. Before the timeout: go when every
		/// prong is at <paramref name="stagedSharePermille"/> of its awarded value and the bars hold, else wait. At or after the timeout: the staged
		/// prongs go if the bars hold on them (<paramref name="goes"/>; a missing prong is released), else withdraw - also when every prong is
		/// staged. A stale report or one of another generation counts as nothing.
		/// </summary>
		public static GoCall Decide(int now, int stageTick, int timeoutTicks, IReadOnlyList<StagedReport> reports, IReadOnlyList<long> awarded,
			IReadOnlyList<int> etaFactorPermille, int stagedSharePermille, int leaderGen, int orderGen, int maxAge, in Bars bars, out bool[] goes)
		{
			var n = awarded.Count;
			goes = new bool[n];
			var value = new long[n];
			var units = new int[n];
			var all = true;
			for (var p = 0; p < n; p++)
			{
				if (Fresh(reports[p], leaderGen, orderGen, now, maxAge))
				{
					value[p] = Math.Max(0, reports[p].Value);
					units[p] = Math.Max(0, reports[p].Units);
				}

				goes[p] = value[p] > 0 && value[p] * 1000 >= awarded[p] * Math.Clamp(stagedSharePermille, 0, 1000);
				all &= goes[p];
			}

			var holds = HoldsBars(value, units, etaFactorPermille, goes, bars);
			if (now < (long)stageTick + timeoutTicks)
			{
				if (all && n > 0 && holds)
					return GoCall.Go;

				Array.Clear(goes, 0, n);
				return GoCall.Wait;
			}

			if (holds)
				return GoCall.Go;

			Array.Clear(goes, 0, n);
			return GoCall.Withdraw;
		}

		/// <summary>Note 03 D7: the next staging attempt on a target is not before lastWithdraw + backoff x 2^(failures - 1).</summary>
		public static int NextTryTick(int lastWithdrawTick, int failures, int backoffTicks)
		{
			if (failures <= 0)
				return int.MinValue;

			var wait = (long)Math.Max(0, backoffTicks) << Math.Min(failures - 1, 20);
			return (int)Math.Min(int.MaxValue, lastWithdrawTick + wait);
		}

		/// <summary>Note 03 D7: after three failed stagings in a game the target is only attacked on one route without staging.</summary>
		public static bool StagingAllowed(int failures) => failures < MaxStagingFailures;
	}

	/// <summary>
	/// TEAM-CLUSTER-01 slice team_pincer, air support (design note 05, with section B of note 04). Departure is a prediction; the attack needs
	/// OBSERVED ground contact. Aircraft that arrive early hold at a point outside remembered anti-air; with no such point they stay home and leave
	/// on contact. Pure: the wiring says where the aircraft are and what was seen.
	/// </summary>
	public static class TeamPincerAir
	{
		/// <summary>Note 05 A3: the valid candidate nearest to home, ties by the smaller cell index. -1 = no hold point.</summary>
		public static int PickHold(IReadOnlyList<(int CellIndex, long DistanceSq, bool Valid)> candidates)
		{
			var best = -1;
			for (var i = 0; i < candidates.Count; i++)
			{
				var c = candidates[i];
				if (!c.Valid)
					continue;

				if (best < 0 || c.DistanceSq < candidates[best].DistanceSq
					|| (c.DistanceSq == candidates[best].DistanceSq && c.CellIndex < candidates[best].CellIndex))
					best = i;
			}

			return best;
		}

		/// <summary>Note 04 B1 and note 05 B1: lead = ratio x (ETA_hold + ETA_strike); a positive ratio is what is learned.</summary>
		public static int Lead(int ratioPermille, int etaHold, int etaStrike) =>
			(int)((long)Math.Clamp(ratioPermille, 500, 2000) * ((long)etaHold + etaStrike) / 1000);

		/// <summary>Note 05 B1: departure = max(go tick, predicted contact - lead). The lead is the only source of earliness.</summary>
		public static int DepartTick(int goTick, int contactPredicted, int ratioPermille, int etaHold, int etaStrike) =>
			Math.Max(goTick, contactPredicted - Lead(ratioPermille, etaHold, etaStrike));

		/// <summary>Note 05 B4: the strike leaves the hold point at max(authorization, arrival at the hold point).</summary>
		public static int StrikeStart(int contactTick, int holdArrivalTick) => Math.Max(contactTick, holdArrivalTick);

		/// <summary>
		/// Note 05 C1 with Sol's edge: from home the aircraft leave on observed contact, and after a return leg not before they are home again.
		/// </summary>
		public static int DirectDepart(int contactTick, int homeArrivalTick) => Math.Max(contactTick, homeArrivalTick);

		/// <summary>Note 05 B3: a contact report counts only with the order's generations.</summary>
		public static bool ContactCounts(int reportLeaderGen, int reportOrderGen, int leaderGen, int orderGen) =>
			reportLeaderGen == leaderGen && reportOrderGen == orderGen;

		/// <summary>
		/// Note 05 B3 and B5: contact authorizes a strike only when it was observed at or before the deadline (predicted contact + the learned
		/// timeout). A later one is no contact for this order.
		/// </summary>
		public static bool ContactOnTime(int contactTick, int deadlineTick) => contactTick >= 0 && contactTick <= deadlineTick;

		public enum AirPhase
		{
			Home,
			ToHold,
			Holding,

			/// <summary>Authorized on the way to the hold point: the group flies on through it and strikes from there without stopping (note 05 B4).</summary>
			Transit,
			Strike,

			/// <summary>Going home after a failed re-pick: the order is still on, the stay-home rule applies once home.</summary>
			Return,

			/// <summary>Going home for good: the timeout passed without contact, or the order is gone.</summary>
			ReturnEnded,

			/// <summary>Done for this order: no departure and no strike any more, whatever is reported later.</summary>
			Ended,
		}

		public enum AirAction { None, Depart, Hold, Repick, FlyThroughHold, StrikeFromHold, StrikeDirect, GoHome }

		public readonly struct Facts
		{
			public readonly int Now;

			/// <summary>The order is still open with the generations the aircraft were given.</summary>
			public readonly bool OrderLive;

			/// <summary>Ground contact was observed ON TIME: a counted report whose observed tick is at or before the deadline (<see cref="ContactOnTime"/>).</summary>
			public readonly bool Contact;

			/// <summary>now is at or past predicted contact + the learned contact timeout.</summary>
			public readonly bool TimedOut;

			/// <summary>now is at or past the departure tick.</summary>
			public readonly bool DepartDue;

			/// <summary>A hold point is assigned and the aircraft may hold in the air (not a must-land type).</summary>
			public readonly bool HasHold;

			/// <summary>The assigned hold point is still outside every remembered anti-air reach.</summary>
			public readonly bool HoldValid;

			/// <summary>A valid candidate exists inside the leash of the old hold point.</summary>
			public readonly bool RepickFound;

			public readonly bool AtHold;
			public readonly bool AtHome;

			public Facts(int now, bool orderLive, bool contact, bool timedOut, bool departDue, bool hasHold, bool holdValid, bool repickFound, bool atHold, bool atHome)
			{
				Now = now;
				OrderLive = orderLive;
				Contact = contact;
				TimedOut = timedOut;
				DepartDue = departDue;
				HasHold = hasHold;
				HoldValid = holdValid;
				RepickFound = repickFound;
				AtHold = atHold;
				AtHome = atHome;
			}
		}

		/// <summary>
		/// One step of an air group (note 05 B and C). The timeout is final: a group that timed out without on-time contact is ended for this
		/// order and no later report launches it. A group that returned after a failed re-pick is given <c>HasHold</c> false by the wiring from then
		/// on (the stay-home rule); contact seen on time during that return leg takes effect only once the group is home.
		/// </summary>
		public static (AirPhase Next, AirAction Do) AirSupportStep(AirPhase phase, in Facts f)
		{
			switch (phase)
			{
				case AirPhase.Home:
					if (!f.OrderLive)
						return (AirPhase.Home, AirAction.None);

					if (f.Contact)
						return (AirPhase.Strike, AirAction.StrikeDirect);

					if (f.TimedOut)
						return (AirPhase.Ended, AirAction.None);

					if (!f.HasHold || !f.HoldValid || !f.DepartDue)
						return (AirPhase.Home, AirAction.None);

					return (AirPhase.ToHold, AirAction.Depart);

				case AirPhase.ToHold:
				case AirPhase.Holding:
					if (!f.OrderLive)
						return (AirPhase.ReturnEnded, AirAction.GoHome);

					if (f.Contact)
					{
						if (phase == AirPhase.Holding || f.AtHold)
							return (AirPhase.Strike, AirAction.StrikeFromHold);

						if (!f.HoldValid)
							return f.RepickFound ? (AirPhase.Transit, AirAction.Repick) : (AirPhase.Return, AirAction.GoHome);

						return (AirPhase.Transit, AirAction.FlyThroughHold);
					}

					if (f.TimedOut)
						return (AirPhase.ReturnEnded, AirAction.GoHome);

					if (!f.HoldValid)
						return f.RepickFound ? (AirPhase.ToHold, AirAction.Repick) : (AirPhase.Return, AirAction.GoHome);

					if (phase == AirPhase.ToHold && f.AtHold)
						return (AirPhase.Holding, AirAction.Hold);

					return (phase, AirAction.None);

				case AirPhase.Transit:
					if (!f.OrderLive)
						return (AirPhase.ReturnEnded, AirAction.GoHome);

					if (f.AtHold)
						return (AirPhase.Strike, AirAction.StrikeFromHold);

					if (!f.HoldValid)
						return f.RepickFound ? (AirPhase.Transit, AirAction.Repick) : (AirPhase.Return, AirAction.GoHome);

					return (AirPhase.Transit, AirAction.None);

				case AirPhase.Strike:
					return f.OrderLive ? (AirPhase.Strike, AirAction.None) : (AirPhase.ReturnEnded, AirAction.GoHome);

				case AirPhase.Return:
					return f.AtHome ? (AirPhase.Home, AirAction.None) : (AirPhase.Return, AirAction.None);

				case AirPhase.ReturnEnded:
					return f.AtHome ? (AirPhase.Ended, AirAction.None) : (AirPhase.ReturnEnded, AirAction.None);

				default:
					return (AirPhase.Ended, AirAction.None);
			}
		}
	}
}
