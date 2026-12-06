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
	// UBA-CORE-02-STALE.
	public static partial class AblationIds
	{
		// BotUnitLeaseRegistryInfo.StaleOrderGuard: the order gate refuses a queued order whose issuer-held lease (token, revision) moved on. Off = no stamp, nothing refused.
		public const string StaleOrderGuard = "stale_order_guard";
	}
}
