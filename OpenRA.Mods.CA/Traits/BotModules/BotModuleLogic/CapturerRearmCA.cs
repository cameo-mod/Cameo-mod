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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ENG-REARM-01 (row ub_capturer_rearm; PT1214-ENG): the unit roll's first-copy weight (FirstBoost) is a lifetime flag, "this bot never ordered the type". A capture consumes the engineer, so after the
	/// first one the roll gave an engineer 1-2% of the infantry draw and none was rebuilt (1v1 NW 12-14: one engineer in 19104 ticks, 17 requests, none queued). The rearm makes a capturer type a first copy
	/// AGAIN while the bot has no capturer alive, queued or just started AND the engineer owner reports a capturable target. It reuses the FirstBoost weight and every existing gate (the capturer cap,
	/// the completion interval, one in production at a time); it adds no number. Pure rules: no state, no random number.
	/// </summary>
	public static class CapturerRearm
	{
		/// <summary>True when a capturer type should count as a first copy now: none alive, none queued, none pending in this pass's batch, none started this tick, and a known target exists.</summary>
		public static bool Wanted(int capturersAlive, int capturersQueued, int capturersPending, bool startedThisTick, int knownTargets) =>
			capturersAlive <= 0 && capturersQueued <= 0 && capturersPending <= 0 && !startedThisTick && knownTargets > 0;

		/// <summary>
		/// The next (ordered, rearmed) state of one capturer type. ordered = the roll's "ever ordered" flag; rearmed = this module lifted that flag because of the demand.
		/// Demand and ordered: lift the flag (the type is a first copy again). No demand and rearmed: put the flag back (the boost must not keep growing for a type nobody wants).
		/// Anything else: unchanged. The order itself puts the flag back through NotifyStarted.
		/// </summary>
		public static (bool Ordered, bool Rearmed) Step(bool ordered, bool rearmed, bool wanted)
		{
			if (wanted && ordered)
				return (false, true);

			if (!wanted && rearmed)
				return (true, false);

			return (ordered, rearmed);
		}
	}
}
