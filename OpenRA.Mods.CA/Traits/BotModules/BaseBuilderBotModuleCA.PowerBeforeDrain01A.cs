#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Frozen;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablatePowerBeforeDrain01A;
		internal FrozenDictionary<string, int> PowerBeforeRank;
		internal bool PowerBeforeDrain01AOn => Info.PowerBeforeDrain01A && switchesActive
			&& !ablatePowerBeforeDrain01A.Off(player, AblationIds.PowerBeforeDrain01A);

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void PowerBeforeRefusal(string item)
		{
#if CAMEO_DEV_LOGGING
			if (!CameoTelemetry.Enabled(world))
				return;

			Log.Write("debug", $"POWER-BEFORE-DRAIN-01A seat={player.ClientIndex} tick={world.WorldTick} item={item} "
				+ $"supply={hardFloorSupply} demand={hardFloorDemand} reserved={hardFloorReservedDrain} forecast=0 verdict=hold");
#endif
		}
	}
}
