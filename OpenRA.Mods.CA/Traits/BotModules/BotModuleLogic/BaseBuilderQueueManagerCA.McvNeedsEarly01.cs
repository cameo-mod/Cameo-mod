#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	// MCV-NEEDS-EARLY-01 (row mcv_needs_early_01). The planner names the building the wanted MCV still misses (from the prerequisites, no type list) and MCV-START-01 puts it first in S2.
	// The tech turn runs before S1 and S2, so radar, helipad, tech centre and the power plants for them took the slots: in game 7cb481e9 the repair facility was wanted at tick 2501 and started at 10991.
	// S2 also asks PickOrPower first, which gives nothing when the building lacks power and no plant is on offer; the planner's own A5 is not asked then. Here the building itself is offered, so A5 picks the plant.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateMcvNeedsEarly;
		bool McvNeedsEarlyOn => McvStartOn && baseBuilder.McvNeedsEarlyArmed && !ablateMcvNeedsEarly.Off(player, AblationIds.McvNeedsEarly01);

		/// <summary>
		/// The missing MCV prerequisite this queue can start now, or null: not in the opening, not while a yard's first or the second refinery is due (they keep their place in S2 and S3), not before its own start delay ends.
		/// The caller adds the gate of the tech turn (refinery and production stand, power is not short, no attack on the core).
		/// </summary>
		string McvNeedNow(BaseBuildSnapshot s, List<ActorInfo> buildable)
		{
			if (s.DefenceQueue || s.OpeningActive || !McvNeedsEarlyOn)
				return null;

			var want = baseBuilder.RefineryLawProvider()?.WantedMcvPrerequisite;
			if (want == null || BuildingDelayRunning(want) || NoSpaceBanned(want) || PlannerTypeInFlight(want) || RefineryFirstStalePrerequisite(want))
				return null;

			if (baseBuilder.YardWantsFirstRefinery() || TechRef2Due(buildable, false))
				return null;

			return GetProducibleBuilding(new HashSet<string> { want }, buildable, a => 0)?.Name;
		}
	}
}
