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
	/// <summary>
	/// DEFENCE-READY-01 slice 1 (USER D1, DEFENCE_READY_DESIGN_03 section 5b): the pure rules of the forecast hold of a READY defence. The hold itself runs on
	/// the READY watchdog's clock (BaseFix02CA.HoldExpired over ReadyHeldTicks), so there is one clock and the hold never outlives ReadyWatchdogTicks.
	/// </summary>
	public static class DefenceReadyHold
	{
		/// <summary>The hold window: the configured (later learned) window, never longer than the watchdog (DESIGN_03 B2: min(window, ReadyWatchdogTicks)).</summary>
		public static int Window(int windowTicks, int watchdogTicks) => Math.Max(0, Math.Min(windowTicks, watchdogTicks));

		/// <summary>A hold is wanted when the row is on, the provider asks for it and the forecast arrival lies inside the window. The watchdog
		/// conditions (on, not expired) are checked by the caller on the shared clock, after this cheap test.</summary>
		public static bool Wanted(bool on, bool providerWants, int etaTicks, int windowTicks, int watchdogTicks) =>
			on && providerWants && etaTicks >= 0 && etaTicks <= Window(windowTicks, watchdogTicks);

		/// <summary>The whole rule in one place, for tests: wanted, the watchdog on (fail open: no watchdog = no hold) and the shared clock not expired.</summary>
		public static bool Holds(bool on, bool providerWants, int etaTicks, int windowTicks, bool watchdogOn, int now, int heldSince, int watchdogTicks) =>
			Wanted(on, providerWants, etaTicks, windowTicks, watchdogTicks) && watchdogOn && !BaseFix02CA.HoldExpired(true, now, heldSince, watchdogTicks);
	}
}
