#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion
namespace OpenRA.Mods.CA.Traits
{
	// UBA-LEASE-MIGRATE slice 1.
	public static partial class AblationIds
	{
		// BotUnitLeaseRegistryInfo.MissionCallers: the migrated callers (MCV retarget, harvester reassign, squad move) use BeginMission / TryRenewExpected. Off = they use TryClaim as before.
		public const string LeaseMissionCallers = "lease_mission_callers";
	}
}
