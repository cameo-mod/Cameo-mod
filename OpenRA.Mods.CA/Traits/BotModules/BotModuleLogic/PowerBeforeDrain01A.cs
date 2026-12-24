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
	internal static class PowerBeforeDrain01A
	{
		internal static bool CreditProgressivePowerHead(bool enabled, bool isHead, bool queueEnabled,
			bool paused, bool done, bool progressive, long supply, long demand) =>
			enabled && isHead && queueEnabled && !paused && !done && progressive && supply > demand;

		internal static bool HoldZero(bool holding, bool refinery, bool armedDefence, bool noYardMcv,
			long supply, long demand) => holding && !refinery && !armedDefence && !noYardMcv
			&& supply <= demand && demand == 0;

		internal static bool SuppressPower(bool mayIssue, bool refinery, bool armedDefence, bool noYardMcv,
			long supply, long demand) => !mayIssue && !refinery && !armedDefence && !noYardMcv && supply > demand;

		internal static bool OfferPlant(bool shortage, bool queueable, bool holding, bool mayIssue) =>
			shortage && queueable && (holding || mayIssue);
	}
}
