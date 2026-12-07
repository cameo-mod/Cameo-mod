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
	/// HARV-CAP-01 (USER ruling HARV-VALUE, RCA ARMY_SIZE_RCA_01): the harvester cap is a credit value that grows with the refineries that STAND.
	/// Cap = value per refinery (learned knob <see cref="Knob"/>, prior 4000) x standing refineries. Every own actor with the Harvester trait counts
	/// at its build cost, and so does every harvester already queued. Pure rules, free of world state, for the tests.
	/// </summary>
	public static class HarvesterRefineryCap
	{
		public const string Knob = "harv.value_per_refinery";

		/// <summary>
		/// Safety bounds only (USER 12-07: 4000 is the learned norm, there is no hard limit). The floor of 1 keeps the value positive for the
		/// geometric mean; <see cref="Cap"/> and <see cref="Verdict"/> compute in long, so the ceiling is the int range. Neither bound is learned.
		/// </summary>
		public const int MinPerRefinery = 1;
		public const int MaxPerRefinery = int.MaxValue;

		public const string ReasonFirst = "first_harvester";
		public const string ReasonUnder = "under_refinery_value_cap";
		public const string ReasonHold = "refinery_value_cap";

		public static int Cap(int valuePerRefinery, int standingRefineries) =>
			(int)Math.Min(int.MaxValue, (long)Math.Max(0, valuePerRefinery) * Math.Max(0, standingRefineries));

		/// <summary>
		/// The verdict for one more harvester of <paramref name="nextCost"/>. With no harvester alive or queued one is always admitted
		/// (TIER-01 R1: a cap below one harvester's cost never leaves a seat without income). Otherwise the live value, the queued value
		/// and the next cost together must stay at or under the cap.
		/// </summary>
		public static string Verdict(int liveHarvesters, int queuedHarvesters, int cap, int liveValue, int queuedValue, int nextCost)
		{
			if (liveHarvesters <= 0 && queuedHarvesters <= 0)
				return ReasonFirst;

			return (long)liveValue + queuedValue + nextCost <= cap ? ReasonUnder : ReasonHold;
		}

		public static bool Admits(string verdict) => verdict != ReasonHold;
	}
}
