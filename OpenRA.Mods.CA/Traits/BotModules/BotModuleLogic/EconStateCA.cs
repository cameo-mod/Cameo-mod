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

		public const string WindowKnob = "bb.econ_window_ticks";
		public const string DwellKnob = "bb.econ_dwell_ticks";
		public const string GraceKnob = "bb.econ_grace_ticks";
		public const string SurplusEnterKnob = "bb.econ_surplus_enter_rise";
		public const string SurplusExitKnob = "bb.econ_surplus_exit_drop";
		public const string StarveEnterKnob = "bb.econ_starve_enter_income";
		public const string StarveExitKnob = "bb.econ_starve_exit_income";

		/// <summary>The resolved thresholds of one evaluation. Credits are per window; Window and Dwell and Grace are world ticks.</summary>
		public readonly record struct Policy(int WindowTicks, int DwellTicks, int GraceTicks, int SurplusEnterRise, int SurplusExitDrop, int StarveEnterIncome, int StarveExitIncome)
		{
			/// <summary>The clamps every caller applies (the learned value can never leave them). The exit income is at least the enter income (hysteresis).</summary>
			public Policy Clamped() => new(
				Math.Clamp(WindowTicks, MinWindow, MaxWindow),
				Math.Clamp(DwellTicks, MinDwell, MaxDwell),
				Math.Clamp(GraceTicks, MinGrace, MaxGrace),
				Math.Clamp(SurplusEnterRise, 0, MaxCredits),
				Math.Clamp(SurplusExitDrop, 0, MaxCredits),
				Math.Clamp(StarveEnterIncome, 0, MaxCredits),
				Math.Clamp(Math.Max(StarveExitIncome, StarveEnterIncome), 0, MaxCredits));
		}

		/// <summary>What one window says: whether it is a full window yet, the bank rise and the income over it, and whether every eligible unit queue is busy.</summary>
		public readonly record struct Reading(bool FullWindow, long BankRise, long Income, bool AllQueuesBusy);

		/// <summary>The state and why it changed last (null = no change since the start).</summary>
		public readonly record struct Result(EconState State, int SinceTick, string Reason);

		/// <summary>
		/// One evaluation. Priority: Starved (income too low), else Surplus (every eligible unit queue busy AND the bank rising), else Balanced.
		/// A change other than the spend waits the dwell; before the grace tick and before a full window the state stays as it is.
		/// </summary>
		public static Result Step(Result current, Policy policy, Reading reading, int now)
		{
			var p = policy.Clamped();
			if (!reading.FullWindow || now < p.GraceTicks)
				return current;

			if (current.SinceTick >= 0 && now - current.SinceTick < p.DwellTicks)
				return current;

			switch (current.State)
			{
				case EconState.Starved:
					if (reading.Income >= p.StarveExitIncome)
						return new Result(EconState.Balanced, now, "income_recovered");

					return current;

				case EconState.Surplus:
					if (reading.Income < p.StarveEnterIncome)
						return new Result(EconState.Starved, now, "income_low");

					if (!reading.AllQueuesBusy)
						return new Result(EconState.Balanced, now, "queue_idle");

					if (reading.BankRise < -(long)p.SurplusExitDrop)
						return new Result(EconState.Balanced, now, "bank_draining");

					return current;

				default:
					if (reading.Income < p.StarveEnterIncome)
						return new Result(EconState.Starved, now, "income_low");

					if (reading.AllQueuesBusy && reading.BankRise >= p.SurplusEnterRise && reading.BankRise > 0)
						return new Result(EconState.Surplus, now, "bank_rising_queues_busy");

					return current;
			}
		}

		/// <summary>The one admitted growth start was ordered: back to Balanced at once (no burst); the next Surplus needs a new evaluation after the dwell.</summary>
		public static Result Spent(Result current, int now) =>
			current.State == EconState.Surplus ? new Result(EconState.Balanced, now, "growth_started") : current;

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

		public EconStateCA.Result Current { get; private set; } = new(EconState.Balanced, -1, null);

		/// <summary>The world tick of the last sample (int.MinValue before the first).</summary>
		public int LastSampleTick => head < 0 ? int.MinValue : ticks[head];

		/// <summary>Whether a sample is due at <paramref name="now"/> (the perf budget <see cref="EconStateCA.SampleTicks"/>).</summary>
		public bool SampleDue(int now) => head < 0 || now - ticks[head] >= EconStateCA.SampleTicks;

		/// <summary>Adds a sample and returns the reading over the window that ends at it.</summary>
		public EconStateCA.Reading Sample(int now, long bank, long earnedTotal, bool allQueuesBusy, int windowTicks)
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

			return new EconStateCA.Reading(true, bank - banks[found], earnedTotal - earned[found], allQueuesBusy);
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
