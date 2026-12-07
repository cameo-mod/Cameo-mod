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
	// PERF-PLAYTEST-01 row (Leader GO 12-07).
	public static partial class AblationIds
	{
		// PERF-PLAYTEST-01: the support power slice meters its scan in work units (legality checks inside the slice; every actor a score looks at counts).
		// The 6v6 playtest of 12-07 had 288 ms calls: the whole-world legality filter ran before the slice, and a candidate's score (area queries up to 22 cells) was never metered.
		// Row off = the candidate-count scan of SUPPORTPOWER-SLICE-01, untouched.
		public const string SupportPowerQuota = "sp_quota";
	}
}
