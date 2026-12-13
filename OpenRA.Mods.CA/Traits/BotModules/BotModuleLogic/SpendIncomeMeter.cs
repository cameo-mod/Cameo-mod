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

using System;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// M8-0 (BOT_ECONOMY_SPEND_PRIORITY_DESIGN_01 section 6; addendum 02 N3). Measures a player's income
	/// as the net change of PlayerResources.Earned between samples, grouped into fixed windows.
	/// Earned counts harvest, oil-derrick income, passive income and bounties. Refunds do not raise it:
	/// GiveCash and GiveResources skip Earned when isRefund is set (PlayerResources.cs:138, :185), and they
	/// reduce Spent instead. The storage cap takes overflow back out of Earned (PlayerResources.cs:145), so
	/// the net change is the income that actually fit. A negative net is kept (signed) and counted.
	/// Shadow only: M8-0 has no reader. Nothing in the bot decides on this value.
	/// </summary>
	public sealed class SpendIncomeMeter
	{
		readonly int windowTicks;
		bool primed;
		long lastEarned;
		long windowStart;
		long windowIncome;
		long negativeSamples;

		public SpendIncomeMeter(int windowTicks)
		{
			if (windowTicks <= 0)
				throw new ArgumentOutOfRangeException(nameof(windowTicks), "windowTicks must be positive.");
			this.windowTicks = windowTicks;
		}

		public int WindowTicks => windowTicks;

		/// <summary>Number of samples where Earned fell (the storage cap took income back). A diagnostic, not an error.</summary>
		public long NegativeSamples => negativeSamples;

		/// <summary>
		/// Feed the current Earned reading at this tick. The first call only primes the meter.
		/// Returns true when a window closes on this sample, with that window's net income.
		/// </summary>
		public bool Sample(long tick, long earned, out long closedWindowIncome)
		{
			closedWindowIncome = 0;
			if (!primed)
			{
				primed = true;
				lastEarned = earned;
				windowStart = tick;
				return false;
			}

			var delta = earned - lastEarned;
			lastEarned = earned;
			if (delta < 0)
				negativeSamples++;
			windowIncome += delta;

			if (tick - windowStart < windowTicks)
				return false;

			closedWindowIncome = windowIncome;
			windowIncome = 0;
			windowStart = tick;
			return true;
		}
	}
}
