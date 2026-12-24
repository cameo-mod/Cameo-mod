#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING || CAMEO_DEV_TEST_COMPILE
namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// LAG-PROBE-01 (R3, DEV only): a rolling per-window budget for the "slow" rows of one bot. The old lifetime cap (200 rows per bot) was used up by
	/// tick 4440 of an 18 873 tick game, so every later spike was lost (1 378 rows). Here each window of WindowTicks ticks has its own budget, so a late
	/// spike is logged as surely as an early one. Rows of BigUs or more have a budget apart from the smaller ones, so a burst of small rows cannot hide
	/// a large one. M5D-LOG-ROOM-01: BigUs is the 5 ms line of the USER rule and BigCap is wide, so a call the rule counts is lost only in a burst of more than
	/// BigCap of them in one window (build 4 lost 26 rows of 2 ms or more with 16 and 16). Pure counting: no clock, no game state, no randomness.
	/// The row count is bounded by (SmallCap + BigCap) per window.
	/// </summary>
	public sealed class SlowRowWindow
	{
		public const int WindowTicks = 300;
		public const int SmallCap = 16;
		public const int BigCap = 64;
		public const long BigUs = 5000;

		int window = -1;
		int small;
		int big;

		/// <summary>Rows admitted over the whole game.</summary>
		public int Admitted { get; private set; }

		/// <summary>Rows refused over the whole game (their window's budget was used up).</summary>
		public int Dropped { get; private set; }

		/// <summary>Decide whether the call (at this tick, us microseconds long) gets a row. The caller has already applied the minimum duration.</summary>
		public bool Admit(int tick, long us)
		{
			var w = tick / WindowTicks;
			if (w != window)
			{
				window = w;
				small = 0;
				big = 0;
			}

			if (us >= BigUs)
			{
				if (big >= BigCap)
				{
					Dropped++;
					return false;
				}

				big++;
			}
			else
			{
				if (small >= SmallCap)
				{
					Dropped++;
					return false;
				}

				small++;
			}

			Admitted++;
			return true;
		}
	}
}
#endif
