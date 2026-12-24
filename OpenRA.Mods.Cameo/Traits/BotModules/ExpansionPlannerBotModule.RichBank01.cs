#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// RICH-BANK-01 (row rich_bank_production_01), the planner side: may the next refinery be the first one of a field? It reads the claim order and the refineries themselves, so it
	// does not depend on refinery_first_01 or ref_first_service_01. The answer is strict: one open field without a refinery is enough, whatever its place in the order.
	public partial class ExpansionPlannerBotModule
	{
		bool IBotExpansionTargetProvider.ReachedFieldUnserved(uint producerId)
		{
			// Unknown = true, so the refinery keeps its place. A bound yard without its refinery is an unserved field too.
			if (!LawActive || !RefDemandZones || ((IBotExpansionTargetProvider)this).RefineryHandoffWanted(producerId))
				return true;

			var tick = world.WorldTick;
			var served = 0;
			foreach (var i in keptClaimOrder)
			{
				// Parked, reserved, on its way or at its cap: the next refinery does not go there.
				if (i >= anchors.Count || i >= anchorFieldIds.Length || AnchorBlockedForClaims(i, tick))
					continue;

				if (RefineryFirstOpen(i, tick))
					return true;

				served++;
			}

			return served == 0;
		}
	}
}
