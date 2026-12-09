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
	// CONSOLIDATE-FINISH slice R.
	public static partial class AblationIds
	{
		// BotUnitLeaseRegistryInfo.ExactReleases: modules end a lease through BotMissionLease.EndExact / EndHeld, by its current token. Off = the legacy owner-only Release.
		public const string LeaseExactReleases = "lease_exact_releases";
	}
}
