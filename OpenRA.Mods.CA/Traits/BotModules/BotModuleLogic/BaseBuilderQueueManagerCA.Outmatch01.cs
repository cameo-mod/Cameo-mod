#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// OUTMATCH-01 stage 1 (row outmatch_01), the building side. Owner: Fable. The unit builder owns the deficit (one scan, one row, one set of knobs); this
	// manager only reads the cash it asks to be kept for units. The queue-busy rescue (QUEUE-BUSY-01/02) does not read it: a queue is never left idle for it.
	partial class BaseBuilderQueueManagerCA
	{
		UnitBuilderBotModuleCA outmatchUnits;
		bool outmatchResolved;

		int OutmatchReserve()
		{
			if (!outmatchResolved)
			{
				outmatchUnits = player.PlayerActor.TraitsImplementing<UnitBuilderBotModuleCA>().FirstEnabledTraitOrDefault();
				outmatchResolved = true;
			}

			return outmatchUnits != null ? outmatchUnits.OutmatchExtraReserve() : 0;
		}
	}
}
