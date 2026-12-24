#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-FIX-E X2 change 4 (ablation rows crawl_goal_flap_guard and crawl_parity_clock_hold; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_02 C3, Fable N3/N4 of _03). A crawl held by the army-parity gate is the
	/// bot's own state, not proof that the route is blocked, so a parity refusal holds the stall clock; but only for a bounded time, keyed on the COMMITTED goal, never on the Target.
	/// <list type="bullet">
	/// <item>N3: one hold start per committed goal. A parity refusal while a goal is committed starts the hold if it is a different goal than the held one, else keeps the start. A Target change, a plan that
	/// returns early, or an admit shorter than the clear time never resets it; an admit that lasts the clear time (2 x ReplanTicks, derived, not a tuning knob), a new committed goal or a release ends it.</item>
	/// <item>The stall clock is held only while now &lt; start + CrawlMaxPauseTicks(); after that it runs as on master, so the sticky expiry or the pause bound ends the goal.</item>
	/// <item>N4: the hold applies only while the pause bound is on and CrawlMaxPauseTicks() &gt; 0 (0 = unbounded there); otherwise there is no hold and the stall clock runs as on master.</item>
	/// <item>R4 (review R_CRAWL_FIX_E f0ac74cf, Leader ruling): the committed goal also has a TOTAL budget of held ticks, CrawlMaxPauseTicks(), over all its holds. A held plan FREEZES the stall clock
	/// (its no-progress start moves by the held ticks, charged to the budget); it never resets it. An admit that ends a hold (2 x ReplanTicks included) gives no budget back and leaves the stall clock
	/// alone; only frontier progress (<see cref="OnProgress"/>) or a new committed goal does. So a refuse/admit oscillation with no progress runs out of budget and the goal parks as on master.</item>
	/// </list>
	/// Pure and world-free, for the tests.
	/// </summary>
	public sealed class CrawlParityHold
	{
		/// <summary>The hold start (-1 = none) and the committed goal it is keyed on.</summary>
		public int Start { get; private set; } = -1;
		public int Goal { get; private set; } = -1;

		/// <summary>R4: the held ticks charged to <see cref="Goal"/> since its last progress (the budget is CrawlMaxPauseTicks()).</summary>
		public int Used { get; private set; }

		int admitSince = -1;

		// R4: the tick up to which the current hold has been charged (-1 = no hold).
		int chargedTo = -1;

		/// <summary>A parity refusal of this plan with <paramref name="committedGoal"/> committed (-1 = none: nothing is held). A new goal starts with the whole budget; the same goal keeps what it used.</summary>
		public void OnRefusal(int committedGoal, int tick)
		{
			// R4: after an admit plan (not long enough to end the hold) the charge restarts here: the admitted ticks ran the stall clock and are never charged.
			var afterAdmit = admitSince >= 0;
			admitSince = -1;
			if (committedGoal < 0)
				return;

			if (Goal != committedGoal)
			{
				Goal = committedGoal;
				Used = 0;
				Start = tick;
				chargedTo = tick;
			}
			else if (Start < 0 || afterAdmit)
			{
				if (Start < 0)
					Start = tick;

				chargedTo = tick;
			}
		}

		/// <summary>
		/// A plan whose parity gate admitted: the hold ends once the admit has lasted <paramref name="clearTicks"/>. R4: the end of a hold keeps the goal and the used budget (no refund without
		/// progress), and the admitted ticks are never charged.
		/// </summary>
		public void OnAdmit(int tick, int clearTicks)
		{
			if (Start < 0)
				return;

			if (admitSince < 0)
				admitSince = tick;

			if (tick - admitSince >= clearTicks)
			{
				Start = -1;
				admitSince = -1;
				chargedTo = -1;
			}
		}

		/// <summary>R4: the crawl made frontier progress: the goal's budget is whole again, and a running hold counts from here.</summary>
		public void OnProgress(int tick)
		{
			Used = 0;
			if (Start >= 0)
			{
				Start = tick;
				chargedTo = tick;
			}
		}

		/// <summary>
		/// R4: one held plan. The ticks since the last charge, within the remaining budget, are charged to <see cref="Used"/>, and the stall clock's no-progress start moves by them (never past
		/// <paramref name="tick"/>): the clock is frozen for the held time, not reset. Returns the new no-progress start.
		/// </summary>
		public int Freeze(int progressTick, int tick, int maxPauseTicks)
		{
			if (Start < 0 || chargedTo < 0)
				return progressTick;

			var held = Math.Clamp(tick - chargedTo, 0, Math.Max(0, maxPauseTicks - Used));
			Used += held;
			chargedTo = tick;
			return Math.Min(tick, progressTick + held);
		}

		/// <summary>A same-plan re-commit of the released goal (X2 change 2) gets its hold and its used budget back.</summary>
		public void Restore(int start, int goal, int used)
		{
			Start = start;
			Goal = goal;
			Used = used;
			admitSince = -1;
			chargedTo = start;
		}

		public void Clear()
		{
			Start = -1;
			Goal = -1;
			Used = 0;
			admitSince = -1;
			chargedTo = -1;
		}

		/// <summary>N4: the hold exists only with its row on, the pause bound on and a bounded pause.</summary>
		public static bool Applies(bool holdOn, bool pauseBoundOn, int maxPauseTicks) => holdOn && pauseBoundOn && maxPauseTicks > 0;

		/// <summary>
		/// The stall clock is held at this plan: the last refusal was parity, the hold is keyed on the goal still committed, its bound has not passed, and (R4) the goal's total held budget is not spent.
		/// </summary>
		public bool HoldsClock(int committedGoal, int tick, int maxPauseTicks, bool lastRefusalWasParity, bool holdOn, bool pauseBoundOn) =>
			Applies(holdOn, pauseBoundOn, maxPauseTicks) && lastRefusalWasParity && Start >= 0 && committedGoal >= 0 && Goal == committedGoal
				&& tick - Start < maxPauseTicks && Used < maxPauseTicks;

		/// <summary>
		/// N2 credit of crawl.parity_floor_pct, one value per game: up = crawl links lost in the corridor within 1500 ticks after a parity pass (the floor let a weak crawl through), down = parity pauses that
		/// reached the pause bound with no own loss in the corridor in that span (the floor held a safe crawl). (up - down) / (up + down) in [-1, 1]; no evidence = null (the estimate is kept).
		/// </summary>
		public static double? FloorSignal(int up, int down) => up + down <= 0 ? null : (up - down) / (double)(up + down);

		/// <summary>The window after a parity pass in which a lost link counts against the floor.</summary>
		public const int PassLossWindowTicks = 1500;

		public static bool LossAfterPass(int lastPassTick, int tick) => lastPassTick >= 0 && tick - lastPassTick <= PassLossWindowTicks;

		/// <summary>A parity pause that ended at the bound counts down only when no corridor loss happened since it started.</summary>
		public static bool QuietPause(int pauseStart, int lastCorridorLossTick) => pauseStart >= 0 && lastCorridorLossTick < pauseStart;

		/// <summary>LEARN-PARITY-SIGNAL-01: a pass tells something about the floor only when it was close to it, a ratio under floor x 1.25; a pass far above the floor would have passed a higher floor too.</summary>
		public const int MarginalPassPct = 125;

		public static bool PassIsMarginal(int ratioPct, int floorPct) => floorPct > 0 && ratioPct * 100L < floorPct * (long)MarginalPassPct;

		/// <summary>The same window below the floor: a refusal is close only at a ratio above floor / 1.25; an army far below would have been refused by a lower floor too.</summary>
		public static bool RefusalIsMarginal(int ratioPct, int floorPct) => floorPct > 0 && ratioPct * (long)MarginalPassPct > floorPct * 100L;

		/// <summary>LEARN-PARITY-SIGNAL-01: the fewest up and down events of one game that give a signal (LearnRule.Balance).</summary>
		public const int MinSignalEvents = 3;
	}
}
