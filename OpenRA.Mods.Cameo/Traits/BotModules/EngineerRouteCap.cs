#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// ENGINEER-CAPTURE-02 (USER ruling 12-06): the number of SafeRoute searches per world tick is a LEARNED value under a HARD perf cap. Pure (no World): the one place the clamp lives.
	/// The learned knob <see cref="Knob"/> (per-mille of the prior, read through IBotLearnedKnobs like every other learned knob) can only choose a count from 1 up to the hard cap;
	/// it can never raise the per-search expansion budget (that stays SafeRouteExpansionBudget) and it never removes the cap. No provider, an unknown knob or a hard cap below 1 = the prior.
	/// Release plays the accepted snapshot; training is DEV-only (DESIGNER rule), so this class only READS.
	/// </summary>
	public static class EngineerRouteCap
	{
		public const string Knob = "engineer.route_calls";

		/// <summary>The lowest count a tick may run once the cap is on: a cap of 0 would refuse every search and the engineers would never be assigned.</summary>
		public const int Floor = 1;

		/// <summary>
		/// The per-tick search count. <paramref name="prior"/> is SafeRouteCallsPerTick (0 = unlimited, the ENG-ROUTE-01 meaning, and then nothing is learned);
		/// <paramref name="hardCap"/> is SafeRouteCallsHardCap, the static upper bound a learned value never passes (a value below 1 leaves the prior as the only bound).
		/// </summary>
		public static int Effective(IBotLearnedKnobs provider, int prior, int hardCap)
		{
			if (prior <= 0)
				return prior;

			var upper = hardCap >= Floor ? hardCap : prior;
			return RefineryLearn.Resolve(provider, Knob, prior, Floor, Math.Max(Floor, upper));
		}
	}
}
