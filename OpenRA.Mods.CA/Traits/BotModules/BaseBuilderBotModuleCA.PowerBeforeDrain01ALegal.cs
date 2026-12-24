#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

// It uses the same cached census and existing plant guards as the hard floor.
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA
	{
		internal bool PowerBeforePlantLegal(ProductionQueue queue, ActorInfo item) =>
			// Check this before the existing rule so it cannot invoke a water scan.
			!Info.NavalProductionTypes.Contains(item.Name)
			&& PowerBeforeDrain01ACompare.Eligible(false,
				HardFloorPlantRuleAllows(queue, item), PowerPlantFitsTarget(item));

		// Called only after HardFloorNeedsPower has refreshed this tick's census.
		internal bool PowerBeforePlantCloses(ActorInfo item) => HardFloorFits(PowerArbiter.PowerChange(item), item.Name);
	}
}
