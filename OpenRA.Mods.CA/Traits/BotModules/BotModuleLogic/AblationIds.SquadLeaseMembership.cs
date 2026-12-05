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
	// UBA-SQUAD-01 S3 (UBA_IMPL_PLAN_06 Phase 1).
	public static partial class AblationIds
	{
		// SquadManagerBotModuleCAInfo.SquadLeaseMembership: a unit is claimed when it enters a squad and released when it leaves its
		// last one. Off = the heartbeat alone claims and releases (the old behaviour).
		public const string SquadLeaseMembership = "squad_lease_membership";
	}
}
