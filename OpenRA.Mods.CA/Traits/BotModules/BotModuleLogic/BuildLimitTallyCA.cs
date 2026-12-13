#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	// Orchestrator 12-13 (per-candidate scans): the build-limit count comes from one per-tick tally instead of a world walk per candidate.
	// The tally holds, per name, the owned Buildable actors plus the items queued in the owned shared queues. Reservations are added live.
	public static class BuildLimitTallyCA
	{
		public static void CountOwned(Dictionary<string, int> tally, string name) =>
			tally[name] = tally.GetValueOrDefault(name) + 1;

		// BuildLimitCountFor: the tally for the name plus the reserved count the caller sums over the owned reservers.
		public static int CountFor(IReadOnlyDictionary<string, int> tally, string name, int reserved) =>
			tally.GetValueOrDefault(name) + reserved;
	}
}
