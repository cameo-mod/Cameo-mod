#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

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
	/// </list>
	/// Pure and world-free, for the tests.
	/// </summary>
	public sealed class CrawlParityHold
	{
		/// <summary>The hold start (-1 = none) and the committed goal it is keyed on.</summary>
		public int Start { get; private set; } = -1;
		public int Goal { get; private set; } = -1;

		int admitSince = -1;

		/// <summary>A parity refusal of this plan with <paramref name="committedGoal"/> committed (-1 = none: nothing is held).</summary>
		public void OnRefusal(int committedGoal, int tick)
		{
			admitSince = -1;
			if (committedGoal < 0)
				return;

			if (Goal != committedGoal || Start < 0)
			{
				Goal = committedGoal;
				Start = tick;
			}
		}

		/// <summary>A plan whose parity gate admitted: the hold ends once the admit has lasted <paramref name="clearTicks"/>.</summary>
		public void OnAdmit(int tick, int clearTicks)
		{
			if (Start < 0)
				return;

			if (admitSince < 0)
				admitSince = tick;

			if (tick - admitSince >= clearTicks)
				Clear();
		}

		/// <summary>A same-plan re-commit of the released goal (X2 change 2) gets its hold back.</summary>
		public void Restore(int start, int goal)
		{
			Start = start;
			Goal = goal;
			admitSince = -1;
		}

		public void Clear()
		{
			Start = -1;
			Goal = -1;
			admitSince = -1;
		}

		/// <summary>N4: the hold exists only with its row on, the pause bound on and a bounded pause.</summary>
		public static bool Applies(bool holdOn, bool pauseBoundOn, int maxPauseTicks) => holdOn && pauseBoundOn && maxPauseTicks > 0;

		/// <summary>The stall clock is held at this plan: the last refusal was parity, the hold is keyed on the goal still committed, and its bound has not passed.</summary>
		public bool HoldsClock(int committedGoal, int tick, int maxPauseTicks, bool lastRefusalWasParity, bool holdOn, bool pauseBoundOn) =>
			Applies(holdOn, pauseBoundOn, maxPauseTicks) && lastRefusalWasParity && Start >= 0 && committedGoal >= 0 && Goal == committedGoal
				&& tick - Start < maxPauseTicks;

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
	}
}
