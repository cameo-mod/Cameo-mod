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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>The economy state of one bot (PROD-FIX-01, row econ_state_01).</summary>
	public enum EconState
	{
		/// <summary>The default: every existing queue is kept busy with units, upgrades and defences; no new production or tech building starts.</summary>
		Balanced = 0,

		/// <summary>Income over the window is too low: harvesters and refineries first (their own stages and the harvester paygo); no new production or tech building starts.</summary>
		Starved = 1,

		/// <summary>Every eligible unit queue is busy and the bank still rises over the window: ONE new production or tech start is admitted, then the state falls back to Balanced.</summary>
		Surplus = 2,

		// THREATENED (units and defences first) is a documented hook for after the weekly reset: the only cheap base-threat signal today (DefenceThreatSeen) latches true
		// for good once seen, so it cannot drive an exit. With no live signal the state is not built (PT1213_PROD_AUDIT_01, Orchestrator PROD-FIX-01 shape).
	}

	/// <summary>
	/// PROD-FIX-01 (PT1213_PROD_AUDIT_01; USER 12-14: "any cash gate must be removed and the bots must pick intelligently what to spend money on depending on the
	/// situation", "more a dynamic decision logic like a state machine"). The pure rule: numbers in, a state out; no world, no random source, no reserve and no
	/// full-cost test. The caller samples (tick, bank, earned) on the existing sweep (at most once per <see cref="SampleTicks"/>) and asks <see cref="Step"/>.
	/// <para>Hysteresis: every threshold has an enter and an exit value and every change but the token spend waits <see cref="Policy.DwellTicks"/> since the last
	/// change, so the state cannot flip-flop. The thresholds and windows are the priors of learned knobs (tools/ai/learnables.yaml, bb.econ_*).</para>
	/// </summary>
	public static class EconStateCA
	{
		/// <summary>A perf budget, not a behaviour number: the bank and income are sampled at most once per this many world ticks.</summary>
		public const int SampleTicks = 25;

		/// <summary>The sample ring holds this many samples (MaxWindow / SampleTicks + 1, rounded up); a window longer than the ring is clamped to it.</summary>
		public const int RingSize = 128;

		public const int MinWindow = 250;
		public const int MaxWindow = 3000;
		public const int MinDwell = 0;
		public const int MaxDwell = 3000;
		public const int MinGrace = 0;
		public const int MaxGrace = 9000;
		public const int MaxCredits = 20000;
		public const int MinGrowthMaxClosed = 750;
		public const int MaxGrowthMaxClosed = 18000;

		public const string WindowKnob = "bb.econ_window_ticks";
		public const string DwellKnob = "bb.econ_dwell_ticks";
		public const string GraceKnob = "bb.econ_grace_ticks";
		public const string SurplusEnterKnob = "bb.econ_surplus_enter_rise";
		public const string SurplusExitKnob = "bb.econ_surplus_exit_drop";
		public const string StarveEnterKnob = "bb.econ_starve_enter_income";
		public const string StarveExitKnob = "bb.econ_starve_exit_income";
		public const string GrowthMaxClosedKnob = "bb.econ_growth_max_closed";

		// FACTORY-GROWTH-01 (row factory_growth_01): the share of the started building's price, in permille, that must stay free for Surplus to stay open after a growth start.
		public const string GrowthKeepKnob = "bb.econ_growth_keep_permille";
		public const int MinGrowthKeep = 250;
		public const int MaxGrowthKeep = 8000;

		/// <summary>Ticks an ordered start may take to show in its queue: a start kept open counts against the free money for this long as well.</summary>
		public const int GrowthKeepOrderTicks = 50;

		// PROD-OPENER-01 (row econ_headroom_01): the production headroom entry into Surplus. Enter 0 = off.
		public const string HeadroomEnterKnob = "bb.prod_headroom_enter_permille";
		public const string HeadroomExitKnob = "bb.prod_headroom_exit_permille";
		public const string HeadroomPendingWeightKnob = "bb.prod_headroom_pending_weight_permille";
		public const string HeadroomGraceKnob = "bb.prod_headroom_grace_ticks";
		public const int MinHeadroomEnter = 1000;
		public const int MaxHeadroomEnter = 4000;
		public const int MinHeadroomExit = 500;
		public const int MaxHeadroomPendingWeight = 2000;
		public const int MaxHeadroomGrace = 3000;

		/// <summary>The reason of a Surplus entered by the production headroom (the Surplus exit tests read it).</summary>
		public const string HeadroomReason = "production_headroom";

		/// <summary>
		/// The resolved thresholds of one evaluation. Credits are per window (the reading is normalised to the window, see <see cref="EconStateMachine.Sample"/>);
		/// Window, Dwell, Grace and GrowthMaxClosed are world ticks.
		/// </summary>
		public readonly record struct Policy(int WindowTicks, int DwellTicks, int GraceTicks, int SurplusEnterRise, int SurplusExitDrop, int StarveEnterIncome, int StarveExitIncome,
			int GrowthMaxClosedTicks, int HeadroomEnterPermille = 0, int HeadroomExitPermille = 0, int HeadroomPendingWeightPermille = 1000, int HeadroomGraceTicks = 0)
		{
			/// <summary>The clamps every caller applies (the learned value can never leave them). The exit income is at least the enter income (hysteresis).</summary>
			public Policy Clamped() => new(
				Math.Clamp(WindowTicks, MinWindow, MaxWindow),
				Math.Clamp(DwellTicks, MinDwell, MaxDwell),
				Math.Clamp(GraceTicks, MinGrace, MaxGrace),
				Math.Clamp(SurplusEnterRise, 0, MaxCredits),
				Math.Clamp(SurplusExitDrop, 0, MaxCredits),
				Math.Clamp(StarveEnterIncome, 0, MaxCredits),
				Math.Clamp(Math.Max(StarveExitIncome, StarveEnterIncome), 0, MaxCredits),
				Math.Clamp(GrowthMaxClosedTicks, MinGrowthMaxClosed, MaxGrowthMaxClosed),
				HeadroomEnterPermille <= 0 ? 0 : Math.Clamp(HeadroomEnterPermille, MinHeadroomEnter, MaxHeadroomEnter),
				HeadroomEnterPermille <= 0 ? 0 : Math.Clamp(HeadroomExitPermille, MinHeadroomExit, Math.Clamp(HeadroomEnterPermille, MinHeadroomEnter, MaxHeadroomEnter)),
				Math.Clamp(HeadroomPendingWeightPermille, 0, MaxHeadroomPendingWeight),
				Math.Clamp(HeadroomGraceTicks, 0, MaxHeadroomGrace));
		}

		/// <summary>
		/// What one window says: whether it is a full window yet, the bank rise and the income over it (both normalised to the window: credits per window, from
		/// the actual span between the two samples), whether every served unit queue is busy, and the actual span in ticks (0 = not a full window).
		/// </summary>
		public readonly record struct Reading(bool FullWindow, long BankRise, long Income, bool AllQueuesBusy, int SpanTicks = 0, long HeadroomSupply = 0, long HeadroomCapacity = 0);

		/// <summary>
		/// PROD-OPENER-01: what the production side can spend. <paramref name="RateMilli"/> = the cash the busy unit queues spend per 1000 ticks on their current items
		/// (ProdCapCA.RateMilli summed, pay-as-you-go), <paramref name="BusyQueues"/> how many are busy, <paramref name="PendingProducers"/> the production buildings started
		/// and not yet standing, <paramref name="HorizonTicks"/> the bank horizon (the prod_cap.horizon_ticks knob; 0 = no headroom reading).
		/// </summary>
		public readonly record struct HeadroomInput(long RateMilli, int BusyQueues, int PendingProducers, int HorizonTicks, int PendingWeightPermille);

		/// <summary>
		/// The headroom reading of one window, in credits per window: the supply (income plus the share of the bank that the horizon says may be spent) and the expected
		/// capacity (what the busy queues spend, plus the average queue rate once per pending producer, weighted). A producer in flight is counted once, so a
		/// building that is not up yet does not invite a second.
		/// </summary>
		public static (long Supply, long Capacity) Headroom(long income, long bank, int windowTicks, HeadroomInput input)
		{
			if (input.HorizonTicks <= 0)
				return (0, 0);

			var capacity = Math.Max(0, input.RateMilli) * windowTicks / 1000;
			var perQueue = input.BusyQueues > 0 ? capacity / input.BusyQueues : 0;
			var expected = capacity + perQueue * Math.Max(0, input.PendingProducers) * Math.Max(0, input.PendingWeightPermille) / 1000;
			var supply = Math.Max(0, income) + Math.Max(0, bank) * windowTicks / input.HorizonTicks;
			return (supply, expected);
		}

		/// <summary>Headroom entry: a full window, every served queue busy (an idle queue is the unit builder's to fill first), income not starved, supply at least enter/1000 of the expected capacity.</summary>
		public static bool HeadroomOpens(Policy p, Reading r, int now) =>
			p.HeadroomEnterPermille > 0 && r.FullWindow && r.AllQueuesBusy && now >= p.HeadroomGraceTicks && r.HeadroomCapacity > 0
			&& r.Income >= p.StarveEnterIncome && r.HeadroomSupply * 1000 >= r.HeadroomCapacity * p.HeadroomEnterPermille;

		/// <summary>Headroom hold (hysteresis): supply stays at least exit/1000 of the expected capacity.</summary>
		public static bool HeadroomHolds(Policy p, Reading r) =>
			p.HeadroomEnterPermille > 0 && r.HeadroomCapacity > 0 && r.HeadroomSupply * 1000 >= r.HeadroomCapacity * p.HeadroomExitPermille;

		/// <summary>
		/// The state, the tick of its last change (-1 = none yet), why it changed last (null = no change since the start), and the tick since which growth has been
		/// closed (the last time the state left Surplus; 0 at the start). The time exit (decay-or-exit rule) reads <see cref="ClosedSinceTick"/>.
		/// </summary>
		public readonly record struct Result(EconState State, int SinceTick, string Reason, int ClosedSinceTick = 0);

		/// <summary>
		/// One evaluation. First the time exit: growth closed for <see cref="Policy.GrowthMaxClosedTicks"/> or longer opens ONE growth start (Surplus) whatever the
		/// reading says, with no dwell and no full window needed (Orchestrator decay-or-exit rule: a gate needs decay or an exit). Then the reading: Starved (income too
		/// low), else Surplus (every served unit queue busy AND the bank rising), else Balanced. A reading change waits the dwell; before the grace tick nothing changes,
		/// and before a full window only the time exit can.
		/// </summary>
		public static Result Step(Result current, Policy policy, Reading reading, int now)
		{
			var p = policy.Clamped();
			if (now < p.GraceTicks)
			{
				// PROD-OPENER-01: the headroom has its own (earlier) grace, so the opening can add its next production building before the general grace ends.
				if (current.State == EconState.Balanced && HeadroomOpens(p, reading, now) && !(current.SinceTick >= 0 && now - current.SinceTick < p.DwellTicks))
					return current with { State = EconState.Surplus, SinceTick = now, Reason = HeadroomReason };

				return current;
			}

			if (current.State != EconState.Surplus && now - current.ClosedSinceTick >= p.GrowthMaxClosedTicks)
				return current with { State = EconState.Surplus, SinceTick = now, Reason = "growth_closed_too_long" };

			if (!reading.FullWindow)
				return current;

			if (current.SinceTick >= 0 && now - current.SinceTick < p.DwellTicks)
				return current;

			switch (current.State)
			{
				case EconState.Starved:
					if (reading.Income >= p.StarveExitIncome)
						return current with { State = EconState.Balanced, SinceTick = now, Reason = "income_recovered" };

					return current;

				case EconState.Surplus:
					if (reading.Income < p.StarveEnterIncome)
						return new Result(EconState.Starved, now, "income_low", now);

					if (!reading.AllQueuesBusy)
						return new Result(EconState.Balanced, now, "queue_idle", now);

					// PROD-OPENER-01: a Surplus the headroom opened stays while the headroom holds (the bank falls because of the spending it asked for) and ends with "headroom_lost".
					var headroomSurplus = current.Reason == HeadroomReason && p.HeadroomEnterPermille > 0;
					if (headroomSurplus && !HeadroomHolds(p, reading))
						return new Result(EconState.Balanced, now, "headroom_lost", now);

					if (!headroomSurplus && reading.BankRise < -(long)p.SurplusExitDrop)
						return new Result(EconState.Balanced, now, "bank_draining", now);

					return current;

				default:
					if (reading.Income < p.StarveEnterIncome)
						return current with { State = EconState.Starved, SinceTick = now, Reason = "income_low" };

					// The classic entry first (Fable F1 on 0ac041a2): a window that meets both keeps the PROD-FIX-01 label and its bank_draining exit, so the headroom only adds openings.
					if (reading.AllQueuesBusy && reading.BankRise >= p.SurplusEnterRise && reading.BankRise > 0)
						return current with { State = EconState.Surplus, SinceTick = now, Reason = "bank_rising_queues_busy" };

					if (HeadroomOpens(p, reading, now))
						return current with { State = EconState.Surplus, SinceTick = now, Reason = HeadroomReason };

					return current;
			}
		}

		/// <summary>
		/// The one admitted growth start was ordered: back to Balanced at once (no burst) and the closed timer restarts (the time exit counts again from here);
		/// the next Surplus needs a new evaluation after the dwell.
		/// </summary>
		public static Result Spent(Result current, int now) =>
			current.State == EconState.Surplus ? new Result(EconState.Balanced, now, "growth_started", now) : current;

		/// <summary>FACTORY-GROWTH-01: the money that is really free after a start: the bank less what the queues still owe, less the start itself (never negative inputs).</summary>
		public static long GrowthFree(long bank, long unpaid, int startedCost) => bank - Math.Max(0, unpaid) - Math.Max(0, startedCost);

		/// <summary>
		/// FACTORY-GROWTH-01: a growth start leaves Surplus open while the free money is at least <paramref name="keepPermille"/> of the price of the building just
		/// started (the amount is derived from that price, no fixed credits). A free or unpriced building never keeps it open.
		/// </summary>
		public static bool GrowthStaysOpen(long bank, long unpaid, int startedCost, int keepPermille) =>
			startedCost > 0 && GrowthFree(bank, unpaid, startedCost) >= (long)startedCost * Math.Clamp(keepPermille, MinGrowthKeep, MaxGrowthKeep) / 1000;

		/// <summary>
		/// FACTORY-GROWTH-01 (BUILD3_INTERACTION_01 K2): a growth start was kept open in the Surplus period that runs now (<paramref name="keptSince"/> = the
		/// SinceTick of the period of the last kept start). False again as soon as the state leaves Surplus: the next Surplus has a new SinceTick.
		/// </summary>
		public static bool GrowthKeptIn(Result current, int keptSince) => current.State == EconState.Surplus && keptSince == current.SinceTick;

		/// <summary>One unit queue as the sample sees it: its type, whether it holds an item, and whether it has anything buildable now.</summary>
		public readonly record struct QueueRead(string Type, bool Busy, bool Buildable);

		/// <summary>Whether a new production or tech building may start now (only in Surplus).</summary>
		public static bool GrowthOpen(EconState state) => state == EconState.Surplus;
	}

	/// <summary>
	/// The sample ring and the current state of one bot (PROD-FIX-01). Integers only; one instance per bot (held by the base builder, shared by its queue managers).
	/// Not saved: after a load the bot starts again in Balanced with an empty ring (the first full window restores the reading).
	/// </summary>
	public sealed class EconStateMachine
	{
		readonly int[] ticks = new int[EconStateCA.RingSize];
		readonly long[] banks = new long[EconStateCA.RingSize];
		readonly long[] earned = new long[EconStateCA.RingSize];
		int count;
		int head = -1;

		// The last sample tick at which each unit queue type held an item (bounded by the unit builder's queue types).
		readonly Dictionary<string, int> lastBusy = new(StringComparer.Ordinal);
		readonly Dictionary<string, (bool Busy, bool Buildable)> typeRead = new(StringComparer.Ordinal);

		public EconStateCA.Result Current { get; private set; } = new(EconState.Balanced, -1, null);

		int growthKeptSince = int.MinValue;

		/// <summary>FACTORY-GROWTH-01 (K2): a growth start was kept open in the Surplus period that runs now.</summary>
		public bool GrowthKept => EconStateCA.GrowthKeptIn(Current, growthKeptSince);

		/// <summary>FACTORY-GROWTH-01 (K2): notes a kept start for the running Surplus period. No state change.</summary>
		public void KeepGrowth()
		{
			if (Current.State == EconState.Surplus)
				growthKeptSince = Current.SinceTick;
		}

		/// <summary>RICH-INCOME-01: the headroom entry rule held at the last sample (income plus bank against what the busy unit queues spend). False with the headroom row off.</summary>
		public bool ProducersShort { get; set; }

		/// <summary>The world tick of the last sample (int.MinValue before the first).</summary>
		public int LastSampleTick => head < 0 ? int.MinValue : ticks[head];

		/// <summary>Whether a sample is due at <paramref name="now"/> (the perf budget <see cref="EconStateCA.SampleTicks"/>).</summary>
		public bool SampleDue(int now) => head < 0 || now - ticks[head] >= EconStateCA.SampleTicks;

		/// <summary>Adds a sample and returns the reading over the window that ends at it.</summary>
		public EconStateCA.Reading Sample(int now, long bank, long earnedTotal, bool allQueuesBusy, int windowTicks, EconStateCA.HeadroomInput headroom = default)
		{
			head = (head + 1) % EconStateCA.RingSize;
			ticks[head] = now;
			banks[head] = bank;
			earned[head] = earnedTotal;
			if (count < EconStateCA.RingSize)
				count++;

			// The newest sample at least windowTicks old; none = the window is not full yet.
			var window = Math.Clamp(windowTicks, EconStateCA.MinWindow, EconStateCA.MaxWindow);
			var found = -1;
			for (var i = 1; i < count; i++)
			{
				var idx = (head - i + EconStateCA.RingSize) % EconStateCA.RingSize;
				if (now - ticks[idx] >= window)
				{
					found = idx;
					break;
				}
			}

			if (found < 0)
				return new EconStateCA.Reading(false, 0, 0, allQueuesBusy);

			// Normalised by the actual span (samples are taken only when a sweep asks, so the span can be far above the window): credits per window.
			var span = now - ticks[found];
			var income = Normalise(earnedTotal - earned[found], span, window);
			var (supply, capacity) = EconStateCA.Headroom(income, bank, window, headroom);
			return new EconStateCA.Reading(true, Normalise(bank - banks[found], span, window), income, allQueuesBusy, span, supply, capacity);
		}

		/// <summary>A delta over <paramref name="span"/> ticks scaled to <paramref name="window"/> ticks (the per-tick rate times the window), truncated toward zero.</summary>
		public static long Normalise(long delta, int span, int window) => span <= 0 ? delta : delta * window / span;

		/// <summary>
		/// Every unit queue the unit builder actually serves is busy. A type counts as served when one of its queues held an item at a sample within the last
		/// <paramref name="windowTicks"/>; a type idle for longer (the unit builder does not use it) or with nothing buildable is idle by design and does not count.
		/// True = at least one served type and every served type holds an item now. Updates the last-busy record.
		/// </summary>
		public bool ServedQueuesBusy(int now, int windowTicks, IReadOnlyList<EconStateCA.QueueRead> queues)
		{
			typeRead.Clear();
			foreach (var q in queues)
			{
				typeRead.TryGetValue(q.Type, out var r);
				typeRead[q.Type] = (r.Busy || q.Busy, r.Buildable || q.Buildable);
			}

			var window = Math.Clamp(windowTicks, EconStateCA.MinWindow, EconStateCA.MaxWindow);
			int busy = 0, idle = 0;
			foreach (var kv in typeRead)
			{
				if (kv.Value.Busy)
				{
					lastBusy[kv.Key] = now;
					busy++;
				}
				else if (kv.Value.Buildable && lastBusy.TryGetValue(kv.Key, out var last) && now - last <= window)
					idle++;
			}

			return busy > 0 && idle == 0;
		}

		/// <summary>Runs one evaluation; returns true when the state changed (the caller logs the transition).</summary>
		public bool Step(EconStateCA.Policy policy, EconStateCA.Reading reading, int now)
		{
			var next = EconStateCA.Step(Current, policy, reading, now);
			var changed = next != Current;
			Current = next;
			return changed;
		}

		/// <summary>The admitted growth start was ordered; returns true when the state changed.</summary>
		public bool Spend(int now)
		{
			var next = EconStateCA.Spent(Current, now);
			var changed = next != Current;
			Current = next;
			return changed;
		}
	}
}
