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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		// EXP-REF-EARLY-SEARCH-01: the cells of this yard's field for the search while its refinery is in production. The guards of RefineryHandoffFartherCells; its pace is neither asked nor used up.
		IReadOnlyCollection<CPos> IBotExpansionTargetProvider.RefineryHandoffEarlyCells(uint producerId)
		{
			if (!ExpRefTxnOn || !LawActive || fields == null || yardRefineryHandoff.FieldFor(producerId) is not int field
				|| field < 0 || field >= fields.Count || !refineryTxn.FartherScanOpen(producerId, world.WorldTick) || ResourceFieldServedOrPending(field))
				return null;

			return fields[field].Cells;
		}
	}
}
