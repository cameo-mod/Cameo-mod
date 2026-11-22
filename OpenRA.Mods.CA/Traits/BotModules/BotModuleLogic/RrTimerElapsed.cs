#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// What a per-visit countdown measured in WORLD TICKS must subtract (RR_TICK_CENSUS_01 hits #8 to #14, the Fransbot scan timers).
	/// A round-robin gated bot is visited once per N ticks, so "--scanTicks" ran N times too slowly; subtracting the ticks since the
	/// previous visit (BotVisitClock.Elapsed, 1 for an ungated bot or no scheduler) is identical to the old decrement at N = 1.
	/// </summary>
	public static class RrTimerElapsed
	{
		/// <summary>Ticks to subtract this visit; 1 when the row <paramref name="rowId"/> is ablated off (DEV only; a release has no provider).</summary>
		public static int Of(IBot bot, ref AblationLatch latch, string rowId) =>
			latch.Off(bot.Player, rowId) ? 1 : Math.Max(1, BotVisitClock.Of(bot).Elapsed);
	}
}
